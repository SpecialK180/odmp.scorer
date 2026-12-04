using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OdmpScore.Core;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>Works on the bytes of a message whose revision is not yet fixed.</summary>
public static class MessageRevision
{
    /// <summary>The message with <c>payload.revision</c> set; everything else stays as it is.</summary>
    public static byte[] With(ReadOnlySpan<byte> message, long revision)
    {
        var node = JsonNode.Parse(message) ?? throw new ArgumentException("The message is not a JSON object.", nameof(message));
        node["payload"]!["revision"] = revision;
        return Encoding.UTF8.GetBytes(node.ToJsonString(OdmpJson.Options));
    }

    /// <summary>The message with <c>payload.fixture_id</c> set, or removed if <paramref name="fixtureId"/> is <c>null</c>.</summary>
    public static byte[] WithFixture(ReadOnlySpan<byte> message, string? fixtureId)
    {
        var node = JsonNode.Parse(message) ?? throw new ArgumentException("The message is not a JSON object.", nameof(message));
        var payload = node["payload"]!.AsObject();
        if (fixtureId is null)
        {
            payload.Remove("fixture_id");
        }
        else
        {
            payload["fixture_id"] = fixtureId;
        }

        return Encoding.UTF8.GetBytes(node.ToJsonString(OdmpJson.Options));
    }

    /// <summary>The same snapshot at detail level <c>result</c>: the legs are left out (what the mapper would build for it).</summary>
    public static byte[] ToResultLevel(ReadOnlySpan<byte> message)
    {
        var node = JsonNode.Parse(message) ?? throw new ArgumentException("The message is not a JSON object.", nameof(message));
        var payload = node["payload"]!.AsObject();
        payload["detail_level"] = OdmpDetailLevels.Result;
        payload.Remove("legs");
        return Encoding.UTF8.GetBytes(node.ToJsonString(OdmpJson.Options));
    }

