using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Statistics;

/// <summary>
/// What one player did over many finished matches (the history). <see cref="Name"/> is the spelling of the most recent match.
/// With a grouping other than <see cref="PlayerGrouping.None"/> <see cref="Period"/> is the first day of the year, month or day the row sums up.
/// Visit figures are <c>null</c> where no visit of the player is recorded (doubles without recorded throwers).
/// </summary>
public sealed record PlayerCareer(
    string Name,
    int Matches,
    int Wins,
    int Draws,
    int Losses,
    int LegsPlayed,
    int LegsWon,
    int Darts,
    double? ThreeDartAverage,
    double? First9Average,
    int Tons,
    int Tons140,
    int Tons180,
    int? HighVisit,
    int Checkouts,
    int? HighFinish,
    int? BestLegDarts,
    DateTimeOffset LastPlayed,
    int KeepLegs = 0,
    int KeepWon = 0,
    int BreakLegs = 0,
    int BreakWon = 0,
    int? WorstLegDarts = null,
    double? DartsPerWonLeg = null,
    DateOnly? Period = null,
    string NameKey = "")
{
    /// <summary>Share of legs won when the player threw first, 0–100.</summary>
    public double? KeepPercent => KeepLegs == 0 ? null : KeepWon * 100.0 / KeepLegs;

    /// <summary>Share of legs won when the opponent threw first, 0–100.</summary>
    public double? BreakPercent => BreakLegs == 0 ? null : BreakWon * 100.0 / BreakLegs;

    /// <summary>Share of won matches, 0–100.</summary>
    public double? WinPercent => Matches == 0 ? null : Wins * 100.0 / Matches;

    /// <summary>Share of won legs, 0–100.</summary>
    public double? LegPercent => LegsPlayed == 0 ? null : LegsWon * 100.0 / LegsPlayed;
}

/// <summary>
/// The figures of a player over several matches. Players are told apart by their name as the protocol compares
/// it (<see cref="PlayerRef.NameKey"/>); the id of the receiver only serves the assignment when a match is sent, so a player with and without
/// an id is still one player. Computer sides are left out, and so are matches that were abandoned or are not over.
/// </summary>
public static class PlayerCareerCalculator
{
    /// <summary>The start score a best leg is counted for; the darts of a 301 leg and a 501 leg cannot be compared.</summary>
    public const int BestLegStartScore = 501;

    private const int FirstVisits = 3;

    /// <summary>One entry per human player of the matches, most matches first (then by name).</summary>
    public static IReadOnlyList<PlayerCareer> Compute(IEnumerable<MatchSnapshot> matches) =>
        Compute(matches, PlayerStatsFilter.None, PlayerGrouping.None);

    /// <summary>
    /// Like <see cref="Compute(IEnumerable{MatchSnapshot})"/>, but only with what passes <paramref name="filter"/>, and with one row per player
    /// and period if <paramref name="grouping"/> asks for it (most matches first, then by name, then the latest period first).
    /// </summary>
    public static IReadOnlyList<PlayerCareer> Compute(IEnumerable<MatchSnapshot> matches, PlayerStatsFilter filter, PlayerGrouping grouping)
    {
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(filter);

        var players = new Dictionary<(string Key, DateOnly? Period), Accumulator>();
        foreach (var match in matches.Where(Counts).Where(filter.IncludesMatch).OrderBy(m => m.EndedAt ?? m.PlayedAt))
        {
            AddMatch(players, match, filter, PeriodOf(match, grouping));
        }

        return [.. players.Values
            .Select(a => a.ToCareer())
            .OrderByDescending(c => c.Matches)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(c => c.Period)];
    }

