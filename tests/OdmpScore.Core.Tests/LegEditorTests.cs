using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class LegEditorTests
{
    private static GameRules Rules(int startScore = 501, OutRule outRule = OutRule.Double, int? maxRounds = null) =>
        GameRules.FromBestOf(1, startScore: startScore, outRule: outRule, maxRounds: maxRounds).Value!;

    private static Side[] Sides(int count = 2, int? secondStartScore = null)
    {
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        return Enumerable.Range(0, count).Select(i => Side.Human(names[i], i == 1 ? secondStartScore : null).Value!).ToArray();
    }

    // Plays visits from side 0 on; a negative value is a bust.
    private static LegState Play(GameRules rules, Side[] sides, params int[] scores)
    {
        var state = LegState.Start(rules, sides, 0).Value!;
        foreach (var score in scores)
        {
            var result = score < 0 ? state.EnterBust() : state.EnterScore(score);
            Assert.Equal(EntryStatus.Accepted, result.Status);
            state = result.State;
        }

        return state;
    }

    private static LegState Accepted(EntryResult result)
    {
        Assert.Equal(EntryStatus.Accepted, result.Status);
        return result.State;
    }

    private static Leg LegOf(LegState state) => state.ToLeg(1, null).Value!;

    private static EditedLeg Edit(GameRules rules, Side[] sides, Leg leg, int index, VisitEdit edit, ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn)
    {
        var result = LegEditor.Edit(rules, sides, leg, index, edit, policy);
        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        return result.Value;
    }

    private static string Reject(GameRules rules, Side[] sides, Leg leg, int index, VisitEdit edit, ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn) =>
        LegEditor.Edit(rules, sides, leg, index, edit, policy).Error?.Code ?? "(no error)";

    // --- Remaining scores are recomputed ---

    [Fact]
    public void Changing_a_visit_recomputes_the_remaining_scores_of_that_side()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60, 45));

        var edited = Edit(rules, sides, leg, 0, VisitEdit.ToScore(140));

        Assert.Equal<int>([140, 60, 45], edited.Leg.Visits.Select(v => v.Score).ToArray());
        Assert.Equal<int>([361, 441, 316], edited.Leg.Visits.Select(v => v.Remaining).ToArray());
        Assert.Equal<int>([316, 441], edited.State.Remaining);
        Assert.Equal(1, edited.State.SideToThrow);
        Assert.Null(edited.Warning);
        Assert.Null(edited.Leg.EndedBy);
    }

    [Fact]
    public void The_edited_leg_does_not_change_the_original()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60, 45));

        _ = Edit(rules, sides, leg, 0, VisitEdit.ToScore(140));

        Assert.Equal(100, leg.Visits[0].Score);
    }

    [Fact]
    public void Writing_the_same_value_gives_an_equal_leg()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60, 45));

        var edited = Edit(rules, sides, leg, 0, VisitEdit.ToScore(100));

        Assert.Equal(leg, edited.Leg);
    }

    [Fact]
    public void A_later_visit_that_no_longer_fits_makes_the_change_rejected_with_its_position()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 60, 0, 30)); // side 0: 40, then 10

        var result = LegEditor.Edit(rules, sides, leg, 0, VisitEdit.ToScore(71)); // remaining 29, but 30 follows

        Assert.False(result.IsSuccess);
        Assert.Equal("entry.exceeds_remaining", result.Error.Code);
        Assert.Contains("Visit 3", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_that_leaves_a_later_visit_valid_is_accepted()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 60, 0, 30));

        var edited = Edit(rules, sides, leg, 0, VisitEdit.ToScore(61)); // 39, then 30 leaves 9

        Assert.Equal(9, edited.State.Remaining[0]);
    }

    [Fact]
    public void Leaving_one_is_rejected_with_double_out_and_allowed_with_straight_out()
    {
        var sides = Sides();
        var doubleOut = Rules(startScore: 100);
        var leg = LegOf(Play(doubleOut, sides, 60, 0, 10)); // side 0: 40, then 30

        Assert.Equal("entry.leaves_one", Reject(doubleOut, sides, leg, 2, VisitEdit.ToScore(39)));

        var straightOut = Rules(startScore: 100, outRule: OutRule.Straight);
        var straightLeg = LegOf(Play(straightOut, sides, 60, 0, 10));
        Assert.Equal(1, Edit(straightOut, sides, straightLeg, 2, VisitEdit.ToScore(39)).State.Remaining[0]);
    }

    [Fact]
    public void A_visit_in_a_running_leg_cannot_be_edited_to_finish_the_leg()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 60, 0, 30));

        Assert.Equal("edit.reaches_zero", Reject(rules, sides, leg, 0, VisitEdit.ToScore(100))); // 0 on the first visit
        Assert.Equal("edit.reaches_zero", Reject(rules, sides, leg, 0, VisitEdit.ToScore(70)));  // later 30 reaches 0
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(181)]
    public void A_score_outside_0_to_180_is_rejected(int score)
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60));

        Assert.Equal("entry.score_range", Reject(rules, sides, leg, 0, VisitEdit.ToScore(score)));
    }

    [Fact]
    public void An_index_outside_the_leg_is_rejected()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60, 45));

        Assert.Equal("edit.visit_index", Reject(rules, sides, leg, -1, VisitEdit.ToScore(10)));
        Assert.Equal("edit.visit_index", Reject(rules, sides, leg, 3, VisitEdit.ToScore(10)));
    }

    // --- Busts ---

    [Fact]
    public void A_bust_stays_a_bust_when_another_visit_changes()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, -1, 45)); // side 0, bust of side 1, side 0

        var edited = Edit(rules, sides, leg, 0, VisitEdit.ToScore(140));

        Assert.True(edited.Leg.Visits[1].Bust);
        Assert.Equal(501, edited.Leg.Visits[1].Remaining);
        Assert.Equal(316, edited.Leg.Visits[2].Remaining);
    }

    [Fact]
    public void A_visit_can_be_edited_into_a_bust_and_a_bust_into_a_visit()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, -1, 45));

        var toBust = Edit(rules, sides, leg, 0, VisitEdit.ToBust());
        Assert.True(toBust.Leg.Visits[0].Bust);
        Assert.Equal(0, toBust.Leg.Visits[0].Score);
        Assert.Equal(501, toBust.Leg.Visits[0].Remaining);
        Assert.Equal(456, toBust.Leg.Visits[2].Remaining);

        var fromBust = Edit(rules, sides, leg, 1, VisitEdit.ToScore(60));
        Assert.False(fromBust.Leg.Visits[1].Bust);
        Assert.Equal(60, fromBust.Leg.Visits[1].Score);
        Assert.Equal(441, fromBust.Leg.Visits[1].Remaining);
    }

    [Fact]
    public void Editing_a_bust_to_zero_makes_it_a_visit_without_the_bust_flag()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, -1));

        var edited = Edit(rules, sides, leg, 1, VisitEdit.ToScore(0));

        Assert.False(edited.Leg.Visits[1].Bust);
        Assert.Equal(0, edited.Leg.Visits[1].Score);
        Assert.Equal(3, edited.Leg.Visits[1].DartsThrown);
    }

    // --- Darts ---

    [Fact]
    public void The_dart_count_can_only_differ_from_three_at_the_checkout()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60));

        Assert.Equal("edit.darts_thrown", Reject(rules, sides, leg, 0, VisitEdit.ToScore(100, 2)));
        Assert.Equal(3, Edit(rules, sides, leg, 0, VisitEdit.ToScore(100, 3)).Leg.Visits[0].DartsThrown);
    }

    // --- A leg that ended by checkout ---

    private static Leg CheckoutLeg(GameRules rules, Side[] sides, int checkoutDarts, params int[] before) =>
        LegOf(Accepted(Play(rules, sides, before).CheckoutRemaining(checkoutDarts)));

    [Fact]
    public void The_dart_count_of_the_checkout_can_be_changed()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = CheckoutLeg(rules, sides, 2, 60, 0); // side 0 finishes 40 in 2 darts

        var edited = Edit(rules, sides, leg, 2, VisitEdit.ToScore(40, 3));

        Assert.Equal(LegEnd.Checkout, edited.Leg.EndedBy);
        Assert.Equal(0, edited.Leg.WinnerSide);
        Assert.Equal(3, edited.Leg.Visits[2].DartsThrown);
        Assert.Equal(0, edited.Leg.Visits[2].Remaining);
        Assert.True(edited.State.IsFinished);
    }

    [Fact]
    public void An_impossible_dart_count_for_the_checkout_is_rejected()
    {
        var rules = Rules(startScore: 120);
        var sides = Sides();
        var leg = CheckoutLeg(rules, sides, 2, 60, 0); // 60 can be finished in 2 or 3 darts

        Assert.Equal("entry.checkout_darts", Reject(rules, sides, leg, 2, VisitEdit.ToScore(60, 1)));
    }

    [Fact]
    public void A_change_that_would_move_the_winner_or_the_end_is_rejected()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = CheckoutLeg(rules, sides, 2, 60, 0);

        // An earlier visit of the winner: the last visit would no longer reach 0.
        Assert.Equal("edit.checkout_changed", Reject(rules, sides, leg, 0, VisitEdit.ToScore(50)));
        // The checkout visit itself no longer reaches 0, or goes beyond it.
        Assert.Equal("edit.checkout_changed", Reject(rules, sides, leg, 2, VisitEdit.ToScore(30)));
        Assert.Equal("entry.exceeds_remaining", Reject(rules, sides, leg, 2, VisitEdit.ToScore(41)));
        // The checkout cannot become a bust.
        Assert.Equal("edit.checkout_changed", Reject(rules, sides, leg, 2, VisitEdit.ToBust()));
    }

    [Fact]
    public void A_visit_of_the_opponent_can_be_changed_without_touching_the_winner()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = CheckoutLeg(rules, sides, 2, 60, 0);

        var edited = Edit(rules, sides, leg, 1, VisitEdit.ToScore(20));

        Assert.Equal(20, edited.Leg.Visits[1].Score);
        Assert.Equal(80, edited.Leg.Visits[1].Remaining);
        Assert.Equal(LegEnd.Checkout, edited.Leg.EndedBy);
        Assert.Equal(0, edited.Leg.WinnerSide);
        Assert.Equal(0, edited.Leg.Visits[2].Remaining);
    }

    [Fact]
    public void The_opponent_cannot_be_edited_to_finish_the_leg_first()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides();
        var leg = CheckoutLeg(rules, sides, 2, 60, 0);

        Assert.Equal("edit.reaches_zero", Reject(rules, sides, leg, 1, VisitEdit.ToScore(100)));
    }

    [Fact]
    public void The_winner_of_a_three_sided_leg_stays_the_winner()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides(3);
        // Order of play s0, s1, s2: s0 60 (40 left), s1 20, s2 0, then s0 finishes the 40 in 2 darts.
        var leg = CheckoutLeg(rules, sides, 2, 60, 20, 0);
        Assert.Equal(0, leg.WinnerSide);

        var edited = Edit(rules, sides, leg, 1, VisitEdit.ToScore(30));

        Assert.Equal(0, edited.Leg.WinnerSide);
        Assert.Equal(LegEnd.Checkout, edited.Leg.EndedBy);
        Assert.Equal(70, edited.Leg.Visits[1].Remaining);
        Assert.Equal("edit.checkout_changed", Reject(rules, sides, leg, 0, VisitEdit.ToScore(55)));
    }

    // --- Round limit and abandoned legs ---

    [Fact]
    public void A_round_limit_leg_keeps_its_end_and_winner()
    {
        var rules = Rules(maxRounds: 2);
        var sides = Sides();
        var waiting = Play(rules, sides, 20, 30, 40, 50);
        var decided = LegOf(Accepted(waiting.ResolveRoundLimit(1)));

        var edited = Edit(rules, sides, decided, 0, VisitEdit.ToScore(25));

        Assert.Equal(LegEnd.RoundLimit, edited.Leg.EndedBy);
        Assert.Equal(1, edited.Leg.WinnerSide);
        Assert.Equal(25, edited.Leg.Visits[0].Score);
        Assert.True(edited.State.IsFinished);

        var noWinner = LegOf(Accepted(waiting.ResolveRoundLimit(null)));
        var editedNoWinner = Edit(rules, sides, noWinner, 3, VisitEdit.ToScore(10));
        Assert.Null(editedNoWinner.Leg.WinnerSide);
        Assert.Equal(LegEnd.RoundLimit, editedNoWinner.Leg.EndedBy);
    }

    [Fact]
    public void A_leg_waiting_for_the_round_limit_decision_stays_waiting()
    {
        var rules = Rules(maxRounds: 2);
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 20, 30, 40, 50));

        var edited = Edit(rules, sides, leg, 1, VisitEdit.ToScore(35));

        Assert.True(edited.State.IsAwaitingRoundLimitDecision);
        Assert.Null(edited.Leg.EndedBy);
    }

    [Fact]
    public void An_abandoned_leg_stays_abandoned()
    {
        var rules = Rules();
        var sides = Sides();
        var running = Play(rules, sides, 100, 60);
        var abandoned = Leg.Create(1, null, 0, running.Visits, null, LegEnd.Abandoned).Value!;

        var edited = Edit(rules, sides, abandoned, 0, VisitEdit.ToScore(140));

        Assert.Equal(LegEnd.Abandoned, edited.Leg.EndedBy);
        Assert.Null(edited.Leg.WinnerSide);
        Assert.Equal(140, edited.Leg.Visits[0].Score);
    }

    // --- Impossible sums ---

    [Fact]
    public void An_impossible_sum_warns_or_is_blocked_by_the_policy()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 100, 60, 45));

        var warned = Edit(rules, sides, leg, 1, VisitEdit.ToScore(179));
        Assert.Equal("entry.impossible_score", warned.Warning?.Code);
        Assert.Equal(179, warned.Leg.Visits[1].Score);

        Assert.Equal("entry.impossible_score", Reject(rules, sides, leg, 1, VisitEdit.ToScore(179), ImpossibleScorePolicy.Block));
    }

    [Fact]
    public void An_earlier_impossible_sum_does_not_block_the_edit_of_another_visit()
    {
        var rules = Rules();
        var sides = Sides();
        var leg = LegOf(Play(rules, sides, 179, 60, 45)); // 179 was accepted with a warning

        var edited = Edit(rules, sides, leg, 1, VisitEdit.ToScore(80), ImpossibleScorePolicy.Block);

        Assert.Null(edited.Warning);
        Assert.Equal(179, edited.Leg.Visits[0].Score);
    }

    // --- Handicap and three sides ---

    [Fact]
    public void A_handicap_side_is_recomputed_from_its_own_start_score()
    {
        var rules = Rules(startScore: 100);
        var sides = Sides(secondStartScore: 40);
        var leg = LegOf(Play(rules, sides, 20, 0)); // side 0: 80, side 1: 40

        var edited = Edit(rules, sides, leg, 1, VisitEdit.ToScore(30));

        Assert.Equal(10, edited.Leg.Visits[1].Remaining);
        Assert.Equal<int>([80, 10], edited.State.Remaining);
    }

    [Fact]
    public void With_three_sides_only_the_edited_side_changes()
    {
        var rules = Rules();
        var sides = Sides(3);
        var leg = LegOf(Play(rules, sides, 100, 60, 45, 20)); // s0 100, s1 60, s2 45, s0 20

        var edited = Edit(rules, sides, leg, 0, VisitEdit.ToScore(120));

        Assert.Equal<int>([381, 441, 456], edited.Leg.Visits.Take(3).Select(v => v.Remaining).ToArray());
        Assert.Equal<int>([361, 441, 456], edited.State.Remaining);
    }
}
