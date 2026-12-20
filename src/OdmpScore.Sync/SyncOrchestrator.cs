using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>What the orchestrator remembers of a match between runs.</summary>
/// <param name="CompletedSent">A <c>match.completed</c> (or corrected) has gone out: the next end is a <c>match.corrected</c>.</param>
/// <param name="AnythingSent">At least one message left the program: deleting the match needs a <c>match.deleted</c>.</param>
public sealed record MatchSyncState(bool CompletedSent, bool AnythingSent);

/// <summary>Keeps <see cref="MatchSyncState"/> across restarts; implemented by storage.</summary>
public interface IMatchSyncStore
{
    IReadOnlyDictionary<string, MatchSyncState> Load();

    void Save(IReadOnlyDictionary<string, MatchSyncState> states);
}

/// <summary>What went wrong inside the program when a message was made.</summary>
public enum DiagnosticKind
{
    /// <summary>The message failed the sender's own validation: a program fault. Nothing was queued.</summary>
    InvalidMessage,

    /// <summary>The receiver is known not to take the message (rules, sides, type, detail). Nothing was queued.</summary>
    CapabilityMismatch,

    /// <summary>The receiver takes neither <c>visits</c> nor <c>result</c>.</summary>
    NoDetailLevel,

    /// <summary>An unexpected exception while making the message; the game goes on.</summary>
    InternalError,
}

/// <summary>A diagnosis for the operator: the game is not blocked, the match is just not (fully) synchronised.</summary>
/// <param name="At">When.</param>
/// <param name="MatchId">The match.</param>
/// <param name="Kind">What kind of problem.</param>
/// <param name="Message">A short text.</param>
/// <param name="Details">One line per finding, <c>code path: message</c>.</param>
public sealed record SyncDiagnostic(DateTimeOffset At, string MatchId, DiagnosticKind Kind, string Message, IReadOnlyList<string> Details);

public sealed class SyncDiagnosticEventArgs(SyncDiagnostic diagnostic) : EventArgs
{
    public SyncDiagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>
/// Joins the game to the transport: every change of an attached match becomes a snapshot message
/// (map, validate, check against the capabilities) and is queued; the outbox, revisions and rejects are handled behind it.
/// The game is never blocked: nothing here waits for the network, and faults become diagnoses.
/// The host calls <see cref="TickAsync"/> from a timer (see <see cref="SuggestedDelay"/>).
/// </summary>
public sealed class SyncOrchestrator : ISnapshotSource, IDisposable
{
    /// <summary>The longest a host should wait between ticks, so capabilities are read and the outbox noticed in time.</summary>
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(60);

    private const int MaxDiagnostics = 100;

    private readonly IClock _clock;
    private readonly Outbox _outbox;
    private readonly CapabilitiesProvider _capabilities;
    private readonly IMatchSyncStore _store;
    private readonly Func<SourceInfo> _source;
    private readonly Func<Envelope<MatchDto>, ValidationResult> _validate;
    private readonly object _gate = new();
    private readonly Dictionary<string, Tracked> _tracked = [];
    private readonly Dictionary<string, MatchSyncState> _states;
    private readonly Dictionary<string, string> _pendingType = [];
    private readonly List<SyncDiagnostic> _diagnostics = [];

    /// <param name="validate">The sender's own validation; the default is <see cref="OdmpValidator.Validate(Envelope{MatchDto})"/> (a seam for tests).</param>
    public SyncOrchestrator(
        IClock clock,
        Outbox outbox,
        CapabilitiesProvider capabilities,
        IMatchSyncStore store,
        Func<SourceInfo> source,
        Func<Envelope<MatchDto>, ValidationResult>? validate = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(source);
        _clock = clock;
        _outbox = outbox;
        _capabilities = capabilities;
        _store = store;
        _source = source;
        _validate = validate ?? OdmpValidator.Validate;
        _states = new Dictionary<string, MatchSyncState>(store.Load(), StringComparer.Ordinal);
        Policy = new RejectPolicy(outbox, capabilities, this, clock);
        _outbox.Progress += OnOutboxProgress;
    }

    /// <summary>The handling of rejects: notices, the stop after <c>unauthorized</c>, the operator's fixture decisions.</summary>
    public RejectPolicy Policy { get; }

    /// <summary>Raised for every diagnosis, outside the internal lock.</summary>
    public event EventHandler<SyncDiagnosticEventArgs>? Diagnostic;

    /// <summary>
    /// Raised after a message was put into the outbox (every change of an attached match), outside the internal lock.
    /// A host uses it to wake its sending loop at once instead of waiting for the next tick.
    /// </summary>
    public event EventHandler? Queued;

    /// <summary>The latest diagnoses (up to 100), oldest first.</summary>
    public IReadOnlyList<SyncDiagnostic> Diagnostics
    {
        get
        {
            lock (_gate)
            {
                return [.. _diagnostics];
            }
        }
    }