    /// <summary>
    /// The matches one row of <see cref="Compute(IEnumerable{MatchSnapshot}, PlayerStatsFilter, PlayerGrouping)"/> is made of (the drill-down):
    /// the matches of the player <paramref name="nameKey"/> (<see cref="PlayerCareer.NameKey"/>) in the period of the row (<see cref="PlayerCareer.Period"/>),
    /// newest first, each with the figures of that one match.
    /// </summary>
    public static IReadOnlyList<PlayerMatch> MatchesOf(IEnumerable<MatchSnapshot> matches, PlayerStatsFilter filter, PlayerGrouping grouping, string nameKey, DateOnly? period)
    {
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(nameKey);

        var found = new List<PlayerMatch>();
        foreach (var match in matches.Where(Counts).Where(filter.IncludesMatch).Where(m => PeriodOf(m, grouping) == period))
        {
            if (Compute([match], filter, PlayerGrouping.None).FirstOrDefault(c => c.NameKey == nameKey) is not { } figures)
            {
                continue;
            }

            var side = match.Sides.ToList().FindIndex(s => s.Players.Any(p => p.NameKey == nameKey));
            var outcome = match.Result.Outcome.Kind == OutcomeKind.Drawn
                ? PlayerMatchResult.Drawn
                : match.Result.Outcome.WinnerSide == side ? PlayerMatchResult.Won : PlayerMatchResult.Lost;
            var opponents = match.Sides.Where((_, i) => i != side).Select(s => string.Join(" & ", s.Players.Select(p => p.Name))).ToList();
            var legs = match.Result.Legs;
            found.Add(new PlayerMatch(
                match,
                match.EndedAt ?? match.PlayedAt,
                opponents,
                outcome,
                side < legs.Count ? legs[side] : 0,
                [.. legs.Where((_, i) => i != side)],
                figures));
        }

        return [.. found.OrderByDescending(m => m.Played)];
    }

    /// <summary>The calendar day of a match (as written down with its own offset).</summary>
    internal static DateOnly DayOf(MatchSnapshot match) => DateOnly.FromDateTime((match.EndedAt ?? match.PlayedAt).DateTime);

    private static DateOnly? PeriodOf(MatchSnapshot match, PlayerGrouping grouping)
    {
        var day = DayOf(match);
        return grouping switch
        {
            PlayerGrouping.Year => new DateOnly(day.Year, 1, 1),
            PlayerGrouping.Month => new DateOnly(day.Year, day.Month, 1),
            PlayerGrouping.Day => day,
            _ => null,
        };
    }

    private static bool Counts(MatchSnapshot match) =>
        match.Phase == MatchPhase.Finished && match.Result.Outcome.Kind is OutcomeKind.Won or OutcomeKind.Drawn;

    private static void AddMatch(Dictionary<(string Key, DateOnly? Period), Accumulator> players, MatchSnapshot match, PlayerStatsFilter filter, DateOnly? period)
    {
        var played = match.EndedAt ?? match.PlayedAt;

        // The players that get figures from this match (name and opponent filter); null for the others.
        Accumulator? Of(PlayerRef player, int side)
        {
            if (match.Sides[side].IsComputer || !filter.IncludesPlayer(match, side, player))
            {
                return null;
            }

            var key = (player.NameKey, period);
            if (!players.TryGetValue(key, out var accumulator))
            {
                accumulator = new Accumulator { Period = period, Key = player.NameKey };
                players[key] = accumulator;
            }

            accumulator.Name = player.Name;
            return accumulator;
        }

        for (var side = 0; side < match.Sides.Count; side++)
        {
            foreach (var player in match.Sides[side].Players)
            {
                Of(player, side)?.AddMatch(match.Result.Outcome, side, played);
            }
        }

        foreach (var leg in match.Legs)
        {
            var firstVisits = new Dictionary<Accumulator, int>();

            for (var side = 0; side < match.Sides.Count; side++)
            {
                foreach (var player in match.Sides[side].Players)
                {
                    Of(player, side)?.AddLeg(won: leg.WinnerSide == side, started: leg.StarterSide == side);
                }
            }

            foreach (var visit in leg.Visits)
            {
                if (visit.Player is not { } thrower || visit.SideIndex >= match.Sides.Count || Of(thrower, visit.SideIndex) is not { } accumulator)
                {
                    continue;
                }

                firstVisits.TryGetValue(accumulator, out var taken);
                firstVisits[accumulator] = taken + 1;
                accumulator.AddVisit(visit, taken < FirstVisits);
            }

            AddFinish(match, leg, Of);
        }
    }

