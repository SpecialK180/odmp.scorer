using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;

namespace OdmpScore.Core.Tests;

public class FinishStatisticsTests
{
    private static Side[] Sides(int count)
    {
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        return Enumerable.Range(0, count).Select(i => Side.Human(names[i]).Value!).ToArray();
    }

    private static LegState Play(int sideCount, int startScore, int starter, int[] scores, int? maxRounds = null)
    {
        var rules = GameRules.FromBestOf(1, startScore: startScore, maxRounds: maxRounds).Value!;
        var state = LegState.Start(rules, Sides(sideCount), starter).Value!;
        foreach (var score in scores)
        {
            var result = state.EnterScore(score);
            Assert.Equal(EntryStatus.Accepted, result.Status);
            state = result.State;
        }

        return state;
    }

    // A leg won by checkout: the visits in `scores`, then the side to throw checks out the remaining score.
    private static Leg CheckoutLeg(int startScore, int starter, int[] scores, int darts, int sideCount = 2, int number = 1, int? set = null)
    {
        var finished = Play(sideCount, startScore, starter, scores).CheckoutRemaining(darts);
        Assert.Equal(EntryStatus.Accepted, finished.Status);
        return finished.State.ToLeg(number, set).Value!;
    }

    // The leg of the example.
    private static Leg ExampleLeg(int darts) => CheckoutLeg(501, 0, [100, 60, 140, 60, 180, 60], darts);

    private static Leg RoundLimitLeg(int starter, int? winner, int number = 1)
    {
        var waiting = Play(2, 501, starter, [20, 30, 40, 50], maxRounds: 2);
        var resolved = waiting.ResolveRoundLimit(winner);
        Assert.Equal(EntryStatus.Accepted, resolved.Status);
        return resolved.State.ToLeg(number, null).Value!;
    }

    // --- The worked example ---

    [Fact]
    public void The_example_gives_the_documented_values_for_the_winner()
    {
        var a = FinishStatisticsCalculator.ForLeg(ExampleLeg(3), 2)[0];

        Assert.Equal(1, a.Checkouts);
        Assert.Equal(81, a.HighFinish);
        Assert.Equal(125.25, a.WinningAverage!.Value, 6);
        Assert.Equal(12, a.BestLegDarts);
        Assert.Equal(12, a.WorstLegDarts);
        Assert.Equal(12.0, a.DartsPerWonLeg!.Value, 6);
        Assert.Equal(1, a.LegsWon);
        Assert.Equal(1, a.KeepLegs);
        Assert.Equal(1, a.KeepWon);
        Assert.Equal(100.0, a.KeepPercent!.Value, 6);
        Assert.Equal(0, a.BreakLegs);
        Assert.Null(a.BreakPercent);
    }

    [Fact]
    public void The_example_gives_the_documented_values_for_the_opponent()
    {
        var b = FinishStatisticsCalculator.ForLeg(ExampleLeg(3), 2)[1];

        Assert.Equal(0, b.Checkouts);
        Assert.Null(b.HighFinish);
        Assert.Null(b.WinningAverage);
        Assert.Null(b.BestLegDarts);
        Assert.Null(b.WorstLegDarts);
        Assert.Null(b.DartsPerWonLeg);
        Assert.Equal(0, b.LegsWon);
        Assert.Null(b.KeepPercent);          // B did not start
        Assert.Equal(1, b.BreakLegs);
        Assert.Equal(0, b.BreakWon);
        Assert.Equal(0.0, b.BreakPercent!.Value, 6);
    }

    [Fact]
    public void A_checkout_with_the_second_dart_makes_the_best_leg_eleven_darts()
    {
        var a = FinishStatisticsCalculator.ForLeg(ExampleLeg(2), 2)[0];

        Assert.Equal(11, a.BestLegDarts);
        Assert.Equal(501.0 * 3 / 11, a.WinningAverage!.Value, 6);
    }

    // --- Several legs ---

