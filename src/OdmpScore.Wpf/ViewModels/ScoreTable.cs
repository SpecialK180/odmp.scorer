using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Input;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>One line of the score table: the visits of one round, one cell per side (empty if the side has not thrown yet).</summary>
public sealed record ScoreRow(int Round, IReadOnlyList<string> Cells, IReadOnlyList<ScoreCell>? Items = null)
{
    /// <summary>The darts thrown by a side up to this round (3, 6, 9, ...), as the middle column of the table shows it.</summary>
    public string Darts => (Round * 3).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The column widths of a third side and of the darts column before it (none with two players).</summary>
    public System.Windows.GridLength SecondDartsWidth => TableColumns.SecondDarts(Cells.Count);

    public System.Windows.GridLength ThirdScoredWidth => TableColumns.ThirdScored(Cells.Count);

    public System.Windows.GridLength ThirdToGoWidth => TableColumns.ThirdToGo(Cells.Count);

    /// <summary>The cell of a third side, or <c>null</c> with two players.</summary>
    public ScoreCell? Third => Items is { Count: > 2 } items ? items[2] : null;
}

/// <summary>The proportions of the score table: scored and to go equally wide per side, a narrower darts column between each two sides.</summary>
public static class TableColumns
{
    /// <summary>The star weight of a scored or a to-go column and of a darts column (the XAML grids use the same numbers).</summary>
    public const double ValueWeight = 2;

    public const double DartsWeight = 1.2;

    public static System.Windows.GridLength SecondDarts(int sides) => new(sides > 2 ? DartsWeight : 0, System.Windows.GridUnitType.Star);

    public static System.Windows.GridLength ThirdScored(int sides) => new(sides > 2 ? ValueWeight : 0, System.Windows.GridUnitType.Star);

    public static System.Windows.GridLength ThirdToGo(int sides) => new(sides > 2 ? ValueWeight : 0, System.Windows.GridUnitType.Star);

    /// <summary>The grid column of the input cell for a side: scored column of side 0, 1 and 2 (the darts columns are 2 and 5).</summary>
    public static int InputColumn(int? side) => side switch
    {
        1 => 3,
        2 => 6,
        _ => 0,
    };
}

/// <summary>One cell of the score table: its text, whether it has a visit, and whether the edit cursor is on it.</summary>
public sealed record ScoreCell(string Text, int Leg, int Round, int Side, bool HasVisit, bool IsSelected, string Remaining = "", bool IsHigh = false, bool IsEditing = false);

/// <summary>Builds the score table from the visits of a leg and finds cells in it; no state, shared by the match and the history.</summary>
public static class ScoreTable
{
    /// <summary>The remaining score of every side: in the running leg, or at the end of the last one, or the start scores.</summary>
    internal static IReadOnlyList<int> RemainingScores(MatchSnapshot snapshot)
    {
        if (snapshot.CurrentLeg is { } current)
        {
            return current.Remaining;
        }

        return [.. snapshot.Sides.Select((side, i) =>
        {
            var last = snapshot.Legs.Count == 0 ? null : snapshot.Legs[^1].Visits.LastOrDefault(v => v.SideIndex == i);
            return last?.Remaining ?? side.StartScore ?? snapshot.Rules.StartScore;
        })];
    }

    /// <summary>The visits of a leg as rows: row n holds the n-th visit of every side.</summary>
    public static IReadOnlyList<ScoreRow> BuildRows(Leg leg, int sideCount, int legIndex = 0, (int Leg, int Round, int Side)? cursor = null, bool editing = false)
    {
        ArgumentNullException.ThrowIfNull(leg);
        var perSide = Enumerable.Range(0, sideCount).Select(side => leg.Visits.Where(v => v.SideIndex == side).ToList()).ToList();
        var rounds = perSide.Count == 0 ? 0 : perSide.Max(v => v.Count);
        return [.. Enumerable.Range(0, rounds).Select(round =>
        {
            var texts = perSide.Select(visits => round < visits.Count ? CellText(visits[round]) : string.Empty).ToList();
            var togo = perSide.Select(visits => round < visits.Count ? visits[round].Remaining.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty).ToList();
            var highs = perSide.Select(visits => round < visits.Count && !visits[round].Bust && visits[round].Score >= 100).ToList();
            var items = texts.Select((text, side) =>
            {
                var selected = cursor is { } c && c.Leg == legIndex && c.Round == round && c.Side == side;
                return new ScoreCell(text, legIndex, round, side, text.Length > 0, selected, togo[side], highs[side], selected && editing);
            }).ToList();
            return new ScoreRow(round + 1, texts, items);
        })];
    }

    internal static string CellText(Visit visit) =>
        visit.Bust ? Strings.Get("Cell.Bust") : visit.Remaining == 0 ? $"{visit.Score} ✓" : visit.Score.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static int VisitIndex(MatchSnapshot snapshot, int leg, int round, int side)
    {
        if (leg < 0 || leg >= snapshot.Legs.Count || round < 0 || side < 0 || side >= snapshot.Sides.Count)
        {
            return -1;
        }

        var seen = 0;
        var visits = snapshot.Legs[leg].Visits;
        for (var i = 0; i < visits.Count; i++)
        {
            if (visits[i].SideIndex == side && seen++ == round)
            {
                return i;
            }
        }

        return -1;
    }

    internal static (int Leg, int Round, int Side)? LastCellOfLeg(MatchSnapshot snapshot, int leg, int preferredSide)
    {
        var rounds = snapshot.Legs[leg].Visits.Count;
        for (var round = rounds - 1; round >= 0; round--)
        {
            if (VisitIndex(snapshot, leg, round, preferredSide) >= 0)
            {
                return (leg, round, preferredSide);
            }
        }

        return null;
    }

    internal static (int Leg, int Round, int Side)? FirstCellOfLeg(MatchSnapshot snapshot, int leg, int preferredSide) =>
        VisitIndex(snapshot, leg, 0, preferredSide) >= 0 ? (leg, 0, preferredSide) : null;
}
