using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class VisitLegOutcomeTests
{
    private static readonly PlayerRef Erika = PlayerRef.Create("Jane Doe").Value!;
    private static readonly PlayerRef Max = PlayerRef.Create("John Smith").Value!;

    private static Visit V(int side, int score, int remaining, bool bust = false, int darts = 3)
    {
        var result = Visit.Create(side, side == 0 ? Erika : Max, score, remaining, bust, darts);
        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        return result.Value;
    }

    [Fact]
    public void A_normal_visit_keeps_its_values()
    {
        var visit = V(0, 60, 441);

        Assert.Equal(0, visit.SideIndex);
        Assert.Equal(Erika, visit.Player);
        Assert.Equal(60, visit.Score);
        Assert.Equal(441, visit.Remaining);
        Assert.False(visit.Bust);
        Assert.Equal(3, visit.DartsThrown);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void Scores_from_0_to_180_are_valid(int score)
    {
        Assert.True(Visit.Create(0, Erika, score, 100, false, 3).IsSuccess);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(181)]
    public void Scores_outside_0_to_180_are_rejected(int score)
    {
        Assert.Equal("visit.score", Visit.Create(0, Erika, score, 100, false, 3).Error?.Code);
    }

    [Fact]
    public void A_negative_remaining_is_rejected()
    {
        Assert.Equal("visit.remaining", Visit.Create(0, Erika, 60, -1, false, 3).Error?.Code);
    }

    [Fact]
    public void A_negative_side_index_is_rejected()
    {
        Assert.Equal("visit.side", Visit.Create(-1, Erika, 60, 441, false, 3).Error?.Code);
    }

    [Fact]
    public void A_bust_has_score_zero_and_three_darts()
    {
        Assert.True(Visit.Create(0, Erika, 0, 40, true, 3).IsSuccess);
        Assert.Equal("visit.bust", Visit.Create(0, Erika, 60, 40, true, 3).Error?.Code);
        Assert.Equal("visit.bust", Visit.Create(0, Erika, 0, 40, true, 2).Error?.Code);
    }

    [Fact]
    public void A_bust_cannot_end_on_zero()
    {
        Assert.Equal("visit.bust", Visit.Create(0, Erika, 0, 0, true, 3).Error?.Code);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_checkout_may_use_one_to_three_darts(int darts)
    {
        Assert.True(Visit.Create(0, Erika, 40, 0, false, darts).IsSuccess);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Darts_thrown_outside_1_to_3_are_rejected_for_a_checkout(int darts)
    {
        Assert.Equal("visit.darts_thrown", Visit.Create(0, Erika, 40, 0, false, darts).Error?.Code);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void Without_a_checkout_three_darts_are_thrown(int darts)
    {
        Assert.Equal("visit.darts_thrown", Visit.Create(0, Erika, 60, 441, false, darts).Error?.Code);
    }

    [Fact]
    public void A_visit_may_have_no_player_when_the_throwers_of_a_team_are_not_recorded()
    {
        var visit = Visit.Create(0, null, 60, 441, false, 3);

        Assert.True(visit.IsSuccess);
        Assert.Null(visit.Value!.Player);
    }

    private static Result<Leg> NewLeg(
        int starter = 0,
        IReadOnlyList<Visit>? visits = null,
        int? winner = null,
        LegEnd? endedBy = null,
        int number = 1,
        int? set = null) =>
        Leg.Create(number, set, starter, visits ?? [], winner, endedBy);

    [Fact]
    public void A_leg_starts_empty_with_a_starter()
    {
        var leg = NewLeg(starter: 1).Value;

        Assert.NotNull(leg);
        Assert.Equal(1, leg.Number);
        Assert.Null(leg.Set);
        Assert.Equal(1, leg.StarterSide);
        Assert.Empty(leg.Visits);
        Assert.Null(leg.WinnerSide);
        Assert.Null(leg.EndedBy);
    }

    [Fact]
    public void A_checkout_leg_ends_with_the_winners_zero_visit()
    {
        var visits = new[] { V(0, 100, 401), V(1, 60, 441), V(0, 40, 0, darts: 3) };
        var result = NewLeg(visits: visits, winner: 0, endedBy: LegEnd.Checkout);

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        Assert.Equal(LegEnd.Checkout, result.Value.EndedBy);
        Assert.Equal(0, result.Value.WinnerSide);
    }

    [Fact]
    public void A_checkout_leg_needs_a_winner_who_threw_the_last_visit()
    {
        var visits = new[] { V(0, 100, 401), V(1, 60, 0) };

        Assert.Equal("leg.winner", NewLeg(visits: visits, winner: null, endedBy: LegEnd.Checkout).Error?.Code);
        Assert.Equal("leg.winner", NewLeg(visits: visits, winner: 0, endedBy: LegEnd.Checkout).Error?.Code);
    }

    [Fact]
    public void A_checkout_leg_needs_a_last_visit_reaching_zero()
    {
        var visits = new[] { V(0, 100, 401), V(1, 60, 441) };

        Assert.Equal("leg.ended_by", NewLeg(visits: visits, winner: 1, endedBy: LegEnd.Checkout).Error?.Code);
        Assert.Equal("leg.ended_by", NewLeg(winner: 0, endedBy: LegEnd.Checkout).Error?.Code);
    }

    [Fact]
    public void Only_the_last_visit_of_a_leg_may_reach_zero()
    {
        var visits = new[] { V(0, 40, 0), V(1, 60, 441) };

        Assert.Equal("leg.visits", NewLeg(visits: visits).Error?.Code);
        Assert.Equal("leg.visits", NewLeg(visits: visits, winner: 1, endedBy: LegEnd.Checkout).Error?.Code);
    }

    [Fact]
    public void A_running_or_abandoned_leg_has_no_winner()
    {
        Assert.Equal("leg.winner", NewLeg(winner: 0).Error?.Code);
        Assert.Equal("leg.winner", NewLeg(winner: 0, endedBy: LegEnd.Abandoned).Error?.Code);
        Assert.True(NewLeg(endedBy: LegEnd.Abandoned).IsSuccess);
    }

    [Fact]
    public void A_round_limit_leg_may_have_a_winner_or_none()
    {
        var visits = new[] { V(0, 60, 441), V(1, 45, 456) };

        Assert.Equal(1, NewLeg(visits: visits, winner: 1, endedBy: LegEnd.RoundLimit).Value?.WinnerSide);
        Assert.Null(NewLeg(visits: visits, winner: null, endedBy: LegEnd.RoundLimit).Value?.WinnerSide);
    }

    [Fact]
    public void Leg_and_set_numbers_start_at_one()
    {
        Assert.Equal("leg.number", NewLeg(number: 0).Error?.Code);
        Assert.Equal("leg.set", NewLeg(set: 0).Error?.Code);
        Assert.Equal(2, NewLeg(set: 2).Value?.Set);
    }

    [Fact]
    public void A_leg_needs_a_non_negative_starter()
    {
        Assert.Equal("leg.starter_side", NewLeg(starter: -1).Error?.Code);
    }

    [Fact]
    public void A_leg_winner_must_not_be_negative()
    {
        var visits = new[] { V(0, 60, 441) };

        Assert.Equal("leg.winner", NewLeg(visits: visits, winner: -1, endedBy: LegEnd.RoundLimit).Error?.Code);
    }

    [Fact]
    public void The_visit_list_of_a_leg_is_a_copy()
    {
        var list = new List<Visit> { V(0, 60, 441) };
        var leg = NewLeg(visits: list).Value!;

        list.Add(V(1, 60, 441));

        Assert.Single(leg.Visits);
    }

    [Fact]
    public void In_progress_has_no_winner()
    {
        var outcome = MatchOutcome.InProgress;

        Assert.Equal(OutcomeKind.InProgress, outcome.Kind);
        Assert.Null(outcome.WinnerSide);
        Assert.False(outcome.IsFinished);
    }

    [Fact]
    public void Won_carries_the_winner()
    {
        var outcome = MatchOutcome.Won(1);

        Assert.Equal(OutcomeKind.Won, outcome.Kind);
        Assert.Equal(1, outcome.WinnerSide);
        Assert.True(outcome.IsFinished);
    }

    [Fact]
    public void Drawn_and_abandoned_have_no_winner_and_are_finished()
    {
        Assert.Equal(OutcomeKind.Drawn, MatchOutcome.Drawn.Kind);
        Assert.Null(MatchOutcome.Drawn.WinnerSide);
        Assert.True(MatchOutcome.Drawn.IsFinished);
        Assert.Equal(OutcomeKind.Abandoned, MatchOutcome.Abandoned.Kind);
        Assert.Null(MatchOutcome.Abandoned.WinnerSide);
        Assert.True(MatchOutcome.Abandoned.IsFinished);
    }

    [Fact]
    public void Won_rejects_a_negative_side()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MatchOutcome.Won(-1));
    }

    [Fact]
    public void Outcomes_compare_by_value()
    {
        Assert.Equal(MatchOutcome.Won(0), MatchOutcome.Won(0));
        Assert.NotEqual(MatchOutcome.Won(0), MatchOutcome.Won(1));
        Assert.NotEqual(MatchOutcome.Drawn, MatchOutcome.Abandoned);
    }
}
