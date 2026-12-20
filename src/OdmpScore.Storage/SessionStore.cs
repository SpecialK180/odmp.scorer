using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Storage;

/// <summary>The rules of a stored match.</summary>
public sealed record StoredRules(
    int StartScore,
    InRule In,
    OutRule Out,
    BullRule Bull,
    MatchFormat Format,
    int LegsToWin,
    int? MaxLegs = null,
    int? SetsToWin = null,
    int? MaxRounds = null);

/// <summary>
/// A stored side: a human by name (with a <paramref name="Partner"/> for doubles), or a computer opponent by level; both may have a handicap.
/// The ids are those of the players in the receiving system (<c>null</c> = none).
/// </summary>
public sealed record StoredSide(
    string? Name = null,
    int? ComputerLevel = null,
    int? StartScore = null,
    string? Partner = null,
    string? ExternalId = null,
    string? PartnerExternalId = null);

/// <summary>
/// A match as <c>session.json</c> holds it: how it was set up and the journal of everything done since.
/// The journal rebuilds the state, the end time and the undo steps (<see cref="MatchSession.Restore"/>).
/// </summary>
public sealed record StoredSession(
    Guid MatchId,
    DateTimeOffset PlayedAt,
    StoredRules Rules,
    IReadOnlyList<StoredSide> Sides,
    bool ChangeStarterAtNewSet,
    IReadOnlyList<SessionCommand> Journal,
    MatchMetadata? Metadata = null,
    bool RecordThrowers = false)
{
    /// <summary>The version of the <c>session.json</c> format this program writes.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Takes down a session.</summary>
    public static StoredSession From(MatchSession session, MatchMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(metadata);
        var snapshot = session.Snapshot;
        var r = snapshot.Rules;
        return new StoredSession(
            snapshot.MatchId,
            snapshot.PlayedAt,
            new StoredRules(r.StartScore, r.In, r.Out, r.Bull, r.Format, r.LegsToWin, r.MaxLegs, r.SetsToWin, r.MaxRounds),
            [.. snapshot.Sides.Select(s => new StoredSide(
                s.IsComputer ? null : s.Players[0].Name,
                s.ComputerLevel,
                s.StartScore,
                s.IsTeam ? s.Players[1].Name : null,
                s.IsComputer ? null : s.Players[0].ExternalId,
                s.IsTeam ? s.Players[1].ExternalId : null))],
            session.ChangeStarterAtNewSet,
            session.Journal,
            metadata,
            session.RecordThrowers);
    }

    /// <summary>Rebuilds the session by playing the journal again; a stored match that does not fit the rules of the program is an error.</summary>
    public Result<RestoredMatch> ToSession(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        var rules = GameRules.Create(Rules.StartScore, Rules.In, Rules.Out, Rules.Bull, Rules.Format, Rules.LegsToWin, Rules.MaxLegs, Rules.SetsToWin, Rules.MaxRounds);
        if (!rules.IsSuccess)
        {
            return Result<RestoredMatch>.Fail(rules.Error.Code, rules.Error.Message);
        }

        var sides = new List<Side>();
        foreach (var stored in Sides)
        {
            var side = stored.ComputerLevel is { } level
                ? Side.Computer(level, stored.StartScore)
                : stored.Partner is not null
                    ? Side.Team(stored.Name, stored.Partner, stored.StartScore, stored.ExternalId, stored.PartnerExternalId)
                    : Side.Human(stored.Name, stored.StartScore, stored.ExternalId);
            if (!side.IsSuccess)
            {
                return Result<RestoredMatch>.Fail(side.Error.Code, side.Error.Message);
            }

            sides.Add(side.Value);
        }

        var session = MatchSession.Restore(rules.Value, sides, ChangeStarterAtNewSet, MatchId, PlayedAt, Journal, clock, RecordThrowers);
        return session.IsSuccess
            ? Result<RestoredMatch>.Success(new RestoredMatch(session.Value, Metadata ?? new MatchMetadata()))
            : Result<RestoredMatch>.Fail(session.Error.Code, session.Error.Message);
    }
}

/// <summary>A match rebuilt from its file, with the optional data to send along.</summary>
public sealed record RestoredMatch(MatchSession Session, MatchMetadata Metadata);

/// <summary>What <see cref="SessionStore.Load"/> found.</summary>
/// <param name="Status"><see cref="StoreStatus.Ok"/> only if a match was rebuilt.</param>
/// <param name="Match">The rebuilt match, if <paramref name="Status"/> is Ok.</param>
/// <param name="Detail">Why not.</param>
/// <param name="CorruptPath">Where an unusable file was put.</param>
public sealed record SessionLoad(StoreStatus Status, RestoredMatch? Match, string? Detail = null, string? CorruptPath = null);

/// <summary><c>session.json</c>: the running match, written after every change, read at start to offer to go on.</summary>
public sealed class SessionStore
{
    private readonly VersionedJsonFile<StoredSession> _file;

