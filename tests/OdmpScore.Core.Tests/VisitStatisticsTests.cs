using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;

namespace OdmpScore.Core.Tests;

public class VisitStatisticsTests
{
    private static readonly PlayerRef[] Players =
    [
        PlayerRef.Create("Jane Doe").Value!,
        PlayerRef.Create("John Smith").Value!,
        PlayerRef.Create("Sam Spade").Value!,
    ];

    // A leg built from (side, score) pairs; remaining scores count down from 5000 so that no visit finishes the leg.
    private static Leg RawLeg(int number, int? set, params (int Side, int Score)[] visits)
    {
        var remaining = new int[3];
        Array.Fill(remaining, 5000);
        var list = new List<Visit>();
        foreach (var (side, score) in visits)
        {
            remaining[side] -= score;
            list.Add(Visit.Create(side, Players[side], score, remaining[side], false, 3).Value!);
        }

        return Leg.Create(number, set, 0, list, null, null).Value!;
    }

    // The leg of the example: 501, double out; A (side 0) 100, 140, 180, then the checkout; B 60, 60, 60.
    private static Leg ExampleLeg(int checkoutDarts)
    {
        var rules = GameRules.FromBestOf(1, startScore: 501).Value!;
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var state = LegState.Start(rules, sides, 0).Value!;
        foreach (var score in new[] { 100, 60, 140, 60, 180, 60 })
        {
            state = state.EnterScore(score).State;
        }

        var finished = state.CheckoutRemaining(checkoutDarts);
        Assert.Equal(EntryStatus.Accepted, finished.Status);
        return finished.State.ToLeg(1, null).Value!;
    }

    // --- The worked example ---

    [Fact]
    public void The_example_of_the_spec_gives_the_documented_values_for_the_winner()
    {
        var stats = StatisticsCalculator.ForLeg(ExampleLeg(3), 2);
        var a = stats[0];

        Assert.Equal(4, a.Visits);
        Assert.Equal(12, a.Darts);
        Assert.Equal(501, a.Points);
        Assert.Equal(125.25, a.ThreeDartAverage!.Value, 6);
        Assert.Equal(41.75, a.PointsPerDart!.Value, 6);
        Assert.Equal(125.25, a.PointsPerVisit!.Value, 6);
        Assert.Equal(140.0, a.First9Average!.Value, 6);
        Assert.Equal(3, a.Tons);
        Assert.Equal(1, a.Tons100To139);
        Assert.Equal(1, a.Tons140To179);
        Assert.Equal(1, a.Tons180);
        Assert.Equal(180, a.HighVisit);
    }

    [Fact]
    public void The_example_of_the_spec_gives_the_documented_values_for_the_opponent()
    {
        var b = StatisticsCalculator.ForLeg(ExampleLeg(3), 2)[1];

        Assert.Equal(3, b.Visits);
        Assert.Equal(9, b.Darts);
        Assert.Equal(180, b.Points);
        Assert.Equal(60.0, b.ThreeDartAverage!.Value, 6);
        Assert.Equal(60.0, b.First9Average!.Value, 6);
        Assert.Equal(0, b.Tons);
        Assert.Equal(60, b.HighVisit);
    }

    [Fact]
    public void A_checkout_with_the_second_dart_counts_eleven_darts()
    {
        var a = StatisticsCalculator.ForLeg(ExampleLeg(2), 2)[0];

        Assert.Equal(11, a.Darts);
        Assert.Equal(501.0 / 11 * 3, a.ThreeDartAverage!.Value, 3);
        Assert.Equal(136.636, a.ThreeDartAverage!.Value, 3);
        Assert.Equal(140.0, a.First9Average!.Value, 6); // the checkout is not among the first three visits
    }

    // --- No data: null, never 0 or NaN ---

    [Fact]
    public void A_side_without_visits_has_no_values()
    {
        var stats = StatisticsCalculator.ForMatch([], 3);

        Assert.Equal(3, stats.Count);
        foreach (var side in stats)
        {
            Assert.Equal(0, side.Visits);
            Assert.Equal(0, side.Darts);
            Assert.Equal(0, side.Points);
            Assert.Null(side.ThreeDartAverage);
            Assert.Null(side.PointsPerDart);
            Assert.Null(side.PointsPerVisit);
            Assert.Null(side.First9Average);
            Assert.Null(side.HighVisit);
            Assert.Equal(0, side.Tons);
        }
    }

    [Fact]
    public void A_side_that_has_not_thrown_in_a_leg_has_no_values_there()
    {
        var leg = RawLeg(1, null, (0, 60), (0, 45));

        var stats = StatisticsCalculator.ForLeg(leg, 2);

        Assert.NotNull(stats[0].ThreeDartAverage);
        Assert.Null(stats[1].ThreeDartAverage);
        Assert.Null(stats[1].HighVisit);
    }

    // --- Busts, zero visits ---

    [Fact]
    public void A_bust_counts_with_score_zero_and_three_darts()
    {
        var rules = GameRules.FromBestOf(1, startScore: 501).Value!;
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var state = LegState.Start(rules, sides, 0).Value!;
        state = state.EnterScore(100).State;
        state = state.EnterScore(0).State;
        state = state.EnterBust().State;

        var a = StatisticsCalculator.ForLeg(state.ToLeg(1, null).Value!, 2)[0];

        Assert.Equal(2, a.Visits);
        Assert.Equal(6, a.Darts);
        Assert.Equal(100, a.Points);
        Assert.Equal(50.0, a.ThreeDartAverage!.Value, 6);
        Assert.Equal(100, a.HighVisit);
    }

