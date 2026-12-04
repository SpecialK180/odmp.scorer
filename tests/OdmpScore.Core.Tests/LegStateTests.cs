using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class LegStateTests
{
    private static Side Human(string name, int? startScore = null) => Side.Human(name, startScore).Value!;

    private static LegState Start(
        int startScore = 501,
        OutRule outRule = OutRule.Double,
        int sideCount = 2,
        int starter = 0,
        BullRule bull = BullRule.TwentyFiveFifty,
        int? secondSideStartScore = null)
    {
        var rules = GameRules.FromBestOf(1, startScore: startScore, outRule: outRule, bull: bull).Value!;
        string[] names = ["Jane Doe", "John Smith", "Sam Spade", "Lena Walker"];
        var sides = new List<Side>();
        for (var i = 0; i < sideCount; i++)
        {
            sides.Add(Human(names[i], i == 1 ? secondSideStartScore : null));
        }

        var result = LegState.Start(rules, sides, starter);
        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        return result.Value;
    }

    private static LegState Accepted(EntryResult result)
    {
        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Null(result.Rejection);
        return result.State;
    }

    // --- Start and order of play ---

    [Fact]
    public void A_new_leg_starts_with_the_start_score_for_every_side()
    {
        var leg = Start();

        Assert.Equal<int>([501, 501], leg.Remaining);
        Assert.Equal(0, leg.StarterSide);
        Assert.Equal(0, leg.SideToThrow);
        Assert.False(leg.IsFinished);
        Assert.Null(leg.WinnerSide);
        Assert.Empty(leg.Visits);
    }

    [Fact]
    public void A_handicap_start_score_applies_to_its_side_only()
    {
        var leg = Start(secondSideStartScore: 401);

        Assert.Equal<int>([501, 401], leg.Remaining);
    }

    [Fact]
    public void The_starter_throws_first()
    {
        var leg = Start(starter: 1);

        Assert.Equal(1, leg.StarterSide);
        Assert.Equal(1, leg.SideToThrow);
    }

    [Fact]
    public void A_leg_needs_at_least_two_sides_and_a_valid_starter()
    {
        var rules = GameRules.FromBestOf(1).Value!;

        Assert.Equal("leg.sides", LegState.Start(rules, [Human("Jane Doe")], 0).Error?.Code);
        Assert.Equal("leg.sides", LegState.Start(rules, [], 0).Error?.Code);
        Assert.Equal("leg.starter_side", LegState.Start(rules, [Human("Jane Doe"), Human("John Smith")], 2).Error?.Code);
        Assert.Equal("leg.starter_side", LegState.Start(rules, [Human("Jane Doe"), Human("John Smith")], -1).Error?.Code);
    }

    [Fact]
    public void Two_sides_throw_in_turn()
    {
        var leg = Start();
        var order = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            order.Add(leg.SideToThrow!.Value);
            leg = Accepted(leg.EnterScore(26));
        }

        Assert.Equal<int>([0, 1, 0, 1, 0], order);
    }

    [Fact]
    public void Three_sides_throw_in_turn_from_the_starter()
    {
        var leg = Start(sideCount: 3, starter: 1);
        var order = new List<int>();
        for (var i = 0; i < 7; i++)
        {
            order.Add(leg.SideToThrow!.Value);
            leg = Accepted(leg.EnterScore(26));
        }

        Assert.Equal<int>([1, 2, 0, 1, 2, 0, 1], order);
    }

    // --- Normal entry ---

    [Fact]
    public void A_visit_lowers_the_remaining_score_of_the_side_that_threw()
    {
        var leg = Start();
        var next = Accepted(leg.EnterScore(60));

        Assert.Equal<int>([441, 501], next.Remaining);
        var visit = Assert.Single(next.Visits);
        Assert.Equal(0, visit.SideIndex);
        Assert.Equal("Jane Doe", visit.Player!.Name);
        Assert.Equal(60, visit.Score);
        Assert.Equal(441, visit.Remaining);
        Assert.False(visit.Bust);
        Assert.Equal(3, visit.DartsThrown);
    }

    [Fact]
    public void The_old_state_is_not_changed()
    {
        var leg = Start();
        _ = leg.EnterScore(60);

        Assert.Equal<int>([501, 501], leg.Remaining);
        Assert.Empty(leg.Visits);
        Assert.Equal(0, leg.SideToThrow);
    }

    [Fact]
    public void Each_side_counts_down_from_its_own_score()
    {
        var leg = Start();
        leg = Accepted(leg.EnterScore(100));
        leg = Accepted(leg.EnterScore(45));
        leg = Accepted(leg.EnterScore(60));

        Assert.Equal<int>([341, 456], leg.Remaining);
        Assert.Equal<int>([0, 1, 0], leg.Visits.Select(v => v.SideIndex).ToArray());
        Assert.Equal<int>([401, 456, 341], leg.Visits.Select(v => v.Remaining).ToArray());
    }

    [Fact]
    public void A_handicap_side_counts_down_from_its_handicap()
    {
        var leg = Start(secondSideStartScore: 401);
        leg = Accepted(leg.EnterScore(100));
        leg = Accepted(leg.EnterScore(100));

        Assert.Equal<int>([401, 301], leg.Remaining);
    }

    [Fact]
    public void Entering_zero_is_a_visit_without_points_and_not_a_bust()
    {
        var leg = Accepted(Start().EnterScore(0));

        var visit = Assert.Single(leg.Visits);
        Assert.Equal(0, visit.Score);
        Assert.False(visit.Bust);
        Assert.Equal(3, visit.DartsThrown);
        Assert.Equal(501, visit.Remaining);
        Assert.Equal(1, leg.SideToThrow);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(181)]
    [InlineData(1000)]
    public void A_score_outside_0_to_180_is_rejected(int score)
    {
        var leg = Start();
        var result = leg.EnterScore(score);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.score_range", result.Rejection?.Code);
        Assert.Same(leg, result.State);
    }

    // --- Bust ---

    [Fact]
    public void The_bust_action_records_a_bust_visit_and_keeps_the_remaining_score()
    {
        var leg = Accepted(Start().EnterScore(100));
        leg = Accepted(leg.EnterScore(45));
        var afterBust = Accepted(leg.EnterBust());

        var visit = afterBust.Visits[^1];
        Assert.True(visit.Bust);
        Assert.Equal(0, visit.Score);
        Assert.Equal(3, visit.DartsThrown);
        Assert.Equal(401, visit.Remaining);
        Assert.Equal(0, visit.SideIndex);
        Assert.Equal<int>([401, 456], afterBust.Remaining);
        Assert.Equal(1, afterBust.SideToThrow);
    }

    [Fact]
    public void A_bust_is_allowed_even_at_a_remaining_score_that_cannot_be_busted_by_rule()
    {
        // Straight out, remaining 2: the bust key is always allowed.
        var leg = Accepted(Start(startScore: 2, outRule: OutRule.Straight).EnterBust());

        Assert.True(leg.Visits[0].Bust);
        Assert.Equal(2, leg.Remaining[0]);
    }

    // --- Rejections ---

    [Fact]
    public void A_sum_above_the_remaining_score_is_rejected()
    {
        var leg = Start(startScore: 40);
        var result = leg.EnterScore(41);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.exceeds_remaining", result.Rejection?.Code);
        Assert.Same(leg, result.State);
        Assert.Empty(result.State.Visits);
    }

    [Theory]
    [InlineData(OutRule.Double)]
    [InlineData(OutRule.Master)]
    public void Leaving_one_is_rejected_unless_the_out_is_straight(OutRule outRule)
    {
        var leg = Start(startScore: 40, outRule: outRule);
        var result = leg.EnterScore(39);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.leaves_one", result.Rejection?.Code);
        Assert.Same(leg, result.State);
    }

    [Fact]
    public void Leaving_one_is_allowed_with_a_straight_out()
    {
        var leg = Accepted(Start(startScore: 40, outRule: OutRule.Straight).EnterScore(39));

        Assert.Equal(1, leg.Remaining[0]);
    }

    [Fact]
    public void Leaving_two_or_more_is_allowed()
    {
        var leg = Accepted(Start(startScore: 40).EnterScore(38));

        Assert.Equal(2, leg.Remaining[0]);
    }

    // --- Checkout candidate ---

    [Theory]
    [InlineData(40, OutRule.Double, "1,2,3")]
    [InlineData(60, OutRule.Double, "2,3")]
    [InlineData(170, OutRule.Double, "3")]
    [InlineData(60, OutRule.Straight, "1,2,3")]
    [InlineData(60, OutRule.Master, "1,2,3")]
    public void A_sum_equal_to_the_remaining_score_is_a_checkout_candidate(int remaining, OutRule outRule, string counts)
    {
        var leg = Start(startScore: remaining, outRule: outRule);
        var result = leg.EnterScore(remaining);

        Assert.Equal(EntryStatus.CheckoutCandidate, result.Status);
        Assert.Null(result.Rejection);
        Assert.Equal(counts, string.Join(",", result.CheckoutDartCounts));
        Assert.Same(leg, result.State);
        Assert.Empty(result.State.Visits);
        Assert.False(result.State.IsFinished);
    }

    [Fact]
    public void A_sum_equal_to_a_bogey_remaining_score_is_rejected()
    {
        var leg = Start(startScore: 169);
        var result = leg.EnterScore(169);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.not_finishable", result.Rejection?.Code);
        Assert.Same(leg, result.State);
    }

    // --- Impossible sums ---

    private static readonly int[] ImpossibleSums = [163, 166, 169, 172, 173, 175, 176, 178, 179];

    [Fact]
    public void Exactly_the_sums_from_the_spec_cannot_be_scored_with_three_darts()
    {
        var impossible = Enumerable.Range(0, 181).Where(s => !VisitScores.IsAchievable(s)).ToArray();

        Assert.Equal<int>(ImpossibleSums, impossible);
        Assert.False(VisitScores.IsAchievable(-1));
        Assert.False(VisitScores.IsAchievable(181));
    }

    [Theory]
    [InlineData(163)]
    [InlineData(166)]
    [InlineData(169)]
    [InlineData(172)]
    [InlineData(173)]
    [InlineData(175)]
    [InlineData(176)]
    [InlineData(178)]
    [InlineData(179)]
    public void An_impossible_sum_is_accepted_with_a_warning_by_default(int score)
    {
        var leg = Start();
        var result = leg.EnterScore(score);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Equal("entry.impossible_score", result.Warning?.Code);
        Assert.Equal(501 - score, result.State.Remaining[0]);
    }

    [Theory]
    [InlineData(163)]
    [InlineData(179)]
    public void An_impossible_sum_is_rejected_when_the_policy_blocks(int score)
    {
        var leg = Start();
        var result = leg.EnterScore(score, ImpossibleScorePolicy.Block);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.impossible_score", result.Rejection?.Code);
        Assert.Same(leg, result.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(171)]
    [InlineData(180)]
    public void A_possible_sum_has_no_warning(int score)
    {
        var result = Start().EnterScore(score, ImpossibleScorePolicy.Block);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Null(result.Warning);
    }

    // --- "Rest in N darts" ---

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Checking_out_the_remaining_score_ends_the_leg(int darts)
    {
        var leg = Accepted(Start(startScore: 40).CheckoutRemaining(darts));

        Assert.True(leg.IsFinished);
        Assert.Equal(0, leg.WinnerSide);
        Assert.Null(leg.SideToThrow);
        Assert.Equal(0, leg.Remaining[0]);
        var visit = Assert.Single(leg.Visits);
        Assert.Equal(40, visit.Score);
        Assert.Equal(0, visit.Remaining);
        Assert.False(visit.Bust);
        Assert.Equal(darts, visit.DartsThrown);
    }

    [Fact]
    public void Only_dart_counts_that_are_possible_can_be_used_to_check_out()
    {
        var leg = Start(startScore: 60);

        var one = leg.CheckoutRemaining(1);
        Assert.Equal(EntryStatus.Rejected, one.Status);
        Assert.Equal("entry.checkout_darts", one.Rejection?.Code);
        Assert.Same(leg, one.State);

        Assert.Equal(EntryStatus.Accepted, leg.CheckoutRemaining(2).Status);
        Assert.Equal(EntryStatus.Accepted, leg.CheckoutRemaining(3).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-1)]
    public void A_dart_count_outside_1_to_3_is_rejected(int darts)
    {
        var result = Start(startScore: 40).CheckoutRemaining(darts);

        Assert.Equal("entry.checkout_darts", result.Rejection?.Code);
    }

    [Fact]
    public void A_remaining_score_that_cannot_be_finished_cannot_be_checked_out()
    {
        foreach (var darts in new[] { 1, 2, 3 })
        {
            Assert.Equal("entry.checkout_darts", Start(startScore: 169).CheckoutRemaining(darts).Rejection?.Code);
        }
    }

    [Fact]
    public void The_checkout_uses_the_current_remaining_score_of_the_side_at_the_throw()
    {
        var leg = Start(startScore: 140);
        leg = Accepted(leg.EnterScore(100)); // side 0: 40
        leg = Accepted(leg.EnterScore(0));   // side 1
        leg = Accepted(leg.CheckoutRemaining(2));

        Assert.Equal(0, leg.WinnerSide);
        Assert.Equal(40, leg.Visits[^1].Score);
    }

    [Fact]
    public void A_side_that_is_not_the_starter_can_win()
    {
        var leg = Start(startScore: 40, starter: 1);
        leg = Accepted(leg.CheckoutRemaining(1));

        Assert.Equal(1, leg.WinnerSide);
        Assert.Equal(1, leg.Visits[0].SideIndex);
    }

    [Fact]
    public void With_three_sides_the_third_can_win()
    {
        var leg = Start(startScore: 40, sideCount: 3);
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.CheckoutRemaining(3));

        Assert.Equal(2, leg.WinnerSide);
    }

    [Fact]
    public void A_handicap_side_checks_out_from_its_own_remaining_score()
    {
        var leg = Start(startScore: 501, starter: 1, secondSideStartScore: 40);
        leg = Accepted(leg.CheckoutRemaining(2));

        Assert.Equal(1, leg.WinnerSide);
        Assert.Equal(40, leg.Visits[0].Score);
    }

    // --- Finished leg ---

    [Fact]
    public void A_finished_leg_accepts_no_more_input()
    {
        var leg = Accepted(Start(startScore: 40).CheckoutRemaining(3));

        foreach (var result in new[] { leg.EnterScore(10), leg.EnterBust(), leg.CheckoutRemaining(3) })
        {
            Assert.Equal(EntryStatus.Rejected, result.Status);
            Assert.Equal("entry.leg_finished", result.Rejection?.Code);
            Assert.Same(leg, result.State);
        }
    }

    // --- Conversion to Leg ---

    [Fact]
    public void A_running_leg_converts_without_end_or_winner()
    {
        var state = Accepted(Start().EnterScore(100));
        var leg = state.ToLeg(2, null);

        Assert.True(leg.IsSuccess, $"Error: {leg.Error}");
        Assert.Equal(2, leg.Value.Number);
        Assert.Null(leg.Value.Set);
        Assert.Equal(0, leg.Value.StarterSide);
        Assert.Null(leg.Value.EndedBy);
        Assert.Null(leg.Value.WinnerSide);
        Assert.Single(leg.Value.Visits);
    }

    [Fact]
    public void A_finished_leg_converts_as_checkout_with_its_winner()
    {
        var state = Start(startScore: 40, starter: 1);
        state = Accepted(state.EnterScore(0));
        state = Accepted(state.CheckoutRemaining(2));
        var leg = state.ToLeg(1, 3);

        Assert.True(leg.IsSuccess, $"Error: {leg.Error}");
        Assert.Equal(3, leg.Value.Set);
        Assert.Equal(LegEnd.Checkout, leg.Value.EndedBy);
        Assert.Equal(0, leg.Value.WinnerSide);
        Assert.Equal(2, leg.Value.Visits.Count);
    }
}
