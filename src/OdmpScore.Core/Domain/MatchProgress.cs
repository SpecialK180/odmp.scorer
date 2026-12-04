namespace OdmpScore.Core.Domain;

/// <summary>Where the next leg goes: its number, its set (or <c>null</c> without sets) and whether it opens a new set.</summary>
public sealed record LegPosition(int Number, int? Set, bool StartsNewSet);

/// <summary>The standing of one set: legs won per side and its winner once decided.</summary>
public sealed record SetStanding(int Number, IReadOnlyList<int> LegsWon, int? WinnerSide)
{
    public bool IsDecided => WinnerSide is not null;
}

/// <summary>The standing of a match computed from its legs (see <see cref="MatchProgress"/>). Side indexes are zero-based.</summary>
public sealed record MatchStanding(
    IReadOnlyList<int> LegsWon,
    IReadOnlyList<int>? SetsWon,
    IReadOnlyList<SetStanding>? Sets,
    MatchOutcome Outcome,
    int FinishedLegs,
    bool HasRunningLeg,
    LegPosition? NextLeg);

/// <summary>
/// Leg, set and match progress: who has won how many legs and sets, whether the
/// match is decided by play or by <c>max_legs</c>, and where the next leg goes. Pure: the legs in, the standing out.
/// </summary>
public static class MatchProgress
{
    /// <summary>
    /// Evaluates the legs of a match in order of play. A running or abandoned leg may only be the last one and
    /// does not count. A finished leg without winner counts for no side but towards <c>max_legs</c>.
    /// The outcome is <see cref="MatchOutcome.InProgress"/>, a win by legs/sets, or a result of <c>max_legs</c>;
    /// ending a match by hand (abandoned, retirement) is up to the caller.
    /// </summary>
    public static Result<MatchStanding> Evaluate(GameRules rules, int sideCount, IReadOnlyList<Leg> legs)
    {
        if (sideCount < 2)
        {
            return Result<MatchStanding>.Fail("match.sides", "A match has at least two sides.");
        }

        var useSets = rules.SetsToWin is not null;
        var legsWon = new int[sideCount];
        var setsWon = new int[sideCount];
        var sets = new List<SetBuilder>();
        var finishedLegs = 0;
        MatchOutcome? decided = null;

        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var isLast = i == legs.Count - 1;

            if (decided is not null)
            {
                return Result<MatchStanding>.Fail("match.leg_after_end", "A leg follows a match that is already decided.");
            }

            var isFinished = leg.EndedBy is LegEnd.Checkout or LegEnd.RoundLimit;
            if (!isFinished && !isLast)
            {
                return Result<MatchStanding>.Fail("match.leg_not_last", "Only the last leg may be running or abandoned.");
            }

            if (leg.WinnerSide is { } winner && winner >= sideCount)
            {
                return Result<MatchStanding>.Fail("match.leg_winner", "A leg winner is not a side of the match.");
            }

            SetBuilder? set = null;
            if (useSets)
            {
                var previous = sets.Count > 0 ? sets[^1] : null;
                var (expectedSet, expectedNumber) = previous switch
                {
                    null => (1, 1),
                    { IsDecided: true } => (previous.Number + 1, 1),
                    _ => (previous.Number, previous.LastLeg + 1),
                };

                if (leg.Set != expectedSet)
                {
                    return Result<MatchStanding>.Fail("match.set_numbering", "The set number does not follow the previous legs.");
                }

                if (leg.Number != expectedNumber)
                {
                    return Result<MatchStanding>.Fail("match.leg_numbering", "The leg number does not follow the previous legs.");
                }

                if (expectedNumber == 1)
                {
                    sets.Add(new SetBuilder(expectedSet, sideCount));
                }

                set = sets[^1];
                set.LastLeg = leg.Number;
            }
            else
            {
                if (leg.Set is not null)
                {
                    return Result<MatchStanding>.Fail("match.set_numbering", "A match without sets has no set numbers.");
                }

                if (leg.Number != i + 1)
                {
                    return Result<MatchStanding>.Fail("match.leg_numbering", "The leg number does not follow the previous legs.");
                }
            }

            if (!isFinished)
            {
                continue;
            }

            finishedLegs++;
            if (leg.WinnerSide is { } legWinner)
            {
                legsWon[legWinner]++;
                if (set is not null)
                {
                    set.LegsWon[legWinner]++;
                    if (!set.IsDecided && set.LegsWon[legWinner] >= rules.LegsToWin)
                    {
                        set.WinnerSide = legWinner;
                        setsWon[legWinner]++;
                    }
                }
            }

            decided = DecideMatch(rules, useSets, legsWon, setsWon, finishedLegs);
        }