    [Fact]
    public void A_side_with_only_zero_visits_has_a_zero_average_and_a_zero_high_visit()
    {
        var a = StatisticsCalculator.ForLeg(RawLeg(1, null, (0, 0), (0, 0)), 2)[0];

        Assert.Equal(0.0, a.ThreeDartAverage!.Value, 6);
        Assert.Equal(0, a.HighVisit);
    }

    // --- Tons ---

    [Fact]
    public void The_ton_classes_have_the_documented_boundaries()
    {
        var leg = RawLeg(1, null, (0, 99), (0, 100), (0, 139), (0, 140), (0, 179), (0, 180));

        var a = StatisticsCalculator.ForLeg(leg, 2)[0];

        Assert.Equal(5, a.Tons);
        Assert.Equal(2, a.Tons100To139);
        Assert.Equal(2, a.Tons140To179);
        Assert.Equal(1, a.Tons180);
        Assert.Equal(180, a.HighVisit);
    }

    // --- First nine ---

    [Fact]
    public void First_nine_takes_the_first_three_visits_of_every_leg()
    {
        var leg1 = RawLeg(1, null, (0, 60), (0, 60), (0, 60), (0, 60)); // first three: 180 in 9 darts
        var leg2 = RawLeg(2, null, (0, 100), (0, 100));                 // 200 in 6 darts

        var a = StatisticsCalculator.ForMatch([leg1, leg2], 2)[0];

        Assert.Equal((180.0 + 200) / (9 + 6) * 3, a.First9Average!.Value, 6);
        Assert.Equal(76.0, a.First9Average!.Value, 6);
        Assert.Equal(6, a.Visits);
    }

    [Fact]
    public void First_nine_uses_the_dart_count_of_a_checkout_within_the_first_three_visits()
    {
        var rules = GameRules.FromBestOf(1, startScore: 100).Value!;
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var state = LegState.Start(rules, sides, 0).Value!;
        state = state.EnterScore(60).State;
        state = state.EnterScore(0).State;
        state = state.CheckoutRemaining(2).State; // 40 with two darts

        var a = StatisticsCalculator.ForLeg(state.ToLeg(1, null).Value!, 2)[0];

        Assert.Equal(5, a.Darts);
        Assert.Equal(60.0, a.First9Average!.Value, 6); // (60 + 40) / (3 + 2) * 3
        Assert.Equal(60.0, a.ThreeDartAverage!.Value, 6);
    }

    // --- Scopes ---

    [Fact]
    public void Leg_set_and_match_scopes_select_the_visits()
    {
        var set1leg1 = RawLeg(1, 1, (0, 60), (1, 100));
        var set1leg2 = RawLeg(2, 1, (0, 80), (1, 40));
        var set2leg1 = RawLeg(1, 2, (0, 140), (1, 20));
        Leg[] legs = [set1leg1, set1leg2, set2leg1];

        var leg = StatisticsCalculator.ForLeg(set1leg2, 2);
        Assert.Equal(80, leg[0].Points);
        Assert.Equal(40, leg[1].Points);

        var set1 = StatisticsCalculator.ForSet(legs, 1, 2);
        Assert.Equal(140, set1[0].Points);
        Assert.Equal(140, set1[1].Points);
        Assert.Equal(2, set1[0].Visits);

        var set2 = StatisticsCalculator.ForSet(legs, 2, 2);
        Assert.Equal(140, set2[0].Points);
        Assert.Equal(20, set2[1].Points);
        Assert.Equal(1, set2[0].Tons);

        var match = StatisticsCalculator.ForMatch(legs, 2);
        Assert.Equal(280, match[0].Points);
        Assert.Equal(160, match[1].Points);
        Assert.Equal(3, match[0].Visits);
        Assert.Equal(140, match[0].HighVisit);
        Assert.Equal(100, match[1].HighVisit);
    }

    [Fact]
    public void A_set_without_legs_has_no_values()
    {
        var stats = StatisticsCalculator.ForSet([RawLeg(1, 1, (0, 60))], 5, 2);

        Assert.All(stats, s => Assert.Null(s.ThreeDartAverage));
    }

    [Fact]
    public void Running_and_abandoned_legs_count_with_their_visits_but_nothing_else_is_invented()
    {
        var running = RawLeg(1, null, (0, 60), (1, 45));
        var abandoned = Leg.Create(2, null, 0, running.Visits, null, LegEnd.Abandoned).Value!;

        var stats = StatisticsCalculator.ForMatch([running, abandoned], 2);

        Assert.Equal(120, stats[0].Points);
        Assert.Equal(6, stats[0].Darts);
        Assert.Equal(60.0, stats[0].ThreeDartAverage!.Value, 6);
    }

    // --- Three sides, handicap players, invalid input ---

    [Fact]
    public void Three_sides_are_counted_separately()
    {
        var leg = RawLeg(1, null, (0, 60), (1, 100), (2, 140), (0, 60), (1, 100), (2, 140));

        var stats = StatisticsCalculator.ForLeg(leg, 3);

        Assert.Equal<int>([120, 200, 280], stats.Select(s => s.Points).ToArray());
        Assert.Equal<int>([0, 2, 2], stats.Select(s => s.Tons).ToArray());
        Assert.Equal<int>([60, 100, 140], stats.Select(s => s.HighVisit!.Value).ToArray());
    }

    [Fact]
    public void A_visit_of_a_side_that_does_not_exist_is_rejected()
    {
        var leg = RawLeg(1, null, (2, 60));

        Assert.Throws<ArgumentException>(() => StatisticsCalculator.ForLeg(leg, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => StatisticsCalculator.ForMatch([], 0));
    }
}
