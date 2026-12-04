using System.Windows.Input;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Input;

/// <summary>Reads and writes the text form of a shortcut key, e.g. <c>Ctrl+Shift+F5</c>.</summary>
public static class ShortcutKeyText
{
    /// <summary>The text form of a key, e.g. <c>Ctrl+Alt+Shift+F5</c>.</summary>
    public static string Format(ShortcutKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return (key.Ctrl ? "Ctrl+" : string.Empty) + (key.Alt ? "Alt+" : string.Empty) + (key.Shift ? "Shift+" : string.Empty) + key.Key;
    }

    /// <summary>Reads <c>Ctrl+Alt+Shift+Key</c> (the modifiers in any order, <c>Strg</c> too, any case); <c>null</c> if it is not a key that can be bound.</summary>
    public static ShortcutKey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        bool ctrl = false, alt = false, shift = false;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL" or "STRG":
                    ctrl = true;
                    break;
                case "ALT":
                    alt = true;
                    break;
                case "SHIFT" or "UMSCHALT":
                    shift = true;
                    break;
                default:
                    return null;
            }
        }

        var key = parts[^1];
        if (key.Length == 1 || (key.Length is >= 2 and <= 3 && key[0] is 'f' or 'F'))
        {
            key = key.ToUpperInvariant();
        }

        return ShortcutRules.IsValidKey(key) ? new ShortcutKey(key, ctrl, alt, shift) : null;
    }
}

/// <summary>Turns a key press of the window into the <see cref="ShortcutKey"/> it would be bound as.</summary>
public static class ShortcutKeyConverter
{
    /// <summary>The key with its modifiers, or <c>null</c> for a modifier alone or a key that cannot be bound.</summary>
    public static ShortcutKey? From(Key key, ModifierKeys modifiers)
    {
        var name = key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            >= Key.NumPad0 and <= Key.NumPad9 => ((int)key - (int)Key.NumPad0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.F1 and <= Key.F24 => key.ToString(),
            _ => key.ToString(),
        };

        return ShortcutRules.IsValidKey(name)
            ? new ShortcutKey(name, modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Alt), modifiers.HasFlag(ModifierKeys.Shift))
            : null;
    }
}