    /// <summary>How long until the outbox has something due (zero if now), or <c>null</c> if nothing waits.</summary>
    public TimeSpan? NextWake => _outbox.NextDue is { } due ? TimeSpan.FromTicks(Math.Max(0, (due - _clock.Now).Ticks)) : null;

    /// <summary>The time a host should wait before the next <see cref="TickAsync"/>.</summary>
    public TimeSpan SuggestedDelay => NextWake is { } wake && wake < IdleInterval ? wake : IdleInterval;

    /// <summary>The remembered state of a match, or <c>null</c>.</summary>
    public MatchSyncState? StateOf(Guid matchId)
    {
        lock (_gate)
        {
            return _states.GetValueOrDefault(Id(matchId));
        }
    }

    /// <summary>
    /// Starts synchronising a match: its current state is queued at once and every later change follows.
    /// Attach a match again after a restart; what was sent before is remembered.
    /// </summary>
    public void Attach(MatchSession session, MatchMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var id = Id(session.Snapshot.MatchId);
        var tracked = new Tracked(session, metadata ?? new MatchMetadata());
        tracked.Handler = (_, args) => Queue(id, tracked, args.Snapshot);

        lock (_gate)
        {
            if (_tracked.TryGetValue(id, out var old))
            {
                old.Session.MatchChanged -= old.Handler;
            }

            _tracked[id] = tracked;
        }

        session.MatchChanged += tracked.Handler;
        Queue(id, tracked, session.Snapshot);
    }

    /// <summary>
    /// Sends the current state of a match once more without following it afterwards, e.g. a match of the history: a finished match
    /// whose <c>match.completed</c> has gone out becomes a <c>match.corrected</c>, otherwise it goes out as <c>match.completed</c>.
    /// </summary>
    public void Resend(MatchSession session, MatchMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        Attach(session, metadata);
        Detach(session.Snapshot.MatchId);
    }

    /// <summary>
    /// Sends a match once more from a saved state that has no session (e.g. read from a CSV file): the message is made from the
    /// <paramref name="snapshot"/> with its own <c>match_id</c>, takes the next revision of that match and is a
    /// <c>match.corrected</c> if a completion has gone out before, else a <c>match.completed</c> or <c>match.updated</c>.
    /// The match is not followed afterwards.
    /// </summary>
    public void ResendSnapshot(MatchSnapshot snapshot, MatchMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        QueueSnapshot(Id(snapshot.MatchId), metadata ?? new MatchMetadata(), false, snapshot);
    }

    /// <summary>Sends a match read from a CSV file; see <see cref="ResendSnapshot"/>.</summary>
    public void Resend(CsvImportResult imported)
    {
        ArgumentNullException.ThrowIfNull(imported);
        var info = imported.Info;
        ResendSnapshot(imported.Snapshot, new MatchMetadata(info.Event, info.MatchNumber, info.FixtureId, info.Ranked));
    }

    /// <summary>Stops following a match (e.g. when it is closed); queued messages stay.</summary>
    public void Detach(Guid matchId)
    {
        var id = Id(matchId);
        lock (_gate)
        {
            if (_tracked.Remove(id, out var tracked))
            {
                tracked.Session.MatchChanged -= tracked.Handler;
            }
        }
    }

    /// <summary>Changes the optional data of a match (event, number, fixture, ranked) and queues the new state.</summary>
    public void SetMetadata(Guid matchId, MatchMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var id = Id(matchId);
        Tracked? tracked;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(id, out tracked))
            {
                return;
            }

            tracked.Metadata = metadata;
        }

