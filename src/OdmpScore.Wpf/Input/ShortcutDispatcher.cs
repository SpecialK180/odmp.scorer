using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Input;

/// <summary>
/// Carries out what a key is bound to: a fixed score as a visit, the remaining score as a checkout in one, two or
/// three darts, the bust key, undo, new game, options, panels, text size, full screen, the leg back, and so on. The bindings are read for
/// every key press, so a change in the settings counts at once. Actions that belong to later tasks (cursor, CSV) are not handled here.
/// </summary>
public sealed class ShortcutDispatcher(MainViewModel main, Func<IReadOnlyList<ShortcutBinding>> bindings)
{
    /// <summary>What is done for a key. <c>false</c> if no binding fits or the action is not handled here.</summary>
    /// <param name="key">The key with its modifiers.</param>
    /// <param name="typing">Whether the focus is in a text field: a binding without a modifier on a letter or a digit then belongs to the typing.</param>
    public bool Execute(ShortcutKey key, bool typing = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (typing && !key.Ctrl && !key.Alt && (key.Key.Length == 1 || key.Key is "Back" or "Space" or "Delete" or "Left" or "Right" or "Home" or "End"))
        {
            return false;
        }

        var identity = key with { Key = key.Key.ToUpperInvariant() };
        var found = bindings().FirstOrDefault(b => b.Key is not null && Same(b.Key, identity));
        return found is not null && Run(found);
    }

    /// <summary>Whether a binding exists for the key.</summary>
    public bool IsBound(ShortcutKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var identity = key with { Key = key.Key.ToUpperInvariant() };
        return bindings().Any(b => b.Key is not null && Same(b.Key, identity));
    }

    private static bool Same(ShortcutKey a, ShortcutKey b) =>
        string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase) && a.Ctrl == b.Ctrl && a.Alt == b.Alt && a.Shift == b.Shift;

    private bool Run(ShortcutBinding binding)
    {
        var match = main.Match;
        switch (binding.Action)
        {
            case ShortcutAction.ScoreValue when binding.Value is { } value:
                return match is not null && match.EnterValue(value);
            case ShortcutAction.RemainingIn1Dart:
                return match is not null && match.CheckoutRemaining(1);
            case ShortcutAction.RemainingIn2Darts:
                return match is not null && match.CheckoutRemaining(2);
            case ShortcutAction.RemainingIn3Darts:
                return match is not null && match.CheckoutRemaining(3);
            case ShortcutAction.LeftScore:
                return match is not null && match.ToggleLeftScore();
            case ShortcutAction.Bust:
                return match is not null && match.Bust();
            case ShortcutAction.Undo:
                return match is not null && match.Undo();
            case ShortcutAction.Redo:
                return match is not null && match.Redo();
            case ShortcutAction.PreviousLeg:
                return match is not null && match.UndoLeg();
            case ShortcutAction.NewGame:
                return Run(main.NewGameCommand);
            case ShortcutAction.Options:
                return Run(main.OpenSettingsCommand);
            case ShortcutAction.TogglePanels:
                var show = !(main.ShowLeftStatistics || main.ShowRightStatistics);
                main.ShowLeftStatistics = show;
                main.ShowRightStatistics = show;
                return true;
            case ShortcutAction.CycleFontSize:
                return Run(main.CycleFontSizeCommand);
            case ShortcutAction.ToggleFullscreen:
                return Run(main.ToggleFullscreenCommand);
            case ShortcutAction.CursorUp:
                return match is not null && match.MoveCursor(-1, 0);
            case ShortcutAction.CursorDown:
                return match is not null && match.MoveCursor(1, 0);
            case ShortcutAction.CursorLeft:
                return match is not null && match.MoveCursor(0, -1);
            case ShortcutAction.CursorRight:
                return match is not null && match.MoveCursor(0, 1);
            case ShortcutAction.ExportCsv:
                return match is not null && match.SaveCsv();
            case ShortcutAction.ChooseStarter:
                // The starter is asked before the first dart; there is nothing to choose afterwards.
                return match is { IsAwaitingStarter: true };
            default:
                return false;
        }
    }

    private static bool Run(CommunityToolkit.Mvvm.Input.IRelayCommand command)
    {
        if (!command.CanExecute(null))
        {
            return false;
        }

        command.Execute(null);
        return true;
    }
}
