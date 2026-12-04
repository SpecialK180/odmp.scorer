using System.IO;
using System.Globalization;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>The two blocks a statistics panel is divided into: counts and records (totals) and the averages and percentages.</summary>
public enum StatisticGroup
{
    Totals,
    Averages,
}

/// <summary>One line of a statistics panel: the name of the figure and its value as text (a dash if there is none yet), its catalog key and the block it belongs to.</summary>
public sealed record StatisticLine(string Label, string Value, string Key = "", StatisticGroup Group = StatisticGroup.Totals);

/// <summary>
/// The statistics of one side as the panel shows them; <see cref="IsStarter"/> marks the side that began the running leg. For a team whose
/// throwers are recorded, <see cref="Players"/> holds the panels of its players (the lines of the team stay in <see cref="Lines"/>).
/// </summary>
public sealed record StatisticsPanel(string Name, IReadOnlyList<StatisticLine> Lines, bool IsStarter = false, IReadOnlyList<StatisticsPanel>? Players = null)
{
    /// <summary>Whether the panel shows one column per player instead of the lines of the side.</summary>
    public bool HasPlayers => Players is { Count: > 0 };

    /// <summary>The counts and records (legs, tons, high scores, best leg), in the order of the catalog.</summary>
    public IReadOnlyList<StatisticLine> Totals => [.. Lines.Where(l => l.Group == StatisticGroup.Totals)];

    /// <summary>The averages and percentages (score, first 9, darts, keep, break), in the order of the catalog.</summary>
    public IReadOnlyList<StatisticLine> Averages => [.. Lines.Where(l => l.Group == StatisticGroup.Averages)];

    public bool HasTotals => Lines.Any(l => l.Group == StatisticGroup.Totals);

    public bool HasAverages => Lines.Any(l => l.Group == StatisticGroup.Averages);

    public static StatisticsPanel Empty(string name) => new(name, []);
}

/// <summary>A figure the operator can show or hide.</summary>
public sealed class StatisticChoice(string key, string label, bool isSelected) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private bool _isSelected = isSelected;

    public string Key { get; } = key;

    public string Label { get; } = label;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>The figures that a panel can show, in the order of the list, with their names.</summary>
public static class StatisticsCatalog
{
    private const string Dash = "–";

    /// <summary>What a figure is computed from, for one side: the visits of the match and of the leg shown, the finishes, the sets won.</summary>
    private sealed record Source(VisitStatistics Match, VisitStatistics Leg, FinishStatistics Finish, int? SetsWon);

    private sealed record Entry(string Key, string LabelKey, Func<Source, string> Value, bool NeedsSets = false, StatisticGroup Group = StatisticGroup.Totals);

    // Every figure belongs to one of two blocks (StatisticGroup): the panel shows "Gesamt" (counts and records) above "Averages" (averages and
    // percentages); inside a block the order of the list is kept. The totals come first (sets, legs, tons, 100+/140+/180's, high out,
    // best and worst leg), then the averages (darts per leg, score average, first 9, checkouts, keep, break); our own figures sit by
    // their kin. The names are short ones; "100+" counts 100-139 and "140+" counts 140-179 (the "Tons" line is the sum).
    private static readonly Entry[] Entries =
    [
        new("sets_won", "Stat.SetsWon", s => Whole(s.SetsWon), NeedsSets: true),
        new("legs_won", "Stat.LegsWon", s => Whole(s.Finish.LegsWon)),
        new("tons", "Stat.Tons", s => Whole(s.Match.Tons)),
        new("tons_100", "Stat.Tons100", s => Whole(s.Match.Tons100To139)),
        new("tons_140", "Stat.Tons140", s => Whole(s.Match.Tons140To179)),
        new("tons_180", "Stat.Tons180", s => Whole(s.Match.Tons180)),
        new("high_visit", "Stat.HighVisit", s => Whole(s.Match.HighVisit)),
        new("high_finish", "Stat.HighFinish", s => Whole(s.Finish.HighFinish)),
        new("best_leg", "Stat.BestLeg", s => Whole(s.Finish.BestLegDarts)),
        new("worst_leg", "Stat.WorstLeg", s => Whole(s.Finish.WorstLegDarts)),
        new("darts_per_won_leg", "Stat.DartsPerLeg", s => Number(s.Finish.DartsPerWonLeg, "0.0"), Group: StatisticGroup.Averages),
        new("average", "Stat.Average", s => Number(s.Match.ThreeDartAverage), Group: StatisticGroup.Averages),
        new("leg_average", "Stat.LegAverage", s => Number(s.Leg.ThreeDartAverage), Group: StatisticGroup.Averages),
        new("first_9", "Stat.First9", s => Number(s.Match.First9Average), Group: StatisticGroup.Averages),
        new("points_per_dart", "Stat.PointsPerDart", s => Number(s.Match.PointsPerDart, "0.000"), Group: StatisticGroup.Averages),
        new("checkouts", "Stat.Checkouts", s => Whole(s.Finish.Checkouts)),
        new("winning_average", "Stat.WinningAverage", s => Number(s.Finish.WinningAverage), Group: StatisticGroup.Averages),
        new("keep_percent", "Stat.Keep", s => Percent(s.Finish.KeepPercent), Group: StatisticGroup.Averages),
        new("break_percent", "Stat.Break", s => Percent(s.Finish.BreakPercent), Group: StatisticGroup.Averages),
    ];

