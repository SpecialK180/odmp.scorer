using System.Net;
using System.Net.Http;
using System.Windows.Controls;
using System.Windows.Threading;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;
using OdmpScore.Wpf.Views;

namespace OdmpScore.Wpf.Tests;

/// <summary>The game history: finished matches from <c>history\</c>, their legs (winner, darts, finish) and the visits of a leg.</summary>
public sealed class HistoryTests : IDisposable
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

    private AppServices Services()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        return services;
    }

    // First to two legs, start score 40: Erika wins leg 1 with one dart, Max leg 2 after a miss with two darts, Erika leg 3.
    private static void PlayMatch(AppServices services)
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var rules = GameRules.FromFirstTo(2, startScore: 40).Value!;
        var vm = new MatchViewModel(services, MatchSession.Create(rules, sides, true, services.Clock, services.Ids).Value!, new MatchMetadata());
        vm.Start(0);
        vm.CheckoutRemaining(1);
        vm.Submit(); // Game Shot: OK
        vm.EnterValue(0);
        vm.EnterValue(0);
        vm.CheckoutRemaining(2);
        vm.Submit();
        vm.CheckoutRemaining(3);
        Assert.True(vm.IsFinished);
        vm.Dispose();
    }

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

    [Fact]
    public void Without_finished_matches_the_history_is_empty_and_shows_no_match()
    {
        var services = Services();

        var vm = new HistoryViewModel(services.History, services.Clock);

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasDetail);
        Assert.Null(vm.SelectedMatch);
        Assert.Empty(vm.Legs);
        Assert.Empty(vm.VisitRows);
    }

    [Fact]
    public void A_finished_match_is_listed_with_players_legs_and_winner()
    {
        var services = Services();
        PlayMatch(services);

        var vm = new HistoryViewModel(services.History, services.Clock);

        var row = Assert.Single(vm.Matches);
        Assert.Equal("Jane Doe – John Smith", row.Players);
        Assert.Equal("2 : 1", row.Score);
        Assert.Equal(string.Empty, row.Winner);
        Assert.Same(row, vm.SelectedMatch);
        Assert.True(vm.HasDetail);
        Assert.Contains("2 : 1", vm.Headline, StringComparison.Ordinal);
    }

    [Fact]
    public void The_legs_of_the_open_match_show_winner_darts_and_finish()
    {
        var services = Services();
        PlayMatch(services);

        var vm = new HistoryViewModel(services.History, services.Clock);

        Assert.Equal(3, vm.Legs.Count);
        Assert.Equal("Jane Doe", vm.Legs[0].Winner);
        Assert.Equal("1 / 0", vm.Legs[0].Darts);
        Assert.Equal("40", vm.Legs[0].Finish);
        Assert.Equal("John Smith", vm.Legs[1].Winner);
        Assert.Equal("3 / 5", vm.Legs[1].Darts);
        Assert.Equal("Jane Doe", vm.Legs[2].Winner);
        Assert.Equal("3 / 0", vm.Legs[2].Darts);
        Assert.Same(vm.Legs[0], vm.SelectedLeg);
    }

    [Fact]
    public void Choosing_a_leg_shows_every_visit_with_the_darts_used_so_far()
    {
        var services = Services();
        PlayMatch(services);
        var vm = new HistoryViewModel(services.History, services.Clock);

        vm.SelectedLeg = vm.Legs[1];

        Assert.Equal(2, vm.VisitRows.Count);
        var first = vm.VisitRows[0];
        Assert.Equal(1, first.Round);
        Assert.Equal<string>(["0", "0"], [.. first.Cells.Select(c => c.Score)]);
        Assert.Equal<string>(["40", "40"], [.. first.Cells.Select(c => c.ToGo)]);
        var second = vm.VisitRows[1];
        Assert.Equal("40 ✓", second.Cells[1].Score);
        Assert.Equal("0", second.Cells[1].ToGo);
        Assert.Equal("5", second.Cells[1].Darts);
        Assert.Equal(string.Empty, second.Cells[0].Score);
        Assert.Contains("John Smith", vm.LegInfo, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_leg_has_a_cell_per_side_with_the_winner_the_starter_and_what_is_left()
    {
        var services = Services();
        PlayMatch(services);

        var vm = new HistoryViewModel(services.History, services.Clock);

        // Leg 1: Erika began and won with 1 dart (finish 40); Max did not throw. Leg 2: Max won with 5 darts, Erika threw 3 and has 40 left.
        var first = vm.Legs[0].Cells;
        Assert.Equal<string>(["1", "0"], [.. first.Select(c => c.Darts)]);
        Assert.Equal<bool>([true, false], [.. first.Select(c => c.IsWinner)]);
        Assert.Equal<bool>([true, false], [.. first.Select(c => c.IsStarter)]);
        Assert.Equal("Checkout 40", first[0].Detail);
        Assert.Equal(string.Empty, first[1].Detail);

        var second = vm.Legs[1].Cells;
        Assert.Equal<bool>([false, true], [.. second.Select(c => c.IsWinner)]);
        Assert.Equal<bool>([false, true], [.. second.Select(c => c.IsStarter)]);
        Assert.Equal("Left 40", second[0].Detail);
        Assert.Equal("Checkout 40", second[1].Detail);
    }

    [Fact]
    public void A_match_shows_its_statistics_and_its_legs_on_one_page()
    {
        var services = Services();
        PlayMatch(services);

        var vm = new HistoryViewModel(services.History, services.Clock);

        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. vm.Names]);
        Assert.NotEmpty(vm.Stats);
        Assert.All(vm.Stats, row => Assert.Equal(2, row.Values.Count));
        Assert.False(vm.HasPlayerStats);
        Assert.Equal(3, vm.Legs.Count);
        Assert.Same(vm.Legs[0], vm.SelectedLeg);
    }

    [Fact]
    public void The_window_has_statistics_legs_and_visits_in_one_scrolling_page()
    {
        var services = Services();
        PlayMatch(services);

        Sta(() =>
        {
            var vm = new HistoryViewModel(services.History, services.Clock);
            var window = new HistoryWindow(vm);
            Pump();

            Assert.IsType<System.Windows.Controls.ScrollViewer>(window.FindName("PageScroll"));
            Assert.True(((ItemsControl)window.FindName("StatList")).Items.Count > 0);
            Assert.Equal(3, ((ListBox)window.FindName("LegList")).Items.Count);
            Assert.Single(((ItemsControl)window.FindName("VisitList")).Items);
        });
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_reported_and_the_others_stay_listed()
    {
        var services = Services();
        PlayMatch(services);
        File.WriteAllText(Path.Combine(services.Paths.HistoryDirectory, "20200101T000000_" + Guid.NewGuid().ToString("D") + ".json"), "{ not json");

        var vm = new HistoryViewModel(services.History, services.Clock);

        Assert.Single(vm.Matches);
        Assert.True(vm.HasProblem);
        Assert.Contains("1", vm.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Refreshing_picks_up_a_match_that_ended_meanwhile_and_keeps_the_choice()
    {
        var services = Services();
        var vm = new HistoryViewModel(services.History, services.Clock);
        Assert.True(vm.IsEmpty);

        PlayMatch(services);
        vm.RefreshCommand.Execute(null);

        Assert.Single(vm.Matches);
        Assert.True(vm.HasDetail);
        var chosen = vm.SelectedMatch;
        vm.RefreshCommand.Execute(null);
        Assert.Equal(chosen!.MatchId, vm.SelectedMatch!.MatchId);
    }

    [Fact]
    public void The_menu_command_opens_the_history_only_when_the_program_gave_a_way()
    {
        var opened = 0;

        Assert.False(new MainViewModel().OpenHistoryCommand.CanExecute(null));
        var vm = new MainViewModel { OpenHistory = () => opened++ };

        Assert.True(vm.OpenHistoryCommand.CanExecute(null));
        vm.OpenHistoryCommand.Execute(null);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void The_window_shows_the_matches_the_legs_and_the_visits_of_the_chosen_leg()
    {
        var services = Services();
        PlayMatch(services);

        Sta(() =>
        {
            var vm = new HistoryViewModel(services.History, services.Clock);
            var window = new HistoryWindow(vm);
            Pump();

            Assert.Single(((ListBox)window.FindName("MatchList")).Items);
            Assert.Equal(3, ((ListBox)window.FindName("LegList")).Items.Count);
            Assert.Single(((ItemsControl)window.FindName("VisitList")).Items);

            vm.SelectedLeg = vm.Legs[1];
            Pump();

            Assert.Equal(2, ((ItemsControl)window.FindName("VisitList")).Items.Count);
            Assert.False(((TextBlock)window.FindName("EmptyText")).IsVisible);
        });
    }

    [Fact]
    public void The_empty_window_says_there_are_no_matches_yet()
    {
        var services = Services();

        Sta(() =>
        {
            var window = new HistoryWindow(new HistoryViewModel(services.History, services.Clock));
            Pump();

            Assert.Equal(System.Windows.Visibility.Visible, ((TextBlock)window.FindName("EmptyText")).Visibility);
            Assert.Equal(System.Windows.Visibility.Collapsed, ((System.Windows.FrameworkElement)window.FindName("DetailPanel")).Visibility);
        });
    }
}
