namespace OdmpScore.Core.Domain;

/// <summary>How a leg ended; a running leg has no end (<c>null</c>).</summary>
public enum LegEnd
{
    /// <summary>The last visit reaches 0 and belongs to the winner.</summary>
    Checkout,

    /// <summary>No finish within the round limit; the winner (if any) was decided outside the scorer.</summary>
    RoundLimit,

    /// <summary>Unfinished and without a winner; only the last leg of a finished match.</summary>
    Abandoned,
}

/// <summary>
/// A leg with its starter and visits in order of play. Checks the shape of a single leg; leg order, scoring
/// arithmetic and the match context are handled by the engine. Side indexes are zero-based.
/// </summary>
public sealed record Leg
{
    private Leg(int number, int? set, int starterSide, IReadOnlyList<Visit> visits, int? winnerSide, LegEnd? endedBy, IReadOnlyList<int>? throwerStarts)
    {
        Number = number;
        Set = set;
        StarterSide = starterSide;
        Visits = visits;
        WinnerSide = winnerSide;
        EndedBy = endedBy;
        ThrowerStarts = throwerStarts;
    }

    /// <summary>From 1; within the set if sets are used, otherwise within the match.</summary>
    public int Number { get; }

    /// <summary>Set number from 1, or <c>null</c> without sets.</summary>
    public int? Set { get; }

    public int StarterSide { get; }

    public IReadOnlyList<Visit> Visits { get; }

    public int? WinnerSide { get; }

    public LegEnd? EndedBy { get; }

    /// <summary>
    /// With recorded throwers (doubles): per side the index of the player (in <see cref="Side.Players"/>) who threw first for the
    /// side in this leg; the players of a team then alternate. <c>null</c> when the throwers are not recorded.
    /// </summary>
    public IReadOnlyList<int>? ThrowerStarts { get; }

    public static Result<Leg> Create(
        int number,
        int? set,
        int starterSide,
        IReadOnlyList<Visit> visits,
        int? winnerSide,
        LegEnd? endedBy,
        IReadOnlyList<int>? throwerStarts = null)
    {
        if (throwerStarts is not null && throwerStarts.Any(i => i is < 0 or >= Side.MaxPlayers))
        {
            return Result<Leg>.Fail("leg.thrower_starts", "A thrower start is the index of a player of the side.");
        }

        if (number < 1)
        {
            return Result<Leg>.Fail("leg.number", "Leg numbers start at 1.");
        }

        if (set is < 1)
        {
            return Result<Leg>.Fail("leg.set", "Set numbers start at 1.");
        }

        if (starterSide < 0)
        {
            return Result<Leg>.Fail("leg.starter_side", "Starter side must not be negative.");
        }

        if (winnerSide is < 0)
        {
            return Result<Leg>.Fail("leg.winner", "Winner side must not be negative.");
        }

        if (endedBy is { } end && !Enum.IsDefined(end))
        {
            return Result<Leg>.Fail("leg.ended_by", "Unknown leg end.");
        }

        var copy = Array.AsReadOnly(visits.ToArray());
        for (var i = 0; i < copy.Count - 1; i++)
        {
            if (copy[i].Remaining == 0)
            {
                return Result<Leg>.Fail("leg.visits", "Only the last visit of a leg may reach 0.");
            }
        }

        var last = copy.Count > 0 ? copy[^1] : null;
        var lastReachesZero = last is { Remaining: 0 };
        switch (endedBy)
        {
            case LegEnd.Checkout:
                if (!lastReachesZero)
                {
                    return Result<Leg>.Fail("leg.ended_by", "A checkout leg ends with a visit reaching 0.");
                }

                if (winnerSide is null || winnerSide != last!.SideIndex)
                {
                    return Result<Leg>.Fail("leg.winner", "The winner of a checkout leg threw the last visit.");
                }

                break;
            case LegEnd.RoundLimit:
                if (lastReachesZero)
                {
                    return Result<Leg>.Fail("leg.ended_by", "A visit reaching 0 is a checkout.");
                }

                break;
            default:
                if (lastReachesZero)
                {
                    return Result<Leg>.Fail("leg.ended_by", "A visit reaching 0 is a checkout.");
                }

                if (winnerSide is not null)
                {
                    return Result<Leg>.Fail("leg.winner", "A running or abandoned leg has no winner.");
                }

                break;
        }

        var starts = throwerStarts is null ? null : Array.AsReadOnly(throwerStarts.ToArray());
        return Result<Leg>.Success(new Leg(number, set, starterSide, copy, winnerSide, endedBy, starts));
    }

    public bool Equals(Leg? other) =>
        other is not null
        && Number == other.Number
        && Set == other.Set
        && StarterSide == other.StarterSide
        && WinnerSide == other.WinnerSide
        && EndedBy == other.EndedBy
        && Visits.SequenceEqual(other.Visits)
        && (ThrowerStarts is null ? other.ThrowerStarts is null : other.ThrowerStarts is not null && ThrowerStarts.SequenceEqual(other.ThrowerStarts));

    public override int GetHashCode() => HashCode.Combine(Number, Set, StarterSide, WinnerSide, EndedBy, Visits.Count);
}
