namespace OdmpScore.Core.Statistics;

/// <summary>
/// Statistics of one side derived from its visits. Averages are <c>null</c> when there is nothing to
/// divide by, never 0 or NaN. A bust counts with score 0 and 3 darts.
/// </summary>
public sealed record VisitStatistics(
    int Visits,
    int Darts,
    int Points,
    double? ThreeDartAverage,
    double? PointsPerDart,
    double? PointsPerVisit,
    double? First9Average,
    int Tons,
    int Tons100To139,
    int Tons140To179,
    int Tons180,
    int? HighVisit);
