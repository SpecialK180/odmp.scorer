using System.Windows;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf;

/// <summary>The main window. Only builds the view; everything it shows comes from <see cref="MainViewModel"/>.</summary>
public partial class MainWindow : Window
{
    // The menu has no height while it is hidden; this is about what it needs when shown.
    private const double MenuHeight = 32;

    private void OnCellClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ViewModels.ScoreCell cell } && DataContext is MainViewModel { Match: { } match })
        {
            e.Handled = match.ClickCell(cell.Leg, cell.Round, cell.Side);
        }
    }

    // A click on a leg of the summary shows that leg in the score table.
    private void OnSummaryLegClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ViewModels.SummaryLegRow row } && DataContext is MainViewModel { Match: { } match })
        {
            e.Handled = match.ShowLeg(row.LegIndex);
        }
    }

    // Enter takes the changed score, Esc closes the cell.
    private void OnEditKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { Match: { } match })
        {
            return;
        }

        if (e.Key == System.Windows.Input.Key.Enter)
        {
            match.Submit();
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            match.Escape();
            e.Handled = true;
        }
    }

    // The cell that opens takes the focus with its score selected; when it closes the focus goes back to the input line.
    private void OnEditVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox box)
        {
            return;
        }

        var opened = e.NewValue is true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(() =>
            {
                if (opened)
                {
                    box.Focus();
                    box.SelectAll();
                }
                else
                {
                    FocusInput();
                }
            }));
    }

    // The input line becomes usable again (new leg, answer given, match resumed): it takes the focus at once, without a click.
    private void OnInputAvailabilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox { IsVisible: true, IsEnabled: true } box)
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Input,
                new Action(() =>
                {
                    if (box.IsVisible && box.IsEnabled && System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.TextBox { IsVisible: true })
                    {
                        box.Focus();
                    }
                }));
        }
    }

    // Puts the cursor into the input line of the score table, if it is there.
    private void FocusInput()
    {
        if (FindByName(MatchContent, "InputBox") is { IsVisible: true, IsEnabled: true } input)
        {
            input.Focus();
        }
    }

    private static FrameworkElement? FindElement(DependencyObject parent, string name)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: var n } element && n == name)
            {
                return element;
            }

            if (FindElement(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static System.Windows.Controls.TextBox? FindByName(DependencyObject parent, string name)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.TextBox { Name: var n } box && n == name)
            {
                return box;
            }

            if (FindByName(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // The newest rows and the input cell stay in view.
    private void OnScoreScrollChanged(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0 && sender is System.Windows.Controls.ScrollViewer viewer
            && FindElement(viewer, "InputRow") is { } inputRow)
        {
            // The empty rows below the input stay out of view: the line being played is the last one that is shown.
            inputRow.BringIntoView();
        }
    }

    // The keys of the settings (F-keys and the like) work wherever the focus is; plain letters and digits are left to a text field.
    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // The input line is off while the "Game Shot" notice is open, so Enter is taken here (it confirms: next leg).
        if (e.Key == System.Windows.Input.Key.Enter && DataContext is MainViewModel { Match: { HasLegShot: true } shot })
        {
            shot.Submit();
            e.Handled = true;
            return;
        }

        // The digits 1-4 answer an open question (starter, darts of the checkout, ...); without one they are typed into the input.
        if (DataContext is MainViewModel { Match: { HasDecision: true } open }
            && Input.ShortcutKeyConverter.From(e.Key, System.Windows.Input.Keyboard.Modifiers) is { Ctrl: false, Alt: false, Shift: false, Key: "1" or "2" or "3" or "4" } digit
            && open.ChooseCommand.CanExecute(int.Parse(digit.Key, System.Globalization.CultureInfo.InvariantCulture)))
        {
            open.ChooseCommand.Execute(int.Parse(digit.Key, System.Globalization.CultureInfo.InvariantCulture));
            e.Handled = true;
            return;
        }

        var pressed = Input.ShortcutKeyConverter.From(e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key, System.Windows.Input.Keyboard.Modifiers);
        if (pressed is not null && _shortcuts is not null && _shortcuts.Execute(pressed, System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox))
        {
            e.Handled = true;
        }
    }

    // F10 would switch Windows into menu mode when released and swallow the next keys (F11/F12 after a refused F10).
    private void OnPreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.System && e.SystemKey == System.Windows.Input.Key.F10
            && Input.ShortcutKeyConverter.From(e.SystemKey, System.Windows.Input.Keyboard.Modifiers) is { } released
            && _shortcuts is not null && _shortcuts.IsBound(released))
        {
            e.Handled = true;
        }
    }

    private readonly Input.ShortcutDispatcher? _shortcuts;

    public MainWindow(MainViewModel viewModel, Func<IReadOnlyList<Storage.ShortcutBinding>>? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        var currentBindings = bindings ?? (() => Storage.DefaultShortcuts.Create());
        _shortcuts = new Input.ShortcutDispatcher(viewModel, currentBindings);
        viewModel.ShowFunctionKeys(currentBindings());
        Activated += (_, _) =>
        {
            viewModel.ShowFunctionKeys(currentBindings());
            if (System.Windows.Input.Keyboard.FocusedElement is null or Window)
            {
                FocusInput();
            }
        };
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        SizeChanged += (_, e) => viewModel.UpdateWindowHeight(e.NewSize.Height);
        MouseMove += (_, e) => viewModel.UpdateMenuReveal(
            e.GetPosition(this).Y,
            MenuHeight,
            MainMenu.Items.OfType<System.Windows.Controls.MenuItem>().Any(item => item.IsSubmenuOpen));
    }
}
