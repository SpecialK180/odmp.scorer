using OdmpScore.Odmp;
using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class MatchViewModelTests : IDisposable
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

    private MatchViewModel Match(
        AppServices? services = null,
        GameRules? rules = null,
        int players = 2,
        bool started = true,
        int starter = 0)
    {
        services ??= Services();
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var sides = names.Take(players).Select(n => Side.Human(n).Value!).ToArray();
        var session = MatchSession.Create(rules ?? GameRules.FromFirstTo(1, startScore: 101).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata(Event: "League"));
        _disposables.Add(vm);
        if (started)
        {
            Assert.True(vm.Start(starter));
        }

        return vm;
    }

    private static bool Enter(MatchViewModel vm, string text)
    {
        vm.InputText = text;
        return vm.Submit();
    }

    // --- Before the start ---

    [Fact]
    public void A_new_match_waits_for_the_choice_of_the_starter_and_takes_no_input()
    {
        var vm = Match(started: false);

        Assert.True(vm.IsAwaitingStarter);
        Assert.False(vm.CanEnterScores);
        Assert.False(vm.SubmitCommand.CanExecute(null));
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. vm.StarterChoices.Select(c => c.Name)]);
        Assert.Equal<string>(["101", "101"], vm.Remaining);
        Assert.Empty(vm.Rows);
        Assert.Null(vm.SideToThrow);

        Assert.False(Enter(vm, "60"));
        Assert.Contains("starter", vm.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Choosing_the_starter_begins_the_match_with_that_side_to_throw()
    {
        var vm = Match(started: false);

        vm.StartCommand.Execute(1);

        Assert.False(vm.IsAwaitingStarter);
        Assert.Equal(MatchPhase.Running, vm.Phase);
        Assert.Equal(1, vm.SideToThrow);
        Assert.True(vm.CanEnterScores);
        Assert.True(vm.SubmitCommand.CanExecute(null));
        Assert.Equal(1, vm.LegNumber);
        Assert.False(vm.Start(0));
        Assert.NotEmpty(vm.Hint);
    }

    [Fact]
    public void A_handicap_shows_in_the_remaining_scores_from_the_start()
    {
        var services = Services();
        var sides = new[] { Side.Human("Jane Doe", 201).Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 101).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session);
        _disposables.Add(vm);

        Assert.Equal<string>(["201", "101"], vm.Remaining);
    }

    // --- Entering visits ---

    [Fact]
    public void A_number_is_entered_the_score_table_and_the_remaining_score_follow_and_the_input_is_cleared()
    {
        var vm = Match();

        Assert.True(Enter(vm, "60"));

        Assert.Equal(string.Empty, vm.InputText);
        Assert.Equal(string.Empty, vm.Hint);
        Assert.Equal<string>(["41", "101"], vm.Remaining);
        Assert.Equal(1, vm.SideToThrow);
        var row = Assert.Single(vm.Rows);
        Assert.Equal(1, row.Round);
        Assert.Equal<string>(["60", string.Empty], row.Cells);
    }

    [Fact]
    public void The_players_take_turns_and_every_round_is_one_row_with_a_column_per_player()
    {
        var vm = Match();

        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "26");

        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal<string>(["60", "45"], vm.Rows[0].Cells);
        Assert.Equal<string>(["26", string.Empty], vm.Rows[1].Cells);
        Assert.Equal<string>(["15", "56"], vm.Remaining);
    }

    [Fact]
    public void Three_players_have_three_columns_and_throw_in_turn()
    {
        var vm = Match(players: 3, rules: GameRules.FromFirstTo(1, startScore: 301).Value!);

        Enter(vm, "100");
        Enter(vm, "60");
        Enter(vm, "41");
        Enter(vm, "26");

        Assert.Equal(3, vm.Rows[0].Cells.Count);
        Assert.Equal<string>(["100", "60", "41"], vm.Rows[0].Cells);
        Assert.Equal<string>(["26", string.Empty, string.Empty], vm.Rows[1].Cells);
        Assert.Equal<string>(["175", "241", "260"], vm.Remaining);
        Assert.Equal(1, vm.SideToThrow);
    }

    [Theory]
    [InlineData("T20+D10+5", "85")]
    [InlineData("t20 + d10 + 5", "85")]
    [InlineData("Bull+25+T20", "135")]
    [InlineData("0", "0")]
    public void A_sum_of_darts_is_calculated(string text, string total)
    {
        var vm = Match(rules: GameRules.FromFirstTo(1, startScore: 501).Value!);

        Assert.True(Enter(vm, text));

        Assert.Equal(total, vm.Rows[0].Cells[0]);
    }

    [Theory]
    [InlineData("", "Please enter a visit")]
    [InlineData("T21", "is not a valid field")]
    [InlineData("abc", "cannot be read")]
    [InlineData("181", "at most 180")]
    [InlineData("T20+T20+T20+T20", "at most 180")]
    public void An_input_that_cannot_be_read_stays_in_the_line_with_a_german_hint(string text, string hint)
    {
        var vm = Match(rules: GameRules.FromFirstTo(1, startScore: 501).Value!);

        Assert.False(Enter(vm, text));

        Assert.Equal(text, vm.InputText);
        Assert.Contains(hint, vm.Hint, StringComparison.Ordinal);
        Assert.False(vm.HintIsWarning);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public void A_sum_above_the_remaining_score_is_refused_with_the_bust_key_hint()
    {
        var vm = Match();
        Enter(vm, "90");
        Enter(vm, "10");

        Assert.False(Enter(vm, "60"));

        Assert.Equal("60", vm.InputText);
        Assert.Contains("Use the bust key", vm.Hint, StringComparison.Ordinal);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public void A_sum_that_leaves_one_with_double_out_is_refused()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "10");

        Assert.False(Enter(vm, "40"));

        Assert.Contains("remaining score of 1", vm.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void An_impossible_sum_is_accepted_with_a_warning_or_refused_by_the_setting()
    {
        var services = Services();
        var warn = Match(services, GameRules.FromFirstTo(1, startScore: 501).Value!);
        Assert.True(Enter(warn, "179"));
        Assert.Contains("not possible", warn.Hint, StringComparison.Ordinal);
        Assert.True(warn.HintIsWarning);
        Assert.Equal<string>(["179", string.Empty], warn.Rows[0].Cells);

        services.UpdateSettings(services.Settings with { ImpossibleScores = ImpossibleScorePolicy.Block });
        var block = Match(services, GameRules.FromFirstTo(1, startScore: 501).Value!);
        Assert.False(Enter(block, "179"));
        Assert.Equal("179", block.InputText);
        Assert.False(block.HintIsWarning);
        Assert.Empty(block.Rows);
    }

    [Fact]
    public void The_bust_key_enters_a_visit_without_points()
    {
        var vm = Match();
        Enter(vm, "60");

        Assert.True(vm.Bust());

        Assert.Equal("Bust", vm.Rows[0].Cells[1]);
        Assert.Equal<string>(["41", "101"], vm.Remaining);
        Assert.Equal(0, vm.SideToThrow);
        vm.BustCommand.Execute(null);
        Assert.Equal("Bust", vm.Rows[1].Cells[0]);
    }

    // --- Undo ---

    [Fact]
    public void Escape_takes_back_the_last_visit_and_clears_the_input()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        vm.InputText = "12";

        vm.UndoCommand.Execute(null);

        Assert.Equal(string.Empty, vm.InputText);
        Assert.Equal<string>(["60", string.Empty], vm.Rows[0].Cells);
        Assert.Equal<string>(["41", "101"], vm.Remaining);
        Assert.Equal(1, vm.SideToThrow);
    }

    [Fact]
    public void Nothing_to_take_back_is_told()
    {
        var vm = Match();

        Assert.False(vm.Undo());

        Assert.Contains("nothing to take back", vm.Hint, StringComparison.Ordinal);
    }

    // --- Checkout ---

    [Fact]
    public void A_sum_that_finishes_the_leg_asks_for_the_darts_and_enters_nothing_yet()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");

        Assert.True(Enter(vm, "41"));

        Assert.True(vm.HasPendingCheckout);
        Assert.Contains(2, vm.PendingCheckout!);
        Assert.Contains(3, vm.PendingCheckout!);
        Assert.False(vm.CanEnterScores);
        Assert.False(vm.SubmitCommand.CanExecute(null));
        Assert.Equal(MatchPhase.Running, vm.Phase);
        Assert.Single(vm.Rows);
        Assert.False(Enter(vm, "10"));
        Assert.Contains("darts", vm.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void The_dart_count_finishes_the_leg_and_the_match()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");

        vm.ConfirmCheckoutCommand.Execute(2);

        Assert.False(vm.HasPendingCheckout);
        Assert.True(vm.IsFinished);
        Assert.Equal("41 ✓", vm.Rows[1].Cells[0]);
        Assert.Equal<string>(["0", "56"], vm.Remaining);
        Assert.False(vm.CanEnterScores);
        Assert.Null(vm.SideToThrow);
    }

    [Fact]
    public void A_number_of_darts_that_is_not_possible_is_refused_and_the_question_stays()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");

        Assert.False(vm.ConfirmCheckout(1));

        Assert.True(vm.HasPendingCheckout);
        Assert.NotEmpty(vm.Hint);
    }

    [Fact]
    public void Cancelling_the_question_or_taking_back_drops_it()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");

        vm.CancelCheckoutCommand.Execute(null);
        Assert.False(vm.HasPendingCheckout);
        Assert.True(vm.CanEnterScores);

        Enter(vm, "41");
        vm.UndoCommand.Execute(null);

        // Esc drops the question only; the visits before it stay.
        Assert.False(vm.HasPendingCheckout);
        Assert.Single(vm.Rows);
        Assert.Equal<string>(["60", "45"], vm.Rows[0].Cells);
    }

    [Fact]
    public void A_new_leg_starts_with_an_empty_table_after_a_leg_ends()
    {
        var vm = Match(rules: GameRules.FromBestOf(3, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.ConfirmCheckout(2);

        // The notice at the end of the leg is open: the table still shows the leg that was won, until it is confirmed.
        Assert.True(vm.HasLegShot);
        Assert.Equal(1, vm.LegNumber);
        Assert.Equal<string>(["0", "56"], vm.Remaining);
        Assert.Equal(2, vm.Rows.Count);
        vm.Submit();

        Assert.False(vm.IsFinished);
        Assert.Equal(2, vm.LegNumber);
        Assert.Empty(vm.Rows);
        Assert.Equal<string>(["101", "101"], vm.Remaining);
        Assert.Equal(1, vm.SideToThrow);
    }

    // --- Round limit ---

    [Fact]
    public void At_the_round_limit_no_visit_is_taken_until_the_winner_is_named()
    {
        var vm = Match(rules: GameRules.FromFirstTo(2, startScore: 301, maxRounds: 1).Value!);
        Enter(vm, "20");
        Enter(vm, "30");

        Assert.True(vm.IsAwaitingRoundLimitDecision);
        Assert.False(vm.CanEnterScores);
        Assert.False(Enter(vm, "10"));
        Assert.Contains("Round limit", vm.Hint, StringComparison.Ordinal);
    }

    // --- Connected to the rest ---

    [Fact]
    public void Every_change_is_queued_for_the_receiver_saved_and_the_leg_end_writes_the_csv()
    {
        var services = Services();
        var vm = Match(services, GameRules.FromBestOf(3, startScore: 101).Value!);

        Assert.Single(services.Outbox.Items);
        Assert.True(File.Exists(services.Paths.Session));

        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.ConfirmCheckout(2);

        Assert.Single(services.Outbox.Items);
        var restored = services.Sessions.Load(services.Clock).Match!.Session;
        Assert.Equal(vm.Session.Journal, restored.Journal);
        Assert.Single(Directory.GetFiles(services.Paths.CsvDirectory, "*.csv"));
    }

    [Fact]
    public void A_finished_match_goes_into_the_history_and_leaves_the_session_file()
    {
        var services = Services();
        var vm = Match(services);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.ConfirmCheckout(2);

        Assert.False(File.Exists(services.Paths.Session));
        Assert.Single(services.History.List());
    }

    [Fact]
    public void A_disposed_match_is_no_longer_queued_or_saved()
    {
        var services = Services();
        var vm = Match(services, started: false);
        vm.Dispose();
        var journalBefore = services.Sessions.Load(services.Clock).Match!.Session.Journal.Count;

        vm.Session.Start(0);

        Assert.Equal(journalBefore, services.Sessions.Load(services.Clock).Match!.Session.Journal.Count);
        Assert.Single(services.Outbox.Items);
        vm.Dispose();
    }

    // --- In the main window ---

    [Fact]
    public void The_main_view_model_shows_the_match_names_remaining_scores_and_lets_go_of_the_old_one()
    {
        var main = new MainViewModel();
        Assert.True(main.HasNoMatch);
        Assert.Equal<string>(["–", "–"], main.RemainingTexts);

        var first = Match(players: 3, rules: GameRules.FromFirstTo(1, startScore: 301).Value!);
        main.SetMatch(first);

        Assert.True(main.HasMatch);
        Assert.Same(first, main.Match);
        Assert.Equal<string>(["Jane Doe", "John Smith", "Sam Spade"], main.PlayerNames);
        Assert.Equal<string>(["301", "301", "301"], main.RemainingTexts);
        Enter(first, "100");
        Assert.Equal<string>(["201", "301", "301"], main.RemainingTexts);

        var services = Services();
        var second = Match(services);
        main.SetMatch(second);
        Assert.Equal<string>(["101", "101"], main.RemainingTexts);

        main.SetMatch(null);
        Assert.True(main.HasNoMatch);
        Assert.Equal<string>(["–", "–"], main.RemainingTexts);
    }

    [Fact]
    public void The_window_shows_the_input_and_the_rows_and_its_keys_are_bound()
    {
        var main = new MainViewModel();
        var vm = Match();
        main.SetMatch(vm);
        Enter(vm, "60");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(main);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                var content = (System.Windows.Controls.ContentControl)window.FindName("MatchContent");
                Assert.Equal(System.Windows.Visibility.Visible, content.Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, ((System.Windows.UIElement)window.FindName("NoMatchText")).Visibility);
                Assert.Same(vm, content.Content);
                var list = (System.Windows.Controls.ItemsControl)window.FindName("RemainingList");
                Assert.Equal(2, list.Items.Count);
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
}