    public SessionStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _file = new VersionedJsonFile<StoredSession>(paths.Session, StoredSession.SchemaVersion);
    }

    /// <summary>Reads the stored match and plays its journal again. An unreadable file, or a journal that cannot be played, is set aside, not deleted.</summary>
    public SessionLoad Load(IClock clock)
    {
        var read = _file.Load();
        if (!read.IsOk)
        {
            return new SessionLoad(read.Status, null, read.Detail, read.CorruptPath);
        }

        var restored = read.Value!.ToSession(clock);
        if (restored.IsSuccess)
        {
            return new SessionLoad(StoreStatus.Ok, restored.Value);
        }

        var moved = _file.MoveAside(restored.Error.Message);
        return new SessionLoad(StoreStatus.Corrupt, null, restored.Error.Message, moved);
    }

    /// <summary>Writes the match as it is now.</summary>
    public SaveResult Save(MatchSession session, MatchMetadata metadata) => _file.Save(StoredSession.From(session, metadata));

    /// <summary>Takes the match down as it is now, to be written later (<see cref="Write"/>) from another thread; the result does not change with the match.</summary>
    public static StoredSession Capture(MatchSession session, MatchMetadata metadata) => StoredSession.From(session, metadata);

    /// <summary>Writes a match taken down by <see cref="Capture"/>.</summary>
    public SaveResult Write(StoredSession stored) => _file.Save(stored);

    /// <summary>Removes the file (the match ended and went to the history, or the operator discarded it).</summary>
    public bool Delete() => _file.Delete();
}

/// <summary>What a failed save of the session should tell the operator.</summary>
public sealed class SessionSaveFailedEventArgs(SaveResult result) : EventArgs
{
    public SaveResult Result { get; } = result;
}

/// <summary>
/// Writes the session after every change of a match, so a crash loses nothing. The game never waits for it to succeed:
/// a failed write is reported as an event and the next change tries again. With a <see cref="HistoryStore"/> a match that is
/// over goes into the history and its <c>session.json</c> is removed; if the end is taken back, the match is
/// a running session again and leaves the history.
/// </summary>
public sealed class SessionRecorder : IDisposable
{
    private readonly SessionStore _store;
    private readonly MatchSession _session;
    private readonly Func<MatchMetadata> _metadata;
    private readonly HistoryStore? _history;
    private readonly Func<int> _historyLimit;
    private readonly BackgroundWriter? _writer;
    private readonly Guid _matchId;
    private readonly object _io = new();
    private StoredSession? _pending;
    private bool _scheduled;
    private bool _archived;

    /// <param name="history">Where finished matches go; <c>null</c> keeps the session file until the app removes it.</param>
    /// <param name="historyLimit">The number of matches the history keeps (0 = all), read at every write.</param>
    /// <param name="writer">
    /// With a writer the file of a running match is written in the background: the state is taken down at once, the writing (and the wait for
    /// the disk) happens behind the game, and a change that comes while one is written replaces the one waiting. The end of a match is
    /// always written at once. Without a writer every change is written before the game goes on.
    /// </param>
    public SessionRecorder(SessionStore store, MatchSession session, Func<MatchMetadata> metadata, HistoryStore? history = null, Func<int>? historyLimit = null, BackgroundWriter? writer = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(metadata);
        _store = store;
        _session = session;
        _metadata = metadata;
        _history = history;
        _historyLimit = historyLimit ?? (() => 0);
        _writer = writer;
        _matchId = session.Snapshot.MatchId;
        _session.MatchChanged += OnChanged;
        Save();
    }

    /// <summary>Raised when the file could not be written (disk full, a newer file in the way).</summary>
    public event EventHandler<SessionSaveFailedEventArgs>? SaveFailed;

    /// <summary>The result of the last write.</summary>
    public SaveResult? LastResult { get; private set; }

    /// <summary>Writes the session now (also after the data to send along changed).</summary>
    public SaveResult Save()
    {
        lock (_io)
        {
            // What waits in the background is older than this state.
            _pending = null;
            return SaveNow();
        }
    }

    private SaveResult SaveNow()
    {
        var metadata = _metadata();
        SaveResult result;
        if (_history is not null && _session.Snapshot.Phase == MatchPhase.Finished)
        {
            // The session file goes only after the history has the match: nothing is lost if the history cannot be written.
            result = _history.Add(_session, metadata, _historyLimit()).Result;
            if (result.IsSaved)
            {
                _archived = true;
                _store.Delete();
            }
            else
            {
                // The history could not take it: keep the finished state in the session file, so the last visit is not lost.
                _store.Save(_session, metadata);
            }
        }
        else
        {
            result = _store.Save(_session, metadata);
            if (result.IsSaved && _archived)
            {
                _history?.Remove(_session.Snapshot.MatchId);
                _archived = false;
            }
        }

        LastResult = result;
        if (!result.IsSaved)
        {
            SaveFailed?.Invoke(this, new SessionSaveFailedEventArgs(result));
        }

        return result;
    }

    /// <inheritdoc/>
    public void Dispose() => _session.MatchChanged -= OnChanged;

    private void OnChanged(object? sender, MatchChangedEventArgs e)
    {
        if (_writer is null || (_history is not null && _session.Snapshot.Phase == MatchPhase.Finished))
        {
            Save();
            return;
        }

        var stored = SessionStore.Capture(_session, _metadata());
        lock (_io)
        {
            _pending = stored;
            if (_scheduled)
            {
                return;
            }

            _scheduled = true;
        }

        _writer.Post(WritePending);
    }

    private void WritePending()
    {
        SaveResult? result;
        lock (_io)
        {
            _scheduled = false;
            var stored = _pending;
            _pending = null;
            if (stored is null)
            {
                return;
            }

            result = _store.Write(stored);
            if (result.IsSaved && _archived)
            {
                _history?.Remove(_matchId);
                _archived = false;
            }

            LastResult = result;
        }

        if (!result.IsSaved)
        {
            SaveFailed?.Invoke(this, new SessionSaveFailedEventArgs(result));
        }
    }
}