        Queue(id, tracked, tracked.Session.Snapshot);
    }

    /// <summary>
    /// Fixture decision after <c>unknown_fixture</c>/<c>fixture_taken</c>: the match goes on without a fixture. The message kept goes out
    /// under the same revision (if it was sent) and every later snapshot leaves the fixture out. <c>false</c> if the match is not waiting.
    /// </summary>
    public bool ResendWithoutFixture(Guid matchId) => DecideFixture(matchId, null);

    /// <summary>Fixture decision: the match goes on under another fixture (see <see cref="ResendWithoutFixture"/>).</summary>
    public bool ResendWithFixture(Guid matchId, string fixtureId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureId);
        return DecideFixture(matchId, fixtureId);
    }

    /// <summary>Fixture decision: give the message up and stop following the match (it can be attached again later).</summary>
    public bool StopSyncing(Guid matchId)
    {
        var id = Id(matchId);
        if (!IsWaitingForFixture(id))
        {
            return false;
        }

        Detach(matchId);
        return Policy.Discard(id);
    }

    private bool IsWaitingForFixture(string id) =>
        Policy.WaitingFor(id) is OdmpErrorCodes.UnknownFixture or OdmpErrorCodes.FixtureTaken;

    private bool DecideFixture(Guid matchId, string? fixtureId)
    {
        var id = Id(matchId);
        if (!IsWaitingForFixture(id))
        {
            return false;
        }

        lock (_gate)
        {
            if (_tracked.TryGetValue(id, out var tracked))
            {
                tracked.Metadata = tracked.Metadata with { FixtureId = fixtureId };
            }
        }

        return Policy.ResendWithFixture(id, fixtureId);
    }

    /// <summary>
    /// The match is thrown away. If anything of it left the program a <c>match.deleted</c> follows (next revision); if not, it is
    /// forgotten without a trace. Either way the match is detached.
    /// </summary>
    public void Withdraw(Guid matchId)
    {
        var id = Id(matchId);
        Detach(matchId);

        bool sent;
        lock (_gate)
        {
            sent = _states.GetValueOrDefault(id)?.AnythingSent ?? false;
        }

        if (!sent && !_outbox.Items.Any(i => i.MatchId == id && i.Revision is not null))
        {
            _outbox.Discard(id);
            lock (_gate)
            {
                _pendingType.Remove(id);
                _states.Remove(id);
                SaveStates();
            }

            return;
        }

        try
        {
            var message = OdmpMapper.MapDeletion(matchId, 1, _clock.Now, _source());
            var check = OdmpValidator.Validate(message);
            if (!check.IsValid)
            {
                Report(id, DiagnosticKind.InvalidMessage, "The deletion failed the program's own validation.", Describe(check));
                return;
            }

            _outbox.Enqueue(id, OdmpJson.SerializeToUtf8Bytes(message));
            lock (_gate)
            {
                _pendingType[id] = OdmpTypes.MatchDeleted;
            }

            Queued?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(id, DiagnosticKind.InternalError, "The deletion could not be queued.", [ex.Message]);
        }
    }

    /// <summary>One round of work: reads the capabilities if due, then sends what is due. Never throws for network or receiver trouble; returns how many messages were sent.</summary>
    public async Task<int> TickAsync(CancellationToken cancellationToken = default)
    {
        await _capabilities.RefreshIfDueAsync(cancellationToken).ConfigureAwait(false);
        return await Policy.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _outbox.Progress -= OnOutboxProgress;
        lock (_gate)
        {
            foreach (var tracked in _tracked.Values)
            {
                tracked.Session.MatchChanged -= tracked.Handler;
            }

            _tracked.Clear();
        }

        Policy.Dispose();
    }

    /// <inheritdoc/>
    public byte[]? Rebuild(string matchId, CapabilitiesDto capabilities, RejectDto reject)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(reject);

        var template = _outbox.TemplateOf(matchId);
        if (template is null)
        {
            return null;
        }

        var read = OdmpJson.Read<Envelope<MatchDto>>(template);
        if (!read.IsSuccess)
        {
            // A deletion or something else that cannot be made to fit.
            return null;
        }

        var current = read.Value!;

        Tracked? tracked;
        lock (_gate)
        {
            _tracked.TryGetValue(matchId, out tracked);
        }

        string? target;
        if (reject.Code == OdmpErrorCodes.TooLarge)
        {
            // Smaller: only the step from visits down to result is possible; later snapshots stay at result.
            target = current.Payload.DetailLevel == OdmpDetailLevels.Visits && capabilities.DetailLevels.Contains(OdmpDetailLevels.Result)
                ? OdmpDetailLevels.Result
                : null;
            if (target is not null && tracked is not null)
            {
                tracked.ResultOnly = true;
            }
        }
        else
        {
            target = tracked?.ResultOnly == true
                ? (capabilities.DetailLevels.Contains(OdmpDetailLevels.Result) ? OdmpDetailLevels.Result : null)
                : CapabilityChecker.ChooseDetailLevel(capabilities);
        }

        if (target is null || target == current.Payload.DetailLevel)
        {
            // Nothing can be changed to make it fit (rules, sides, type …): the message is given up.
            return null;
        }

        if (target == OdmpDetailLevels.Result)
        {
            return MessageRevision.ToResultLevel(template);
        }

        return tracked is null ? null : Build(matchId, tracked.Metadata, tracked.Session.Snapshot, MatchDetail.Visits, capabilities: null);
    }

    private static string Id(Guid matchId) => matchId.ToString("D");

    /// <summary>
    /// When set, the messages of the match are made and queued behind the game (in order), so an input does not wait for validation and the
    /// disk; <see cref="BackgroundWriter.Flush"/> waits for them. Without it they are queued before the call returns.
    /// </summary>
    public BackgroundWriter? Writer { get; set; }

    private void Queue(string id, Tracked tracked, MatchSnapshot snapshot)
    {
        var metadata = tracked.Metadata;
        var resultOnly = tracked.ResultOnly;
        if (Writer is { } writer)
        {
            writer.Post(() => QueueSnapshot(id, metadata, resultOnly, snapshot));
        }
        else
        {
            QueueSnapshot(id, metadata, resultOnly, snapshot);
        }
    }

    private void QueueSnapshot(string id, MatchMetadata metadata, bool resultOnly, MatchSnapshot snapshot)
    {
        try
        {
            var caps = _capabilities.State;
            var detail = DetailFor(resultOnly, caps.Capabilities);
            if (detail is null)
            {
                Report(id, DiagnosticKind.NoDetailLevel, "The receiver takes neither visits nor result.", []);
                return;
            }

            var built = Build(id, metadata, snapshot, detail.Value, caps.IsKnown ? caps.Capabilities : null);
            if (built is not null)
            {
                // While the operator has to decide about the fixture, newer snapshots wait with the kept one instead of being refused again.
                var waiting = Policy.WaitingFor(id);
                var hold = waiting is OdmpErrorCodes.UnknownFixture or OdmpErrorCodes.FixtureTaken ? waiting : null;
                _outbox.Enqueue(id, built, hold);
                Queued?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The game must go on whatever happens here.
            Report(id, DiagnosticKind.InternalError, "The state of the match could not be queued.", [ex.Message]);
        }
    }

    // Returns the message bytes (revision not fixed), or null after a diagnosis was reported.
    private byte[]? Build(string id, MatchMetadata metadata, MatchSnapshot snapshot, MatchDetail detail, CapabilitiesDto? capabilities)
    {
        bool completedSent;
        lock (_gate)
        {
            completedSent = _states.GetValueOrDefault(id)?.CompletedSent ?? false;
        }

        var type = OdmpMapper.TypeFor(snapshot, completedSent);
        var message = OdmpMapper.MapMatch(snapshot, detail, metadata, 1, _clock.Now, _source(), type);

        var check = _validate(message);
        if (!check.IsValid)
        {
            Report(id, DiagnosticKind.InvalidMessage, "The message failed the program's own validation.", Describe(check));
            return null;
        }

        if (capabilities is not null)
        {
            var violations = CapabilityChecker.CheckMessage(capabilities, message);
            if (violations.Count > 0)
            {
                Report(id, DiagnosticKind.CapabilityMismatch, "The receiver does not take this match.", [.. violations.Select(v => $"{v.Code} {v.Member}: {v.Message}")]);
                return null;
            }
        }

        lock (_gate)
        {
            _pendingType[id] = type;
        }

        return OdmpJson.SerializeToUtf8Bytes(message);
    }

    private static MatchDetail? DetailFor(bool resultOnly, CapabilitiesDto capabilities)
    {
        if (resultOnly)
        {
            return capabilities.DetailLevels.Contains(OdmpDetailLevels.Result) ? MatchDetail.Result : null;
        }

        return CapabilityChecker.ChooseDetailLevel(capabilities) switch
        {
            OdmpDetailLevels.Visits => MatchDetail.Visits,
            OdmpDetailLevels.Result => MatchDetail.Result,
            _ => null,
        };
    }

    private void OnOutboxProgress(object? sender, OutboxEventArgs e)
    {
        if (e.Revision is null)
        {
            return;
        }

        lock (_gate)
        {
            var state = _states.GetValueOrDefault(e.MatchId) ?? new MatchSyncState(false, false);
            var completed = state.CompletedSent
                || (_pendingType.GetValueOrDefault(e.MatchId) is OdmpTypes.MatchCompleted or OdmpTypes.MatchCorrected);
            var updated = new MatchSyncState(completed, true);
            if (updated != state)
            {
                _states[e.MatchId] = updated;
                SaveStates();
            }
        }
    }

    private void SaveStates() => _store.Save(new Dictionary<string, MatchSyncState>(_states, StringComparer.Ordinal));

    private static List<string> Describe(ValidationResult result) =>
        [.. result.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")];

    private void Report(string id, DiagnosticKind kind, string message, IReadOnlyList<string> details)
    {
        var diagnostic = new SyncDiagnostic(_clock.Now, id, kind, message, details);
        lock (_gate)
        {
            _diagnostics.Add(diagnostic);
            if (_diagnostics.Count > MaxDiagnostics)
            {
                _diagnostics.RemoveAt(0);
            }
        }

        Diagnostic?.Invoke(this, new SyncDiagnosticEventArgs(diagnostic));
    }

    private sealed class Tracked(MatchSession session, MatchMetadata metadata)
    {
        public MatchSession Session { get; } = session;

        public MatchMetadata Metadata { get; set; } = metadata;

        public bool ResultOnly { get; set; }

        public EventHandler<MatchChangedEventArgs> Handler { get; set; } = (_, _) => { };
    }
}
