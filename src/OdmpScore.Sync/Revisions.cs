using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>What a receiver's <c>ack</c> means for the revision a message carried (rules 1–3).</summary>
public enum AckDisposition
{
    /// <summary>Applied (<c>stale: false</c>), or a duplicate of this very revision (<c>stale: true</c> with the same revision).</summary>
    Accepted,

    /// <summary>The receiver already holds a higher revision: count above it and send the latest message again.</summary>
    Resynchronise,

    /// <summary>A stale answer naming a lower revision than the one sent contradicts rule 1; the message was not applied.</summary>
    Inconsistent,
}

/// <summary>The revision counters of all matches: one up per message, assigned when a message is sent for the first time (rule 2). Thread-safe.</summary>
public sealed class RevisionCounters
{
    /// <summary>The highest revision of the protocol (2⁵³−1).</summary>
    public const long MaxRevision = 9_007_199_254_740_991;

    private readonly object _gate = new();
    private readonly Dictionary<string, long> _last;

    /// <param name="restored">The last assigned revision per match id, as <see cref="ToDictionary"/> gave it.</param>
    public RevisionCounters(IReadOnlyDictionary<string, long>? restored = null)
    {
        _last = restored is null ? [] : new Dictionary<string, long>(restored, StringComparer.Ordinal);
    }

    /// <summary>The last revision assigned or seen for a match; 0 if none.</summary>
    public long Last(string matchId)
    {
        lock (_gate)
        {
            return _last.GetValueOrDefault(matchId);
        }
    }

    /// <summary>Takes the next revision of a match; <c>null</c> when the protocol's maximum is reached.</summary>
    public long? Next(string matchId)
    {
        lock (_gate)
        {
            var last = _last.GetValueOrDefault(matchId);
            if (last >= MaxRevision)
            {
                return null;
            }

            _last[matchId] = last + 1;
            return last + 1;
        }
    }

    /// <summary>Makes sure the next revision is above <paramref name="revision"/>; never lowers the counter.</summary>
    public void RaiseTo(string matchId, long revision)
    {
        lock (_gate)
        {
            if (revision > _last.GetValueOrDefault(matchId))
            {
                _last[matchId] = revision;
            }
        }
    }

    /// <summary>A copy of the counters, for persistence.</summary>
    public IReadOnlyDictionary<string, long> ToDictionary()
    {
        lock (_gate)
        {
            return new Dictionary<string, long>(_last, StringComparer.Ordinal);
        }
    }

    /// <summary>Reads an <c>ack</c> for a message sent with <paramref name="sentRevision"/>.</summary>
    public static AckDisposition Classify(long sentRevision, AckDto ack)
    {
        ArgumentNullException.ThrowIfNull(ack);
        if (!ack.Stale || ack.Revision == sentRevision)
        {
            return AckDisposition.Accepted;
        }

        return ack.Revision > sentRevision && ack.Revision <= MaxRevision ? AckDisposition.Resynchronise : AckDisposition.Inconsistent;
    }
}

/// <summary>A message that has taken its revision: the exact bytes to send again if no answer comes.</summary>
public sealed record SentMessage(long Revision, byte[] Bytes);

/// <summary>The result of <see cref="RevisionedSender.SendAsync"/>: the message as last sent (to keep until answered) and how it went.</summary>
public sealed record RevisionedSend(SendResult Result, SentMessage? Message, int Resyncs);

/// <summary>
/// Sends the latest message of a match under the right revision: takes one when the message goes out for the first time,
/// resends an unanswered one unchanged, and counts above the receiver's revision after a stale answer (rule 2).
/// </summary>
public sealed class RevisionedSender
{
    /// <summary>How often one send may be restarted under a higher revision before it is given up as no answer.</summary>
    public const int MaxResyncs = 5;

    private readonly IMessageSender _sender;
    private readonly RevisionCounters _counters;

    public RevisionedSender(IMessageSender sender, RevisionCounters counters)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(counters);
        _sender = sender;
        _counters = counters;
    }

    /// <summary>
    /// Sends a message of <paramref name="matchId"/>. With <paramref name="earlier"/> (sent before, never answered) its bytes go out
    /// again unchanged; without it, <paramref name="build"/> makes the message for the next revision.
    /// <paramref name="build"/> is called again for a higher revision after a stale answer, so it must build the latest state.
    /// </summary>
    /// <param name="assigned">Called for every newly built message after it took its revision and before it is sent, so a caller can persist it first (a crash must not lose a revision that may have been applied).</param>
    public async Task<RevisionedSend> SendAsync(
        string matchId,
        SentMessage? earlier,
        Func<long, byte[]> build,
        CancellationToken cancellationToken,
        Action<SentMessage>? assigned = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(matchId);
        ArgumentNullException.ThrowIfNull(build);

        var message = earlier;
        for (var resyncs = 0; ; resyncs++)
        {
            if (message is null)
            {
                if (_counters.Next(matchId) is not { } revision)
                {
                    return new RevisionedSend(SendResult.SetupFault(0, "revision.exhausted"), null, resyncs);
                }

                message = new SentMessage(revision, build(revision));
                assigned?.Invoke(message);
            }

            var result = await _sender.SendAsync(message.Bytes, cancellationToken).ConfigureAwait(false);
            if (result.Kind != SendKind.Acknowledged)
            {
                return new RevisionedSend(result, message, resyncs);
            }

            switch (RevisionCounters.Classify(message.Revision, result.Ack!))
            {
                case AckDisposition.Accepted:
                    return new RevisionedSend(result, message, resyncs);
                case AckDisposition.Inconsistent:
                    return new RevisionedSend(SendResult.NoAnswer("revision.inconsistent_ack", result.Status), message, resyncs);
            }

            if (resyncs >= MaxResyncs)
            {
                return new RevisionedSend(SendResult.NoAnswer("revision.resync_limit", result.Status), message, resyncs);
            }

            // The receiver holds a higher revision: this message was not applied. Count above it and send the latest state again.
            _counters.RaiseTo(matchId, result.Ack!.Revision);
            message = null;
        }
    }
}
