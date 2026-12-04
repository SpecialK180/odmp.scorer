using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class GameRulesTests
{
    private static GameRules Ok(Result<GameRules> result)
    {
        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        return result.Value;
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(5, 3)]
    [InlineData(6, 4)]
    [InlineData(7, 4)]
    public void Best_of_n_needs_floor_n_half_plus_one_legs(int n, int legsToWin)
    {
        var rules = Ok(GameRules.FromBestOf(n));

        Assert.Equal(MatchFormat.BestOf, rules.Format);
        Assert.Equal(legsToWin, rules.LegsToWin);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void First_to_n_needs_n_legs(int n)
    {
        var rules = Ok(GameRules.FromFirstTo(n));

        Assert.Equal(MatchFormat.FirstTo, rules.Format);
        Assert.Equal(n, rules.LegsToWin);
    }

    [Fact]
    public void Defaults_are_501_straight_in_double_out_and_25_50_bull()
    {
        var rules = Ok(GameRules.FromBestOf(5));

        Assert.Equal(501, rules.StartScore);
        Assert.Equal(InRule.Straight, rules.In);
        Assert.Equal(OutRule.Double, rules.Out);
        Assert.Equal(BullRule.TwentyFiveFifty, rules.Bull);
        Assert.Null(rules.MaxLegs);
        Assert.Null(rules.SetsToWin);
        Assert.Null(rules.MaxRounds);
    }

    [Fact]
    public void Best_of_six_with_max_legs_six_can_end_three_all()
    {
        var rules = Ok(GameRules.FromBestOf(6, maxLegs: 6));

        Assert.Equal(4, rules.LegsToWin);
        Assert.Equal(6, rules.MaxLegs);
    }

    [Fact]
    public void All_members_can_be_set()
    {
        var rules = Ok(GameRules.FromFirstTo(
            2,
            startScore: 301,
            inRule: InRule.Double,
            outRule: OutRule.Master,
            bull: BullRule.FiftyFifty,
            maxLegs: 5,
            setsToWin: 3,
            maxRounds: 20));

        Assert.Equal(301, rules.StartScore);
        Assert.Equal(InRule.Double, rules.In);
        Assert.Equal(OutRule.Master, rules.Out);
        Assert.Equal(BullRule.FiftyFifty, rules.Bull);
        Assert.Equal(2, rules.LegsToWin);
        Assert.Equal(5, rules.MaxLegs);
        Assert.Equal(3, rules.SetsToWin);
        Assert.Equal(20, rules.MaxRounds);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(101)]
    [InlineData(9999)]
    public void Start_scores_within_2_to_9999_are_valid(int startScore)
    {
        Assert.Equal(startScore, Ok(GameRules.FromBestOf(3, startScore: startScore)).StartScore);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10000)]
    public void Start_scores_outside_2_to_9999_are_rejected(int startScore)
    {
        var result = GameRules.FromBestOf(3, startScore: startScore);

        Assert.False(result.IsSuccess);
        Assert.Equal("game.start_score", result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Best_of_and_first_to_below_one_are_rejected(int n)
    {
        Assert.Equal("game.legs_to_win", GameRules.FromBestOf(n).Error?.Code);
        Assert.Equal("game.legs_to_win", GameRules.FromFirstTo(n).Error?.Code);
    }

    [Fact]
    public void Create_takes_legs_to_win_as_given()
    {
        var rules = Ok(GameRules.Create(501, InRule.Straight, OutRule.Double, BullRule.TwentyFiveFifty, MatchFormat.BestOf, 4));

        Assert.Equal(4, rules.LegsToWin);
        Assert.Equal("game.legs_to_win", GameRules.Create(501, InRule.Straight, OutRule.Double, BullRule.TwentyFiveFifty, MatchFormat.BestOf, 0).Error?.Code);
    }

    [Fact]
    public void Optional_limits_below_one_are_rejected()
    {
        Assert.Equal("game.max_legs", GameRules.FromBestOf(3, maxLegs: 0).Error?.Code);
        Assert.Equal("game.sets_to_win", GameRules.FromBestOf(3, setsToWin: 0).Error?.Code);
        Assert.Equal("game.max_rounds", GameRules.FromBestOf(3, maxRounds: 0).Error?.Code);
    }

    [Fact]
    public void Undefined_enum_values_are_rejected()
    {
        Assert.Equal("game.in", GameRules.FromBestOf(3, inRule: (InRule)99).Error?.Code);
        Assert.Equal("game.out", GameRules.FromBestOf(3, outRule: (OutRule)99).Error?.Code);
        Assert.Equal("game.bull", GameRules.FromBestOf(3, bull: (BullRule)99).Error?.Code);
    }

    [Fact]
    public void Equal_rules_compare_equal()
    {
        Assert.Equal(Ok(GameRules.FromBestOf(5)), Ok(GameRules.FromBestOf(5)));
        Assert.NotEqual(Ok(GameRules.FromBestOf(5)), Ok(GameRules.FromBestOf(3)));
    }
}
