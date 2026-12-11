using System.Globalization;
using System.Windows.Media;

namespace OdmpScore.Wpf.Themes;

/// <summary>The colours a scheme consists of: their names, the hex form, and a contrast check.</summary>
public static class ThemeColors
{
    /// <summary>The names of the colours (the keys of the brushes without the suffix <c>Brush</c>), in the order the editor lists them.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "WindowBackground", "PanelBackground", "PanelBorder", "Text", "MutedText", "Accent", "OnAccent",
        "BarBackground", "HeaderBackground", "HeaderText", "Label", "InputCell", "GridLine", "TableBackground",
        "MiddleColumn", "RemainingBackground", "RemainingText", "ActiveBorder", "Card", "CardBorder", "KeyCapBorder",
    ];

    /// <summary>Text on a background, as pairs of names; a low contrast here makes the window hard to read.</summary>
    public static IReadOnlyList<(string Text, string Background)> ReadablePairs { get; } =
    [
        ("Text", "WindowBackground"), ("Text", "PanelBackground"), ("MutedText", "PanelBackground"), ("OnAccent", "Accent"),
        ("HeaderText", "HeaderBackground"), ("RemainingText", "RemainingBackground"), ("Text", "InputCell"), ("Label", "PanelBackground"),
    ];

    /// <summary>The key of the brush in the resources.</summary>
    public static string BrushKey(string name) => name + "Brush";

    /// <summary>The colour as <c>#RRGGBB</c> (the alpha channel is always opaque).</summary>
    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>Reads <c>#RRGGBB</c> or <c>RRGGBB</c> (also <c>#RGB</c>); <c>false</c> for anything else.</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        var value = text?.Trim().TrimStart('#') ?? string.Empty;
        if (value.Length == 3 && value.All(Uri.IsHexDigit))
        {
            value = string.Concat(value.Select(c => new string(c, 2)));
        }

        if (value.Length != 6 || !value.All(Uri.IsHexDigit))
        {
            return false;
        }

        color = Color.FromRgb(
            byte.Parse(value[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(value[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(value[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>The relative luminance (0 black … 1 white) after WCAG.</summary>
    public static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    /// <summary>The contrast ratio of two colours, 1 … 21.</summary>
    public static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>The pairs of <see cref="ReadablePairs"/> whose contrast is below 3 : 1 (the minimum for large text).</summary>
    public static IReadOnlyList<(string Text, string Background)> LowContrast(IReadOnlyDictionary<string, Color> colors) =>
        [.. ReadablePairs.Where(p => colors.TryGetValue(p.Text, out var t) && colors.TryGetValue(p.Background, out var b) && Contrast(t, b) < MinimumContrast)];

    public const double MinimumContrast = 3.0;
}
