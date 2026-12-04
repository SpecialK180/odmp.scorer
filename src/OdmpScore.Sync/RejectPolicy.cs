using OdmpScore.Core;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>What the sender did about a reject (or setup fault) it shows to the operator.</summary>
public enum NoticeAction
{
    /// <summary>The message was given up; later snapshots of the match go out as usual.</summary>
    Discarded,

    /// <summary>The message was replaced by one that fits and goes out under the same revision.</summary>
    Amended,

    /// <summary>Sending stopped for all matches until the token (or the setup) is fixed; the messages are kept.</summary>
    Stopped,

    /// <summary>The message is kept; the operator must decide (resend with or without a fixture, or discard).</summary>
    WaitingForOperator,
}

/// <summary>
/// A reject shown to the operator with its code and the receiver's message (rule 10). The texts are data from the receiver:
/// display them as plain text.
/// </summary>
/// <param name="At">When it was handled.</param>
/// <param name="Code">The ODMP error code, <c>setup_fault</c> or <c>revision_exhausted</c>.</param>
/// <param name="MatchId">The match concerned.</param>
/// <param name="Message">The <c>message</c> of the reject, or what the transport knows.</param>
/// <param name="Action">What was done.</param>
public sealed record OperatorNotice(DateTimeOffset At, string Code, string MatchId, string Message, NoticeAction Action);

public sealed class OperatorNoticeEventArgs(OperatorNotice notice) : EventArgs
{
    public OperatorNotice Notice { get; } = notice;
}

/// <summary>Builds a message that fits after a reject; implemented by the orchestrator, which knows the match.</summary>
public interface ISnapshotSource
{
    /// <summary>
    /// The newest state of a match as a message that fits <paramref name="capabilities"/> (any revision, e.g. at a lower detail
    /// level), or <c>null</c> if there is none: the rejected message is then discarded.
    /// </summary>
    byte[]? Rebuild(string matchId, CapabilitiesDto capabilities, RejectDto reject);
}

/// <summary>
/// Acts on what the receiver rejects, per rule 10: shows every reject except <c>rate_limited</c>, stops on
/// <c>unauthorized</c>/<c>forbidden</c> and setup faults until <see cref="TokenReplaced"/>, rereads the capabilities and amends
/// after <c>unsupported_*</c>/<c>too_large</c>, discards what cannot be fixed, and keeps fixture rejects for the operator.
/// </summary>
public sealed class RejectPolicy : IDisposable
{
    /// <summary>How often a message is amended under the same revision before it is given up.</summary>
    public const int MaxAmendments = 3;

    private const int MaxNotices = 100;

    private readonly Outbox _outbox;
    private readonly CapabilitiesProvider _capabilities;
    private readonly ISnapshotSource _source;
    private readonly IClock _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, OutboxEventArgs> _lastBlocked = [];
    private readonly Dictionary<string, string> _waiting = [];
    private readonly Dictionary<string, int> _amendments = [];
    private readonly List<OperatorNotice> _notices = [];

