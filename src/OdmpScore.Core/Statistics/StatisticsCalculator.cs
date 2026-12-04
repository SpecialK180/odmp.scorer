using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Statistics;

/// <summary>
/// Computes the statistics from legs. The scope (leg, set, match) is the choice of legs. All visits
/// of the given legs count, also those of a running, abandoned or round-limit leg. The receiver derives its values
/// from the same visits with the same formulas (protocol section 8), so display and ranking agree.
/// </summary>
public static class StatisticsCalculator
{
    private const int FirstVisits = 3;

    /// <summary>The statistics per side (in the order of the sides) over the visits of one leg.</summary>
    public static IReadOnlyList<VisitStatistics> ForLeg(Leg leg, int sideCount) => ForLegs([leg], sideCount);

    /// <summary>The statistics per side over all legs of the given set number.</summary>
    public static IReadOnlyList<VisitStatistics> ForSet(IReadOnlyList<Leg> legs, int set, int sideCount) =>
        ForLegs([.. legs.Where(leg => leg.Set == set)], sideCount);

    /// <summary>The statistics per side over all given legs.</summary>
    public static IReadOnlyList<VisitStatistics> ForMatch(IReadOnlyList<Leg> legs, int sideCount) => ForLegs(legs, sideCount);

    /// <summary>
    /// The statistics per player over all given legs, for doubles with recorded throwers: one entry per player of every side, the
    /// players of the first side first (see <see cref="PlayerIndex.Of"/>). Visits without a player are not counted. The first nine
    /// darts are the first three visits the player threw in a leg.
    /// </summary>
    public static IReadOnlyList<VisitStatistics> ForPlayers(IReadOnlyList<Leg> legs, IReadOnlyList<Side> sides)
    {
        ArgumentNullException.ThrowIfNull(sides);
        return ForLegs(legs, PlayerIndex.Count(sides), visit => PlayerIndex.Of(sides, visit));
    }

    private static VisitStatistics[] ForLegs(IReadOnlyList<Leg> legs, int sideCount) => ForLegs(legs, sideCount, visit => visit.SideIndex);

    // An entity is a side or a player; entityOf gives the number of the entity a visit counts for (or null for none).
    private static VisitStatistics[] ForLegs(IReadOnlyList<Leg> legs, int entityCount, Func<Visit, int?> entityOf)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(entityCount, 1);

        var accumulators = Enumerable.Range(0, entityCount).Select(_ => new Accumulator()).ToArray();
        foreach (var leg in legs)
        {
            var taken = new int[entityCount];
            foreach (var visit in leg.Visits)
            {
                if (entityOf(visit) is not { } entity)
                {
                    continue;
                }

                if (entity >= entityCount)
                {
                    throw new ArgumentException($"A visit belongs to entry {entity}, but there are {entityCount} entries.", nameof(legs));
                }

                var accumulator = accumulators[entity];
                accumulator.Add(visit, countsForFirstNine: taken[entity] < FirstVisits);
                taken[entity]++;
            }
        }

        return [.. accumulators.Select(a => a.ToStatistics())];
    }

    private static double? Ratio(double numerator, int denominator) => denominator == 0 ? null : numerator / denominator;

    private sealed class Accumulator
    {
        private int _visits;
        private int _darts;
        private int _points;
        private int _firstNinePoints;
        private int _firstNineDarts;
        private int _tons100To139;
        private int _tons140To179;
        private int _tons180;
        private int? _highVisit;

        public void Add(Visit visit, bool countsForFirstNine)
        {
            _visits++;
            _darts += visit.DartsThrown;
            _points += visit.Score;
            if (countsForFirstNine)
            {
                _firstNinePoints += visit.Score;
                _firstNineDarts += visit.DartsThrown;
            }

            switch (visit.Score)
            {
                case 180:
                    _tons180++;
                    break;
                case >= 140:
                    _tons140To179++;
                    break;
                case >= 100:
                    _tons100To139++;
                    break;
            }

            _highVisit = _highVisit is { } high ? Math.Max(high, visit.Score) : visit.Score;
        }

        public VisitStatistics ToStatistics() => new(
            _visits,
            _darts,
            _points,
            Ratio(_points * 3.0, _darts),
            Ratio(_points, _darts),
            Ratio(_points, _visits),
            Ratio(_firstNinePoints * 3.0, _firstNineDarts),
            _tons100To139 + _tons140To179 + _tons180,
            _tons100To139,
            _tons140To179,
            _tons180,
            _highVisit);
    }
}
