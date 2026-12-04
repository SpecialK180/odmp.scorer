using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class CheckoutFlowTests
{
    private static LegState Start(int startScore, int sideCount = 2, int starter = 0)
    {
        var rules = GameRules.FromBestOf(1, startScore: startScore).Value!;
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var sides = names.Take(sideCount).Select(n => Side.Human(n).Value!).ToList();
        return LegState.Start(rules, sides, starter).Value!;
    }

    private static LegState Accepted(EntryResult result)
    {
        Assert.Equal(EntryStatus.Accepted, result.Status);
        return result.State;
    }

    private static int[] VisitCounts(LegState leg, int sideCount) =>
        Enumerable.Range(0, sideCount).Select(s => leg.Visits.Count(v => v.SideIndex == s)).ToArray();

    // --- Candidate, confirm, cancel ---

    [Fact]
    public void Confirming_a_candidate_ends_the_leg_with_the_chosen_dart_count()
    {
        var leg = Start(40);
        var candidate = leg.EnterScore(40);

        var result = leg.ConfirmCheckout(candidate, 2);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.True(result.State.IsFinished);
        Assert.Equal(0, result.State.WinnerSide);
        var visit = Assert.Single(result.State.Visits);
        Assert.Equal(40, visit.Score);
        Assert.Equal(0, visit.Remaining);
        Assert.Equal(2, visit.DartsThrown);
        Assert.False(visit.Bust);
    }

    [Fact]
    public void Cancelling_a_candidate_leaves_the_leg_as_it_was_and_playable()
    {
        var leg = Start(40);
        var candidate = leg.EnterScore(40);

        // Cancel: the candidate is simply dropped; nothing was recorded.
        Assert.Same(leg, candidate.State);
        Assert.Empty(candidate.State.Visits);
        Assert.Equal(0, candidate.State.SideToThrow);

        // The side can enter something else afterwards.
        var next = Accepted(candidate.State.EnterScore(30));
        Assert.Equal(10, next.Remaining[0]);
    }

    [Fact]
    public void A_dart_count_that_is_not_possible_is_rejected_on_confirm()
    {
        var leg = Start(60);
        var candidate = leg.EnterScore(60);

        var result = leg.ConfirmCheckout(candidate, 1);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.checkout_darts", result.Rejection?.Code);
        Assert.Same(leg, result.State);
        Assert.Equal(EntryStatus.Accepted, leg.ConfirmCheckout(candidate, 2).Status);
        Assert.Equal(EntryStatus.Accepted, leg.ConfirmCheckout(candidate, 3).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void A_dart_count_outside_1_to_3_is_rejected_on_confirm(int darts)
    {
        var leg = Start(40);

        Assert.Equal("entry.checkout_darts", leg.ConfirmCheckout(leg.EnterScore(40), darts).Rejection?.Code);
    }

    [Fact]
    public void Only_a_checkout_candidate_can_be_confirmed()
    {
        var leg = Start(40);

        var accepted = leg.EnterScore(10);
        var rejected = leg.EnterScore(41);

        Assert.Equal("entry.no_candidate", leg.ConfirmCheckout(accepted, 2).Rejection?.Code);
        Assert.Equal("entry.no_candidate", leg.ConfirmCheckout(rejected, 2).Rejection?.Code);
    }

    [Fact]
    public void A_candidate_of_an_older_state_cannot_be_confirmed()
    {
        var leg = Start(80);
        var candidate = leg.EnterScore(80);
        var moved = Accepted(leg.EnterScore(10)); // someone entered something in between

        var result = moved.ConfirmCheckout(candidate, 3);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.candidate_stale", result.Rejection?.Code);
        Assert.Same(moved, result.State);
    }

    [Fact]
    public void A_candidate_cannot_be_confirmed_twice()
    {
        var leg = Start(40);
        var candidate = leg.EnterScore(40);
        var finished = Accepted(leg.ConfirmCheckout(candidate, 3));

        var again = finished.ConfirmCheckout(candidate, 3);

        Assert.Equal(EntryStatus.Rejected, again.Status);
        Assert.NotNull(again.Rejection);
        Assert.Single(finished.Visits);
    }

    [Fact]
    public void Confirm_needs_a_candidate()
    {
        Assert.Throws<ArgumentNullException>(() => Start(40).ConfirmCheckout(null!, 3));
    }

    // --- Mandatory edge case: every side keeps its last entered visit ---

    [Fact]
    public void When_the_starter_checks_out_the_opponent_has_no_visit_in_that_round()
    {
        var leg = Start(141);
        leg = Accepted(leg.EnterScore(41)); // round 1: starter 100 left
        leg = Accepted(leg.EnterScore(45));
        leg = Accepted(leg.EnterScore(60)); // round 2: starter 40 left
        leg = Accepted(leg.EnterScore(26));

        // Round 3: the starter checks out first.
        var candidate = leg.EnterScore(40);
        var finished = Accepted(leg.ConfirmCheckout(candidate, 2));

        Assert.Equal(0, finished.WinnerSide);
        Assert.Equal<int>([3, 2], VisitCounts(finished, 2));
        // No visit with 0 was invented for the opponent.
        Assert.Equal(0, finished.Visits[^1].SideIndex);
        Assert.DoesNotContain(finished.Visits, v => v.SideIndex == 1 && v.Score == 0);
        Assert.Equal<int>([41, 45, 60, 26, 40], finished.Visits.Select(v => v.Score).ToArray());
    }

    [Fact]
    public void When_the_non_starter_checks_out_the_starters_visit_of_that_round_keeps_its_value()
    {
        var leg = Start(160);
        leg = Accepted(leg.EnterScore(60)); // starter 100 left
        leg = Accepted(leg.EnterScore(60)); // opponent 100 left
        leg = Accepted(leg.EnterScore(58)); // starter 42 left; not a checkout
        leg = Accepted(leg.EnterScore(60)); // opponent 40 left

        // Round 3: the starter throws first, then the non-starter checks out.
        leg = Accepted(leg.EnterScore(7));
        var candidate = leg.EnterScore(40);
        var finished = Accepted(leg.ConfirmCheckout(candidate, 3));

        Assert.Equal(1, finished.WinnerSide);
        Assert.Equal<int>([3, 3], VisitCounts(finished, 2));
        var starterRound3 = finished.Visits.Where(v => v.SideIndex == 0).ElementAt(2);
        Assert.Equal(7, starterRound3.Score);
        Assert.Equal(35, starterRound3.Remaining);
        Assert.Equal(1, finished.Visits[^1].SideIndex);
    }

    [Fact]
    public void With_three_sides_the_sides_after_the_winner_do_not_throw_any_more()
    {
        // Order of play 0, 1, 2. Side 1 checks out in round 2: side 2 has no visit in round 2.
        var leg = Start(40, sideCount: 3);
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.EnterScore(0)); // round 2: side 0 keeps its 0 visit
        var candidate = leg.EnterScore(40);
        var finished = Accepted(leg.ConfirmCheckout(candidate, 1));

        Assert.Equal(1, finished.WinnerSide);
        Assert.Equal<int>([2, 2, 1], VisitCounts(finished, 3));
        Assert.Null(finished.SideToThrow);
        Assert.Equal(EntryStatus.Rejected, finished.EnterScore(10).Status);
    }

    [Fact]
    public void With_three_sides_and_the_last_side_checking_out_everybody_keeps_a_visit()
    {
        var leg = Start(40, sideCount: 3);
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.EnterScore(0));
        var finished = Accepted(leg.ConfirmCheckout(leg.EnterScore(40), 2));

        Assert.Equal(2, finished.WinnerSide);
        Assert.Equal<int>([1, 1, 1], VisitCounts(finished, 3));
    }

    [Fact]
    public void With_three_sides_and_a_starter_in_the_middle_only_the_sides_after_the_winner_in_play_order_are_skipped()
    {
        // Order of play 1, 2, 0. Side 2 (second to throw) checks out in round 1: side 0 does not throw.
        var leg = Start(40, sideCount: 3, starter: 1);
        leg = Accepted(leg.EnterScore(0)); // side 1
        var finished = Accepted(leg.ConfirmCheckout(leg.EnterScore(40), 3)); // side 2

        Assert.Equal(2, finished.WinnerSide);
        Assert.Equal<int>([0, 1, 1], VisitCounts(finished, 3));
    }
}
