namespace OdmpScore.Core.Domain;

/// <summary>The state of a match as ODMP's <c>outcome</c>.</summary>
public enum OutcomeKind
{
    InProgress,
    Won,
    Drawn,
    Abandoned,
}

/// <summary>Outcome of a match; the winner side (zero-based) is set exactly for <see cref="OutcomeKind.Won"/>.</summary>
public sealed record MatchOutcome
{
    private MatchOutcome(OutcomeKind kind, int? winnerSide)
    {
        Kind = kind;
        WinnerSide = winnerSide;
    }

    public static MatchOutcome InProgress { get; } = new(OutcomeKind.InProgress, null);

    public static MatchOutcome Drawn { get; } = new(OutcomeKind.Drawn, null);

    public static MatchOutcome Abandoned { get; } = new(OutcomeKind.Abandoned, null);

    public OutcomeKind Kind { get; }

    public int? WinnerSide { get; }

    public bool IsFinished => Kind != OutcomeKind.InProgress;

    public static MatchOutcome Won(int winnerSide)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(winnerSide);
        return new MatchOutcome(OutcomeKind.Won, winnerSide);
    }
}
