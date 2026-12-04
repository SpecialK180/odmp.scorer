using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class DartboardTests
{
    [Fact]
    public void The_numbers_run_around_the_board_from_the_top()
    {
        Assert.Equal<int>(
            [20, 1, 18, 4, 13, 6, 10, 15, 2, 17, 3, 19, 7, 16, 8, 11, 14, 9, 12, 5],
            Dartboard.Numbers);
    }

    [Fact]
    public void The_board_has_the_numbers_one_to_twenty_once()
    {
        Assert.Equal(Enumerable.Range(1, 20), Dartboard.Numbers.OrderBy(n => n));
    }

    [Theory]
    [InlineData(20, 5, 1)]
    [InlineData(1, 20, 18)]
    [InlineData(18, 1, 4)]
    [InlineData(5, 12, 20)]
    [InlineData(12, 9, 5)]
    [InlineData(19, 3, 7)]
    public void A_number_has_its_neighbours_left_and_right_and_the_ring_closes(int number, int left, int right)
    {
        var (actualLeft, actualRight) = Dartboard.Neighbours(number);

        Assert.Equal(left, actualLeft);
        Assert.Equal(right, actualRight);
    }

    [Fact]
    public void The_neighbours_of_every_number_match_the_real_board()
    {
        // The neighbour pairs of the physical board (as sets), checked independently of the order list.
        var expected = new Dictionary<int, int[]>
        {
            [1] = [20, 18],
            [2] = [15, 17],
            [3] = [17, 19],
            [4] = [18, 13],
            [5] = [12, 20],
            [6] = [13, 10],
            [7] = [19, 16],
            [8] = [16, 11],
            [9] = [14, 12],
            [10] = [6, 15],
            [11] = [8, 14],
            [12] = [9, 5],
            [13] = [4, 6],
            [14] = [11, 9],
            [15] = [10, 2],
            [16] = [7, 8],
            [17] = [2, 3],
            [18] = [1, 4],
            [19] = [3, 7],
            [20] = [5, 1],
        };

        foreach (var (number, pair) in expected)
        {
            var (left, right) = Dartboard.Neighbours(number);
            Assert.Equal(pair.Order(), new[] { left, right }.Order());
            Assert.NotEqual(number, left);
            Assert.NotEqual(left, right);
        }
    }

    [Fact]
    public void Neighbours_are_mutual()
    {
        foreach (var number in Dartboard.Numbers)
        {
            var (left, right) = Dartboard.Neighbours(number);
            Assert.Equal(number, Dartboard.Neighbours(left).Right);
            Assert.Equal(number, Dartboard.Neighbours(right).Left);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    [InlineData(25)]
    [InlineData(-1)]
    public void Only_the_numbers_one_to_twenty_have_neighbours(int number)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Dartboard.Neighbours(number));
    }
}

public class DartTests
{
    [Theory]
    [InlineData(1, 1, 2, 3)]
    [InlineData(20, 20, 40, 60)]
    [InlineData(19, 19, 38, 57)]
    public void Single_double_and_treble_multiply_the_number(int number, int single, int doubled, int treble)
    {
        Assert.Equal(single, Dart.Single(number).Value(BullRule.TwentyFiveFifty));
        Assert.Equal(doubled, Dart.Double(number).Value(BullRule.TwentyFiveFifty));
        Assert.Equal(treble, Dart.Treble(number).Value(BullRule.TwentyFiveFifty));
        Assert.Equal(single, Dart.Single(number).Value(BullRule.FiftyFifty));
    }

    [Fact]
    public void The_bull_is_worth_50_and_the_outer_bull_depends_on_the_bull_rule()
    {
        Assert.Equal(50, Dart.Bull.Value(BullRule.TwentyFiveFifty));
        Assert.Equal(50, Dart.Bull.Value(BullRule.FiftyFifty));
        Assert.Equal(25, Dart.OuterBull.Value(BullRule.TwentyFiveFifty));
        Assert.Equal(50, Dart.OuterBull.Value(BullRule.FiftyFifty));
    }

    [Fact]
    public void A_dart_outside_the_board_scores_nothing()
    {
        Assert.Equal(0, Dart.Miss.Value(BullRule.TwentyFiveFifty));
        Assert.Equal(0, Dart.Miss.Value(BullRule.FiftyFifty));
        Assert.False(Dart.Miss.IsDouble(BullRule.TwentyFiveFifty));
        Assert.False(Dart.Miss.IsTreble);
    }

    [Fact]
    public void Doubles_include_the_bull_and_under_50_50_the_outer_bull()
    {
        Assert.True(Dart.Double(20).IsDouble(BullRule.TwentyFiveFifty));
        Assert.False(Dart.Single(20).IsDouble(BullRule.TwentyFiveFifty));
        Assert.False(Dart.Treble(20).IsDouble(BullRule.TwentyFiveFifty));
        Assert.True(Dart.Bull.IsDouble(BullRule.TwentyFiveFifty));
        Assert.False(Dart.OuterBull.IsDouble(BullRule.TwentyFiveFifty));
        Assert.True(Dart.OuterBull.IsDouble(BullRule.FiftyFifty));
    }

    [Fact]
    public void Only_trebles_are_trebles()
    {
        Assert.True(Dart.Treble(7).IsTreble);
        Assert.False(Dart.Double(7).IsTreble);
        Assert.False(Dart.Bull.IsTreble);
    }

    [Theory]
    [InlineData(1, "S1")]
    [InlineData(20, "S20")]
    public void The_sector_names_follow_odmp_for_singles(int number, string sector)
    {
        Assert.Equal(sector, Dart.Single(number).Sector);
    }

    [Fact]
    public void The_sector_names_follow_odmp()
    {
        Assert.Equal("D16", Dart.Double(16).Sector);
        Assert.Equal("T20", Dart.Treble(20).Sector);
        Assert.Equal("25", Dart.OuterBull.Sector);
        Assert.Equal("Bull", Dart.Bull.Sector);
        Assert.Equal("None", Dart.Miss.Sector);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    [InlineData(25)]
    [InlineData(-3)]
    public void Only_the_numbers_one_to_twenty_make_single_double_and_treble_darts(int number)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Dart.Single(number));
        Assert.Throws<ArgumentOutOfRangeException>(() => Dart.Double(number));
        Assert.Throws<ArgumentOutOfRangeException>(() => Dart.Treble(number));
    }

    [Fact]
    public void Darts_compare_by_value()
    {
        Assert.Equal(Dart.Treble(20), Dart.Treble(20));
        Assert.NotEqual(Dart.Treble(20), Dart.Double(20));
        Assert.NotEqual(Dart.Single(20), Dart.Single(5));
        Assert.Equal(Dart.Bull, Dart.Bull);
    }

    [Fact]
    public void An_unknown_bull_rule_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Dart.Bull.Value((BullRule)99));
    }
}
