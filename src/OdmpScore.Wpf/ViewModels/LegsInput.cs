using System.Globalization;
using OdmpScore.Core.Domain;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>
/// The legs number as people say and type it: "Best of 5" or "First to 3".
/// The rules keep the number of legs to win (Best of 5 = 3 legs to win).
/// </summary>
public static class LegsInput
{
    /// <summary>The number to show for the legs to win of the rules.</summary>
    public static string ToText(MatchFormat format, int legsToWin) =>
        (format == MatchFormat.BestOf ? (2 * legsToWin) - 1 : legsToWin).ToString(CultureInfo.InvariantCulture);

    /// <summary>The legs to win for a typed number; null when it is not a number or "Best of" gets an even one.</summary>
    public static int? ToLegsToWin(MatchFormat format, string? text)
    {
        if (!int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }

        if (format != MatchFormat.BestOf)
        {
            return n;
        }

        // Zero and below go on to the rules to be refused; an even number has no clear winner count.
        return n < 1 ? n : n % 2 == 0 ? null : (n / 2) + 1;
    }

    /// <summary>The same legs to win, shown for another format (Best of 5 becomes First to 3); unusable text stays.</summary>
    public static string Convert(string text, MatchFormat from, MatchFormat to)
    {
        if (from == to || ToLegsToWin(from, text) is not { } legs || legs < 1)
        {
            return text;
        }

        return ToText(to, legs);
    }
}
