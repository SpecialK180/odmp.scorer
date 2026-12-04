using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Statistics;

/// <summary>
/// Computes the finish and leg statistics. As with <see cref="StatisticsCalculator"/> the scope
/// (leg, set, match) is the choice of legs. Only finished legs (checkout or round limit) count; running and
/// abandoned legs are ignored.
/// </summary>
public static class FinishStatisticsCalculator
{
    public static IReadOnlyList<FinishStatistics> ForLeg(Leg leg, int sideCount) => ForLegs([leg], sideCount);

    public static IReadOnlyList<FinishStatistics> ForSet(IReadOnlyList<Leg> legs, int set, int sideCount) =>
        ForLegs([.. legs.Where(leg => leg.Set == set)], sideCount);

    public static IReadOnlyList<FinishStatistics> ForMatch(IReadOnlyList<Leg> legs, int sideCount) => ForLegs(legs, sideCount);

    private static FinishStatistics[] ForLegs(IReadOnlyList<Leg> legs, int sideCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sideCount, 1);

        var accumulators = Enumerable.Range(0, sideCount).Select(_ => new Accumulator()).ToArray();
        foreach (var leg in legs)
        {
            if (leg.EndedBy is not (LegEnd.Checkout or LegEnd.RoundLimit))
            {
                continue;
            }

            if (leg.StarterSide >= sideCount || leg.WinnerSide >= sideCount)
            {
                throw new ArgumentException($"A leg names a side that does not exist ({sideCount} sides).", nameof(legs));
            }

            AddLeg(accumulators, leg);
        }

        return [.. accumulators.Select(a => a.ToStatistics())];
    }

    /// <summary>
    /// The finish and leg statistics per player (doubles with recorded throwers), in the order of <see cref="PlayerIndex"/>. The legs,
    /// keep and break, the darts and points of a won leg are those of the team the player belongs to; the checkouts and the high finish
    /// are the player's own (the player who threw the last visit).
    /// </summary>
    public static IReadOnlyList<FinishStatistics> ForPlayers(IReadOnlyList<Leg> legs, IReadOnlyList<Side> sides)
    {
        ArgumentNullException.ThrowIfNull(legs);
        ArgumentNullException.ThrowIfNull(sides);

        var count = PlayerIndex.Count(sides);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var accumulators = Enumerable.Range(0, count).Select(_ => new Accumulator()).ToArray();
        foreach (var leg in legs)
        {
            if (leg.EndedBy is not (LegEnd.Checkout or LegEnd.RoundLimit))
            {
                continue;
            }

            if (leg.StarterSide >= sides.Count || leg.WinnerSide >= sides.Count)
            {
                throw new ArgumentException($"A leg names a side that does not exist ({sides.Count} sides).", nameof(legs));
            }

            for (var side = 0; side < sides.Count; side++)
            {
                for (var p = 0; p < sides[side].Players.Count; p++)
                {
                    var player = accumulators[PlayerIndex.FirstOf(sides, side) + p];
                    player.AddLegPlayed(started: side == leg.StarterSide, won: side == leg.WinnerSide);
                    if (leg.EndedBy == LegEnd.Checkout && side == leg.WinnerSide)
                    {
                        var ownVisits = leg.Visits.Where(v => v.SideIndex == side).ToArray();
                        var last = leg.Visits[^1];
                        player.AddCheckoutLeg(
                            checkoutScore: last.Score,
                            points: ownVisits.Sum(v => v.Score),
                            darts: ownVisits.Sum(v => v.DartsThrown),
                            own: last.Player is not null && last.Player.Equals(sides[side].Players[p]));
                    }
                }
            }
        }

        return [.. accumulators.Select(a => a.ToStatistics())];
    }

    private static void AddLeg(Accumulator[] accumulators, Leg leg)
    {
        for (var side = 0; side < accumulators.Length; side++)
        {
            accumulators[side].AddLegPlayed(started: side == leg.StarterSide, won: side == leg.WinnerSide);
        }

        if (leg.EndedBy != LegEnd.Checkout || leg.WinnerSide is not { } winner)
        {
            return;
        }

        var ownVisits = leg.Visits.Where(v => v.SideIndex == winner).ToArray();
        accumulators[winner].AddCheckoutLeg(
            checkoutScore: leg.Visits[^1].Score,
            points: ownVisits.Sum(v => v.Score),
            darts: ownVisits.Sum(v => v.DartsThrown));
    }

    private static double? Percent(int part, int whole) => whole == 0 ? null : part * 100.0 / whole;

    private sealed class Accumulator
    {
        private int _legsWon;
        private int _keepLegs;
        private int _keepWon;
        private int _breakLegs;
        private int _breakWon;
        private int _checkouts;
        private int _checkoutLegs;
        private int? _highFinish;
        private int _winningPoints;
        private int _winningDarts;
        private int? _bestLeg;
        private int? _worstLeg;

        public void AddLegPlayed(bool started, bool won)
        {
            if (won)
            {
                _legsWon++;
            }

            if (started)
            {
                _keepLegs++;
                _keepWon += won ? 1 : 0;
            }
            else
            {
                _breakLegs++;
                _breakWon += won ? 1 : 0;
            }
        }

        // own: the checkout is this entry's own (always for a side; for a player of a team only if the player threw it).
        public void AddCheckoutLeg(int checkoutScore, int points, int darts, bool own = true)
        {
            _checkoutLegs++;
            if (own)
            {
                _checkouts++;
                _highFinish = _highFinish is { } high ? Math.Max(high, checkoutScore) : checkoutScore;
            }

            _winningPoints += points;
            _winningDarts += darts;
            _bestLeg = _bestLeg is { } best ? Math.Min(best, darts) : darts;
            _worstLeg = _worstLeg is { } worst ? Math.Max(worst, darts) : darts;
        }

        public FinishStatistics ToStatistics() => new(
            _checkouts,
            _highFinish,
            _winningDarts == 0 ? null : _winningPoints * 3.0 / _winningDarts,
            _bestLeg,
            _worstLeg,
            _checkoutLegs == 0 ? null : (double)_winningDarts / _checkoutLegs,
            _legsWon,
            _keepLegs,
            _keepWon,
            Percent(_keepWon, _keepLegs),
            _breakLegs,
            _breakWon,
            Percent(_breakWon, _breakLegs));
    }
}
