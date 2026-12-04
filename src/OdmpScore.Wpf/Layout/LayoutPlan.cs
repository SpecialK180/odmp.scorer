namespace OdmpScore.Wpf.Layout;

/// <summary>Which zones of the main window are shown.</summary>
public sealed record ZoneVisibility(
    bool Header = true,
    bool RemainingRow = true,
    bool LeftStatistics = true,
    bool ScoreTable = true,
    bool RightStatistics = true,
    bool Footer = true);

/// <summary>Where the statistics of one player go: the left or the right column and the row in it.</summary>
public sealed record StatisticsPlacement(int Side, bool Left, int Row);

/// <summary>
/// The proportions of the main window, worked out from the zones that are shown and the number of players: columns 20 / 60 / 20
/// (statistics left, score table, statistics right) in star weights, where the score table takes the room of hidden zones. Pure
/// numbers; the window applies them to a <c>Grid</c>, there is no pixel arithmetic.
/// </summary>
/// <param name="LeftWeight">Star weight of the left column; 0 when it is hidden.</param>
/// <param name="TableWeight">Star weight of the score table; 0 when it is hidden.</param>
/// <param name="RightWeight">Star weight of the right column; 0 when it is hidden.</param>
/// <param name="Placements">Where the statistics of every player are put.</param>
/// <param name="RightRows">How many rows the right column has (two with three players: they share it).</param>
/// <param name="RemainingColumns">The number of equal fields of the remaining-score row: one per player.</param>
/// <param name="Zones">The zones as asked for.</param>
public sealed record LayoutPlan(
    double LeftWeight,
    double TableWeight,
    double RightWeight,
    IReadOnlyList<StatisticsPlacement> Placements,
    int RightRows,
    int RemainingColumns,
    ZoneVisibility Zones)
{
    /// <summary>The share of a statistics column of the width of the middle row.</summary>
    public const double StatisticsWeight = 20;

    public const double TotalWeight = 100;

    public const int MinPlayers = 2;

    public const int MaxPlayers = 3;

    public bool LeftVisible => LeftWeight > 0;

    public bool TableVisible => TableWeight > 0;

    public bool RightVisible => RightWeight > 0;

    /// <summary>
    /// With three players the statistics are not in the side columns but two small lines in the remaining-score cards; they are
    /// shown while either statistics zone is.
    /// </summary>
    public bool MiniStatsVisible => RemainingColumns == MaxPlayers && (Zones.LeftStatistics || Zones.RightStatistics);

    /// <summary>The players whose statistics are in the left column.</summary>
    public IEnumerable<StatisticsPlacement> LeftPlacements => Placements.Where(p => p.Left);

    /// <summary>The players whose statistics are in the right column.</summary>
    public IEnumerable<StatisticsPlacement> RightPlacements => Placements.Where(p => !p.Left);

    /// <summary>
    /// The plan for 2 or 3 players. ASSUMPTION: with two players the statistics of the first are left and of the second right; with
    /// three the first is left and the other two share the right column one above the other.
    /// </summary>
    public static LayoutPlan For(int playerCount, ZoneVisibility? zones = null)
    {
        var count = Math.Clamp(playerCount, MinPlayers, MaxPlayers);
        zones ??= new ZoneVisibility();

        var left = zones.LeftStatistics;
        var right = zones.RightStatistics;
        var table = zones.ScoreTable;

        double leftWeight = 0;
        double rightWeight = 0;
        double tableWeight = 0;
        var stats = (left ? StatisticsWeight : 0) + (right ? StatisticsWeight : 0);
        if (table)
        {
            leftWeight = left ? StatisticsWeight : 0;
            rightWeight = right ? StatisticsWeight : 0;
            tableWeight = TotalWeight - stats;
        }
        else if (stats > 0)
        {
            // Without the table the statistics share the whole width equally.
            leftWeight = left ? TotalWeight / ((left ? 1 : 0) + (right ? 1 : 0)) : 0;
            rightWeight = right ? TotalWeight / ((left ? 1 : 0) + (right ? 1 : 0)) : 0;
        }

        var placements = new List<StatisticsPlacement> { new(0, true, 0), new(1, false, 0) };
        if (count == 3)
        {
            placements.Add(new StatisticsPlacement(2, false, 1));

            // Three players: the table takes the whole width, the side columns stay empty.
            return new LayoutPlan(0, table ? TotalWeight : 0, 0, placements, 2, count, zones);
        }

        return new LayoutPlan(leftWeight, tableWeight, rightWeight, placements, count == 3 ? 2 : 1, count, zones);
    }
}
