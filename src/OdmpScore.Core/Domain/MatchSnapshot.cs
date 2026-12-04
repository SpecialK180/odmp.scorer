namespace OdmpScore.Core.Domain;

/// <summary>Where a match is in its life: set up, being played, or over.</summary>
public enum MatchPhase
{
    /// <summary>Set up, the starter of the first leg is not chosen yet.</summary>
    Setup,

    /// <summary>A leg is running.</summary>
    Running,

    /// <summary>Ended by play or by hand.</summary>
    Finished,
}

/// <summary>
/// The result of a match as ODMP's <c>result</c> (protocol 7.5): the outcome, legs per side (with sets the sum
/// over all sets) and the set members, which are <c>null</c> without sets. Side indexes are zero-based.
/// </summary>
public sealed record MatchResult(
    MatchOutcome Outcome,
    IReadOnlyList<int> Legs,
    IReadOnlyList<int>? Sets,
    IReadOnlyList<IReadOnlyList<int>>? SetScores,
    IReadOnlyList<int?>? SetWinners);

/// <summary>An immutable picture of a match at one moment; what the synchronisation and the UI read.</summary>
public sealed record MatchSnapshot(
    Guid MatchId,
    DateTimeOffset PlayedAt,
    DateTimeOffset? EndedAt,
    GameRules Rules,
    IReadOnlyList<Side> Sides,
    MatchPhase Phase,
    IReadOnlyList<Leg> Legs,
    LegState? CurrentLeg,
    MatchResult Result,
    bool RecordThrowers = false,
    bool ThrowersPending = false)
{
    /// <summary>The side that throws next, or <c>null</c> when nobody can (no leg running, waiting for a decision, over).</summary>
    public int? SideToThrow => CurrentLeg?.SideToThrow;

    /// <summary>The running leg reached the round limit and waits for the winner to be named.</summary>
    public bool IsAwaitingRoundLimitDecision => CurrentLeg?.IsAwaitingRoundLimitDecision ?? false;
}