    [Fact]
    public void Checkouts_high_finish_best_and_worst_leg_over_several_legs()
    {
        var long81 = ExampleLeg(3);                                      // A: 501 in 12 darts, finish 81
        var short40 = CheckoutLeg(100, 0, [60, 0], 2, number: 2);        // A: 100 in 5 darts, finish 40
        Leg[] legs = [long81, short40];

        var a = FinishStatisticsCalculator.ForMatch(legs, 2)[0];

        Assert.Equal(2, a.Checkouts);
        Assert.Equal(81, a.HighFinish);
        Assert.Equal(5, a.BestLegDarts);
        Assert.Equal(12, a.WorstLegDarts);
        Assert.Equal(8.5, a.DartsPerWonLeg!.Value, 6);
        Assert.Equal((501.0 + 100) * 3 / 17, a.WinningAverage!.Value, 6);
        Assert.Equal(2, a.LegsWon);
    }

    [Fact]
    public void The_winning_average_only_uses_the_legs_won_by_checkout()
    {
        var won = CheckoutLeg(100, 0, [60, 0], 2);                       // A 100 points in 5 darts
        var lost = CheckoutLeg(40, 1, [0, 20], 1, number: 2);            // B starts, A throws 20 and loses; B wins with the 40

        var a = FinishStatisticsCalculator.ForMatch([won, lost], 2)[0];

        Assert.Equal(1, a.Checkouts);
        Assert.Equal(100.0 * 3 / 5, a.WinningAverage!.Value, 6);
    }

    [Fact]
    public void Keep_and_break_are_counted_for_each_side()
    {
        var leg1 = CheckoutLeg(40, 0, [], 1, number: 1);                 // 0 starts and wins
        var leg2 = CheckoutLeg(40, 1, [], 1, number: 2);                 // 1 starts and wins
        var leg3 = CheckoutLeg(40, 0, [0], 1, number: 3);                // 0 starts, 1 wins

        var stats = FinishStatisticsCalculator.ForMatch([leg1, leg2, leg3], 2);

        Assert.Equal(2, stats[0].KeepLegs);
        Assert.Equal(1, stats[0].KeepWon);
        Assert.Equal(50.0, stats[0].KeepPercent!.Value, 6);
        Assert.Equal(1, stats[0].BreakLegs);
        Assert.Equal(0, stats[0].BreakWon);
        Assert.Equal(0.0, stats[0].BreakPercent!.Value, 6);

        Assert.Equal(1, stats[1].KeepLegs);
        Assert.Equal(100.0, stats[1].KeepPercent!.Value, 6);
        Assert.Equal(2, stats[1].BreakLegs);
        Assert.Equal(50.0, stats[1].BreakPercent!.Value, 6);

        Assert.Equal<int>([1, 2], stats.Select(s => s.LegsWon).ToArray());
        Assert.Equal<int>([1, 2], stats.Select(s => s.Checkouts).ToArray());
        Assert.Equal(40, stats[1].HighFinish);
        Assert.Equal(1, stats[1].BestLegDarts);
        Assert.Equal(1.0, stats[1].DartsPerWonLeg!.Value, 6);
    }

    // --- Round limit ---

    [Fact]
    public void A_round_limit_win_counts_as_a_leg_and_for_keep_and_break_but_not_for_the_checkout_values()
    {
        var leg = RoundLimitLeg(starter: 0, winner: 1);

        var stats = FinishStatisticsCalculator.ForLeg(leg, 2);

        Assert.Equal<int>([0, 1], stats.Select(s => s.LegsWon).ToArray());
        Assert.Equal(1, stats[0].KeepLegs);
        Assert.Equal(0, stats[0].KeepWon);
        Assert.Equal(1, stats[1].BreakLegs);
        Assert.Equal(1, stats[1].BreakWon);
        Assert.Equal(100.0, stats[1].BreakPercent!.Value, 6);

        var winner = stats[1];
        Assert.Equal(0, winner.Checkouts);
        Assert.Null(winner.HighFinish);
        Assert.Null(winner.WinningAverage);
        Assert.Null(winner.BestLegDarts);
        Assert.Null(winner.WorstLegDarts);
        Assert.Null(winner.DartsPerWonLeg);
    }

