using OdmpScore.Core.Input;

namespace OdmpScore.Core.Tests;

public class ScoreExpressionTests
{
    private static ScoreExpression Ok(string input)
    {
        var result = ScoreExpression.Parse(input);
        Assert.True(result.IsSuccess, $"'{input}' should be valid, error: {result.Error}");
        return result.Value;
    }

    private static ScoreParseError Fail(string? input)
    {
        var result = ScoreExpression.Parse(input);
        Assert.False(result.IsSuccess, $"'{input}' should be invalid");
        return result.Error;
    }

    [Fact]
    public void Treble_double_and_single_sum_to_114()
    {
        var expression = Ok("T19+D19+19");

        Assert.Equal(114, expression.Total);
        Assert.Equal<int>([57, 38, 19], expression.Terms);
    }

    [Theory]
    [InlineData("Bull", 50)]
    [InlineData("bull", 50)]
    [InlineData("BULL", 50)]
    [InlineData("B", 50)]
    [InlineData("b", 50)]
    [InlineData("25", 25)]
    [InlineData("S20", 20)]
    [InlineData("s20", 20)]
    [InlineData("S1", 1)]
    [InlineData("D20", 40)]
    [InlineData("d20", 40)]
    [InlineData("D1", 2)]
    [InlineData("T20", 60)]
    [InlineData("t1", 3)]
    public void Single_dart_terms_have_their_value(string input, int expected)
    {
        Assert.Equal(expected, Ok(input).Total);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("60", 60)]
    [InlineData("100", 100)]
    [InlineData("180", 180)]
    [InlineData("  45  ", 45)]
    public void A_plain_integer_is_the_visit_total(string input, int expected)
    {
        var expression = Ok(input);

        Assert.Equal(expected, expression.Total);
        Assert.Equal<int>([expected], expression.Terms);
    }

    [Theory]
    [InlineData("T20 + T20 + T20", 180)]
    [InlineData("  t20+d10 +  5 ", 85)]
    [InlineData("T 20+D 20", 100)]
    [InlineData("Bull+Bull+Bull", 150)]
    [InlineData("25+25+25", 75)]
    [InlineData("20+1", 21)]
    [InlineData("T20+0+0", 60)]
    [InlineData("B+25", 75)]
    [InlineData("39+20+20", 79)]
    [InlineData("60+22", 82)]
    [InlineData("120+39", 159)]
    [InlineData("T20+19", 79)]
    [InlineData("60+60+60", 180)]
    [InlineData("1+1+1+1+1", 5)]
    public void Terms_are_summed_regardless_of_case_and_spaces(string input, int expected)
    {
        Assert.Equal(expected, Ok(input).Total);
    }

    [Fact]
    public void In_a_sum_a_bare_number_counts_as_it_is()
    {
        Assert.Equal<int>([19, 20], Ok("19+20").Terms);
    }

    [Theory]
    [InlineData("T20+T20+T20+1")]
    [InlineData("120+61")]
    [InlineData("100+50+50")]
    public void A_sum_above_180_is_rejected(string input)
    {
        Assert.Equal(ScoreParseErrorCode.TooHigh, Fail(input).Code);
    }

    [Theory]
    [InlineData("181")]
    [InlineData("999")]
    [InlineData("99999999999999999999")]
    public void A_plain_total_above_180_is_rejected(string input)
    {
        Assert.Equal(ScoreParseErrorCode.TooHigh, Fail(input).Code);
    }

    [Theory]
    [InlineData("T21", "T21")]
    [InlineData("D0", "D0")]
    [InlineData("T0", "T0")]
    [InlineData("S21", "S21")]
    public void Invalid_sectors_are_rejected_with_the_offending_term(string input, string fragment)
    {
        var error = Fail(input);

        Assert.Equal(ScoreParseErrorCode.InvalidSector, error.Code);
        Assert.Equal(fragment, error.Fragment);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_input_is_rejected(string? input)
    {
        Assert.Equal(ScoreParseErrorCode.Empty, Fail(input).Code);
    }

    [Theory]
    [InlineData("T")]
    [InlineData("D")]
    [InlineData("S")]
    [InlineData("+20")]
    [InlineData("20+")]
    [InlineData("20++20")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("20 30")]
    [InlineData("B20")]
    [InlineData("Bulls")]
    [InlineData("T-20")]
    [InlineData("٢٠")]
    public void Malformed_input_is_rejected(string input)
    {
        Assert.Equal(ScoreParseErrorCode.InvalidSyntax, Fail(input).Code);
    }
}
