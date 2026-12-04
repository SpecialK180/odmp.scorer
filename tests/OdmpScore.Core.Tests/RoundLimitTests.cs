using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class RoundLimitTests
{
    private static LegState Start(int? maxRounds, int startScore = 501, int sideCount = 2, int starter = 0)
    {
        var rules = GameRules.FromBestOf(1, startScore: startScore, maxRounds: maxRounds).Value!;
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var sides = names.Take(sideCount).Select(n => Side.Human(n).Value!).ToList();
        return LegState.Start(rules, sides, starter).Value!;
    }

    private static LegState Accepted(EntryResult result)
    {
        Assert.Equal(EntryStatus.Accepted, result.Status);
        return result.State;
    }

    private static LegState Throw(LegState leg, int visits, int score = 20)
    {
        for (var i = 0; i < visits; i++)
        {
            leg = Accepted(leg.EnterScore(score));
        }

        return leg;
    }

    [Fact]
    public void The_leg_runs_until_every_side_has_thrown_the_limit()
    {
        var leg = Start(maxRounds: 3);

        leg = Throw(leg, 5); // two sides, 3 rounds = 6 visits; one still missing
        Assert.False(leg.IsAwaitingRoundLimitDecision);
        Assert.Equal(1, leg.SideToThrow);

        leg = Throw(leg, 1);
        Assert.True(leg.IsAwaitingRoundLimitDecision);
        Assert.False(leg.IsFinished);
        Assert.Null(leg.SideToThrow);
        Assert.Null(leg.WinnerSide);
        Assert.Null(leg.EndedBy);
        Assert.Equal(6, leg.Visits.Count);
    }

    [Fact]
    public void The_limit_is_reached_after_the_last_side_in_play_order_has_thrown()
    {
        var leg = Start(maxRounds: 3, starter: 1);

        leg = Throw(leg, 5); // order 1,0,1,0,1: side 0 still has to throw its 3rd visit
        Assert.False(leg.IsAwaitingRoundLimitDecision);
        Assert.Equal(0, leg.SideToThrow);

        leg = Throw(leg, 1);
        Assert.True(leg.IsAwaitingRoundLimitDecision);
    }

    [Fact]
    public void With_three_sides_every_side_must_have_thrown_the_limit()
    {
        var leg = Start(maxRounds: 2, sideCount: 3);

        leg = Throw(leg, 5);
        Assert.False(leg.IsAwaitingRoundLimitDecision);

        leg = Throw(leg, 1);
        Assert.True(leg.IsAwaitingRoundLimitDecision);
        Assert.Equal(6, leg.Visits.Count);
    }

    [Fact]
    public void Busts_count_as_visits_towards_the_limit()
    {
        var leg = Start(maxRounds: 2);

        leg = Accepted(leg.EnterBust());
        leg = Accepted(leg.EnterScore(0));
        leg = Accepted(leg.EnterBust());
        leg = Accepted(leg.EnterScore(60));

        Assert.True(leg.IsAwaitingRoundLimitDecision);
    }

    [Fact]
    public void Without_a_limit_the_leg_keeps_running()
    {
        var leg = Start(maxRounds: null);

        leg = Throw(leg, 40, score: 1);

        Assert.False(leg.IsAwaitingRoundLimitDecision);
        Assert.NotNull(leg.SideToThrow);
    }

    [Fact]
    public void While_waiting_for_the_decision_no_more_input_is_accepted()
    {
        var leg = Throw(Start(maxRounds: 1), 2);

        foreach (var result in new[] { leg.EnterScore(10), leg.EnterBust(), leg.CheckoutRemaining(3) })
        {
            Assert.Equal(EntryStatus.Rejected, result.Status);
            Assert.Equal("entry.round_limit_reached", result.Rejection?.Code);
            Assert.Same(leg, result.State);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void The_decision_names_the_winner(int winner)
    {
        var leg = Throw(Start(maxRounds: 2), 4);

        var result = leg.ResolveRoundLimit(winner);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.True(result.State.IsFinished);
        Assert.False(result.State.IsAwaitingRoundLimitDecision);
        Assert.Equal(LegEnd.RoundLimit, result.State.EndedBy);
        Assert.Equal(winner, result.State.WinnerSide);
        Assert.Null(result.State.SideToThrow);
        Assert.Equal(4, result.State.Visits.Count);
    }

    [Fact]
    public void The_decision_can_be_no_winner()
    {
        var leg = Throw(Start(maxRounds: 2), 4);

        var result = leg.ResolveRoundLimit(null);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.True(result.State.IsFinished);
        Assert.Equal(LegEnd.RoundLimit, result.State.EndedBy);
        Assert.Null(result.State.WinnerSide);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void A_winner_that_is_not_a_side_is_rejected(int winner)
    {
        var leg = Throw(Start(maxRounds: 2), 4);

        var result = leg.ResolveRoundLimit(winner);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.winner_side", result.Rejection?.Code);
        Assert.Same(leg, result.State);
    }

    [Fact]
    public void The_decision_is_only_possible_once_the_limit_is_reached()
    {
        var leg = Throw(Start(maxRounds: 2), 3);
        var noLimit = Throw(Start(maxRounds: null), 4);

        Assert.Equal("entry.round_limit_not_reached", leg.ResolveRoundLimit(0).Rejection?.Code);
        Assert.Equal("entry.round_limit_not_reached", noLimit.ResolveRoundLimit(0).Rejection?.Code);
        Assert.Same(leg, leg.ResolveRoundLimit(0).State);
    }

    [Fact]
    public void The_decision_cannot_be_made_twice()
    {
        var leg = Throw(Start(maxRounds: 1), 2);
        var resolved = Accepted(leg.ResolveRoundLimit(1));

        var again = resolved.ResolveRoundLimit(0);

        Assert.Equal(EntryStatus.Rejected, again.Status);
        Assert.Equal("entry.leg_finished", again.Rejection?.Code);
        Assert.Equal(1, again.State.WinnerSide);
    }

    [Fact]
    public void A_resolved_leg_accepts_no_more_input()
    {
        var resolved = Accepted(Throw(Start(maxRounds: 1), 2).ResolveRoundLimit(0));

        Assert.Equal("entry.leg_finished", resolved.EnterScore(20).Rejection?.Code);
        Assert.Equal("entry.leg_finished", resolved.EnterBust().Rejection?.Code);
    }

    [Fact]
    public void A_checkout_in_the_last_round_still_wins_by_checkout()
    {
        var leg = Start(maxRounds: 2, startScore: 40);
        leg = Throw(leg, 3, score: 0);
        leg = Accepted(leg.CheckoutRemaining(1)); // the last side in the last round

        Assert.True(leg.IsFinished);
        Assert.False(leg.IsAwaitingRoundLimitDecision);
        Assert.Equal(LegEnd.Checkout, leg.EndedBy);
        Assert.Equal(1, leg.WinnerSide);
    }

    [Fact]
    public void A_checkout_before_the_limit_ends_the_leg_by_checkout()
    {
        var leg = Start(maxRounds: 5, startScore: 40);
        leg = Accepted(leg.CheckoutRemaining(2));

        Assert.Equal(LegEnd.Checkout, leg.EndedBy);
    }

    [Fact]
    public void A_leg_decided_by_the_round_limit_converts_to_a_round_limit_leg()
    {
        var resolved = Accepted(Throw(Start(maxRounds: 2), 4).ResolveRoundLimit(1));

        var leg = resolved.ToLeg(3, null);

        Assert.True(leg.IsSuccess, $"Error: {leg.Error}");
        Assert.Equal(LegEnd.RoundLimit, leg.Value.EndedBy);
        Assert.Equal(1, leg.Value.WinnerSide);
        Assert.Equal(4, leg.Value.Visits.Count);
    }

    [Fact]
    public void A_round_limit_leg_without_a_winner_converts_with_no_winner()
    {
        var resolved = Accepted(Throw(Start(maxRounds: 2), 4).ResolveRoundLimit(null));

        var leg = resolved.ToLeg(1, null);

        Assert.True(leg.IsSuccess, $"Error: {leg.Error}");
        Assert.Equal(LegEnd.RoundLimit, leg.Value.EndedBy);
        Assert.Null(leg.Value.WinnerSide);
    }

    [Fact]
    public void A_leg_waiting_for_the_decision_converts_as_running()
    {
        var waiting = Throw(Start(maxRounds: 2), 4);

        var leg = waiting.ToLeg(1, null);

        Assert.True(leg.IsSuccess, $"Error: {leg.Error}");
        Assert.Null(leg.Value.EndedBy);
        Assert.Null(leg.Value.WinnerSide);
    }
}
