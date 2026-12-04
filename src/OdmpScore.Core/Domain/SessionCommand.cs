namespace OdmpScore.Core.Domain;

/// <summary>The kinds of commands a <see cref="MatchSession"/> records in its journal.</summary>
public enum CommandKind
{
    /// <summary>The starter of the first leg was chosen (<see cref="SessionCommand.Side"/>).</summary>
    Start,

    /// <summary>A visit with a score (<see cref="SessionCommand.Value"/>).</summary>
    Score,

    /// <summary>A bust.</summary>
    Bust,

    /// <summary>"Rest in N darts" (<see cref="SessionCommand.Darts"/>).</summary>
    CheckoutRemaining,

    /// <summary>A checkout candidate (<see cref="SessionCommand.Value"/> is its score) confirmed with <see cref="SessionCommand.Darts"/>.</summary>
    ConfirmCheckout,

    /// <summary>The winner of a leg at the round limit (<see cref="SessionCommand.Side"/>, or none).</summary>
    ResolveRoundLimit,

    /// <summary>The match ended by hand: <see cref="SessionCommand.Outcome"/> and, for a win, <see cref="SessionCommand.Side"/>.</summary>
    EndMatch,

    /// <summary>A visit changed to <see cref="SessionCommand.Value"/> (<see cref="SessionCommand.Darts"/> for a checkout).</summary>
    EditVisit,

    /// <summary>A visit changed into a bust.</summary>
    EditVisitAsBust,

    /// <summary>The starter of a leg after the first was changed before its first visit (<see cref="SessionCommand.Side"/>).</summary>
    ChangeStarter,

    /// <summary>The first thrower of every side was chosen for the running leg (<see cref="SessionCommand.Throwers"/>, one player index per side).</summary>
    ChooseThrowers,
}

/// <summary>
/// One step of the journal of a match: what the operator (or the computer) did and when. Replaying the journal of a match
/// (<see cref="MatchSession.Restore"/>) rebuilds the match, its end time and its undo steps.
/// A flat record so that it is easy to write as JSON; which members are set depends on <see cref="Kind"/>.
/// </summary>
public sealed record SessionCommand(
    CommandKind Kind,
    DateTimeOffset At,
    int? Side = null,
    int? Value = null,
    int? Darts = null,
    int? LegIndex = null,
    int? VisitIndex = null,
    ImpossibleScorePolicy Policy = ImpossibleScorePolicy.Warn,
    OutcomeKind? Outcome = null,
    IReadOnlyList<int>? Throwers = null)
{
    // Value equality, also for the list of throwers (a record would compare the list by reference).
    public bool Equals(SessionCommand? other) =>
        other is not null
        && Kind == other.Kind
        && At == other.At
        && Side == other.Side
        && Value == other.Value
        && Darts == other.Darts
        && LegIndex == other.LegIndex
        && VisitIndex == other.VisitIndex
        && Policy == other.Policy
        && Outcome == other.Outcome
        && (Throwers is null ? other.Throwers is null : other.Throwers is not null && Throwers.SequenceEqual(other.Throwers));

    public override int GetHashCode() =>
        HashCode.Combine(HashCode.Combine(Kind, At, Side, Value, Darts, LegIndex, VisitIndex), Policy, Outcome, Throwers?.Count);
}
