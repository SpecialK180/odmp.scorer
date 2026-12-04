namespace OdmpScore.Core.Statistics;

/// <summary>
/// Finish and leg statistics of one side. Checkout values (<see cref="Checkouts"/>,
/// <see cref="HighFinish"/>, <see cref="WinningAverage"/>, best/worst leg, <see cref="DartsPerWonLeg"/>) only use
/// legs won by checkout; a leg decided at the round limit counts for <see cref="LegsWon"/> and keep/break only.
/// Percentages are 0–100 and <c>null</c> without legs to divide by. There is no checkout percentage: the scorer
/// records no double attempts.
/// </summary>
public sealed record FinishStatistics(
    int Checkouts,
    int? HighFinish,
    double? WinningAverage,
    int? BestLegDarts,
    int? WorstLegDarts,
    double? DartsPerWonLeg,
    int LegsWon,
    int KeepLegs,
    int KeepWon,
    double? KeepPercent,
    int BreakLegs,
    int BreakWon,
    double? BreakPercent);
