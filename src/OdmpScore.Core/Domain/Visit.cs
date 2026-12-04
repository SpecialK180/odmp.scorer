namespace OdmpScore.Core.Domain;

/// <summary>
/// One visit (turn) of a side: the total, the remaining score after it and the darts counted.
/// Checks only what the visit itself determines; the remaining score against the previous visit is the
/// leg engine's job. <see cref="SideIndex"/> is zero-based (ODMP numbers sides from 1). <see cref="Player"/> is the thrower;
/// <c>null</c> when the visit of a doubles team does not record who threw it.
/// </summary>
public sealed record Visit
{
    public const int MaxScore = 180;

    private Visit(int sideIndex, PlayerRef? player, int score, int remaining, bool bust, int dartsThrown)
    {
        SideIndex = sideIndex;
        Player = player;
        Score = score;
        Remaining = remaining;
        Bust = bust;
        DartsThrown = dartsThrown;
    }

    public int SideIndex { get; }

    /// <summary>The player who threw the visit, or <c>null</c> if it is not recorded (a doubles team without recorded throwers).</summary>
    public PlayerRef? Player { get; }

    /// <summary>0–180; 0 for a bust.</summary>
    public int Score { get; }

    public int Remaining { get; }

    public bool Bust { get; }

    /// <summary>3, except for the checkout: the number of the finishing dart (1–3).</summary>
    public int DartsThrown { get; }

    public static Result<Visit> Create(int sideIndex, PlayerRef? player, int score, int remaining, bool bust, int dartsThrown)
    {
        if (sideIndex < 0)
        {
            return Result<Visit>.Fail("visit.side", "Side index must not be negative.");
        }

        if (score is < 0 or > MaxScore)
        {
            return Result<Visit>.Fail("visit.score", $"Score must be 0-{MaxScore}.");
        }

        if (remaining < 0)
        {
            return Result<Visit>.Fail("visit.remaining", "Remaining score must not be negative.");
        }

        if (bust && (score != 0 || remaining == 0 || dartsThrown != 3))
        {
            return Result<Visit>.Fail("visit.bust", "A bust scores 0, uses 3 darts and does not reach 0.");
        }

        var isCheckout = remaining == 0;
        if (isCheckout ? dartsThrown is < 1 or > 3 : dartsThrown != 3)
        {
            return Result<Visit>.Fail("visit.darts_thrown", "Darts thrown is 3, or 1-3 for the checkout.");
        }

        return Result<Visit>.Success(new Visit(sideIndex, player, score, remaining, bust, dartsThrown));
    }
}
