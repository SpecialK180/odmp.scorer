using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchProgressTests
{
    private static readonly PlayerRef[] Players =
    [
        PlayerRef.Create("Jane Doe").Value!,
        PlayerRef.Create("John Smith").Value!,
        PlayerRef.Create("Sam Spade").Value!,
    ];

    // A finished leg won by `winner` (checkout), or a round-limit leg without winner if winner is null.
    private static Leg Won(int number, int? set, int winner, int starter = 0)
    {
        var visit = Visit.Create(winner, Players[winner], 40, 0, false, 2).Value!;
        return Leg.Create(number, set, starter, [visit], winner, LegEnd.Checkout).Value!;
    }

    private static Leg NoWinner(int number, int? set, int starter = 0)
    {
        var visit = Visit.Create(0, Players[0], 60, 41, false, 3).Value!;
        return Leg.Create(number, set, starter, [visit], null, LegEnd.RoundLimit).Value!;
    }

    private static Leg Running(int number, int? set, int starter = 0) =>
        Leg.Create(number, set, starter, [], null, null).Value!;

    private static Leg Abandoned(int number, int? set, int starter = 0) =>
        Leg.Create(number, set, starter, [], null, LegEnd.Abandoned).Value!;

    private static GameRules Rules(int firstTo, int? maxLegs = null, int? setsToWin = null) =>
        GameRules.FromFirstTo(firstTo, startScore: 101, maxLegs: maxLegs, setsToWin: setsToWin).Value!;

    private static MatchStanding Evaluate(GameRules rules, int sides, params Leg[] legs)
    {
        var result = MatchProgress.Evaluate(rules, sides, legs);
        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        return result.Value;
    }

    private static string Error(GameRules rules, int sides, params Leg[] legs) =>
        MatchProgress.Evaluate(rules, sides, legs).Error?.Code ?? "(no error)";

    // --- Without sets ---

    [Fact]
    public void Before_the_first_leg_nothing_is_won_and_leg_one_comes_next()
    {
        var standing = Evaluate(Rules(3), 2);

        Assert.Equal<int>([0, 0], standing.LegsWon);
        Assert.Null(standing.SetsWon);
        Assert.Null(standing.Sets);
        Assert.Equal(MatchOutcome.InProgress, standing.Outcome);
        Assert.Equal(new LegPosition(1, null, false), standing.NextLeg);
        Assert.False(standing.HasRunningLeg);
        Assert.Equal(0, standing.FinishedLegs);
    }

    [Fact]
    public void Legs_are_counted_per_side_and_the_next_leg_follows()
    {
        var standing = Evaluate(Rules(3), 2, Won(1, null, 0), Won(2, null, 1), Won(3, null, 0));

        Assert.Equal<int>([2, 1], standing.LegsWon);
        Assert.Equal(MatchOutcome.InProgress, standing.Outcome);
        Assert.Equal(new LegPosition(4, null, false), standing.NextLeg);
        Assert.Equal(3, standing.FinishedLegs);
    }

    [Fact]
    public void The_match_is_won_when_a_side_reaches_the_legs_to_win()
    {
        var standing = Evaluate(Rules(3), 2, Won(1, null, 0), Won(2, null, 1), Won(3, null, 0), Won(4, null, 0));

        Assert.Equal<int>([3, 1], standing.LegsWon);
        Assert.Equal(MatchOutcome.Won(0), standing.Outcome);
        Assert.Null(standing.NextLeg);
    }

    [Fact]
    public void Best_of_five_is_won_at_three_legs()
    {
        var rules = GameRules.FromBestOf(5, startScore: 101).Value!;

        var standing = Evaluate(rules, 2, Won(1, null, 1), Won(2, null, 1), Won(3, null, 1));

        Assert.Equal(MatchOutcome.Won(1), standing.Outcome);
    }

    [Fact]
    public void With_three_sides_the_first_to_reach_the_legs_to_win_wins()
    {
        var standing = Evaluate(Rules(2), 3, Won(1, null, 0), Won(2, null, 2), Won(3, null, 1), Won(4, null, 2));

        Assert.Equal<int>([1, 1, 2], standing.LegsWon);
        Assert.Equal(MatchOutcome.Won(2), standing.Outcome);
    }

    [Fact]
    public void A_leg_without_a_winner_counts_for_no_side()
    {
        var standing = Evaluate(Rules(3), 2, Won(1, null, 0), NoWinner(2, null));

        Assert.Equal<int>([1, 0], standing.LegsWon);
        Assert.Equal(2, standing.FinishedLegs);
        Assert.Equal(new LegPosition(3, null, false), standing.NextLeg);
    }

    [Fact]
    public void A_running_leg_is_not_counted_and_there_is_no_next_leg_yet()
    {
        var standing = Evaluate(Rules(3), 2, Won(1, null, 0), Running(2, null));

        Assert.Equal<int>([1, 0], standing.LegsWon);
        Assert.Equal(1, standing.FinishedLegs);
        Assert.True(standing.HasRunningLeg);
        Assert.Null(standing.NextLeg);
        Assert.Equal(MatchOutcome.InProgress, standing.Outcome);
    }

    [Fact]
    public void An_abandoned_last_leg_is_not_counted_and_has_no_successor()
    {
        var standing = Evaluate(Rules(3), 2, Won(1, null, 0), Abandoned(2, null));

        Assert.Equal<int>([1, 0], standing.LegsWon);
        Assert.False(standing.HasRunningLeg);
        Assert.Null(standing.NextLeg);
        Assert.Equal(MatchOutcome.InProgress, standing.Outcome);
    }

    // --- max_legs ---

    [Fact]
    public void Best_of_six_with_max_legs_six_ends_drawn_three_all()
    {
        var rules = GameRules.FromBestOf(6, startScore: 101, maxLegs: 6).Value!;
        var legs = new List<Leg>();

        // Winners by leg: 0, 1, 0, 1, 0 -> [3,2] after five legs, still open.
        for (var i = 1; i <= 5; i++)
        {
            legs.Add(Won(i, null, (i - 1) % 2));
        }

        var afterFive = Evaluate(rules, 2, [.. legs]);
        Assert.Equal<int>([3, 2], afterFive.LegsWon);
        Assert.Equal(MatchOutcome.InProgress, afterFive.Outcome);

        legs.Add(Won(6, null, 1));
        var afterSix = Evaluate(rules, 2, [.. legs]);

        Assert.Equal<int>([3, 3], afterSix.LegsWon);
        Assert.Equal(MatchOutcome.Drawn, afterSix.Outcome);
        Assert.Null(afterSix.NextLeg);
    }

    [Fact]
    public void Reaching_the_legs_to_win_before_max_legs_wins_the_match()
    {
        var rules = GameRules.FromBestOf(6, startScore: 101, maxLegs: 6).Value!;

        var standing = Evaluate(rules, 2, Won(1, null, 0), Won(2, null, 0), Won(3, null, 1), Won(4, null, 0), Won(5, null, 0));

        Assert.Equal<int>([4, 1], standing.LegsWon);
        Assert.Equal(MatchOutcome.Won(0), standing.Outcome);
    }

    [Fact]
    public void Max_legs_below_the_legs_to_win_ends_the_match_for_the_leader()
    {
        var rules = GameRules.FromFirstTo(4, startScore: 101, maxLegs: 3).Value!;

        var standing = Evaluate(rules, 2, Won(1, null, 0), Won(2, null, 1), Won(3, null, 0));

        Assert.Equal<int>([2, 1], standing.LegsWon);
        Assert.Equal(MatchOutcome.Won(0), standing.Outcome);
    }

    [Fact]
    public void Max_legs_with_an_equal_score_is_drawn()
    {
        var rules = GameRules.FromFirstTo(4, startScore: 101, maxLegs: 2).Value!;

        var standing = Evaluate(rules, 2, Won(1, null, 0), Won(2, null, 1));

        Assert.Equal(MatchOutcome.Drawn, standing.Outcome);
    }

    [Fact]
    public void With_three_sides_a_shared_top_is_a_draw_and_a_single_top_wins()
    {
        var rules = GameRules.FromFirstTo(5, startScore: 101, maxLegs: 4).Value!;

        var shared = Evaluate(rules, 3, Won(1, null, 0), Won(2, null, 1), Won(3, null, 0), Won(4, null, 1));
        Assert.Equal<int>([2, 2, 0], shared.LegsWon);
        Assert.Equal(MatchOutcome.Drawn, shared.Outcome);

        var single = Evaluate(rules, 3, Won(1, null, 0), Won(2, null, 1), Won(3, null, 2), Won(4, null, 0));
        Assert.Equal<int>([2, 1, 1], single.LegsWon);
        Assert.Equal(MatchOutcome.Won(0), single.Outcome);
    }

    [Fact]
    public void Legs_without_a_winner_count_towards_max_legs()
    {
        var rules = GameRules.FromFirstTo(4, startScore: 101, maxLegs: 3).Value!;

        var standing = Evaluate(rules, 2, Won(1, null, 0), NoWinner(2, null), NoWinner(3, null));

        Assert.Equal(3, standing.FinishedLegs);
        Assert.Equal(MatchOutcome.Won(0), standing.Outcome);

        var allEmpty = Evaluate(rules, 2, NoWinner(1, null), NoWinner(2, null), NoWinner(3, null));
        Assert.Equal(MatchOutcome.Drawn, allEmpty.Outcome);
    }

    // --- Sets (protocol examples 10 and 19) ---

    [Fact]
    public void Sets_first_to_two_reproduces_example_10()
    {
        var rules = Rules(2, setsToWin: 2);

        var standing = Evaluate(
            rules,
            2,
            Won(1, 1, 0), Won(2, 1, 1), Won(3, 1, 0), // set 1: 2:1 for side 0
            Won(1, 2, 1), Won(2, 2, 1),               // set 2: 0:2
            Won(1, 3, 0), Won(2, 3, 0));              // set 3: 2:0

        Assert.Equal<int>([4, 3], standing.LegsWon);
        Assert.Equal<int>([2, 1], standing.SetsWon!);
        Assert.Equal<int>([2, 1], standing.Sets![0].LegsWon);
        Assert.Equal<int>([0, 2], standing.Sets[1].LegsWon);
        Assert.Equal<int>([2, 0], standing.Sets[2].LegsWon);
        Assert.Equal<int?>([0, 1, 0], standing.Sets.Select(s => s.WinnerSide).ToArray());
        Assert.Equal(MatchOutcome.Won(0), standing.Outcome);
        Assert.Null(standing.NextLeg);
    }

    [Fact]
    public void Sets_in_progress_reproduce_example_19()
    {
        var rules = Rules(2, setsToWin: 3);

        var standing = Evaluate(
            rules,
            2,
            Won(1, 1, 0), Won(2, 1, 0),
            Won(1, 2, 0), Won(2, 2, 0),
            Running(1, 3));

        Assert.Equal<int>([4, 0], standing.LegsWon);
        Assert.Equal<int>([2, 0], standing.SetsWon!);
        Assert.Equal(3, standing.Sets!.Count);
        Assert.Equal<int>([0, 0], standing.Sets[2].LegsWon);
        Assert.Null(standing.Sets[2].WinnerSide);
        Assert.False(standing.Sets[2].IsDecided);
        Assert.True(standing.Sets[0].IsDecided);
        Assert.Equal(MatchOutcome.InProgress, standing.Outcome);
        Assert.True(standing.HasRunningLeg);
    }

    [Fact]
    public void Before_the_first_leg_with_sets_set_one_leg_one_comes_next()
    {
        var standing = Evaluate(Rules(2, setsToWin: 2), 2);

        Assert.Equal(new LegPosition(1, 1, false), standing.NextLeg);
        Assert.Empty(standing.Sets!);
        Assert.Equal<int>([0, 0], standing.SetsWon!);
    }

    [Fact]
    public void Within_a_running_set_the_next_leg_continues_the_set()
    {
        var standing = Evaluate(Rules(2, setsToWin: 2), 2, Won(1, 1, 0), Won(2, 1, 1));

        Assert.Equal(new LegPosition(3, 1, false), standing.NextLeg);
        Assert.False(standing.Sets![0].IsDecided);
    }

    [Fact]
    public void After_a_decided_set_the_next_leg_opens_a_new_set()
    {
        var standing = Evaluate(Rules(2, setsToWin: 2), 2, Won(1, 1, 0), Won(2, 1, 0));

        Assert.Equal<int>([1, 0], standing.SetsWon!);
        Assert.Equal(new LegPosition(1, 2, true), standing.NextLeg);
    }

    [Fact]
    public void A_set_with_three_sides_is_won_by_the_first_to_reach_the_legs_to_win()
    {
        var standing = Evaluate(Rules(2, setsToWin: 2), 3, Won(1, 1, 0), Won(2, 1, 1), Won(3, 1, 2), Won(4, 1, 1));

        Assert.Equal<int>([1, 2, 1], standing.Sets![0].LegsWon);
        Assert.Equal(1, standing.Sets[0].WinnerSide);
        Assert.Equal<int>([0, 1, 0], standing.SetsWon!);
    }

    [Fact]
    public void Sets_tied_at_max_legs_are_decided_by_sets_then_legs()
    {
        // ASSUMPTION: with sets, max_legs ends the match and the side with more sets wins, then more legs.
        var rules = Rules(2, maxLegs: 4, setsToWin: 2);

        var bySets = Evaluate(rules, 2, Won(1, 1, 0), Won(2, 1, 1), Won(3, 1, 0), Won(1, 2, 1));
        Assert.Equal<int>([2, 2], bySets.LegsWon);
        Assert.Equal<int>([1, 0], bySets.SetsWon!);
        Assert.Equal(MatchOutcome.Won(0), bySets.Outcome);

        var otherSide = Evaluate(rules, 2, Won(1, 1, 0), Won(2, 1, 1), Won(3, 1, 1), Won(1, 2, 0));
        Assert.Equal<int>([2, 2], otherSide.LegsWon);
        Assert.Equal<int>([0, 1], otherSide.SetsWon!);
        Assert.Equal(MatchOutcome.Won(1), otherSide.Outcome);

        // No set decided yet: sets are level at 0:0, so the legs decide.
        var byLegs = Evaluate(Rules(3, maxLegs: 3, setsToWin: 2), 2, Won(1, 1, 0), Won(2, 1, 0), Won(3, 1, 1));
        Assert.Equal<int>([0, 0], byLegs.SetsWon!);
        Assert.Equal<int>([2, 1], byLegs.LegsWon);
        Assert.Equal(MatchOutcome.Won(0), byLegs.Outcome);

        var drawn = Evaluate(Rules(3, maxLegs: 2, setsToWin: 2), 2, Won(1, 1, 0), Won(2, 1, 1));
        Assert.Equal(MatchOutcome.Drawn, drawn.Outcome);
    }

    // --- Handicap ---

    [Fact]
    public void Legs_played_with_a_handicap_start_score_count_like_any_other()
    {
        var rules = GameRules.FromFirstTo(1, startScore: 100).Value!;
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith", startScore: 40).Value! };

        // The handicap side starts at 40 and checks out at once.
        var leg = LegState.Start(rules, sides, starterSide: 1).Value!;
        leg = leg.CheckoutRemaining(2).State;
        var finishedLeg = leg.ToLeg(1, null).Value!;

        var standing = Evaluate(rules, 2, finishedLeg);

        Assert.Equal<int>([0, 1], standing.LegsWon);
        Assert.Equal(MatchOutcome.Won(1), standing.Outcome);
    }

    // --- Inconsistent input ---

    [Fact]
    public void Fewer_than_two_sides_are_rejected()
    {
        Assert.Equal("match.sides", Error(Rules(3), 1));
    }

    [Fact]
    public void Leg_numbers_must_run_from_one_without_gaps()
    {
        Assert.Equal("match.leg_numbering", Error(Rules(3), 2, Won(2, null, 0)));
        Assert.Equal("match.leg_numbering", Error(Rules(3), 2, Won(1, null, 0), Won(3, null, 1)));
    }

    [Fact]
    public void A_set_number_is_required_exactly_when_sets_are_played()
    {
        Assert.Equal("match.set_numbering", Error(Rules(3), 2, Won(1, 1, 0)));
        Assert.Equal("match.set_numbering", Error(Rules(2, setsToWin: 2), 2, Won(1, null, 0)));
    }

    [Fact]
    public void A_new_set_starts_only_after_the_previous_one_is_decided()
    {
        var rules = Rules(2, setsToWin: 3);

        Assert.Equal("match.set_numbering", Error(rules, 2, Won(1, 1, 0), Won(1, 2, 0)));
        Assert.Equal("match.set_numbering", Error(rules, 2, Won(1, 2, 0)));
    }

    [Fact]
    public void A_decided_set_takes_no_more_legs()
    {
        var rules = Rules(2, setsToWin: 3);

        Assert.Equal("match.set_numbering", Error(rules, 2, Won(1, 1, 0), Won(2, 1, 0), Won(3, 1, 1)));
    }

    [Fact]
    public void A_leg_after_the_match_is_decided_is_rejected()
    {
        Assert.Equal("match.leg_after_end", Error(Rules(1), 2, Won(1, null, 0), Won(2, null, 1)));
        Assert.Equal("match.leg_after_end", Error(Rules(1), 2, Won(1, null, 0), Running(2, null)));
    }

    [Fact]
    public void Only_the_last_leg_may_be_running_or_abandoned()
    {
        Assert.Equal("match.leg_not_last", Error(Rules(3), 2, Running(1, null), Won(2, null, 0)));
        Assert.Equal("match.leg_not_last", Error(Rules(3), 2, Abandoned(1, null), Won(2, null, 0)));
    }

    [Fact]
    public void A_winner_must_be_one_of_the_sides()
    {
        Assert.Equal("match.leg_winner", Error(Rules(3), 2, Won(1, null, 2)));
    }
}
