using System.Text;

namespace OdmpScore.Odmp;

/// <summary>Makes free text fit the protocol (section 5): no control characters, a length counted in code points.</summary>
public static class OdmpText
{
    /// <summary>
    /// Replaces control characters (U+0000–U+001F, U+007F) by spaces, trims the text and cuts it to
    /// <paramref name="maxCodePoints"/> code points (never in the middle of a surrogate pair). Returns <c>null</c> if
    /// nothing is left, so that an optional member can be left out.
    /// </summary>
    public static string? Clean(string? text, int maxCodePoints)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCodePoints, 1);
        if (text is null)
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            builder.Append(rune.Value is <= 0x1F or 0x7F ? " " : rune.ToString());
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        var count = 0;
        var end = 0;
        foreach (var rune in cleaned.EnumerateRunes())
        {
            if (count == maxCodePoints)
            {
                break;
            }

            count++;
            end += rune.Utf16SequenceLength;
        }

        return end == cleaned.Length ? cleaned : cleaned[..end].TrimEnd();
    }
}
