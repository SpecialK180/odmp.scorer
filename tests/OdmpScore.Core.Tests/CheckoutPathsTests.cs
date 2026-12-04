using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public sealed class CheckoutPathsTests
{
    [Theory]
    [InlineData(170, "T20 T20 Bull")]
    [InlineData(167, "T20 T19 Bull")]
    [InlineData(164, "T20 T18 Bull")]
    [InlineData(160, "T20 T20 D20")]
    [InlineData(141, "T20 T19 D12")]
    [InlineData(110, "T20 Bull")]
    [InlineData(100, "T20 D20")]
    [InlineData(96, "T20 D18")]
    [InlineData(81, "T19 D12")]
    [InlineData(60, "20 D20")]
    [InlineData(50, "Bull")]
    [InlineData(40, "D20")]
    [InlineData(32, "D16")]
    public void Double_out_suggests_the_usual_path(int score, string expected)
    {
        Assert.Equal(expected, CheckoutPaths.SuggestText(score, OutRule.Double, BullRule.TwentyFiveFifty));
    }

    [Theory]
    [InlineData(171)]
    [InlineData(169)]
    [InlineData(168)]
    [InlineData(166)]
    [InlineData(165)]
    [InlineData(163)]
    [InlineData(162)]
    [InlineData(159)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-5)]
    public void Scores_that_cannot_be_finished_have_no_path(int score)
    {
        Assert.Empty(CheckoutPaths.Suggest(score, OutRule.Double, BullRule.TwentyFiveFifty));
    }

    [Theory]
    [InlineData(OutRule.Double, BullRule.TwentyFiveFifty)]
    [InlineData(OutRule.Double, BullRule.FiftyFifty)]
    [InlineData(OutRule.Master, BullRule.TwentyFiveFifty)]
    [InlineData(OutRule.Master, BullRule.FiftyFifty)]
    [InlineData(OutRule.Straight, BullRule.TwentyFiveFifty)]
    [InlineData(OutRule.Straight, BullRule.FiftyFifty)]
    public void Every_path_adds_up_finishes_legally_and_has_the_fewest_darts(OutRule outRule, BullRule bull)
    {
        for (var score = 1; score <= 180; score++)
        {
            var possible = CheckoutRules.PossibleCheckoutDartCounts(score, outRule, bull);
            var path = CheckoutPaths.Suggest(score, outRule, bull);

            if (possible.Count == 0)
            {
                Assert.Empty(path);
                continue;
            }

            Assert.Equal(possible[0], path.Count);
            Assert.Equal(score, path.Sum(Value));
            Assert.True(Finishes(path[^1], outRule), $"{score}: {string.Join(' ', path)} does not finish with {outRule}");
            var left = score;
            foreach (var label in path.Take(path.Count - 1))
            {
                left -= Value(label);
                Assert.True(left >= (outRule == OutRule.Straight ? 1 : 2), $"{score}: {string.Join(' ', path)} busts");
            }
        }
    }

    [Fact]
    public void Fifty_fifty_has_no_outer_bull()
    {
        foreach (var score in Enumerable.Range(1, 170))
        {
            Assert.DoesNotContain("25", CheckoutPaths.Suggest(score, OutRule.Straight, BullRule.FiftyFifty));
        }
    }

    [Fact]
    public void Text_is_empty_without_a_path()
    {
        Assert.Equal(string.Empty, CheckoutPaths.SuggestText(169, OutRule.Double, BullRule.TwentyFiveFifty));
    }

    [Fact]
    public void Undefined_rules_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CheckoutPaths.Suggest(40, (OutRule)9, BullRule.TwentyFiveFifty));
        Assert.Throws<ArgumentOutOfRangeException>(() => CheckoutPaths.Suggest(40, OutRule.Double, (BullRule)9));
    }

    private static int Value(string label) => label switch
    {
        "Bull" => 50,
        _ when label[0] == 'D' => 2 * int.Parse(label[1..], System.Globalization.CultureInfo.InvariantCulture),
        _ when label[0] == 'T' => 3 * int.Parse(label[1..], System.Globalization.CultureInfo.InvariantCulture),
        _ => int.Parse(label, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static bool Finishes(string label, OutRule outRule) => outRule switch
    {
        OutRule.Straight => true,
        OutRule.Double => label == "Bull" || label[0] == 'D',
        _ => label == "Bull" || label[0] is 'D' or 'T',
    };
}