        return Result<MatchStanding>.Success(BuildStanding(rules, useSets, legs, legsWon, setsWon, sets, finishedLegs, decided));
    }

    private static MatchOutcome? DecideMatch(GameRules rules, bool useSets, int[] legsWon, int[] setsWon, int finishedLegs)
    {
        for (var side = 0; side < legsWon.Length; side++)
        {
            var reached = useSets ? setsWon[side] >= rules.SetsToWin : legsWon[side] >= rules.LegsToWin;
            if (reached)
            {
                return MatchOutcome.Won(side);
            }
        }

        if (rules.MaxLegs is not { } maxLegs || finishedLegs < maxLegs)
        {
            return null;
        }

        // ASSUMPTION (max_legs with sets, not fixed by the spec): the match ends and the side with more sets wins,
        // then the side with more legs. Without sets the side with more legs wins. A shared top is a draw.
        var keys = Enumerable.Range(0, legsWon.Length)
            .Select(side => (Sets: useSets ? setsWon[side] : 0, Legs: legsWon[side]))
            .ToArray();
        var best = keys.Max();
        var leaders = Enumerable.Range(0, keys.Length).Where(side => keys[side] == best).ToArray();
        return leaders.Length == 1 ? MatchOutcome.Won(leaders[0]) : MatchOutcome.Drawn;
    }

    private static MatchStanding BuildStanding(
        GameRules rules,
        bool useSets,
        IReadOnlyList<Leg> legs,
        int[] legsWon,
        int[] setsWon,
        List<SetBuilder> sets,
        int finishedLegs,
        MatchOutcome? decided)
    {
        var last = legs.Count > 0 ? legs[^1] : null;
        var hasRunningLeg = last is { EndedBy: null };
        var outcome = decided ?? MatchOutcome.InProgress;

        LegPosition? next = null;
        if (decided is null && !hasRunningLeg && last?.EndedBy != LegEnd.Abandoned)
        {
            next = (useSets, last) switch
            {
                (false, null) => new LegPosition(1, null, false),
                (false, _) => new LegPosition(legs.Count + 1, null, false),
                (true, null) => new LegPosition(1, 1, false),
                _ when sets[^1].IsDecided => new LegPosition(1, sets[^1].Number + 1, true),
                _ => new LegPosition(sets[^1].LastLeg + 1, sets[^1].Number, false),
            };
        }

        return new MatchStanding(
            Array.AsReadOnly(legsWon),
            useSets ? Array.AsReadOnly(setsWon) : null,
            useSets ? sets.Select(s => s.ToStanding()).ToArray() : null,
            outcome,
            finishedLegs,
            hasRunningLeg,
            next);
    }

    private sealed class SetBuilder(int number, int sideCount)
    {
        public int Number { get; } = number;

        public int[] LegsWon { get; } = new int[sideCount];

        public int? WinnerSide { get; set; }

        public int LastLeg { get; set; }

        public bool IsDecided => WinnerSide is not null;

        public SetStanding ToStanding() => new(Number, Array.AsReadOnly(LegsWon), WinnerSide);
    }
}
