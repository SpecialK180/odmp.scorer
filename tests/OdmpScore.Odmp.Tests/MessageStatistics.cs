namespace OdmpScore.Odmp.Tests;

/// <summary>
/// What a receiver derives from the visits of a message (protocol section 8), written independently of the scorer's
/// own statistics so that the two can be compared: 3-dart average, first nine, tons, high visit, checkouts,
/// highest finish and the darts of legs won by checkout.
/// </summary>
internal sealed record MessageStatistics(
    int Visits,
    int Darts,
    int Points,
    double? Average,
    double? FirstNine,
    int Tons,
    int? HighVisit,
    int Checkouts,
    int? HighFinish,
    int? BestLeg,
    int? WorstLeg,
    double? DartsPerWonLeg,
    double? WinningAverage)
{
    /// <param name="match">The match as sent (detail level visits).</param>
    /// <param name="side">The side number, from 1.</param>
    public static MessageStatistics From(MatchDto match, int side)
    {
        var legs = match.Legs ?? [];
        var all = legs.SelectMany(leg => leg.Visits).Where(visit => visit.Side == side).ToList();

        var points = all.Sum(visit => visit.Score);
        var darts = all.Sum(visit => visit.DartsThrown);

        var firstNine = legs.SelectMany(leg => leg.Visits.Where(visit => visit.Side == side).Take(3)).ToList();
        var firstNinePoints = firstNine.Sum(visit => visit.Score);
        var firstNineDarts = firstNine.Sum(visit => visit.DartsThrown);

        var checkouts = all.Where(visit => visit.Remaining == 0).ToList();

        var wonByCheckout = legs
            .Where(leg => leg.EndedBy == OdmpLegEnds.Checkout && leg.WinnerSide == side)
            .Select(leg => leg.Visits.Where(visit => visit.Side == side).ToList())
            .ToList();
        var wonDarts = wonByCheckout.Select(visits => visits.Sum(visit => visit.DartsThrown)).ToList();
        var wonPoints = wonByCheckout.Sum(visits => visits.Sum(visit => visit.Score));

        return new MessageStatistics(
            all.Count,
            darts,
            points,
            darts == 0 ? null : points * 3.0 / darts,
            firstNineDarts == 0 ? null : firstNinePoints * 3.0 / firstNineDarts,
            all.Count(visit => visit.Score >= 100),
            all.Count == 0 ? null : all.Max(visit => visit.Score),
            checkouts.Count,
            checkouts.Count == 0 ? null : checkouts.Max(visit => visit.Score),
            wonDarts.Count == 0 ? null : wonDarts.Min(),
            wonDarts.Count == 0 ? null : wonDarts.Max(),
            wonDarts.Count == 0 ? null : (double)wonDarts.Sum() / wonDarts.Count,
            wonDarts.Count == 0 ? null : wonPoints * 3.0 / wonDarts.Sum());
    }
}
