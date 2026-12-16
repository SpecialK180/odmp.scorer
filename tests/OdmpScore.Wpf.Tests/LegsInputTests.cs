using OdmpScore.Core.Domain;
using OdmpScore.Wpf.ViewModels;
using Xunit;

namespace OdmpScore.Wpf.Tests;

public sealed class LegsInputTests
{
    [Theory]
    [InlineData(MatchFormat.BestOf, 3, "5")]
    [InlineData(MatchFormat.BestOf, 4, "7")]
    [InlineData(MatchFormat.FirstTo, 3, "3")]
    public void The_rules_show_the_number_people_say(MatchFormat format, int legsToWin, string text) =>
        Assert.Equal(text, LegsInput.ToText(format, legsToWin));

    [Theory]
    [InlineData(MatchFormat.BestOf, "5", 3)]
    [InlineData(MatchFormat.BestOf, "7", 4)]
    [InlineData(MatchFormat.BestOf, "1", 1)]
    [InlineData(MatchFormat.FirstTo, "3", 3)]
    [InlineData(MatchFormat.FirstTo, "4", 4)]
    public void A_typed_number_gives_the_legs_to_win(MatchFormat format, string text, int legsToWin) =>
        Assert.Equal(legsToWin, LegsInput.ToLegsToWin(format, text));

    [Theory]
    [InlineData(MatchFormat.BestOf, "4")]
    [InlineData(MatchFormat.BestOf, "x")]
    [InlineData(MatchFormat.FirstTo, "")]
    public void A_best_of_with_an_even_number_or_a_non_number_is_refused(MatchFormat format, string text) =>
        Assert.Null(LegsInput.ToLegsToWin(format, text));

    [Fact]
    public void Switching_the_format_keeps_the_legs_to_win()
    {
        Assert.Equal("3", LegsInput.Convert("5", MatchFormat.BestOf, MatchFormat.FirstTo));
        Assert.Equal("5", LegsInput.Convert("3", MatchFormat.FirstTo, MatchFormat.BestOf));
        Assert.Equal("x", LegsInput.Convert("x", MatchFormat.FirstTo, MatchFormat.BestOf));
    }
}
