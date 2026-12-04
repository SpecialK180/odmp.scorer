using System.Globalization;
using OdmpScore.Core.Domain;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>One figure of the summary with its value for every side, in the order of the sides; <see cref="IsGroupStart"/> marks the first figure of its block (the heading goes above it).</summary>
public sealed record SummaryStatRow(string Label, IReadOnlyList<string> Values, StatisticGroup Group = StatisticGroup.Totals, bool IsGroupStart = false)
{
    public bool IsTotalsStart => IsGroupStart && Group == StatisticGroup.Totals;

    public bool IsAveragesStart => IsGroupStart && Group == StatisticGroup.Averages;
}

/// <summary>
/// One leg of the summary: who began, who won, the darts every side used (<c>15 / 18</c>, in the order of the sides) and the finish (the
/// score of the checkout, or why there was none). <see cref="LegIndex"/> counts the legs of the match from 0.
/// </summary>
public sealed record SummaryLegRow(int LegIndex, string Title, string Starter, string Winner, string Darts, string Finish);

/// <summary>What is shown when a match is over: the result, the statistics of every side and every leg.</summary>
public sealed record MatchSummary(
    string Headline,
    IReadOnlyList<string> Names,
    string DartsHeader,
    IReadOnlyList<SummaryStatRow> Stats,
    IReadOnlyList<SummaryLegRow> Legs,
    IReadOnlyList<string>? PlayerNames = null,
    IReadOnlyList<SummaryStatRow>? PlayerStats = null)
{
    /// <summary>Whether the figures per player are shown below those of the sides (doubles with recorded throwers).</summary>
    public bool HasPlayerStats => PlayerNames is { Count: > 0 };
}

/// <summary>Makes the <see cref="MatchSummary"/> of a finished match.</summary>
public static class MatchSummaryBuilder
{
    private const string Dash = "–";

    public static MatchSummary Build(MatchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var names = snapshot.Sides.Select(s => s.Name).ToList();

        var panels = StatisticsCatalog.Build(snapshot.Legs, snapshot.Sides, StatisticsCatalog.Keys, snapshot.Result.Sets);
        var stats = Rows(panels);

        // Doubles with recorded throwers: the figures per player, one column per player of all teams, only here after the match.
        var playerPanels = snapshot.RecordThrowers
            ? StatisticsCatalog.Build(snapshot.Legs, snapshot.Sides, StatisticsCatalog.Keys, snapshot.Result.Sets, perPlayer: true).SelectMany(p => p.Players ?? []).ToList()
            : [];
        var playerStats = Rows(playerPanels);

        var legs = snapshot.Legs.Select((leg, index) => new SummaryLegRow(
            index,
            leg.Set is { } set ? Strings.Format("Summary.LegSet", set, leg.Number) : Strings.Format("Summary.LegTitle", leg.Number),
            names[leg.StarterSide],
            leg.WinnerSide is { } winner ? names[winner] : Dash,
            string.Join(" / ", Enumerable.Range(0, names.Count).Select(side => leg.Visits.Where(v => v.SideIndex == side).Sum(v => v.DartsThrown).ToString(CultureInfo.InvariantCulture))),
            FinishOf(leg))).ToList();

        return new MatchSummary(Headline(snapshot, names), names, Strings.Format("Summary.DartsOf", string.Join(" / ", names)), stats, legs, [.. playerPanels.Select(p => p.Name)], playerStats);
    }

    /// <summary>One row per figure: totals first, then the averages, each block starting with a heading (every panel shows the same figures).</summary>
    private static List<SummaryStatRow> Rows(IReadOnlyList<StatisticsPanel> panels)
    {
        if (panels.Count == 0)
        {
            return [];
        }

        var rows = new List<SummaryStatRow>();
        foreach (var group in Enum.GetValues<StatisticGroup>())
        {
            var indexes = Enumerable.Range(0, panels[0].Lines.Count).Where(i => panels[0].Lines[i].Group == group).ToList();
            rows.AddRange(indexes.Select((i, n) => new SummaryStatRow(panels[0].Lines[i].Label, [.. panels.Select(p => p.Lines[i].Value)], group, n == 0)));
        }

        return rows;
    }

    private static string FinishOf(Leg leg) => leg.EndedBy switch
    {
        LegEnd.Checkout when leg.Visits.Count > 0 => leg.Visits[^1].Score.ToString(CultureInfo.InvariantCulture),
        LegEnd.RoundLimit => Strings.Get("Summary.RoundLimit"),
        LegEnd.Abandoned => Strings.Get("Summary.Abandoned"),
        _ => Dash,
    };

    private static string Headline(MatchSnapshot snapshot, List<string> names)
    {
        var outcome = snapshot.Result.Outcome;
        var text = outcome.Kind switch
        {
            OutcomeKind.Won when outcome.WinnerSide is { } winner => Strings.Format("Decision.WonBy", names[winner]),
            OutcomeKind.Drawn => Strings.Get("Decision.Drawn"),
            OutcomeKind.Abandoned => Strings.Get("Decision.Abandoned"),
            _ => string.Empty,
        };
        var score = string.Join(" : ", snapshot.Result.Sets ?? snapshot.Result.Legs);
        return text.Length == 0 ? score : $"{text} · {score}";
    }
}
