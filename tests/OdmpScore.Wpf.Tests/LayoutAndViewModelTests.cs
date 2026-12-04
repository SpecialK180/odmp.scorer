using System.Globalization;
using OdmpScore.Storage;
using OdmpScore.Wpf.Layout;
using OdmpScore.Wpf.Resources;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public class LayoutPlanTests
{
    [Fact]
    public void With_two_players_and_all_zones_the_middle_row_is_20_60_20()
    {
        var plan = LayoutPlan.For(2);

        Assert.Equal(20, plan.LeftWeight);
        Assert.Equal(60, plan.TableWeight);
        Assert.Equal(20, plan.RightWeight);
        Assert.Equal(2, plan.RemainingColumns);
        Assert.Equal(1, plan.RightRows);
    }

    [Fact]
    public void The_statistics_of_two_players_are_left_and_right()
    {
        var plan = LayoutPlan.For(2);

        Assert.Equal<int>([0], [.. plan.LeftPlacements.Select(p => p.Side)]);
        Assert.Equal<int>([1], [.. plan.RightPlacements.Select(p => p.Side)]);
    }

    [Fact]
    public void With_three_players_the_statistics_are_small_lines_and_the_table_takes_the_whole_width()
    {
        var plan = LayoutPlan.For(3);

        Assert.Equal(3, plan.RemainingColumns);
        Assert.Equal((0.0, 100.0, 0.0), Weights(plan));
        Assert.True(plan.MiniStatsVisible);
        Assert.False(LayoutPlan.For(3, new ZoneVisibility(LeftStatistics: false, RightStatistics: false)).MiniStatsVisible);
        Assert.False(LayoutPlan.For(2).MiniStatsVisible);
    }

    [Fact]
    public void With_three_players_only_the_table_takes_room()
    {
        Assert.Equal((0.0, 0.0, 0.0), Weights(LayoutPlan.For(3, new ZoneVisibility(ScoreTable: false))));
        Assert.Equal((0.0, 100.0, 0.0), Weights(LayoutPlan.For(3, new ZoneVisibility(LeftStatistics: false, RightStatistics: false))));
        Assert.Equal((0.0, 0.0, 0.0), Weights(LayoutPlan.For(3, new ZoneVisibility(ScoreTable: false, LeftStatistics: false, RightStatistics: false))));
    }

    [Theory]
    [InlineData(false, true, true, 0, 80, 20)]
    [InlineData(true, true, false, 20, 80, 0)]
    [InlineData(false, true, false, 0, 100, 0)]
    public void The_score_table_takes_the_room_of_hidden_statistics(bool left, bool table, bool right, double l, double t, double r)
    {
        var plan = LayoutPlan.For(2, new ZoneVisibility(LeftStatistics: left, ScoreTable: table, RightStatistics: right));

        Assert.Equal(l, plan.LeftWeight);
        Assert.Equal(t, plan.TableWeight);
        Assert.Equal(r, plan.RightWeight);
    }

    [Fact]
    public void Without_the_table_the_statistics_share_the_width()
    {
        Assert.Equal((50.0, 0.0, 50.0), Weights(LayoutPlan.For(2, new ZoneVisibility(ScoreTable: false))));
        Assert.Equal((100.0, 0.0, 0.0), Weights(LayoutPlan.For(2, new ZoneVisibility(ScoreTable: false, RightStatistics: false))));
        Assert.Equal((0.0, 0.0, 100.0), Weights(LayoutPlan.For(2, new ZoneVisibility(ScoreTable: false, LeftStatistics: false))));
        Assert.Equal((0.0, 0.0, 0.0), Weights(LayoutPlan.For(2, new ZoneVisibility(ScoreTable: false, LeftStatistics: false, RightStatistics: false))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    public void The_number_of_players_is_kept_within_two_and_three(int players)
    {
        var plan = LayoutPlan.For(players);

        Assert.InRange(plan.RemainingColumns, 2, 3);
    }

    [Fact]
    public void The_visibility_flags_follow_the_weights()
    {
        var plan = LayoutPlan.For(2, new ZoneVisibility(LeftStatistics: false));

        Assert.False(plan.LeftVisible);
        Assert.True(plan.TableVisible);
        Assert.True(plan.RightVisible);
    }

    [Fact]
    public void The_weights_always_add_up_to_the_whole_or_nothing()
    {
        foreach (var left in new[] { true, false })
        {
            foreach (var table in new[] { true, false })
            {
                foreach (var right in new[] { true, false })
                {
                    var (l, t, r) = Weights(LayoutPlan.For(3, new ZoneVisibility(LeftStatistics: left, ScoreTable: table, RightStatistics: right)));

                    Assert.True(l + t + r is 100 or 0, $"{left} {table} {right}: {l + t + r}");
                }
            }
        }
    }

    private static (double, double, double) Weights(LayoutPlan plan) => (plan.LeftWeight, plan.TableWeight, plan.RightWeight);
}

public class StringsTests
{
    [Fact]
    public void A_text_is_found_and_german()
    {
        Assert.Equal("OdmpScore", Strings.Get("App.Title"));
        Assert.Equal("_View", Strings.Get("Menu.View"));
        Assert.Equal("No match started", Strings.Get("Zone.NoMatch"));
    }

    [Fact]
    public void A_missing_key_shows_as_the_key_in_exclamation_marks_not_as_an_exception()
    {
        Assert.Equal("!No.Such.Key!", Strings.Get("No.Such.Key"));
        Assert.Equal("!No.Such.Key!", Strings.Texts["No_Such_Key"]);
    }

    [Fact]
    public void A_text_with_a_placeholder_is_formatted()
    {
        Assert.Equal("Player 2", Strings.Format("Player.Default", 2));
    }

    [Fact]
    public void The_xaml_form_with_underscores_finds_the_same_text()
    {
        Assert.Equal(Strings.Get("Menu.View.Header"), Strings.Texts["Menu_View_Header"]);
    }

    [Fact]
    public void The_texts_do_not_depend_on_the_culture_of_the_machine()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");

            Assert.Equal("_View", Strings.Get("Menu.View"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void Every_key_used_by_the_window_exists()
    {
        var xaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MainWindow.xaml.txt"));
        var keys = System.Text.RegularExpressions.Regex.Matches(xaml, @"Path=\[([A-Za-z_]+)\]").Select(m => m.Groups[1].Value).Distinct().ToList();

        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.DoesNotContain("!", Strings.Texts[key], StringComparison.Ordinal));
    }
}

public class MainViewModelTests
{
    [Fact]
    public void A_new_window_shows_every_zone_with_two_players_in_the_default_layout()
    {
        var vm = new MainViewModel();

        Assert.True(vm.ShowHeader && vm.ShowRemainingRow && vm.ShowLeftStatistics && vm.ShowScoreTable && vm.ShowRightStatistics && vm.ShowFooter);
        Assert.Equal(2, vm.PlayerCount);
        Assert.False(vm.HasThreePlayers);
        Assert.Equal<string>(["Player 1", "Player 2"], vm.PlayerNames);
        Assert.Equal(60, vm.Layout.TableWeight);
        Assert.Equal("Ready", vm.StatusText);
    }

    [Fact]
    public void Hiding_a_zone_changes_the_layout_and_tells_the_window()
    {
        var vm = new MainViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.ShowLeftStatistics = false;

        Assert.Contains(nameof(MainViewModel.ShowLeftStatistics), changed);
        Assert.Contains(nameof(MainViewModel.Layout), changed);
        Assert.Equal(0, vm.Layout.LeftWeight);
        Assert.Equal(80, vm.Layout.TableWeight);
        Assert.False(vm.Zones.LeftStatistics);
    }

    [Fact]
    public void Setting_the_same_value_changes_nothing()
    {
        var vm = new MainViewModel();
        var raised = 0;
        vm.PropertyChanged += (_, _) => raised++;

        vm.ShowHeader = true;

        Assert.Equal(0, raised);
    }

    [Fact]
    public void Three_players_change_the_header_names_and_the_layout()
    {
        var vm = new MainViewModel();

        vm.SetPlayers(["Jane Doe", "John Smith", "Sam Spade"]);

        Assert.True(vm.HasThreePlayers);
        Assert.Equal(3, vm.PlayerCount);
        Assert.Equal("Sam Spade", vm.PlayerNames[2]);
        Assert.Equal(3, vm.Layout.RemainingColumns);
        Assert.Equal(2, vm.Layout.RightRows);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void A_list_of_names_that_is_not_two_or_three_falls_back_to_the_default_names(int count)
    {
        var vm = new MainViewModel();
        vm.SetPlayers([.. Enumerable.Range(1, count).Select(i => $"P{i}")]);

        Assert.Equal(2, vm.PlayerCount);
        Assert.Equal("Player 1", vm.PlayerNames[0]);
        vm.SetPlayers(null);
        Assert.Equal(2, vm.PlayerCount);
    }

    [Fact]
    public void The_font_size_steps_are_14_18_and_24_points_and_cycle()
    {
        var vm = new MainViewModel();
        Assert.Equal(18, vm.FontPoints);
        Assert.True(vm.IsFontMedium);

        vm.CycleFontSizeCommand.Execute(null);
        Assert.Equal(FontSizeStep.Large, vm.FontSize);
        Assert.Equal(24, vm.FontPoints);
        vm.CycleFontSizeCommand.Execute(null);
        Assert.Equal(FontSizeStep.Small, vm.FontSize);
        Assert.Equal(14, vm.FontPoints);
        Assert.True(vm.IsFontSmall);
        vm.SetFontSizeCommand.Execute(FontSizeStep.Large);
        Assert.True(vm.IsFontLarge);
        Assert.False(vm.IsFontSmall);
    }

    [Fact]
    public void The_theme_is_set_by_command_and_reports_which_is_checked()
    {
        var vm = new MainViewModel();
        Assert.True(vm.IsThemeSystem);

        vm.SetThemeCommand.Execute(ThemeChoice.Dark);

        Assert.Equal(ThemeChoice.Dark, vm.Theme);
        Assert.True(vm.IsThemeDark);
        Assert.False(vm.IsThemeSystem);
        Assert.False(vm.IsThemeLight);
    }

    [Fact]
    public void Fullscreen_is_toggled_by_command()
    {
        var vm = new MainViewModel();

        vm.ToggleFullscreenCommand.Execute(null);
        Assert.True(vm.Fullscreen);
        vm.ToggleFullscreenCommand.Execute(null);

        Assert.False(vm.Fullscreen);
    }

    [Fact]
    public void The_settings_the_window_starts_with_are_applied()
    {
        var display = new DisplaySettings(FontSizeStep.Large, ThemeChoice.Dark, true, false, false, false, ["average"]);

        var vm = new MainViewModel(display);

        Assert.Equal(FontSizeStep.Large, vm.FontSize);
        Assert.Equal(ThemeChoice.Dark, vm.Theme);
        Assert.True(vm.Fullscreen);
        Assert.False(vm.ShowLeftStatistics);
        Assert.False(vm.ShowRightStatistics);
        Assert.False(vm.ShowScoreTable);
        Assert.False(vm.ShowFooter);
        Assert.Equal(100 - 100, vm.Layout.LeftWeight + vm.Layout.TableWeight + vm.Layout.RightWeight);
    }

    [Fact]
    public void A_change_that_belongs_to_the_settings_is_reported_with_the_settings_as_they_are_now()
    {
        var saved = new List<DisplaySettings>();
        var vm = new MainViewModel(new DisplaySettings(StatisticKeys: ["average", "tons"]), saved.Add);

        vm.ShowScoreTable = false;
        vm.Theme = ThemeChoice.Light;
        vm.FontSize = FontSizeStep.Small;
        vm.Fullscreen = true;
        vm.ShowFooter = false;

        Assert.Equal(5, saved.Count);
        var last = saved[^1];
        Assert.False(last.ShowScoreTable);
        Assert.Equal(ThemeChoice.Light, last.Theme);
        Assert.Equal(FontSizeStep.Small, last.FontSize);
        Assert.True(last.Fullscreen);
        Assert.False(last.ShowSyncStatus);
        Assert.True(last.ShowStatistics);
        Assert.Equal<string>(["average", "tons"], last.StatisticKeys!);
    }

    [Fact]
    public void The_debug_status_line_is_off_by_default_independent_of_the_footer_and_saved()
    {
        var saved = new List<DisplaySettings>();
        var vm = new MainViewModel(null, saved.Add);

        Assert.True(vm.ShowFooter);
        Assert.False(vm.ShowDebugStatus);
        Assert.False(vm.ShowStatusText);
        Assert.False(vm.ShowStatusRow);

        vm.ShowDebugStatus = true;

        Assert.True(vm.ShowStatusText);
        Assert.True(vm.ShowStatusRow);
        Assert.True(saved[^1].ShowDebugStatus);

        vm.ShowFooter = false;

        Assert.True(vm.ShowStatusRow);
        Assert.True(new MainViewModel(saved[^1]).ShowDebugStatus);
    }

    [Fact]
    public void Hiding_the_header_or_the_remaining_row_is_not_a_setting()
    {
        var saved = new List<DisplaySettings>();
        var vm = new MainViewModel(null, saved.Add);

        vm.ShowHeader = false;
        vm.ShowRemainingRow = false;

        Assert.DoesNotContain(saved, s => !s.ShowStatistics);
        Assert.False(vm.ShowHeader);
    }

    [Fact]
    public void Statistics_are_one_setting_for_both_sides()
    {
        var saved = new List<DisplaySettings>();
        var vm = new MainViewModel(null, saved.Add);

        vm.ShowLeftStatistics = false;
        Assert.True(saved[^1].ShowStatistics);
        vm.ShowRightStatistics = false;

        Assert.False(saved[^1].ShowStatistics);
    }

    [Fact]
    public void The_status_text_can_be_set()
    {
        var vm = new MainViewModel();
        var raised = false;
        vm.PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(MainViewModel.StatusText);

        vm.StatusText = "Offline";

        Assert.True(raised);
        Assert.Equal("Offline", vm.StatusText);
    }
}
