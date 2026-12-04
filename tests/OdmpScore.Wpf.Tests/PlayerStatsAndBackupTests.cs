using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.ViewModels;
using OdmpScore.Wpf.Views;

namespace OdmpScore.Wpf.Tests;

/// <summary>The statistics of the players over the history, and the menu items that save and restore a backup.</summary>
public sealed class PlayerStatsAndBackupTests : IDisposable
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

    private AppServices Services(string name = "board")
    {
        var services = AppComposition.Create(new StoragePaths(Path.Combine(_dir, name)), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        return services;
    }

    // First to one leg, start score 101: the starter (side 0) scores 60, the other 45, the starter checks out 41 with two darts.
    private static void PlayMatch(AppServices services, string first, string second)
    {
        var sides = new[] { Side.Human(first).Value!, Side.Human(second).Value! };
        var rules = GameRules.FromFirstTo(1, startScore: 101).Value!;
        var vm = new MatchViewModel(services, MatchSession.Create(rules, sides, true, services.Clock, services.Ids).Value!, new MatchMetadata());
        vm.Start(0);
        vm.EnterValue(60);
        vm.EnterValue(45);
        vm.CheckoutRemaining(2);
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

    [Fact]
    public void The_window_shows_a_column_per_figure_and_the_empty_note_only_without_players()
    {
        var empty = Services("e");
        var full = Services("f");
        PlayMatch(full, "Jane Doe", "John Smith");

        Sta(() =>
        {
            var window = new PlayerStatsWindow(new PlayerStatsViewModel(empty.History, empty.Clock));
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            Assert.Equal(23, ((DataGrid)window.FindName("Table")).Columns.Count);
            Assert.Equal(Visibility.Visible, ((TextBlock)window.FindName("EmptyText")).Visibility);

            var filled = new PlayerStatsWindow(new PlayerStatsViewModel(full.History, full.Clock));
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            Assert.Equal(Visibility.Collapsed, ((TextBlock)filled.FindName("EmptyText")).Visibility);
            Assert.Equal(2, ((DataGrid)filled.FindName("Table")).Items.Count);
        });
    }

    [Fact]
    public void Without_finished_matches_there_are_no_players()
    {
        var services = Services();

        var vm = new PlayerStatsViewModel(services.History, services.Clock);

        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public void Every_player_of_the_history_gets_a_row_with_formatted_figures()
    {
        var services = Services();
        PlayMatch(services, "Jane Doe", "John Smith");
        PlayMatch(services, "Jane Doe", "John Smith");

        var vm = new PlayerStatsViewModel(services.History, services.Clock);

        Assert.False(vm.IsEmpty);
        Assert.Equal(2, vm.Rows.Count);
        var erika = vm.Rows.Single(r => r.Name == "Jane Doe");
        Assert.Equal((2, 2, 0), (erika.Matches, erika.Wins, erika.Losses));
        Assert.Equal("2 : 0", erika.LegsText);
        Assert.Equal("100", erika.WinPercentText);
        Assert.Equal("41", erika.HighFinishText);
        Assert.Equal(60, erika.HighVisit);
        Assert.NotEqual("–", erika.AverageText);
        Assert.Equal("–", erika.BestLegText);
        Assert.Contains("2", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Filters_and_grouping_change_the_rows_and_the_csv_follows_them()
    {
        var services = Services();
        PlayMatch(services, "Jane Doe", "John Smith");
        PlayMatch(services, "Jane Doe", "Max Muster");
        var vm = new PlayerStatsViewModel(services.History, services.Clock);
        Assert.Equal(3, vm.Rows.Count);

        Assert.Equal(["Jane Doe", "John Smith", "Max Muster"], vm.PlayerNames);

        vm.OpponentFilter = "Max*";
        Assert.Equal(["Jane Doe"], vm.Rows.Select(r => r.Name));
        Assert.Equal(1, vm.Rows[0].Matches);

        vm.OpponentFilter = string.Empty;
        vm.Kind = PlayerMatchKind.Doubles;
        Assert.True(vm.IsEmpty);
        vm.Kind = PlayerMatchKind.Singles;
        Assert.Equal(3, vm.Rows.Count);
        vm.Kind = PlayerMatchKind.All;

        vm.StartScoreText = "501";
        Assert.True(vm.IsEmpty);
        vm.StartScoreText = "101";
        Assert.Equal(3, vm.Rows.Count);

        vm.Grouping = PlayerGrouping.Year;
        Assert.True(vm.IsGrouped);
        Assert.All(vm.Rows, r => Assert.Equal(DateTime.Now.Year.ToString(System.Globalization.CultureInfo.CurrentCulture), r.PeriodText));

        var lines = vm.BuildCsv().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Equal(23, lines[0].Split(';').Length);
        Assert.Contains("Jane Doe", lines[1]);
    }

    [Fact]
    public void A_row_can_be_drilled_down_to_its_matches()
    {
        var services = Services();
        PlayMatch(services, "Jane Doe", "John Smith");
        PlayMatch(services, "Max Muster", "Jane Doe");
        var vm = new PlayerStatsViewModel(services.History, services.Clock);
        var jane = vm.Rows.Single(r => r.Name == "Jane Doe");

        var drill = vm.DrillDown(jane);

        Assert.Equal(2, drill.Rows.Count);
        Assert.False(drill.ShowBoard);
        Assert.Equal(["Max Muster", "John Smith"], drill.Rows.Select(r => r.Opponent).Order(StringComparer.Ordinal).Reverse());
        Assert.All(drill.Rows, r => Assert.Equal(101, r.StartScore));
        Assert.Contains(drill.Rows, r => r.LegsText == "1 : 0" && r.HighVisit == 60);
        Assert.Contains(drill.Rows, r => r.LegsText == "0 : 1" && r.HighVisit == 45);

        var detail = drill.OpenMatch(drill.Rows[0]);
        Assert.NotNull(detail);
        Assert.False(detail.ShowList);
        Assert.Single(detail.Matches);
        Assert.True(detail.HasDetail);
        Assert.Single(detail.Legs);
        Assert.NotEmpty(detail.Stats);
        Assert.NotEmpty(detail.VisitRows);

        vm.OpponentFilter = "John*";
        Assert.Single(vm.DrillDown(vm.Rows.Single(r => r.Name == "Jane Doe")).Rows);

        Sta(() =>
        {
            var window = new PlayerMatchesWindow(drill);
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            Assert.Equal(2, ((DataGrid)window.FindName("Table")).Items.Count);

            var page = new HistoryWindow(detail);
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            Assert.Equal(Visibility.Collapsed, ((UIElement)page.FindName("ListPanel")).Visibility);
            Assert.Equal(Visibility.Visible, ((UIElement)page.FindName("DetailPanel")).Visibility);
        });
    }

    [Fact]
    public void The_period_hides_matches_that_are_too_old()
    {
        var services = Services();
        PlayMatch(services, "Jane Doe", "John Smith");
        var vm = new PlayerStatsViewModel(services.History, services.Clock);
        Assert.Equal(2, vm.Rows.Count);

        // Every period contains the match just played (the clock of the program is the real one).
        vm.Days = 30;
        Assert.Equal(2, vm.Rows.Count);
        vm.Days = 365;
        Assert.Equal(2, vm.Rows.Count);
        vm.Days = 0;
        Assert.Equal(2, vm.PeriodChoices.Count(c => c.Value is 30 or 365));
    }

    [Fact]
    public void The_statistics_cover_all_boards_of_the_shared_folder_and_can_be_limited_to_one()
    {
        var shared = Path.Combine(_dir, "shared");
        var a = Services("a");
        var b = Services("b");
        PlayMatch(a, "Jane Doe", "John Smith");
        PlayMatch(b, "Jane Doe", "Max Muster");
        new SharedHistory(() => shared, () => "Board A").PublishAll(a.History);
        var ofB = new SharedHistory(() => shared, () => "Board B");
        ofB.PublishAll(b.History);

        var vm = new PlayerStatsViewModel(b.History, b.Clock, ofB, "Board B");

        Assert.Equal(2, vm.Rows.Single(r => r.Name == "Jane Doe").Matches);
        Assert.Equal(3, vm.Rows.Count);
        Assert.True(vm.HasBoardChoice);
        Assert.Equal(["", "Board A", "Board B"], vm.BoardChoices.Select(c => c.Value));

        vm.Board = "Board A";
        Assert.Equal(1, vm.Rows.Single(r => r.Name == "Jane Doe").Matches);
        Assert.DoesNotContain(vm.Rows, r => r.Name == "Max Muster");
        Assert.False(vm.SharedUnreachable);
    }

    [Fact]
    public void A_unreachable_shared_folder_leaves_the_matches_of_this_board_and_says_so()
    {
        var a = Services("a");
        PlayMatch(a, "Jane Doe", "John Smith");
        var missing = new SharedHistory(() => Path.Combine(_dir, "nowhere"), () => "Board A");

        var vm = new PlayerStatsViewModel(a.History, a.Clock, missing, "Board A");

        Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.SharedUnreachable);
        Assert.False(vm.HasBoardChoice);
    }

    [Fact]
    public async Task RefreshAsync_reads_the_history_in_the_background_and_then_shows_it()
    {
        var a = Services("a");
        PlayMatch(a, "Jane Doe", "John Smith");
        var vm = new PlayerStatsViewModel(a.History, a.Clock, loadNow: false);
        Assert.True(vm.IsEmpty);

        await vm.RefreshAsync();

        Assert.Equal(2, vm.Rows.Count);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public void A_board_that_shares_its_device_name_with_another_says_so()
    {
        var shared = Path.Combine(_dir, "shared");
        var a = Services("a");
        var b = Services("b");
        PlayMatch(a, "Jane Doe", "John Smith");
        PlayMatch(b, "Jane Doe", "Max Muster");
        new SharedHistory(() => shared, () => "Board 1", "id-a").PublishAll(a.History);
        var ofB = new SharedHistory(() => shared, () => "Board 1", "id-b");
        ofB.PublishAll(b.History);

        var vm = new PlayerStatsViewModel(b.History, b.Clock, ofB, "Board 1");

        Assert.True(vm.HasSharedProblem);
        Assert.Contains("Board 1", vm.SharedProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_backup_made_through_the_menu_can_be_restored_on_another_board()
    {
        var source = Services("a");
        PlayMatch(source, "Jane Doe", "John Smith");
        var zip = Path.Combine(_dir, "backup.zip");
        var messages = new List<string>();
        string? suggested = null;

        var create = new BackupActions(source, name => { suggested = name; return zip; }, () => null, () => true, messages.Add);
        Assert.True(create.Create());

        Assert.EndsWith(".zip", suggested, StringComparison.Ordinal);
        Assert.True(File.Exists(zip));
        Assert.Contains(zip, Assert.Single(messages), StringComparison.Ordinal);

        var target = Services("b");
        var restore = new BackupActions(target, _ => null, () => zip, () => true, messages.Add);
        Assert.True(restore.Restore());

        Assert.Single(target.History.List());
        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public void Cancelling_a_dialog_or_the_question_changes_nothing()
    {
        var source = Services("a");
        PlayMatch(source, "Jane Doe", "John Smith");
        var zip = Path.Combine(_dir, "backup.zip");
        Assert.True(new BackupActions(source, _ => zip, () => null, () => true, _ => { }).Create());

        var target = Services("b");
        var messages = new List<string>();
        Assert.False(new BackupActions(target, _ => null, () => null, () => true, messages.Add).Restore());
        Assert.False(new BackupActions(target, _ => null, () => zip, () => false, messages.Add).Restore());
        Assert.False(new BackupActions(target, _ => null, () => null, () => true, messages.Add).Create());

        Assert.Empty(target.History.List());
        Assert.Empty(messages);
    }

    [Fact]
    public void A_file_that_is_no_backup_is_reported_in_german()
    {
        var target = Services("b");
        var file = Path.Combine(_dir, "irgendwas.zip");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(file, "not a zip");
        var messages = new List<string>();

        Assert.False(new BackupActions(target, _ => null, () => file, () => true, messages.Add).Restore());

        Assert.Single(messages);
        Assert.DoesNotContain("!Backup", messages[0], StringComparison.Ordinal);
    }
}
