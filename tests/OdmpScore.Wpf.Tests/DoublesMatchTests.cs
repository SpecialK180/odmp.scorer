using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>A doubles match on screen: the question who throws first for each team, the thrower under "On throw", the panels per player.</summary>
public sealed class DoublesMatchTests : IDisposable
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

    private MatchViewModel Match(bool recordThrowers, int startScore = 301, bool started = true)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        Side[] sides = [Side.Team("Jane Doe", "Jack Sample").Value!, Side.Team("John Smith", "Lena Test").Value!];
        var session = MatchSession.Create(GameRules.FromBestOf(3, startScore: startScore).Value!, sides, true, services.Clock, services.Ids, recordThrowers).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata());
        _disposables.Add(vm);
        if (started)
        {
            vm.Start(0);
        }

        return vm;
    }

    private static void Enter(MatchViewModel vm, string text)
    {
        vm.InputText = text;
        Assert.True(vm.Submit());
    }

    [Fact]
    public void The_sides_are_shown_by_both_names()
    {
        var vm = Match(recordThrowers: true, started: false);

        Assert.Equal<string>(["Jane Doe / Jack Sample", "John Smith / Lena Test"], vm.PlayerNames);
        Assert.Equal<string>(["Jane Doe / Jack Sample", "John Smith / Lena Test"], [.. vm.Decision!.Options.Select(o => o.Label)]);
    }

    [Fact]
    public void After_the_starter_the_first_thrower_of_every_team_is_asked_one_team_after_the_other()
    {
        var vm = Match(recordThrowers: true);

        var first = vm.Decision!;

        Assert.Equal(DecisionKind.Throwers, first.Kind);
        Assert.Equal("Who throws first for Jane Doe / Jack Sample?", first.Title);
        Assert.Equal<string>(["Jane Doe", "Jack Sample"], [.. first.Options.Select(o => o.Label)]);
        Assert.False(vm.CanEnterScores);

        vm.ChooseCommand.Execute(2);

        var second = vm.Decision!;
        Assert.Equal(DecisionKind.Throwers, second.Kind);
        Assert.Equal("Who throws first for John Smith / Lena Test?", second.Title);
        Assert.False(vm.CanEnterScores);

        vm.ChooseCommand.Execute(1);

        Assert.Null(vm.Decision);
        Assert.True(vm.CanEnterScores);
        Assert.Equal([1, 0], vm.Session.Snapshot.CurrentLeg!.ThrowerStarts);
    }

    [Fact]
    public void Entering_a_score_while_the_throwers_are_open_says_what_is_missing()
    {
        var vm = Match(recordThrowers: true);

        vm.InputText = "60";

        Assert.False(vm.Submit());
        Assert.Contains("who throws first", vm.Hint, StringComparison.Ordinal);
        Assert.False(vm.Bust());
    }

    [Fact]
    public void The_thrower_of_the_team_at_the_board_is_named_and_changes_with_every_visit()
    {
        var vm = Match(recordThrowers: true);
        vm.ChooseCommand.Execute(1);
        vm.ChooseCommand.Execute(2);

        Assert.Equal("Throwing: Jane Doe", vm.RemainingCells[0].Thrower);
        Assert.Equal(string.Empty, vm.RemainingCells[1].Thrower);

        Enter(vm, "60");

        Assert.Equal(string.Empty, vm.RemainingCells[0].Thrower);
        Assert.Equal("Throwing: Lena Test", vm.RemainingCells[1].Thrower);

        Enter(vm, "45");
        Assert.Equal("Throwing: Jack Sample", vm.RemainingCells[0].Thrower);
    }

    [Fact]
    public void Every_leg_asks_for_the_throwers_again()
    {
        var vm = Match(recordThrowers: true, startScore: 101);
        vm.ChooseCommand.Execute(1);
        vm.ChooseCommand.Execute(1);
        Enter(vm, "60");
        Enter(vm, "20");
        Enter(vm, "41");
        vm.ConfirmCheckout(2);
        vm.Submit(); // Game Shot: OK

        Assert.Equal(2, vm.Session.Snapshot.Legs.Count);
        Assert.Equal(DecisionKind.Throwers, vm.Decision!.Kind);
        Assert.False(vm.CanEnterScores);
    }

    [Fact]
    public void Without_recorded_throwers_nothing_is_asked_and_no_thrower_is_shown()
    {
        var vm = Match(recordThrowers: false);

        Assert.Null(vm.Decision);
        Assert.True(vm.CanEnterScores);
        Enter(vm, "60");
        Assert.All(vm.RemainingCells, c => Assert.Equal(string.Empty, c.Thrower));
    }

    [Fact]
    public void During_the_match_the_panels_show_the_team_even_with_recorded_throwers()
    {
        var vm = Match(recordThrowers: true);
        vm.ChooseCommand.Execute(1);
        vm.ChooseCommand.Execute(1);
        Enter(vm, "100");  // Erika
        Enter(vm, "26");   // Max
        Enter(vm, "60");   // Jonas

        var team = vm.Panels[0];

        Assert.False(team.HasPlayers);
        Assert.Equal("Jane Doe / Jack Sample", team.Name);
        Assert.Equal(80d, double.Parse(team.Lines.First(l => l.Key == "average").Value, System.Globalization.CultureInfo.CurrentCulture));
    }

    [Fact]
    public void The_summary_of_a_finished_match_shows_the_figures_per_player_when_the_throwers_were_recorded()
    {
        var vm = Match(recordThrowers: true);
        vm.ChooseCommand.Execute(1);
        vm.ChooseCommand.Execute(1);
        Enter(vm, "100");  // Erika
        Enter(vm, "26");   // Max
        Enter(vm, "60");   // Jonas
        vm.Session.EndMatch(MatchOutcome.Won(0));

        var summary = vm.Summary!;

        Assert.True(summary.HasPlayerStats);
        Assert.Equal<string>(["Jane Doe", "Jack Sample", "John Smith", "Lena Test"], summary.PlayerNames!);
        var average = summary.PlayerStats!.Single(r => r.Label == "Match Avg");
        Assert.Equal(4, average.Values.Count);
        Assert.Equal(100d, double.Parse(average.Values[0], System.Globalization.CultureInfo.CurrentCulture));
        Assert.Equal(60d, double.Parse(average.Values[1], System.Globalization.CultureInfo.CurrentCulture));
        // Only what is the player's own: nothing of the team's figures is repeated.        var shown = summary.PlayerStats!.Select(r => r.Label).ToList();        Assert.All(StatisticsCatalog.PlayerKeys, key => Assert.Contains(StatisticsCatalog.LabelOf(key), shown));        foreach (var teamKey in new[] { "sets_won", "legs_won", "best_leg", "worst_leg", "darts_per_won_leg", "winning_average", "keep_percent", "break_percent" })        {            Assert.DoesNotContain(StatisticsCatalog.LabelOf(teamKey), shown);        }
        // The figures per side stay as they were.
        Assert.Equal(2, summary.Names.Count);
    }

    [Fact]
    public void The_summary_of_a_doubles_match_without_recorded_throwers_has_no_figures_per_player()
    {
        var vm = Match(recordThrowers: false);
        Enter(vm, "100");
        vm.Session.EndMatch(MatchOutcome.Abandoned);

        Assert.False(vm.Summary!.HasPlayerStats);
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

    private static void Pump() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));

    private static System.Windows.FrameworkElement? Find(System.Windows.DependencyObject parent, string name)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.FrameworkElement { Name: var n } element && n == name)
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
    public void The_window_shows_the_statistics_of_the_team_during_the_match_and_names_the_thrower()
    {
        var main = new MainViewModel();
        var vm = Match(recordThrowers: true);
        vm.ChooseCommand.Execute(1);
        vm.ChooseCommand.Execute(1);
        Enter(vm, "60");
        Enter(vm, "45");
        Sta(() =>
        {
            var window = new MainWindow(main);
            window.Show();
            main.SetMatch(vm);
            Pump();
            window.UpdateLayout();

            Assert.NotEmpty(((System.Windows.Controls.ItemsControl)window.FindName("LeftStatistics")).Items);
            Assert.Null(window.FindName("LeftPlayerStatistics"));
            var thrower = (System.Windows.Controls.TextBlock)Find(window, "ThrowerText")!;
            Assert.Equal("Throwing: Jack Sample", thrower.Text);
            Assert.Equal(System.Windows.Visibility.Visible, thrower.Visibility);
            window.Close();
        });
    }

    [Theory]
    [InlineData(true, System.Windows.Visibility.Visible)]
    [InlineData(false, System.Windows.Visibility.Collapsed)]
    public void The_summary_window_shows_the_players_only_when_the_throwers_were_recorded(bool recordThrowers, System.Windows.Visibility expected)
    {
        var main = new MainViewModel();
        var vm = Match(recordThrowers: recordThrowers);
        if (recordThrowers)
        {
            vm.ChooseCommand.Execute(1);
            vm.ChooseCommand.Execute(1);
        }

        Enter(vm, "100");
        Enter(vm, "26");
        vm.Session.EndMatch(MatchOutcome.Won(0));
        Sta(() =>
        {
            var window = new MainWindow(main);
            window.Show();
            main.SetMatch(vm);
            Pump();
            window.UpdateLayout();

            var content = (System.Windows.Controls.ContentControl)window.FindName("MatchContent");
            Assert.Equal(expected, Find(content, "SummaryPlayers")!.Visibility);
            if (recordThrowers)
            {
                Assert.NotEmpty(((System.Windows.Controls.ItemsControl)Find(content, "SummaryPlayerStats")!).Items);
            }

            window.Close();
        });
    }
}
