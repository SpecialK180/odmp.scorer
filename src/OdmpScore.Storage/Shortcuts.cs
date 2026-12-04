namespace OdmpScore.Storage;

/// <summary>What a key does.</summary>
public enum ShortcutAction
{
    /// <summary>Enters a fixed score as a visit; needs <see cref="ShortcutBinding.Value"/> (0–180).</summary>
    ScoreValue,

    /// <summary>Takes the current remaining score as a checkout with one dart.</summary>
    RemainingIn1Dart,

    RemainingIn2Darts,

    RemainingIn3Darts,

    Bust,
    Undo,
    NewGame,
    Options,
    TogglePanels,
    CycleFontSize,
    ToggleFullscreen,
    ChooseStarter,
    PreviousLeg,
    CursorUp,
    CursorDown,
    CursorLeft,
    CursorRight,
    ExportCsv,

    /// <summary>The next number typed is the score that is left (the remaining score), not the score thrown.</summary>
    LeftScore,

    /// <summary>Brings back the step that "Undo" took back.</summary>
    Redo,
}

/// <summary>A key with modifiers, e.g. <c>Ctrl+F5</c>; <see cref="Key"/> is the name of a WPF key (<c>F5</c>, <c>Z</c>, <c>Add</c>).</summary>
public sealed record ShortcutKey(string Key, bool Ctrl = false, bool Alt = false, bool Shift = false)
{
    /// <summary>Text for a menu or a message, e.g. <c>Ctrl+Shift+F5</c>.</summary>
    public string Display =>
        string.Concat(Ctrl ? "Ctrl+" : string.Empty, Alt ? "Alt+" : string.Empty, Shift ? "Shift+" : string.Empty, Key);

    internal string Identity => $"{(Ctrl ? 'C' : '-')}{(Alt ? 'A' : '-')}{(Shift ? 'S' : '-')}:{Key.ToUpperInvariant()}";
}

/// <summary>One entry of the list of shortcuts.</summary>
public sealed record ShortcutBinding(ShortcutAction Action, ShortcutKey Key, int? Value = null);

/// <summary>Checks of the list of shortcuts: valid entries and conflicts.</summary>
public static class ShortcutRules
{
    public const int MinScore = 0;

    public const int MaxScore = 180;

    private static readonly HashSet<string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Escape", "Enter", "Space", "Tab", "Back", "Left", "Right", "Up", "Down", "Insert", "Delete", "Home", "End",
        "PageUp", "PageDown", "Add", "Subtract", "Multiply", "Divide", "Decimal", "OemPlus", "OemMinus", "OemComma", "OemPeriod",
    };

    /// <summary>Whether the name is a key a binding may use: F1–F24, A–Z, 0–9 and the named keys above.</summary>
    public static bool IsValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (key.Length == 1)
        {
            return char.IsAsciiLetterUpper(key[0]) || char.IsAsciiDigit(key[0]);
        }

        if (key[0] == 'F' && int.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return number is >= 1 and <= 24;
        }

        return NamedKeys.Contains(key);
    }

    /// <summary>Why a binding cannot be used, or <c>null</c> if it can.</summary>
    public static string? Problem(ShortcutBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (!Enum.IsDefined(binding.Action))
        {
            return "unknown action";
        }

        if (binding.Key is null || !IsValidKey(binding.Key.Key))
        {
            return $"'{binding.Key?.Key}' is not a key that can be used";
        }

        if (binding.Action == ShortcutAction.ScoreValue)
        {
            return binding.Value is >= MinScore and <= MaxScore ? null : $"a score value needs a value from {MinScore} to {MaxScore}";
        }

        return binding.Value is null ? null : "only a score value takes a value";
    }

    /// <summary>The groups of bindings that use the same key combination (two or more each).</summary>
    public static IReadOnlyList<IReadOnlyList<ShortcutBinding>> Conflicts(IEnumerable<ShortcutBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        return [.. bindings
            .Where(b => b.Key is not null)
            .GroupBy(b => b.Key.Identity)
            .Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<ShortcutBinding>)[.. g])];
    }
}

