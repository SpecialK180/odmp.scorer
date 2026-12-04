using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class AimPlannerTests
{
    private static readonly AimPlanner Planner = new();

    private static GameRules Rules(OutRule outRule = OutRule.Double, BullRule bull = BullRule.TwentyFiveFifty) =>
        GameRules.FromBestOf(1, startScore: 501, outRule: outRule, bull: bull).Value!;

    private static Dart Aim(int remaining, int dartsLeft = 3, int level = 12, OutRule outRule = OutRule.Double, BullRule bull = BullRule.TwentyFiveFifty) =>
        Planner.ChooseTarget(Rules(outRule, bull), level, remaining, dartsLeft);

    // --- Scoring ---

    [Theory]
    [InlineData(501)]
    [InlineData(300)]
    [InlineData(181)]
    public void Far_from_the_finish_the_opponent_aims_at_the_treble_twenty(int remaining)
    {
        Assert.Equal(Dart.Treble(20), Aim(remaining));
        Assert.Equal(Dart.Treble(20), Aim(remaining, dartsLeft: 1, level: 1));
    }

    // --- Finishing ---

    [Theory]
    [InlineData(40, 1, "D20")]
    [InlineData(32, 1, "D16")]
    [InlineData(16, 1, "D8")]
    [InlineData(2, 1, "D1")]
    [InlineData(40, 3, "D20")]
    [InlineData(170, 3, "T20")]
    public void With_a_finish_in_reach_the_opponent_aims_at_it(int remaining, int dartsLeft, string sector)
    {
        Assert.Equal(sector, Aim(remaining, dartsLeft).Sector);
    }

    [Fact]
    public void Fifty_is_finished_on_the_bull()
    {
        Assert.Equal(Dart.Bull, Aim(50, dartsLeft: 1));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(100)]
    [InlineData(81)]
    [InlineData(41)]
    public void Without_a_finish_in_one_dart_the_opponent_aims_to_leave_one(int remaining)
    {
        var leave = remaining - Aim(remaining, dartsLeft: 1).Value(BullRule.TwentyFiveFifty);

        Assert.True(leave == 50 || (leave is >= 2 and <= 40 && leave % 2 == 0), $"{remaining} leaves {leave}");
    }

    [Fact]
    public void The_out_rule_changes_what_is_aimed_at()
    {
        Assert.Equal(Dart.Treble(20), Aim(60, dartsLeft: 1, outRule: OutRule.Master));
        Assert.Equal(Dart.Single(1), Aim(1, dartsLeft: 1, outRule: OutRule.Straight));

        var straight = Aim(20, dartsLeft: 1, outRule: OutRule.Straight);
        Assert.Equal(20, straight.Value(BullRule.TwentyFiveFifty));

        var double20 = Aim(20, dartsLeft: 1);
        Assert.True(double20.Ring == Ring.Double && double20.Value(BullRule.TwentyFiveFifty) == 20);
    }

    [Fact]
    public void The_bull_rule_decides_whether_the_outer_bull_can_finish()
    {
        // 50 with 50_50: both parts of the bull are doubles, so the opponent aims at the middle of the whole bull area as well.
        var aim = Aim(50, dartsLeft: 1, bull: BullRule.FiftyFifty);

        Assert.True(aim.IsBullArea);
    }

    // --- Chances ---

    [Fact]
    public void A_finish_is_more_likely_with_more_darts_and_at_a_higher_level()
    {
        var rules = Rules();
        var oneDart = Planner.FinishChance(rules, 12, 40, 1);
        var threeDarts = Planner.FinishChance(rules, 12, 40, 3);

        Assert.InRange(oneDart, 0.4, 0.95);
        Assert.True(threeDarts > oneDart);

        for (var level = 1; level < 12; level++)
        {
            Assert.True(Planner.FinishChance(rules, level + 1, 40, 3) > Planner.FinishChance(rules, level, 40, 3), $"level {level}");
        }
    }

    [Theory]
    [InlineData(169)]
    [InlineData(168)]
    [InlineData(166)]
    [InlineData(165)]
    [InlineData(163)]
    [InlineData(162)]
    [InlineData(159)]
    [InlineData(181)]
    public void A_score_that_cannot_be_finished_in_three_darts_has_no_chance(int remaining)
    {
        Assert.Equal(0.0, Planner.FinishChance(Rules(), 12, remaining, 3));
    }

    [Fact]
    public void The_highest_finish_can_be_reached_and_one_dart_cannot_reach_a_finish_above_fifty()
    {
        Assert.True(Planner.FinishChance(Rules(), 12, 170, 3) > 0.0);
        Assert.Equal(0.0, Planner.FinishChance(Rules(), 12, 51, 1));
        Assert.True(Planner.FinishChance(Rules(OutRule.Straight), 12, 60, 1) > 0.0);
    }

    // --- Arguments ---

    [Fact]
    public void The_arguments_are_checked()
    {
        Assert.Throws<ArgumentNullException>(() => Planner.ChooseTarget(null!, 12, 40, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Aim(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Aim(40, dartsLeft: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Aim(40, dartsLeft: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => Aim(40, level: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Aim(40, level: 13));
    }

    [Fact]
    public void A_planner_with_another_scatter_plans_for_that_scatter()
    {
        var steady = new AimPlanner(_ => 2.0);
        var wild = new AimPlanner(_ => 60.0);

        Assert.True(steady.FinishChance(Rules(), 1, 40, 1) > 0.9);
        Assert.True(wild.FinishChance(Rules(), 1, 40, 1) < 0.1);
    }

    [Fact]
    public void The_same_question_gets_the_same_answer()
    {
        Assert.Equal(Aim(97, 2, 7), Aim(97, 2, 7));
        Assert.Equal(new AimPlanner().ChooseTarget(Rules(), 5, 121, 3), new AimPlanner().ChooseTarget(Rules(), 5, 121, 3));
    }
}
