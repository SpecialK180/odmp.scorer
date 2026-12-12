using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public class MenuTests
{
    private static readonly string[] MenuItemNames =
    [
        "NewGameMenuItem",
        "SettingsMenuItem",
        "HistoryMenuItem",
        "PlayerStatsMenuItem",
        "BackupMenuItem",
        "RestoreMenuItem",
        "ExitMenuItem",
        "AboutMenuItem",
        "UndoMenuItem",
        "BustMenuItem",
        "SaveCsvMenuItem",
        "SendCsvMenuItem",
        "DiscardMatchMenuItem",
        "EndMatchMenuItem",
    ];

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));

    // --- The menu in full screen ---

    [Fact]
    public void Outside_full_screen_the_menu_is_always_shown_and_the_pointer_changes_nothing()
    {
        var vm = new MainViewModel();

        Assert.True(vm.IsMenuVisible);
        vm.UpdateMenuReveal(500, 32, false);
        vm.UpdateMenuReveal(0, 32, false);

        Assert.True(vm.IsMenuVisible);
    }

    [Fact]
    public void In_full_screen_the_menu_is_hidden_until_the_pointer_touches_the_top_edge()
    {
        var vm = new MainViewModel();
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.Fullscreen = true;

        Assert.False(vm.IsMenuVisible);
        Assert.Contains(nameof(MainViewModel.IsMenuVisible), changes);
        vm.UpdateMenuReveal(100, 32, false);
        Assert.False(vm.IsMenuVisible);
        vm.UpdateMenuReveal(MainViewModel.MenuRevealZone + 1, 32, false);
        Assert.False(vm.IsMenuVisible);

        vm.UpdateMenuReveal(MainViewModel.MenuRevealZone, 32, false);

        Assert.True(vm.IsMenuVisible);
    }

    [Fact]
    public void The_shown_menu_stays_while_the_pointer_is_on_it_or_a_submenu_is_open_and_goes_below()
    {
        var vm = new MainViewModel { Fullscreen = true };
        vm.UpdateMenuReveal(0, 32, false);

        vm.UpdateMenuReveal(30, 32, false);
        Assert.True(vm.IsMenuVisible);
        vm.UpdateMenuReveal(400, 32, true);
        Assert.True(vm.IsMenuVisible);

        vm.UpdateMenuReveal(400, 32, false);

        Assert.False(vm.IsMenuVisible);
    }

    [Fact]
    public void Leaving_full_screen_shows_the_menu_again_and_entering_it_again_hides_it()
    {
        var vm = new MainViewModel { Fullscreen = true };
        vm.UpdateMenuReveal(0, 32, false);
        Assert.True(vm.IsMenuVisible);

        vm.ToggleFullscreenCommand.Execute(null);
        Assert.True(vm.IsMenuVisible);

        vm.ToggleFullscreenCommand.Execute(null);
        Assert.False(vm.IsMenuVisible);
    }

    [Fact]
    public void A_program_started_in_full_screen_has_no_menu_to_begin_with()
    {
        var vm = new MainViewModel(new DisplaySettings(Fullscreen: true));

        Assert.False(vm.IsMenuVisible);
    }

    // --- Exit ---

    [Fact]
    public void Exit_is_possible_only_when_the_application_gave_a_way()
    {
        var closed = 0;

        Assert.False(new MainViewModel().ExitCommand.CanExecute(null));
        var vm = new MainViewModel(null, null, null, null, () => closed++);

        Assert.True(vm.ExitCommand.CanExecute(null));
        vm.ExitCommand.Execute(null);
        Assert.Equal(1, closed);
    }

    // --- The window ---

    [Fact]
    public void Every_function_has_its_menu_item()
    {
        Sta(() =>
        {
            var window = new MainWindow(new MainViewModel());
            Pump();

            foreach (var name in MenuItemNames)
            {
                Assert.IsType<MenuItem>(window.FindName(name));
            }

            var menu = (Menu)window.FindName("MainMenu");
            Assert.Equal(4, menu.Items.Count);
        });
    }

    [Fact]
    public void The_menu_item_for_the_view_offers_zones_full_screen_colours_text_size_and_figures()
    {
        Sta(() =>
        {
            var window = new MainWindow(new MainViewModel());
            Pump();
            var menu = (Menu)window.FindName("MainMenu");
            var view = menu.Items.OfType<MenuItem>().Single(m => (m.Header as string)?.Contains("View", StringComparison.Ordinal) == true);

            var headers = view.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList();

            Assert.Contains("_Header", headers);
            Assert.Contains("_Remaining-score row", headers);
            Assert.Contains("Statistics _left", headers);
            Assert.Contains("_Score table", headers);
            Assert.Contains("Statistics _right", headers);
            Assert.Contains("_Footer", headers);
            Assert.Contains("_Full screen", headers);
            Assert.Contains("_Colour scheme", headers);
            Assert.Contains("_Text size", headers);
            Assert.Contains("_Statistics figures …", headers);
            var size = view.Items.OfType<MenuItem>().Single(m => (string)m.Header == "_Text size");
            Assert.Equal(3, size.Items.Count);
        });
    }

    [Fact]
    public void In_full_screen_the_menu_collapses_and_comes_back_at_the_top_edge()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow(vm);
            Pump();
            var menu = (Menu)window.FindName("MainMenu");
            Assert.Equal(Visibility.Visible, menu.Visibility);

            vm.Fullscreen = true;
            Pump();
            Assert.Equal(Visibility.Collapsed, menu.Visibility);

            vm.UpdateMenuReveal(1, 32, false);
            Pump();
            Assert.Equal(Visibility.Visible, menu.Visibility);

            vm.UpdateMenuReveal(300, 32, false);
            Pump();
            Assert.Equal(Visibility.Collapsed, menu.Visibility);
        });
    }

    [Fact]
    public void The_three_text_sizes_are_small_medium_and_large_for_the_whole_window()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow(vm);
            Pump();

            Assert.Equal(18, window.FontSize);
            vm.SetFontSizeCommand.Execute(FontSizeStep.Small);
            Pump();
            Assert.Equal(14, window.FontSize);
            vm.SetFontSizeCommand.Execute(FontSizeStep.Large);
            Pump();
            Assert.Equal(24, window.FontSize);
        });
    }
}
