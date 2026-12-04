using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class StarterRotationTests
{
    [Theory]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    [InlineData(3, 0, 1)]
    [InlineData(3, 1, 2)]
    [InlineData(3, 2, 0)]
    public void The_starter_moves_on_to_the_next_side_each_leg(int sideCount, int previous, int expected)
    {
        Assert.Equal(expected, StarterRotation.NextLegStarter(sideCount, previous));
    }

    [Fact]
    public void Two_sides_alternate_leg_after_leg()
    {
        var starters = new List<int> { 1 };
        for (var i = 0; i < 4; i++)
        {
            starters.Add(StarterRotation.NextLegStarter(2, starters[^1]));
        }

        Assert.Equal<int>([1, 0, 1, 0, 1], starters);
    }

    [Fact]
    public void Three_sides_rotate_in_order()
    {
        var starters = new List<int> { 0 };
        for (var i = 0; i < 6; i++)
        {
            starters.Add(StarterRotation.NextLegStarter(3, starters[^1]));
        }

        Assert.Equal<int>([0, 1, 2, 0, 1, 2, 0], starters);
    }

    [Theory]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    [InlineData(3, 2, 0)]
    public void With_the_option_on_each_new_set_is_opened_by_the_next_side(int sideCount, int previousOpener, int expected)
    {
        Assert.Equal(expected, StarterRotation.NextSetOpener(sideCount, previousOpener, changeAtNewSet: true));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public void With_the_option_off_each_new_set_is_opened_by_the_same_side(int sideCount, int previousOpener)
    {
        Assert.Equal(previousOpener, StarterRotation.NextSetOpener(sideCount, previousOpener, changeAtNewSet: false));
    }

    [Fact]
    public void Set_openers_follow_the_set_not_the_number_of_legs_played()
    {
        // Set 1 has two legs, started by 0 and 1. Rotating on from the last leg would give 0 again,
        // but with the option on the next set is opened by the next set opener: 1.
        var opener = 0;
        var lastLegStarter = StarterRotation.NextLegStarter(2, opener);
        Assert.Equal(1, lastLegStarter);
        Assert.Equal(0, StarterRotation.NextLegStarter(2, lastLegStarter));

        Assert.Equal(1, StarterRotation.NextSetOpener(2, opener, changeAtNewSet: true));
    }

    [Fact]
    public void Three_sides_open_sets_in_turn()
    {
        var opener = 0;
        var openers = new List<int> { opener };
        for (var i = 0; i < 3; i++)
        {
            opener = StarterRotation.NextSetOpener(3, opener, changeAtNewSet: true);
            openers.Add(opener);
        }

        Assert.Equal<int>([0, 1, 2, 0], openers);
    }

    [Fact]
    public void Invalid_arguments_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StarterRotation.NextLegStarter(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StarterRotation.NextLegStarter(2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => StarterRotation.NextLegStarter(2, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StarterRotation.NextSetOpener(1, 0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => StarterRotation.NextSetOpener(3, 3, false));
    }
}