    // The checkout of a leg goes to the player who threw it; the darts of a won leg only count for a single player at the usual start score.
    private static void AddFinish(MatchSnapshot match, Leg leg, Func<PlayerRef, int, Accumulator?> of)
    {
        if (leg.EndedBy != LegEnd.Checkout || leg.WinnerSide is not { } winner || winner >= match.Sides.Count || match.Sides[winner].IsComputer)
        {
            return;
        }

        var visits = leg.Visits.Where(v => v.SideIndex == winner).ToList();
        if (visits.Count == 0)
        {
            return;
        }

        var last = visits[^1];
        if (last.Player is { } thrower)
        {
            of(thrower, winner)?.AddCheckout(last.Score);
        }

        var side = match.Sides[winner];
        if (side.Players.Count == 1 && (side.StartScore ?? match.Rules.StartScore) == BestLegStartScore)
        {
            of(side.Players[0], winner)?.AddWonLeg(visits.Sum(v => v.DartsThrown));
        }
    }

    private sealed class Accumulator
    {
        private int _matches;
        private int _wins;
        private int _draws;
        private int _legsPlayed;
        private int _legsWon;
        private int _darts;
        private int _points;
        private int _firstNinePoints;
        private int _firstNineDarts;
        private int _tons;
        private int _tons140;
        private int _tons180;
        private int? _highVisit;
        private int _checkouts;
        private int? _highFinish;
        private int? _bestLeg;
        private int? _worstLeg;
        private int _wonLegs;
        private int _wonLegDarts;
        private int _keepLegs;
        private int _keepWon;
        private int _breakLegs;
        private int _breakWon;
        private DateTimeOffset _lastPlayed = DateTimeOffset.MinValue;

        public string Name { get; set; } = string.Empty;

        public DateOnly? Period { get; init; }

        public string Key { get; init; } = string.Empty;

        public void AddMatch(MatchOutcome outcome, int side, DateTimeOffset played)
        {
            _matches++;
            if (outcome.Kind == OutcomeKind.Drawn)
            {
                _draws++;
            }
            else if (outcome.WinnerSide == side)
            {
                _wins++;
            }

            if (played > _lastPlayed)
            {
                _lastPlayed = played;
            }
        }

        public void AddLeg(bool won, bool started)
        {
            _legsPlayed++;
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

        public void AddVisit(Visit visit, bool countsForFirstNine)
        {
            _darts += visit.DartsThrown;
            _points += visit.Score;
            if (countsForFirstNine)
            {
                _firstNinePoints += visit.Score;
                _firstNineDarts += visit.DartsThrown;
            }

            if (visit.Score >= 100)
            {
                _tons++;
            }

            if (visit.Score >= 140)
            {
                _tons140++;
            }

            if (visit.Score == 180)
            {
                _tons180++;
            }

            _highVisit = Math.Max(_highVisit ?? 0, visit.Score);
        }

        public void AddCheckout(int score)
        {
            _checkouts++;
            _highFinish = Math.Max(_highFinish ?? 0, score);
        }

        public void AddWonLeg(int darts)
        {
            _bestLeg = _bestLeg is { } best ? Math.Min(best, darts) : darts;
            _worstLeg = _worstLeg is { } worst ? Math.Max(worst, darts) : darts;
            _wonLegs++;
            _wonLegDarts += darts;
        }

        public PlayerCareer ToCareer() => new(
            Name,
            _matches,
            _wins,
            _draws,
            _matches - _wins - _draws,
            _legsPlayed,
            _legsWon,
            _darts,
            _darts == 0 ? null : _points * 3.0 / _darts,
            _firstNineDarts == 0 ? null : _firstNinePoints * 3.0 / _firstNineDarts,
            _tons,
            _tons140,
            _tons180,
            _highVisit,
            _checkouts,
            _highFinish,
            _bestLeg,
            _lastPlayed,
            _keepLegs,
            _keepWon,
            _breakLegs,
            _breakWon,
            _worstLeg,
            _wonLegs == 0 ? null : (double)_wonLegDarts / _wonLegs,
            Period,
            Key);
    }
}
