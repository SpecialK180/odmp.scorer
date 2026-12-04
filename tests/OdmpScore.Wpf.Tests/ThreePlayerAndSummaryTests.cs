using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>The view with three players (legs under the names, short statistics) and the summary of a finished match.</summary>
public sealed class ThreePlayerAndSummaryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    // Start score 40, so that one checkout ends a leg.
    private MatchViewModel NewMatch(int sides = 2, int firstTo = 1, int? sets = null, bool start = true)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var people = Enumerable.Range(1, sides).Select(i => Side.Human(i switch { 1 => "Jane Doe", 2 => "John Smith", _ => "Sam Spade" }).Value!).ToArray();
        var rules = GameRules.FromFirstTo(firstTo, startScore: 40, setsToWin: sets).Value!;
        var vm = new MatchViewModel(services, MatchSession.Create(rules, people, true, services.Clock, services.Ids).Value!, new MatchMetadata());
        _disposables.Add(vm);
        if (start)
        {
            vm.Start(0);
        }

        return vm;
    }

    // --- Three players ---

    [Fact]
    public void Under_every_name_the_legs_won_are_shown()
    {
        var vm = NewMatch(sides: 3, firstTo: 2);
        Assert.Equal<string>(["Legs 0", "Legs 0", "Legs 0"], [.. vm.SideScoreTexts]);

        vm.CheckoutRemaining(1);

        Assert.Equal<string>(["Legs 1", "Legs 0", "Legs 0"], [.. vm.SideScoreTexts]);
    }

    [Fact]
    public void With_sets_the_sets_and_the_legs_of_the_set_are_shown_under_the_names()
    {
        var vm = NewMatch(sides: 3, firstTo: 2, sets: 2);
        vm.CheckoutRemaining(1);

        Assert.Equal<string>(["Sets 0 · Legs 1", "Sets 0 · Legs 0", "Sets 0 · Legs 0"], [.. vm.SideScoreTexts]);
    }

    [Fact]
    public void Under_the_remaining_scores_two_small_lines_show_average_first_nine_best_leg_and_high_out()
    {
        var vm = NewMatch(sides: 3, firstTo: 2);

        Assert.All(vm.RemainingCells, c => Assert.Equal("Avg: – · F9: –", c.MiniLine1));
        Assert.All(vm.RemainingCells, c => Assert.Equal("Best Leg – · High Out –", c.MiniLine2));
        Assert.Equal<bool>([true, false, false], [.. vm.RemainingCells.Select(c => c.IsStarter)]);

        vm.EnterValue(0);
        vm.EnterValue(0);
        vm.EnterValue(0);
        vm.CheckoutRemaining(1);

        Assert.StartsWith("Avg: ", vm.RemainingCells[0].MiniLine1, StringComparison.Ordinal);
        Assert.DoesNotContain("–", vm.RemainingCells[0].MiniLine1, StringComparison.Ordinal);
        Assert.Equal("Best Leg 4 · High Out 40", vm.RemainingCells[0].MiniLine2);
        var zero = 0d.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal($"Avg: {zero} · F9: {zero}", vm.RemainingCells[1].MiniLine1);
        Assert.Equal("Best Leg – · High Out –", vm.RemainingCells[1].MiniLine2);
    }

    [Fact]
    public void With_two_players_the_remaining_cards_have_no_statistics_lines()
    {
        var vm = NewMatch(sides: 2, firstTo: 2);

        Assert.All(vm.RemainingCells, c => Assert.Equal(string.Empty, c.MiniLine1));
        Assert.All(vm.RemainingCells, c => Assert.False(c.IsStarter));
    }

    [Fact]
    public void The_main_view_model_gives_three_players_small_lines_instead_of_the_side_columns()
    {
        var main = new MainViewModel();
        Assert.True(main.ShowLeftZone);
        Assert.True(main.ShowRightZone);
        Assert.False(main.ShowMiniStats);
        Assert.False(main.ShowSideScores);

        var vm = NewMatch(sides: 3, firstTo: 2);
        main.SetMatch(vm);
        vm.CheckoutRemaining(1);

        Assert.False(main.ShowLeftZone);
        Assert.False(main.ShowRightZone);
        Assert.True(main.ShowMiniStats);
        Assert.True(main.ShowSideScores);
        Assert.Equal("Legs 1", main.LeftScoreLine);
        Assert.Equal("Legs 0", main.RightScoreLine);
        Assert.Equal("Legs 0", main.ThirdScoreLine);

        main.ShowLeftStatistics = false;
        Assert.True(main.ShowMiniStats);
        main.ShowRightStatistics = false;
        Assert.False(main.ShowMiniStats);
    }

    // --- The summary ---

    [Fact]
    public void A_running_match_has_no_summary()
    {
        var vm = NewMatch();

        Assert.Null(vm.Summary);
        Assert.False(vm.IsSummaryVisible);
        Assert.True(vm.IsTableVisible);
        Assert.False(vm.ToggleSummary());
    }

    [Fact]
    public void When_the_match_ends_the_summary_shows_the_result_the_statistics_and_the_legs()
    {
        var vm = NewMatch();

        vm.CheckoutRemaining(1);
        vm.Submit(); // Game Shot: OK

        Assert.True(vm.IsFinished);
        Assert.True(vm.IsSummaryVisible);
        var summary = vm.Summary!;
        Assert.Equal("Won by Jane Doe · 1 : 0", summary.Headline);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. summary.Names]);
        Assert.Equal(StatisticsCatalog.Keys.Count - 1, summary.Stats.Count); // no sets in this match
        Assert.All(summary.Stats, row => Assert.Equal(2, row.Values.Count));
        Assert.Contains(summary.Stats, r => r.Label == "Checkouts" && r.Values[0] == "1" && r.Values[1] == "0");

        var leg = Assert.Single(summary.Legs);
        Assert.Equal("Leg 1", leg.Title);
        Assert.Equal("Jane Doe", leg.Starter);
        Assert.Equal("Jane Doe", leg.Winner);
        Assert.Equal("1 / 0", leg.Darts);
        Assert.Equal("40", leg.Finish);
        Assert.Equal("Darts (Jane Doe / John Smith)", summary.DartsHeader);
    }

    [Fact]
    public void Every_leg_is_listed_with_its_darts_and_finish_also_with_sets()
    {
        var vm = NewMatch(firstTo: 1, sets: 2);
        vm.CheckoutRemaining(1);
        vm.Submit(); // Game Shot: OK
        vm.EnterValue(0);
        vm.CheckoutRemaining(1);

        var summary = vm.Summary!;
        Assert.Equal(2, summary.Legs.Count);
        Assert.Equal<string>(["Set 1 · Leg 1", "Set 2 · Leg 1"], [.. summary.Legs.Select(l => l.Title)]);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. summary.Legs.Select(l => l.Starter)]);
        Assert.Equal<string>(["Jane Doe", "Jane Doe"], [.. summary.Legs.Select(l => l.Winner)]);
        Assert.Equal<string>(["1 / 0", "1 / 3"], [.. summary.Legs.Select(l => l.Darts)]);
        Assert.Equal("Won by Jane Doe · 2 : 0", summary.Headline);
    }

    [Fact]
    public void A_match_ended_by_hand_says_so_and_a_leg_without_a_finish_says_why()
    {
        var vm = NewMatch(firstTo: 3);
        vm.EnterValue(0);
        vm.RequestEndMatch();
        vm.Choose(4); // Abandoned (2 sides: 1 and 2 win, 3 draw, 4 abandoned)

        var summary = vm.Summary!;
        Assert.Equal("Abandoned · 0 : 0", summary.Headline);
        Assert.Equal("Abandoned", Assert.Single(summary.Legs).Finish);
        Assert.Equal("–", summary.Legs[0].Winner);
    }

    [Fact]
    public void The_operator_can_switch_between_summary_and_table_and_a_leg_row_opens_the_leg()
    {
        var vm = NewMatch(firstTo: 2);
        vm.CheckoutRemaining(1);
        vm.Submit(); // Game Shot: OK
        vm.EnterValue(0);
        vm.CheckoutRemaining(1);
        vm.Submit(); // Game Shot: OK
        Assert.True(vm.IsSummaryVisible);
        Assert.False(vm.IsSummaryToggleVisible);

        Assert.True(vm.ToggleSummary());
        Assert.False(vm.IsSummaryVisible);
        Assert.True(vm.IsSummaryToggleVisible);
        Assert.True(vm.IsTableVisible);

        Assert.True(vm.ToggleSummary());
        Assert.True(vm.ShowLeg(1));
        Assert.False(vm.IsSummaryVisible);
        Assert.Equal(2, vm.ShownLegNumber);
        Assert.True(vm.HasCursor);

        Assert.False(vm.ShowLeg(7));
    }

    [Fact]
    public void Taking_the_end_of_the_match_back_closes_the_summary()
    {
        var vm = NewMatch();
        vm.CheckoutRemaining(1);
        vm.Submit(); // Game Shot: OK
        Assert.True(vm.IsSummaryVisible);

        Assert.True(vm.Undo());

        Assert.False(vm.IsFinished);
        Assert.Null(vm.Summary);
        Assert.False(vm.IsSummaryVisible);
    }

    // --- The window ---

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

    private static FrameworkElement? Find(DependencyObject parent, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: var n } element && n == name)
            {
                return element;
            }

            if (Find(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    [Fact]
    public void The_window_shows_the_legs_under_three_names()
    {
        var main = new MainViewModel();
        var vm = NewMatch(sides: 3, firstTo: 2);
        Sta(() =>
        {
            var window = new MainWindow(main);
            window.Show();
            Pump();
            var left = (System.Windows.Controls.TextBlock)window.FindName("LeftLegs");
            Assert.Equal(Visibility.Collapsed, left.Visibility);

            main.SetMatch(vm);
            vm.CheckoutRemaining(1);
            Pump();
            window.UpdateLayout();

            Assert.Equal(Visibility.Visible, left.Visibility);
            Assert.Equal("Legs 1", left.Text);
            Assert.Equal("Legs 0", ((System.Windows.Controls.TextBlock)window.FindName("RightLegs")).Text);
            Assert.Equal("Legs 0", ((System.Windows.Controls.TextBlock)window.FindName("ThirdLegs")).Text);
            window.Close();
        });
    }

    [Fact]
    public void The_window_shows_the_summary_when_the_match_ends_and_the_table_on_request()
    {
        var main = new MainViewModel();
        var vm = NewMatch();
        Sta(() =>
        {
            var window = new MainWindow(main);
            window.Show();
            main.SetMatch(vm);
            Pump();
            var content = (System.Windows.Controls.ContentControl)window.FindName("MatchContent");
            window.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, Find(content, "SummaryPanel")!.Visibility);
            Assert.Equal(Visibility.Collapsed, Find(content, "SummaryToggle")!.Visibility);

            vm.CheckoutRemaining(1);
            vm.Submit(); // Game Shot: OK
            Pump();
            window.UpdateLayout();

            Assert.Equal(Visibility.Visible, Find(content, "SummaryPanel")!.Visibility);
            Assert.Equal(Visibility.Collapsed, Find(content, "SummaryToggle")!.Visibility);
            Assert.Single(((System.Windows.Controls.ItemsControl)Find(content, "SummaryLegs")!).Items);
            Assert.Equal(StatisticsCatalog.Keys.Count - 1, ((System.Windows.Controls.ItemsControl)Find(content, "SummaryStats")!).Items.Count);

            vm.ToggleSummary();
            Pump();
            window.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, Find(content, "SummaryPanel")!.Visibility);
            Assert.Equal(Visibility.Visible, Find(content, "SummaryToggle")!.Visibility);
            window.Close();
        });
    }
}
