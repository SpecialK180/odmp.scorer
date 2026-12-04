using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Storage;
using OdmpScore.Wpf.Input;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>One line of the shortcut list while it is edited: the action, the key as text and, for a score, its value as text.</summary>
public sealed class ShortcutRowViewModel(ShortcutAction action, string keyText, string valueText) : ObservableObject
{
    private ShortcutAction _action = action;
    private string _keyText = keyText;
    private string _valueText = valueText;
    private string _error = string.Empty;

    public ShortcutAction Action
    {
        get => _action;
        set => SetProperty(ref _action, value);
    }

    public string KeyText
    {
        get => _keyText;
        set => SetProperty(ref _keyText, value);
    }

    public string ValueText
    {
        get => _valueText;
        set => SetProperty(ref _valueText, value);
    }

    /// <summary>The text of what is wrong with this line, empty if nothing.</summary>
    public string Error
    {
        get => _error;
        set => SetProperty(ref _error, value);
    }
}

/// <summary>The "Shortcuts" page of the settings: the list of bindings, added to, removed from, reset and checked.</summary>
public sealed class ShortcutsViewModel : ObservableObject
{
    private string _conflicts = string.Empty;

    public ShortcutsViewModel(IEnumerable<ShortcutBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        Load(bindings);
        AddCommand = new RelayCommand(() => Rows.Add(new ShortcutRowViewModel(ShortcutAction.ScoreValue, string.Empty, string.Empty)));
        RemoveCommand = new RelayCommand<ShortcutRowViewModel>(row =>
        {
            if (row is not null)
            {
                Rows.Remove(row);
            }
        });
        ResetCommand = new RelayCommand(() => Load(DefaultShortcuts.Create()));
    }

    public ObservableCollection<ShortcutRowViewModel> Rows { get; } = [];

    public IReadOnlyList<Choice<ShortcutAction>> Actions { get; } =
        [.. Enum.GetValues<ShortcutAction>().Select(a => new Choice<ShortcutAction>(a, Strings.Get("Shortcut.Action." + a)))];

    public IRelayCommand AddCommand { get; }

    public IRelayCommand<ShortcutRowViewModel> RemoveCommand { get; }

    public IRelayCommand ResetCommand { get; }

    /// <summary>The text about keys used twice, empty if there are none.</summary>
    public string Conflicts
    {
        get => _conflicts;
        private set => SetProperty(ref _conflicts, value);
    }

    /// <summary>Checks every line and the whole list; the texts go to the lines and <see cref="Conflicts"/>. Returns whether the list can be saved.</summary>
    public bool Validate()
    {
        var ok = true;
        var parsed = new List<ShortcutBinding>();
        foreach (var row in Rows)
        {
            row.Error = string.Empty;
            var key = ShortcutKeyText.Parse(row.KeyText);
            if (key is null)
            {
                row.Error = Strings.Get("Shortcuts.Error.Key");
                ok = false;
                continue;
            }

            int? value = null;
            if (row.Action == ShortcutAction.ScoreValue)
            {
                if (!int.TryParse(row.ValueText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n is < ShortcutRules.MinScore or > ShortcutRules.MaxScore)
                {
                    row.Error = Strings.Get("Shortcuts.Error.Value");
                    ok = false;
                    continue;
                }

                value = n;
            }
            else if (!string.IsNullOrWhiteSpace(row.ValueText))
            {
                row.Error = Strings.Get("Shortcuts.Error.OnlyScore");
                ok = false;
                continue;
            }

            parsed.Add(new ShortcutBinding(row.Action, key, value));
        }

        var groups = ShortcutRules.Conflicts(parsed);
        Conflicts = string.Join(
            "\n",
            groups.Select(g => Strings.Format(
                "Shortcuts.Error.Conflict",
                ShortcutKeyText.Format(g[0].Key),
                string.Join(", ", g.Select(b => Strings.Get("Shortcut.Action." + b.Action) + (b.Value is { } v ? " " + v.ToString(CultureInfo.InvariantCulture) : string.Empty))))));
        return ok && groups.Count == 0;
    }

    /// <summary>The list as bindings (call after <see cref="Validate"/> returned <c>true</c>).</summary>
    public IReadOnlyList<ShortcutBinding> ToBindings() =>
        [.. Rows.Select(r => new ShortcutBinding(
            r.Action,
            ShortcutKeyText.Parse(r.KeyText)!,
            r.Action == ShortcutAction.ScoreValue ? int.Parse(r.ValueText.Trim(), CultureInfo.InvariantCulture) : null))];

    private void Load(IEnumerable<ShortcutBinding> bindings)
    {
        Rows.Clear();
        foreach (var b in bindings)
        {
            Rows.Add(new ShortcutRowViewModel(b.Action, ShortcutKeyText.Format(b.Key), b.Value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty));
        }

        Conflicts = string.Empty;
    }
}
