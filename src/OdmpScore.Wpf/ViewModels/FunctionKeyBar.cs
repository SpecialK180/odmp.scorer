using System.Globalization;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>One cell of the bar of function keys under the main window: the key and what it does.</summary>
public sealed record FunctionKeyCell(string Key, string Label);

/// <summary>The function keys F1-F12 (without modifiers) as the bar at the bottom of the window shows them.</summary>
public static class FunctionKeyBar
{
    public const int KeyCount = 12;

    /// <summary>Twelve cells, F1 to F12, in the order of the keys; a key without a binding has an empty label.</summary>
    public static IReadOnlyList<FunctionKeyCell> From(IEnumerable<ShortcutBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var plain = bindings
            .Where(b => b.Key is { Ctrl: false, Alt: false, Shift: false })
            .GroupBy(b => b.Key.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return [.. Enumerable.Range(1, KeyCount).Select(n =>
        {
            var key = $"F{n}";
            return new FunctionKeyCell(key, plain.TryGetValue(key, out var binding) ? LabelOf(binding) : string.Empty);
        })];
    }

    private static string LabelOf(ShortcutBinding binding) =>
        binding is { Action: ShortcutAction.ScoreValue, Value: { } value }
            ? value.ToString(CultureInfo.InvariantCulture)
            : Strings.Get("Shortcut.Action." + binding.Action);
}