    public RejectPolicy(Outbox outbox, CapabilitiesProvider capabilities, ISnapshotSource source, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clock);
        _outbox = outbox;
        _capabilities = capabilities;
        _source = source;
        _clock = clock;
        _outbox.Progress += OnProgress;
    }

    /// <summary>Raised for every notice, outside the internal lock.</summary>
    public event EventHandler<OperatorNoticeEventArgs>? NoticeRaised;

    /// <summary>The latest notices (up to 100), oldest first.</summary>
    public IReadOnlyList<OperatorNotice> Notices
    {
        get
        {
            lock (_gate)
            {
                return [.. _notices];
            }
        }
    }

    /// <summary>Whether sending is stopped until <see cref="TokenReplaced"/>.</summary>
    public bool IsStopped => _outbox.IsPaused;

    /// <summary>Runs the outbox once, then deals with whatever it blocked; returns how many messages were sent.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var sent = await _outbox.ProcessAsync(cancellationToken).ConfigureAwait(false);
        await HandleBlockedAsync(cancellationToken).ConfigureAwait(false);
        return sent;
    }

    /// <summary>The operator entered a new token (or fixed the setup): sending resumes and kept messages go out again.</summary>
    public void TokenReplaced()
    {
        _capabilities.Invalidate();
        _outbox.Resume();
    }

    /// <summary>The code of the reject a match waits for the operator's decision on (e.g. <c>fixture_taken</c>), or <c>null</c>.</summary>
    public string? WaitingFor(string matchId)
    {
        lock (_gate)
        {
            return _waiting.GetValueOrDefault(matchId);
        }
    }

    /// <summary>The operator's decision for a fixture reject: resend without (<c>null</c>) or with another fixture, under the same revision.</summary>
    public bool ResendWithFixture(string matchId, string? fixtureId)
    {
        var item = _outbox.Items.FirstOrDefault(i => i.MatchId == matchId && i.Blocked);
        if (item is null)
        {
            return false;
        }

        lock (_gate)
        {
            _waiting.Remove(matchId);
        }

        return _outbox.Amend(matchId, MessageRevision.WithFixture(_outbox.TemplateOf(matchId)!, fixtureId));
    }

    /// <summary>The operator's decision to give a message up.</summary>
    public bool Discard(string matchId)
    {
        lock (_gate)
        {
            _waiting.Remove(matchId);
        }

        return _outbox.Discard(matchId);
    }

    /// <inheritdoc/>
    public void Dispose() => _outbox.Progress -= OnProgress;

    private void OnProgress(object? sender, OutboxEventArgs e)
    {
        if (e.Kind != OutboxEventKind.Blocked)
        {
            return;
        }

        lock (_gate)
        {
            _lastBlocked[e.MatchId] = e;
        }

        // Stop at once: the other messages of this run would only be refused too.
        var code = e.Result.Reject?.Code;
        if (code is OdmpErrorCodes.Unauthorized or OdmpErrorCodes.Forbidden || (e.Result.Kind == SendKind.SetupFault && e.Result.Status is > 0))
        {
            _outbox.Pause();
        }
    }

    private async Task HandleBlockedAsync(CancellationToken cancellationToken)
    {
        var blocked = _outbox.Items.Where(i => i.Blocked).ToList();
        lock (_gate)
        {
            var stillBlocked = blocked.Select(i => i.MatchId).ToHashSet();
            foreach (var gone in _waiting.Keys.Where(k => !stillBlocked.Contains(k)).ToList())
            {
                _waiting.Remove(gone);
            }
        }

        foreach (var item in blocked)
        {
            OutboxEventArgs? seen;
            lock (_gate)
            {
                if (_waiting.ContainsKey(item.MatchId))
                {
                    continue;
                }

                _lastBlocked.TryGetValue(item.MatchId, out seen);
            }

            var reject = seen?.Result.Reject ?? new RejectDto(item.LastError ?? "unknown", "(no message; the program was restarted)");
            var setup = seen?.Result.Kind == SendKind.SetupFault ? seen.Result : null;
            await HandleAsync(item, reject, setup, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(OutboxItem item, RejectDto reject, SendResult? setupFault, CancellationToken cancellationToken)
    {
        var id = item.MatchId;

        if (setupFault is not null)
        {
            if (setupFault.Status is null or 0)
            {
                Wait(id, "revision_exhausted", setupFault.Detail ?? "No revision is left for this match.");
            }
            else
            {
                Stop(id, "setup_fault", setupFault.Detail ?? "The receiver cannot be used.");
            }

            return;
        }

        switch (reject.Code)
        {
            case OdmpErrorCodes.Unauthorized or OdmpErrorCodes.Forbidden:
                Stop(id, reject.Code, reject.Message);
                break;

            case OdmpErrorCodes.UnsupportedVersion or OdmpErrorCodes.UnsupportedCapability or OdmpErrorCodes.UnsupportedRules or OdmpErrorCodes.TooLarge:
                await RefitAsync(item, reject, cancellationToken).ConfigureAwait(false);
                break;

            case OdmpErrorCodes.InvalidMessage or OdmpErrorCodes.InconsistentResult or OdmpErrorCodes.TooOld:
                GiveUp(id, reject.Code, reject.Message);
                break;

            default:
                // unknown_fixture, fixture_taken and any code this sender does not know: the operator decides.
                Wait(id, reject.Code, reject.Message);
                break;
        }
    }

    private void Stop(string matchId, string code, string message)
    {
        // The message is kept (a later one replaces it) and goes out again, unchanged if sent, once the token is replaced.
        _outbox.Release(matchId);
        _outbox.Pause();
        Raise(code, matchId, message, NoticeAction.Stopped);
    }

    private void Wait(string matchId, string code, string message)
    {
        lock (_gate)
        {
            _waiting[matchId] = code;
        }

        Raise(code, matchId, message, NoticeAction.WaitingForOperator);
    }

    private void GiveUp(string matchId, string code, string message)
    {
        _outbox.Discard(matchId);
        Raise(code, matchId, message, NoticeAction.Discarded);
    }

    private async Task RefitAsync(OutboxItem item, RejectDto reject, CancellationToken cancellationToken)
    {
        var id = item.MatchId;

        // The capabilities may have changed: read them again (a failed read leaves the last valid ones).
        await _capabilities.RefreshAsync(cancellationToken).ConfigureAwait(false);

        var key = $"{id}/{item.Revision}";
        int count;
        lock (_gate)
        {
            _amendments[key] = count = _amendments.GetValueOrDefault(key) + 1;
        }

        var fitting = count > MaxAmendments ? null : _source.Rebuild(id, _capabilities.State.Capabilities, reject);
        if (fitting is null)
        {
            GiveUp(id, reject.Code, reject.Message);
            return;
        }

        _outbox.Amend(id, fitting);
        Raise(reject.Code, id, reject.Message, NoticeAction.Amended);
    }

    private void Raise(string code, string matchId, string message, NoticeAction action)
    {
        var notice = new OperatorNotice(_clock.Now, code, matchId, message, action);
        lock (_gate)
        {
            _notices.Add(notice);
            if (_notices.Count > MaxNotices)
            {
                _notices.RemoveAt(0);
            }
        }

        NoticeRaised?.Invoke(this, new OperatorNoticeEventArgs(notice));
    }
}