    /// <summary>The <c>payload.match_id</c> of a message, or <c>null</c> if it has none.</summary>
    public static string? MatchIdOf(ReadOnlySpan<byte> message)
    {
        try
        {
            return JsonNode.Parse(message)?["payload"]?["match_id"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>One match's place in the outbox as it is stored.</summary>
/// <param name="MatchId">The match.</param>
/// <param name="Template">The newest message of the match (revision not yet fixed).</param>
/// <param name="Sent">The message with its revision once it has been sent at least once and is unanswered.</param>
/// <param name="Attempts">Unanswered attempts in a row.</param>
/// <param name="NextAttemptAt">Not before; <c>null</c> for now.</param>
/// <param name="Blocked">Waits for a decision (reject, setup fault).</param>
/// <param name="LastError">What the last attempt came to, for the operator.</param>
public sealed record OutboxEntryData(
    string MatchId,
    byte[] Template,
    SentMessage? Sent,
    int Attempts,
    DateTimeOffset? NextAttemptAt,
    bool Blocked,
    string? LastError);

/// <summary>The whole outbox as stored: entries in order and the revision counters.</summary>
public sealed record OutboxSnapshot(IReadOnlyList<OutboxEntryData> Entries, IReadOnlyDictionary<string, long> Revisions)
{
    public static OutboxSnapshot Empty { get; } = new([], new Dictionary<string, long>());
}

/// <summary>Keeps the outbox across crashes and restarts; implemented by storage.</summary>
public interface IOutboxStore
{
    OutboxSnapshot Load();

    /// <summary>Writes the whole state; called after every change and before a revision is used.</summary>
    void Save(OutboxSnapshot snapshot);
}

/// <summary>What happened to a match's message.</summary>
public enum OutboxEventKind
{
    /// <summary>Acknowledged; the entry is gone.</summary>
    Delivered,

    /// <summary>No answer; it is sent again unchanged later.</summary>
    Retrying,

    /// <summary>The receiver asked to wait; nothing is sent until then.</summary>
    RateLimited,

    /// <summary>Rejected or a setup fault: kept, not retried, until released or discarded.</summary>
    Blocked,
}

public sealed class OutboxEventArgs(string matchId, OutboxEventKind kind, SendResult result, long? revision) : EventArgs
{
    public string MatchId { get; } = matchId;

    public OutboxEventKind Kind { get; } = kind;

    public SendResult Result { get; } = result;

    public long? Revision { get; } = revision;
}

/// <summary>What the operator or the UI sees of one entry.</summary>
public sealed record OutboxItem(string MatchId, long? Revision, int Attempts, DateTimeOffset? NextAttemptAt, bool Blocked, string? LastError);

/// <summary>
/// The persistent queue of messages: at most one message per match, the newest replaces older unanswered ones
/// (rule 9), a sent message is repeated unchanged with backoff of 1 s doubling to about 60 s, <c>rate_limited</c> is waited out.
/// It never blocks the game: it only works when <see cref="ProcessAsync"/> is called.
/// </summary>
public sealed class Outbox : IDisposable
{
    /// <summary>The first wait after no answer.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait after no answer, before jitter.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    // ASSUMPTION: a 429 without a Retry-After is waited out for this long.
    public static readonly TimeSpan DefaultRateLimitWait = TimeSpan.FromSeconds(5);

    private readonly IClock _clock;
    private readonly IRandom _random;
    private readonly IOutboxStore _store;
    private readonly RevisionCounters _counters;
    private readonly RevisionedSender _sender;
    private readonly object _gate = new();
    private readonly List<Entry> _entries;
    private readonly SemaphoreSlim _run = new(1, 1);
    private DateTimeOffset? _rateLimitedUntil;
    private bool _paused;

    public Outbox(IClock clock, IRandom random, IMessageSender sender, IOutboxStore store)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(store);
        _clock = clock;
        _random = random;
        _store = store;

        var snapshot = store.Load();
        _counters = new RevisionCounters(snapshot.Revisions);
        _sender = new RevisionedSender(sender, _counters);
        _entries = [.. snapshot.Entries.Select(Entry.From)];
    }

    /// <summary>Raised after every attempt that changed something (outside the internal lock).</summary>
    public event EventHandler<OutboxEventArgs>? Progress;

    /// <summary>The revision counters, e.g. to show or to persist elsewhere.</summary>
    public IReadOnlyDictionary<string, long> Revisions => _counters.ToDictionary();

    /// <summary>The entries in the order they will be tried.</summary>
    public IReadOnlyList<OutboxItem> Items
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Select(e => new OutboxItem(e.MatchId, e.Sent?.Revision, e.Attempts, e.NextAttemptAt, e.Blocked, e.LastError))];
            }
        }
    }

    /// <summary>When the next attempt is due: now for a fresh entry, later for a waiting one; <c>null</c> if nothing is ready to be tried.</summary>
    public DateTimeOffset? NextDue
    {
        get
        {
            lock (_gate)
            {
                if (_paused)
                {
                    return null;
                }

                DateTimeOffset? due = null;
                foreach (var entry in _entries.Where(e => !e.Blocked))
                {
                    var at = entry.NextAttemptAt ?? _clock.Now;
                    due = due is null || at < due ? at : due;
                }

                return due is { } d && _rateLimitedUntil is { } limited && limited > d ? limited : due;
            }
        }
    }

    /// <summary>
    /// Queues the newest message of a match (revision not yet fixed: any valid value, it is set when the message is first sent).
    /// It replaces whatever is still unanswered for the match, sent or not.
    /// </summary>
    /// <param name="holdReason">If set, the entry waits blocked (with this as its last error) until released: used while the operator has to decide about the match.</param>
    public void Enqueue(string matchId, byte[] message, string? holdReason = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(matchId);
        ArgumentNullException.ThrowIfNull(message);
        if (MessageRevision.MatchIdOf(message) != matchId)
        {
            throw new ArgumentException("The message is not a message of this match.", nameof(message));
        }

        lock (_gate)
        {
            var entry = _entries.Find(e => e.MatchId == matchId);
            if (entry is null)
            {
                _entries.Add(new Entry { MatchId = matchId, Template = message, Blocked = holdReason is not null, LastError = holdReason });
            }
            else
            {
                entry.Template = message;
                entry.Sent = null;
                entry.Attempts = 0;
                entry.NextAttemptAt = null;
                entry.Blocked = holdReason is not null;
                entry.LastError = holdReason;
                entry.Version++;
            }

            Persist();
        }
    }

    /// <summary>Whether sending is stopped (token or setup problem) until <see cref="Resume"/>.</summary>
    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    /// <summary>Stops all sending; queuing and replacing go on.</summary>
    public void Pause()
    {
        lock (_gate)
        {
            _paused = true;
        }
    }

    /// <summary>Allows sending again.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
        }
    }

    /// <summary>
    /// Replaces the message of a match that was sent (and so has its revision) by another one under the <b>same</b> revision, e.g. at a
    /// lower detail level after <c>unsupported_capability</c> (rule 10); without a revision it acts like <see cref="Enqueue"/>. Makes the entry ready.
    /// </summary>
    public bool Amend(string matchId, byte[] template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (MessageRevision.MatchIdOf(template) != matchId)
        {
            throw new ArgumentException("The message is not a message of this match.", nameof(template));
        }

        lock (_gate)
        {
            var entry = _entries.Find(e => e.MatchId == matchId);
            if (entry is null)
            {
                return false;
            }

            entry.Template = template;
            entry.Sent = entry.Sent is { } sent ? new SentMessage(sent.Revision, MessageRevision.With(template, sent.Revision)) : null;
            entry.Attempts = 0;
            entry.NextAttemptAt = null;
            entry.Blocked = false;
            entry.LastError = null;
            entry.Version++;
            Persist();
            return true;
        }
    }

    /// <summary>The newest queued message (revision not fixed) of a match, or <c>null</c>.</summary>
    public byte[]? TemplateOf(string matchId)
    {
        lock (_gate)
        {
            return _entries.Find(e => e.MatchId == matchId)?.Template;
        }
    }

    /// <summary>Gives up the entry of a match (the operator decided).</summary>
    public bool Discard(string matchId)
    {
        lock (_gate)
        {
            var removed = _entries.RemoveAll(e => e.MatchId == matchId) > 0;
            if (removed)
            {
                Persist();
            }

            return removed;
        }
    }

    /// <summary>Makes a blocked entry ready again; a message already sent goes out unchanged.</summary>
    public bool Release(string matchId)
    {
        lock (_gate)
        {
            var entry = _entries.Find(e => e.MatchId == matchId && e.Blocked);
            if (entry is null)
            {
                return false;
            }

            entry.Blocked = false;
            entry.Attempts = 0;
            entry.NextAttemptAt = null;
            entry.LastError = null;
            Persist();
            return true;
        }
    }

    /// <summary>Releases every blocked entry; returns how many.</summary>
    public int ReleaseAll()
    {
        lock (_gate)
        {
            var blocked = _entries.Where(e => e.Blocked).ToList();
            foreach (var entry in blocked)
            {
                entry.Blocked = false;
                entry.Attempts = 0;
                entry.NextAttemptAt = null;
                entry.LastError = null;
            }

            if (blocked.Count > 0)
            {
                Persist();
            }

            return blocked.Count;
        }
    }

    /// <summary>Tries every entry that is due once, in order; returns how many messages were sent.</summary>
    public async Task<int> ProcessAsync(CancellationToken cancellationToken = default)
    {
        await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var attempts = 0;
            foreach (var matchId in DueMatches())
            {
                if (IsPaused || (_rateLimitedUntil is { } until && _clock.Now < until))
                {
                    break;
                }

                if (await TryOneAsync(matchId, cancellationToken).ConfigureAwait(false))
                {
                    attempts++;
                }
            }

            return attempts;
        }
        finally
        {
            _run.Release();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _run.Dispose();

    /// <summary>The wait after the <paramref name="attempt"/>th unanswered attempt: 1 s, 2 s, 4 s … up to about 60 s, with a little jitter.</summary>
    public static TimeSpan Backoff(int attempt, double jitter)
    {
        var seconds = Math.Min(MaxBackoff.TotalSeconds, FirstBackoff.TotalSeconds * Math.Pow(2, Math.Max(0, attempt - 1)));
        return TimeSpan.FromSeconds(seconds * (0.9 + (0.2 * jitter)));
    }

    private List<string> DueMatches()
    {
        lock (_gate)
        {
            if (_paused)
            {
                return [];
            }

            var now = _clock.Now;
            return [.. _entries.Where(e => !e.Blocked && (e.NextAttemptAt is null || e.NextAttemptAt <= now)).Select(e => e.MatchId)];
        }
    }

    private async Task<bool> TryOneAsync(string matchId, CancellationToken cancellationToken)
    {
        Entry entry;
        byte[] template;
        SentMessage? earlier;
        int version;
        lock (_gate)
        {
            var found = _entries.Find(e => e.MatchId == matchId && !e.Blocked);
            if (found is null)
            {
                return false;
            }

            entry = found;
            template = entry.Template;
            earlier = entry.Sent;
            version = entry.Version;
        }

        var sent = await _sender.SendAsync(
            matchId,
            earlier,
            revision => MessageRevision.With(template, revision),
            cancellationToken,
            message =>
            {
                // Save the revision before the message leaves: after a crash it may have been applied.
                lock (_gate)
                {
                    if (entry.Version == version && _entries.Contains(entry))
                    {
                        entry.Sent = message;
                    }

                    Persist();
                }
            }).ConfigureAwait(false);

        OutboxEventArgs? raised;
        lock (_gate)
        {
            if (entry.Version != version || !_entries.Contains(entry))
            {
                // A newer message replaced this one while it was on its way: its answer does not matter any more.
                Persist();
                return true;
            }

            raised = Apply(entry, sent);
            Persist();
        }

        Progress?.Invoke(this, raised);
        return true;
    }

    private OutboxEventArgs Apply(Entry entry, RevisionedSend sent)
    {
        var result = sent.Result;
        var revision = sent.Message?.Revision;
        entry.Sent = sent.Message;

        switch (result.Kind)
        {
            case SendKind.Acknowledged:
                _entries.Remove(entry);
                return new OutboxEventArgs(entry.MatchId, OutboxEventKind.Delivered, result, revision);

            case SendKind.NoAnswer:
                entry.Attempts++;
                entry.NextAttemptAt = _clock.Now + Backoff(entry.Attempts, _random.NextDouble());
                entry.LastError = result.Detail;
                return new OutboxEventArgs(entry.MatchId, OutboxEventKind.Retrying, result, revision);

            case SendKind.Rejected when result.Reject!.Code == OdmpErrorCodes.RateLimited:
                var wait = result.Reject.RetryAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : DefaultRateLimitWait;
                _rateLimitedUntil = _clock.Now + wait;
                entry.LastError = OdmpErrorCodes.RateLimited;
                return new OutboxEventArgs(entry.MatchId, OutboxEventKind.RateLimited, result, revision);

            default:
                entry.Blocked = true;
                entry.LastError = result.Reject?.Code ?? result.Detail;
                return new OutboxEventArgs(entry.MatchId, OutboxEventKind.Blocked, result, revision);
        }
    }

    private void Persist() =>
        _store.Save(new OutboxSnapshot(
            [.. _entries.Select(e => new OutboxEntryData(e.MatchId, e.Template, e.Sent, e.Attempts, e.NextAttemptAt, e.Blocked, e.LastError))],
            _counters.ToDictionary()));

    private sealed class Entry
    {
        public required string MatchId { get; init; }

        public required byte[] Template { get; set; }

        public SentMessage? Sent { get; set; }

        public int Attempts { get; set; }

        public DateTimeOffset? NextAttemptAt { get; set; }

        public bool Blocked { get; set; }

        public string? LastError { get; set; }

        // Counts replacements; an answer to an older version is dropped.
        public int Version { get; set; }

        public static Entry From(OutboxEntryData data) => new()
        {
            MatchId = data.MatchId,
            Template = data.Template,
            Sent = data.Sent,
            Attempts = data.Attempts,
            NextAttemptAt = data.NextAttemptAt,
            Blocked = data.Blocked,
            LastError = data.LastError,
        };
    }
}
