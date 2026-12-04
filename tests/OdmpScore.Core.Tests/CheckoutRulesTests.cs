using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class CheckoutRulesTests
{
    private static string Counts(int score, OutRule outRule = OutRule.Double, BullRule bull = BullRule.TwentyFiveFifty) =>
        string.Join(",", CheckoutRules.PossibleCheckoutDartCounts(score, outRule, bull));

    // Double out (default). Well-known values and finishes.
    [Theory]
    [InlineData(2, "1,2,3")]     // D1
    [InlineData(40, "1,2,3")]    // D20
    [InlineData(50, "1,2,3")]    // Bull
    [InlineData(3, "2,3")]       // S1 D1
    [InlineData(41, "2,3")]      // S1 D20
    [InlineData(51, "2,3")]      // S11 D20
    [InlineData(60, "2,3")]      // S20 D20
    [InlineData(61, "2,3")]      // T7 D20
    [InlineData(100, "2,3")]     // T20 D20
    [InlineData(110, "2,3")]     // T20 Bull: the most with two darts
    [InlineData(111, "3")]
    [InlineData(120, "3")]       // T20 S20 D20
    [InlineData(158, "3")]       // T20 T20 D19
    [InlineData(160, "3")]       // T20 T20 D20
    [InlineData(167, "3")]       // T20 T19 Bull
    [InlineData(170, "3")]       // T20 T20 Bull: the highest finish
    public void Double_out_counts(int score, string expected)
    {
        Assert.Equal(expected, Counts(score));
    }

    [Theory]
    [InlineData(159)]
    [InlineData(162)]
    [InlineData(163)]
    [InlineData(165)]
    [InlineData(166)]
    [InlineData(168)]
    [InlineData(169)]
    public void Double_out_bogey_numbers_cannot_be_finished(int score)
    {
        Assert.Equal(string.Empty, Counts(score));
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(171)]
    [InlineData(180)]
    [InlineData(10000)]
    public void Double_out_cannot_finish_below_2_or_above_170(int score)
    {
        Assert.Equal(string.Empty, Counts(score));
    }

    [Fact]
    public void Under_25_50_the_outer_bull_is_a_single_and_does_not_finish_a_double_out()
    {
        Assert.Equal("2,3", Counts(25)); // S1 D12; the 25 itself is not a double
    }

    [Fact]
    public void Under_50_50_the_outer_bull_counts_as_50_and_as_a_double()
    {
        Assert.Equal("1,2,3", Counts(50, OutRule.Double, BullRule.FiftyFifty));
        Assert.Equal("2,3", Counts(25, OutRule.Double, BullRule.FiftyFifty));
        Assert.Equal("3", Counts(170, OutRule.Double, BullRule.FiftyFifty));
    }

    // Straight out: any dart finishes.
    [Theory]
    [InlineData(1, "1,2,3")]
    [InlineData(25, "1,2,3")]    // outer bull, single 25 under 25_50
    [InlineData(60, "1,2,3")]    // T20
    [InlineData(61, "2,3")]
    [InlineData(120, "2,3")]     // T20 T20
    [InlineData(121, "3")]
    [InlineData(180, "3")]       // T20 T20 T20
    public void Straight_out_counts(int score, string expected)
    {
        Assert.Equal(expected, Counts(score, OutRule.Straight));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(181)]
    public void Straight_out_range(int score)
    {
        Assert.Equal(string.Empty, Counts(score, OutRule.Straight));
    }

    [Fact]
    public void Under_50_50_the_outer_bull_is_not_worth_25_for_a_straight_out()
    {
        Assert.Equal("1,2,3", Counts(25, OutRule.Straight, BullRule.TwentyFiveFifty));
        Assert.Equal("2,3", Counts(25, OutRule.Straight, BullRule.FiftyFifty)); // no dart scores 25
        Assert.Equal("1,2,3", Counts(50, OutRule.Straight, BullRule.FiftyFifty));
    }

    // Master out: a double or a treble finishes.
    [Theory]
    [InlineData(1, "")]          // 1 is a bust
    [InlineData(2, "1,2,3")]     // D1
    [InlineData(3, "1,2,3")]     // T1
    [InlineData(57, "1,2,3")]    // T19
    [InlineData(59, "2,3")]      // S20 T13
    [InlineData(60, "1,2,3")]    // T20
    [InlineData(120, "2,3")]     // T20 T20
    [InlineData(121, "3")]
    [InlineData(180, "3")]       // T20 T20 T20
    [InlineData(181, "")]
    public void Master_out_counts(int score, string expected)
    {
        Assert.Equal(expected, Counts(score, OutRule.Master));
    }

    [Fact]
    public void Undefined_rules_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CheckoutRules.PossibleCheckoutDartCounts(40, (OutRule)99, BullRule.TwentyFiveFifty));
        Assert.Throws<ArgumentOutOfRangeException>(() => CheckoutRules.PossibleCheckoutDartCounts(40, OutRule.Double, (BullRule)99));
    }

    [Fact]
    public void The_result_is_ascending_and_stable_between_calls()
    {
        var first = CheckoutRules.PossibleCheckoutDartCounts(40, OutRule.Double, BullRule.TwentyFiveFifty);
        var second = CheckoutRules.PossibleCheckoutDartCounts(40, OutRule.Double, BullRule.TwentyFiveFifty);

        Assert.Equal<int>([1, 2, 3], first);
        Assert.Equal<int>(first, second);
    }
}