    /// <summary>The figures that are a player's own in doubles; the others (legs, sets, keep, break, darts per leg, winning average) belong to the team.</summary>
    public static IReadOnlySet<string> PlayerKeys { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "tons", "tons_100", "tons_140", "tons_180", "high_visit", "high_finish", "average", "leg_average", "first_9", "points_per_dart", "checkouts",
    };

    /// <summary>Every figure that can be chosen.</summary>
    public static IReadOnlyList<string> Keys { get; } = [.. Entries.Select(e => e.Key)];

    /// <summary>The name of a figure, or the key if it is not known.</summary>
    public static string LabelOf(string key) => Entries.FirstOrDefault(e => e.Key == key) is { } entry ? Strings.Get(entry.LabelKey) : key;

    /// <summary>
    /// The panels of all sides for the legs of a match, showing the figures of <paramref name="keys"/> in the order of the catalog,
    /// whatever the order of the keys (unknown keys are skipped, a repeated key counts once). The figure of the leg is that of the
    /// last leg (the running one). The sets are only shown when the match is played with sets, i.e. when <paramref name="setsWon"/>
    /// (the sets won per side) is given.
    /// </summary>
    public static IReadOnlyList<StatisticsPanel> Build(IReadOnlyList<Leg> legs, IReadOnlyList<Side> sides, IEnumerable<string> keys, IReadOnlyList<int>? setsWon = null, bool perPlayer = false)
    {
        ArgumentNullException.ThrowIfNull(legs);
        ArgumentNullException.ThrowIfNull(sides);
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        var chosen = Entries.Where(e => wanted.Contains(e.Key) && (!e.NeedsSets || setsWon is not null)).ToList();
        var visits = StatisticsCalculator.ForMatch(legs, sides.Count);
        var legVisits = legs.Count == 0 ? StatisticsCalculator.ForMatch([], sides.Count) : StatisticsCalculator.ForLeg(legs[^1], sides.Count);
        var finishes = FinishStatisticsCalculator.ForMatch(legs, sides.Count);

        // With recorded throwers a team also gets one entry per player. A player shows only the figures that are the player's own (
        // PlayerKeys); what belongs to the team (legs, sets, keep/break, darts per leg, winning average) is left to the team's figures.
        var playerVisits = perPlayer ? StatisticsCalculator.ForPlayers(legs, sides) : null;
        var playerLegVisits = perPlayer ? StatisticsCalculator.ForPlayers(legs.Count == 0 ? [] : [legs[^1]], sides) : null;
        var playerFinishes = perPlayer ? FinishStatisticsCalculator.ForPlayers(legs, sides) : null;

        StatisticLine[] Lines(Source source, bool onlyPlayerFigures = false) =>
            [.. chosen.Where(e => !onlyPlayerFigures || PlayerKeys.Contains(e.Key)).Select(e => new StatisticLine(Strings.Get(e.LabelKey), e.Value(source), e.Key, e.Group))];

        return [.. sides.Select((side, i) =>
        {
            var setCount = setsWon is { } sets && i < sets.Count ? sets[i] : (int?)null;
            var panel = new StatisticsPanel(side.Name, Lines(new Source(visits[i], legVisits[i], finishes[i], setCount)));
            if (playerVisits is null || playerLegVisits is null || playerFinishes is null || !side.IsTeam)
            {
                return panel;
            }

            var first = PlayerIndex.FirstOf(sides, i);
            return panel with
            {
                Players = [.. side.Players.Select((player, p) => new StatisticsPanel(
                    player.Name,
                    Lines(new Source(playerVisits[first + p], playerLegVisits[first + p], playerFinishes[first + p], setCount), onlyPlayerFigures: true)))],
            };
        })];
    }

    /// <summary>The same figure for a side as text, e.g. for tests and the CSV view (the key must exist); the leg is taken as the match, there are no sets.</summary>
    public static string ValueOf(string key, VisitStatistics visits, FinishStatistics finish) =>
        Entries.First(e => e.Key == key).Value(new Source(visits, visits, finish, null));

    private static string Number(double? value, string format = "0.00") => value?.ToString(format, CultureInfo.CurrentCulture) ?? Dash;

    private static string Whole(int? value) => value?.ToString(CultureInfo.CurrentCulture) ?? Dash;

    private static string Percent(double? value) => value is { } v ? v.ToString("0", CultureInfo.CurrentCulture) + " %" : Dash;

    /// <summary>The figures chosen when nothing is saved.</summary>
    public static IReadOnlyList<string> Defaults => AppSettings.DefaultStatisticKeys;
}

/// <summary>
/// The remaining score of one side as the row under the header shows it, with the suggested way to finish (empty if none) and, with three players, two small lines of
/// statistics. <see cref="Thrower"/> says which player of a team throws next (empty unless the match records the throwers).
/// </summary>
public sealed record RemainingCell(string Text, bool IsToThrow, string Checkout = "", string MiniLine1 = "", string MiniLine2 = "", bool IsStarter = false, string Thrower = "");