    [Fact]
    public void A_round_limit_leg_without_a_winner_is_a_leg_nobody_won()
    {
        var leg = RoundLimitLeg(starter: 0, winner: null);

        var stats = FinishStatisticsCalculator.ForLeg(leg, 2);

        Assert.Equal<int>([0, 0], stats.Select(s => s.LegsWon).ToArray());
        Assert.Equal(1, stats[0].KeepLegs);
        Assert.Equal(0.0, stats[0].KeepPercent!.Value, 6);
        Assert.Equal(1, stats[1].BreakLegs);
        Assert.Equal(0.0, stats[1].BreakPercent!.Value, 6);
    }

    // --- Unfinished legs ---

    [Fact]
    public void Running_and_abandoned_legs_count_for_nothing_here()
    {
        var running = Play(2, 501, 0, [60, 45]).ToLeg(1, null).Value!;
        var abandoned = Leg.Create(2, null, 1, running.Visits, null, LegEnd.Abandoned).Value!;

        var stats = FinishStatisticsCalculator.ForMatch([running, abandoned], 2);

        Assert.All(stats, s =>
        {
            Assert.Equal(0, s.LegsWon);
            Assert.Equal(0, s.KeepLegs);
            Assert.Equal(0, s.BreakLegs);
            Assert.Null(s.KeepPercent);
            Assert.Null(s.BreakPercent);
            Assert.Null(s.WinningAverage);
        });
    }

    [Fact]
    public void Without_legs_there_are_no_values()
    {
        var stats = FinishStatisticsCalculator.ForMatch([], 3);

        Assert.Equal(3, stats.Count);
        Assert.All(stats, s =>
        {
            Assert.Equal(0, s.Checkouts);
            Assert.Null(s.HighFinish);
            Assert.Null(s.WinningAverage);
            Assert.Null(s.BestLegDarts);
            Assert.Null(s.DartsPerWonLeg);
            Assert.Null(s.KeepPercent);
            Assert.Null(s.BreakPercent);
        });
    }

    // --- Three sides ---

    [Fact]
    public void With_three_sides_every_side_but_the_starter_breaks()
    {
        // Order of play 1, 2, 0: side 1 starts, side 2 wins.
        var leg = CheckoutLeg(40, starter: 1, scores: [0], darts: 1, sideCount: 3);

        var stats = FinishStatisticsCalculator.ForLeg(leg, 3);

        Assert.Equal<int>([1, 1, 1], stats.Select(s => s.BreakLegs + s.KeepLegs).ToArray());
        Assert.Equal(1, stats[1].KeepLegs);
        Assert.Equal(0.0, stats[1].KeepPercent!.Value, 6);
        Assert.Equal(100.0, stats[2].BreakPercent!.Value, 6);
        Assert.Equal(1, stats[0].BreakLegs);
        Assert.Equal(0.0, stats[0].BreakPercent!.Value, 6);
        Assert.Equal<int>([0, 0, 1], stats.Select(s => s.Checkouts).ToArray());
    }

    // --- Scopes ---

    [Fact]
    public void Set_and_leg_scopes_select_the_legs()
    {
        var set1 = CheckoutLeg(40, 0, [], 1, number: 1, set: 1);
        var set2 = CheckoutLeg(40, 1, [], 1, number: 1, set: 2);
        Leg[] legs = [set1, set2];

        var forSet1 = FinishStatisticsCalculator.ForSet(legs, 1, 2);
        Assert.Equal<int>([1, 0], forSet1.Select(s => s.LegsWon).ToArray());

        var forSet2 = FinishStatisticsCalculator.ForSet(legs, 2, 2);
        Assert.Equal<int>([0, 1], forSet2.Select(s => s.LegsWon).ToArray());

        var forLeg = FinishStatisticsCalculator.ForLeg(set2, 2);
        Assert.Equal<int>([0, 1], forLeg.Select(s => s.LegsWon).ToArray());

        var match = FinishStatisticsCalculator.ForMatch(legs, 2);
        Assert.Equal<int>([1, 1], match.Select(s => s.LegsWon).ToArray());
    }

    // --- Invalid input ---

    [Fact]
    public void A_leg_that_names_a_side_that_does_not_exist_is_rejected()
    {
        var leg = CheckoutLeg(40, starter: 1, scores: [0], darts: 1, sideCount: 3);

        Assert.Throws<ArgumentException>(() => FinishStatisticsCalculator.ForLeg(leg, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => FinishStatisticsCalculator.ForMatch([], 0));
    }
}