/// <summary>The delivered assignment of keys; the operator can change it and reset it.</summary>
public static class DefaultShortcuts
{
    /// <summary>
    /// The default keys: F1-F8 enter 0, 26, 41, 45, 60, 81, 85 and 100, F10-F12 take the remaining
    /// score in 1-3 darts. F9 is "Left Score". What the bar does not
    /// need goes on Ctrl: 140 and 180 on Ctrl+F1/F2, full screen on Ctrl+F3, the settings on Ctrl+O, bust on Ctrl+B.
    /// </summary>
    public static IReadOnlyList<ShortcutBinding> Create() =>
    [
        Score("F1", 0),
        Score("F2", 26),
        Score("F3", 41),
        Score("F4", 45),
        Score("F5", 60),
        Score("F6", 81),
        Score("F7", 85),
        Score("F8", 100),
        new(ShortcutAction.LeftScore, new ShortcutKey("F9")),
        new(ShortcutAction.RemainingIn1Dart, new ShortcutKey("F10")),
        new(ShortcutAction.RemainingIn2Darts, new ShortcutKey("F11")),
        new(ShortcutAction.RemainingIn3Darts, new ShortcutKey("F12")),
        new(ShortcutAction.ScoreValue, new ShortcutKey("F1", Ctrl: true), 140),
        new(ShortcutAction.ScoreValue, new ShortcutKey("F2", Ctrl: true), 180),
        new(ShortcutAction.ToggleFullscreen, new ShortcutKey("F3", Ctrl: true)),
        new(ShortcutAction.Options, new ShortcutKey("O", Ctrl: true)),
        new(ShortcutAction.Bust, new ShortcutKey("B", Ctrl: true)),
        new(ShortcutAction.Undo, new ShortcutKey("Z", Ctrl: true)),
        new(ShortcutAction.Redo, new ShortcutKey("Y", Ctrl: true)),
        new(ShortcutAction.NewGame, new ShortcutKey("N", Ctrl: true)),
        new(ShortcutAction.ExportCsv, new ShortcutKey("E", Ctrl: true)),
        new(ShortcutAction.TogglePanels, new ShortcutKey("P", Ctrl: true)),
        new(ShortcutAction.CycleFontSize, new ShortcutKey("Add", Ctrl: true)),
        new(ShortcutAction.ChooseStarter, new ShortcutKey("S", Ctrl: true)),
        new(ShortcutAction.PreviousLeg, new ShortcutKey("L", Ctrl: true)),
        new(ShortcutAction.CursorUp, new ShortcutKey("Up", Ctrl: true)),
        new(ShortcutAction.CursorDown, new ShortcutKey("Down", Ctrl: true)),
        new(ShortcutAction.CursorLeft, new ShortcutKey("Left", Ctrl: true)),
        new(ShortcutAction.CursorRight, new ShortcutKey("Right", Ctrl: true)),
    ];

    // Actions that were added after the first release: a list saved before has no key for them.
    private static readonly ShortcutAction[] AddedLater = [ShortcutAction.Redo];

    /// <summary>
    /// A saved list plus the default keys of the actions that came later, unless the list already has the action or uses its key. Without
    /// this a new action stays unbound for everybody who has saved the keys once.
    /// </summary>
    public static IReadOnlyList<ShortcutBinding> WithNewActions(IReadOnlyList<ShortcutBinding> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (saved.Count == 0)
        {
            // Somebody who has no keys at all wants none.
            return saved;
        }

        var result = saved.ToList();
        foreach (var binding in Create().Where(b => AddedLater.Contains(b.Action)))
        {
            if (!result.Any(b => b.Action == binding.Action) && !result.Any(b => b.Key is not null && b.Key.Identity == binding.Key.Identity))
            {
                result.Add(binding);
            }
        }

        return result;
    }

    private static ShortcutBinding Score(string key, int value) => new(ShortcutAction.ScoreValue, new ShortcutKey(key), value);
}
