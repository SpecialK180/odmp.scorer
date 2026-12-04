using System.Diagnostics.CodeAnalysis;

namespace OdmpScore.Core.Input;

/// <summary>Why an input could not be read as a visit score.</summary>
public enum ScoreParseErrorCode
{
    /// <summary>Nothing was entered.</summary>
    Empty,

    /// <summary>The text does not follow the grammar.</summary>
    InvalidSyntax,

    /// <summary>A term names a sector that does not exist (e.g. <c>T21</c>).</summary>
    InvalidSector,

    /// <summary>More than three terms (darts).</summary>
    TooManyTerms,

    /// <summary>A plain total above 180.</summary>
    TooHigh,
}

/// <summary>A parse error; <see cref="Fragment"/> is the offending part of the input.</summary>
public sealed record ScoreParseError(ScoreParseErrorCode Code, string Fragment);

/// <summary>Outcome of <see cref="ScoreExpression.Parse"/>: either a value or an error.</summary>
public readonly struct ScoreParseResult
{
    private readonly ScoreExpression? _value;
    private readonly ScoreParseError? _error;

    private ScoreParseResult(ScoreExpression? value, ScoreParseError? error)
    {
        _value = value;
        _error = error;
    }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => _value is not null;

    public ScoreExpression? Value => _value;

    public ScoreParseError? Error => _error;

    internal static ScoreParseResult Success(ScoreExpression value) => new(value, null);

    internal static ScoreParseResult Failure(ScoreParseErrorCode code, string fragment) =>
        new(null, new ScoreParseError(code, fragment));
}

/// <summary>
/// A visit score entered as a total (<c>60</c>) or as a sum of dart terms (<c>T19+D19+19</c>).
/// Grammar: <c>expr = term ('+' term)*</c>; a term is <c>S?n</c>, <c>Dn</c>, <c>Tn</c>
/// (n = 1–20), <c>Bull</c>, <c>B</c> or <c>25</c>; case-insensitive, spaces allowed.
/// A single plain integer 0–180 is the visit total itself. Within a sum a bare number is a single
/// (1–20 or 25), and <c>0</c> is a missed dart. The parser does not know the match rules: <c>Bull</c>
/// is always 50 and <c>25</c> always 25.
/// </summary>
public sealed record ScoreExpression(int Total, IReadOnlyList<int> Terms)
{
    public const int MaxTotal = 180;
    public const int MaxTerms = 3;

    public static ScoreParseResult Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return ScoreParseResult.Failure(ScoreParseErrorCode.Empty, string.Empty);
        }

        var parts = input.Split('+');
        if (parts.Length > MaxTerms)
        {
            return ScoreParseResult.Failure(ScoreParseErrorCode.TooManyTerms, input.Trim());
        }

        if (parts.Length == 1 && IsAllAsciiDigits(parts[0].Trim()))
        {
            return ParsePlainTotal(parts[0].Trim());
        }

        var terms = new List<int>(parts.Length);
        foreach (var raw in parts)
        {
            var text = raw.Trim();
            if (!TryParseTerm(text, out var value, out var code))
            {
                return ScoreParseResult.Failure(code, text);
            }

            terms.Add(value);
        }

        return ScoreParseResult.Success(new ScoreExpression(terms.Sum(), terms));
    }

    private static ScoreParseResult ParsePlainTotal(string digits)
    {
        // More than four digits can never be a valid total; avoids overflow.
        if (digits.Length > 4 || int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) > MaxTotal)
        {
            return ScoreParseResult.Failure(ScoreParseErrorCode.TooHigh, digits);
        }

        var total = int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        return ScoreParseResult.Success(new ScoreExpression(total, [total]));
    }

    private static bool TryParseTerm(string text, out int value, out ScoreParseErrorCode code)
    {
        value = 0;
        code = ScoreParseErrorCode.InvalidSyntax;
        if (text.Length == 0)
        {
            return false;
        }

        if (text.Equals("B", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Bull", StringComparison.OrdinalIgnoreCase))
        {
            value = 50;
            return true;
        }

        var multiplier = char.ToUpperInvariant(text[0]) switch
        {
            'S' => 1,
            'D' => 2,
            'T' => 3,
            _ => 0,
        };

        // Prefixed sector (S/D/T) with optional spaces before the number, or a bare number.
        var numberText = multiplier == 0 ? text : text[1..].TrimStart();
        if (!IsAllAsciiDigits(numberText) || numberText.Length > 4)
        {
            return false;
        }

        var number = int.Parse(numberText, System.Globalization.CultureInfo.InvariantCulture);
        if (multiplier == 0)
        {
            // A bare number inside a sum: a single 1–20, the outer bull 25, or a miss (0).
            if (number is 0 or 25 || number is >= 1 and <= 20)
            {
                value = number;
                return true;
            }
        }
        else if (number is >= 1 and <= 20)
        {
            value = number * multiplier;
            return true;
        }

        code = ScoreParseErrorCode.InvalidSector;
        return false;
    }

    private static bool IsAllAsciiDigits(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
