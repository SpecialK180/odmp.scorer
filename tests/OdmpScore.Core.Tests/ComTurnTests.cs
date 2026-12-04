using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class ComTurnTests
{
    // Level 1 has the widest scatter; the offsets of the scripted misses are measured against it.
    private static readonly double Sigma1 = ComLevels.SigmaMm(1);

    private sealed class RecordingAim : IAimPlanner
    {
        public List<(int Level, int Remaining, int DartsLeft)> Calls { get; } = [];

        public Dart ChooseTarget(GameRules rules, int level, int remaining, int dartsLeft)
        {
            Calls.Add((level, remaining, dartsLeft));
            return Dart.Treble(20);
        }
    }

    private static GameRules Rules(
        InRule inRule = InRule.Straight,
        OutRule outRule = OutRule.Double,
        BullRule bull = BullRule.TwentyFiveFifty) =>
        GameRules.FromBestOf(1, startScore: 501, inRule: inRule, outRule: outRule, bull: bull).Value!;

    private static ComTurnResult Play(ComTurn turn, ScriptedRandom random)
    {
        while (!turn.IsComplete)
        {
            turn.ThrowNextDart(random);
        }

        Assert.NotNull(turn.Result);
        return turn.Result;
    }

    private static ComTurn NewTurn(
        int remaining,
        IAimPlanner? aim = null,
        GameRules? rules = null,
        bool isIn = true,
        int level = 12) =>
        new(rules ?? Rules(), aim ?? new ScriptedAim(), level, remaining, isIn);

    // A dart aimed at the D20 that lands on the S5: 41 mm to the left and 39 mm below the aim point.
    private static double[] MissToFive() => Throws.Offset(-41.4, -38.6, Sigma1);

    // --- A normal visit ---

    [Fact]
    public void A_visit_of_three_perfect_darts_at_the_treble_twenty_scores_180()
    {
        var turn = NewTurn(501);

        var result = Play(turn, Throws.Perfect());

        Assert.Equal(180, result.Score);
        Assert.False(result.IsBust);
        Assert.False(result.IsCheckout);
        Assert.Equal(3, result.DartsThrown);
        Assert.Equal<Dart>([Dart.Treble(20), Dart.Treble(20), Dart.Treble(20)], result.Darts);
    }

    [Fact]
    public void A_visit_has_at_most_three_darts_and_then_stays_complete()
    {
        var turn = NewTurn(501);
        var random = Throws.Perfect(4);

        Assert.False(turn.IsComplete);
        Assert.Null(turn.Result);
        turn.ThrowNextDart(random);
        turn.ThrowNextDart(random);
        Assert.False(turn.IsComplete);
        Assert.Equal(2, turn.Darts.Count);
        turn.ThrowNextDart(random);

        Assert.True(turn.IsComplete);
        Assert.Throws<InvalidOperationException>(() => turn.ThrowNextDart(random));
    }

    [Fact]
    public void The_targets_come_from_the_planner_for_the_remaining_score_before_each_dart()
    {
        // 100 -> T20 (60) leaves 40 -> D20 finishes.
        var turn = NewTurn(100, new ScriptedAim((100, Dart.Treble(20)), (40, Dart.Double(20))));

        var result = Play(turn, Throws.Perfect());

        Assert.True(result.IsCheckout);
        Assert.Equal(100, result.Score);
        Assert.Equal(2, result.DartsThrown);
        Assert.Equal<Dart>([Dart.Treble(20), Dart.Double(20)], result.Darts);
    }

    [Fact]
    public void The_planner_is_asked_with_the_level_the_remaining_score_and_the_darts_left()
    {
        var planner = new RecordingAim();
        var turn = NewTurn(501, planner, level: 7);

        Play(turn, Throws.Perfect());

        Assert.Equal([(7, 501, 3), (7, 441, 2), (7, 381, 1)], planner.Calls);
    }

    // --- Checkout ---

    [Fact]
    public void A_double_that_reaches_zero_finishes_with_that_dart()
    {
        var turn = NewTurn(40, new ScriptedAim((40, Dart.Double(20))));

        var result = Play(turn, Throws.Perfect());

        Assert.True(result.IsCheckout);
        Assert.False(result.IsBust);
        Assert.Equal(40, result.Score);
        Assert.Equal(1, result.DartsThrown);
        Assert.Single(result.Darts);
    }

    [Fact]
    public void Reaching_zero_without_a_double_is_a_bust_under_a_double_out_and_a_finish_under_a_straight_out()
    {
        var aim = new ScriptedAim((20, Dart.Single(20)));

        var bust = Play(NewTurn(20, aim), Throws.Perfect());
        Assert.True(bust.IsBust);
        Assert.False(bust.IsCheckout);

        var finish = Play(NewTurn(20, aim, Rules(outRule: OutRule.Straight)), Throws.Perfect());
        Assert.True(finish.IsCheckout);
        Assert.Equal(20, finish.Score);
        Assert.Equal(1, finish.DartsThrown);
    }

    [Fact]
    public void A_treble_finishes_under_a_master_out_only()
    {
        var aim = new ScriptedAim((60, Dart.Treble(20)));

        Assert.True(Play(NewTurn(60, aim, Rules(outRule: OutRule.Master)), Throws.Perfect()).IsCheckout);
        Assert.True(Play(NewTurn(60, aim, Rules(outRule: OutRule.Double)), Throws.Perfect()).IsBust);
        Assert.True(Play(NewTurn(60, aim, Rules(outRule: OutRule.Straight)), Throws.Perfect()).IsCheckout);
    }

    [Fact]
    public void The_bull_finishes_and_the_outer_bull_depends_on_the_bull_rule()
    {
        // 50: the bull is a double.
        Assert.True(Play(NewTurn(50, new ScriptedAim((50, Dart.Bull))), Throws.Perfect()).IsCheckout);

        // 50 with the outer bull: a double and worth 50 under 50_50, only 25 under 25_50.
        var outer = new ScriptedAim((50, Dart.OuterBull));
        var fifty = Play(NewTurn(50, outer, Rules(bull: BullRule.FiftyFifty)), Throws.Perfect());
        Assert.True(fifty.IsCheckout);
        Assert.Equal(1, fifty.DartsThrown);

        // Under 25_50 the outer bull leaves 25; the next target is the treble 20 again, which busts.
        var twentyFive = Play(NewTurn(50, outer, Rules(bull: BullRule.TwentyFiveFifty)), Throws.Perfect());
        Assert.False(twentyFive.IsCheckout);
        Assert.True(twentyFive.IsBust);
        Assert.Equal<Dart>([Dart.OuterBull, Dart.Treble(20)], twentyFive.Darts);
    }

    // --- Bust ---

    [Fact]
    public void Going_below_zero_is_a_bust_that_ends_the_visit_at_once()
    {
        var turn = NewTurn(50);

        var result = Play(turn, Throws.Perfect());

        Assert.True(result.IsBust);
        Assert.False(result.IsCheckout);
        Assert.Equal(0, result.Score);
        Assert.Equal(3, result.DartsThrown);
        Assert.Single(result.Darts); // only the darts thrown are listed
    }

    [Fact]
    public void Leaving_one_is_a_bust_unless_the_out_is_straight()
    {
        var aim = new ScriptedAim((21, Dart.Single(20)), (1, Dart.Single(1)));

        var bust = Play(NewTurn(21, aim), Throws.Perfect());
        Assert.True(bust.IsBust);
        Assert.Single(bust.Darts);

        var finish = Play(NewTurn(21, aim, Rules(outRule: OutRule.Straight)), Throws.Perfect());
        Assert.True(finish.IsCheckout);
        Assert.Equal(21, finish.Score);
        Assert.Equal(2, finish.DartsThrown);
    }

    // --- A miss ---

    [Fact]
    public void A_dart_that_misses_lands_where_the_scatter_puts_it()
    {
        // Aimed at the double 20, the dart lands outboard: no score, the visit goes on.
        var turn = NewTurn(100, new ScriptedAim((100, Dart.Double(20))), level: 1);
        var random = new ScriptedRandom([.. Throws.Offset(0, 10, Sigma1), 0, 0, 0, 0]);

        var dart = turn.ThrowNextDart(random);

        Assert.Equal(Dart.Miss, dart);
        Assert.False(turn.IsComplete);
        Assert.Equal<Dart>([Dart.Miss], turn.Darts);
    }

    // --- Getting in ---

    [Fact]
    public void With_a_double_in_the_opponent_aims_at_the_double_until_he_is_in()
    {
        var turn = NewTurn(501, rules: Rules(inRule: InRule.Double), isIn: false);

        var result = Play(turn, Throws.Perfect());

        Assert.Equal<Dart>([Dart.Double(20), Dart.Treble(20), Dart.Treble(20)], result.Darts);
        Assert.Equal(40 + 60 + 60, result.Score);
    }

    [Fact]
    public void Darts_before_the_double_in_score_nothing()
    {
        // The first dart aimed at D20 lands on the single 5 (no score: not in yet), then D20 and T20 hit.
        var random = new ScriptedRandom([.. MissToFive(), 0, 0, 0, 0]);
        var turn = NewTurn(501, rules: Rules(inRule: InRule.Double), isIn: false, level: 1);

        var result = Play(turn, random);

        Assert.Equal<Dart>([Dart.Single(5), Dart.Double(20), Dart.Treble(20)], result.Darts);
        Assert.Equal(40 + 60, result.Score);
        Assert.False(result.IsBust);
    }

    [Fact]
    public void With_a_master_in_a_treble_gets_the_opponent_in()
    {
        var turn = NewTurn(501, rules: Rules(inRule: InRule.Master), isIn: false);

        var result = Play(turn, Throws.Perfect());

        Assert.Equal(180, result.Score);
    }

    [Fact]
    public void A_visit_that_never_gets_in_scores_zero_without_a_bust()
    {
        var random = new ScriptedRandom([.. MissToFive(), .. MissToFive(), .. MissToFive()]);
        var turn = NewTurn(501, rules: Rules(inRule: InRule.Double), isIn: false, level: 1);

        var result = Play(turn, random);

        Assert.Equal(0, result.Score);
        Assert.False(result.IsBust);
        Assert.Equal(3, result.DartsThrown);
        Assert.Equal(3, result.Darts.Count);
    }

    // --- Arguments ---

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public void A_level_outside_one_to_twelve_is_rejected(int level)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewTurn(501, level: level));
    }

    [Fact]
    public void The_remaining_score_must_be_at_least_one_and_the_parts_must_exist()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewTurn(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => NewTurn(-5));
        Assert.Throws<ArgumentNullException>(() => new ComTurn(null!, new ScriptedAim(), 1, 501, true));
        Assert.Throws<ArgumentNullException>(() => new ComTurn(Rules(), null!, 1, 501, true));
    }

    [Fact]
    public void The_same_seed_plays_the_same_visit()
    {
        var planner = new AimPlanner();
        ComTurnResult Run(int seed)
        {
            var random = new SeededRandom(seed);
            var turn = new ComTurn(Rules(), planner, 7, 150, true);
            while (!turn.IsComplete)
            {
                turn.ThrowNextDart(random);
            }

            return turn.Result!;
        }

        var first = Run(31);
        var again = Run(31);

        Assert.Equal(first.Score, again.Score);
        Assert.Equal(first.IsBust, again.IsBust);
        Assert.Equal<Dart>(first.Darts, again.Darts);
    }
}
