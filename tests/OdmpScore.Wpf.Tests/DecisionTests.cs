using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class DecisionTests : IDisposable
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

    private MatchViewModel Match(int players = 2, GameRules? rules = null, bool started = true)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var sides = names.Take(players).Select(n => Side.Human(n).Value!).ToArray();
        var session = MatchSession.Create(rules ?? GameRules.FromBestOf(3, startScore: 101).Value!, sides, true, services.Clock, services.Ids).Value!;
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

    // --- Game Shot ---

    [Fact]
    public void A_won_leg_asks_for_OK_before_the_next_one_and_says_who_won_with_how_many_darts()
    {
        var vm = Match(rules: GameRules.FromBestOf(3, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);

        Assert.Equal(DecisionKind.LegShot, vm.Decision!.Kind);
        Assert.Equal("Game Shot 2 darts - Jane Doe - 5 darts", vm.Decision.Title);
        Assert.False(vm.CanEnterScores);

        Assert.True(vm.Choose(1));

        Assert.Null(vm.Decision);
        Assert.True(vm.CanEnterScores);
        Assert.Equal(2, vm.LegNumber);
    }

    [Fact]
    public void With_a_message_box_the_old_leg_stays_until_OK_and_the_panel_stays_closed()
    {
        var vm = Match(rules: GameRules.FromBestOf(3, startScore: 101).Value!);
        string? shown = null;
        Action<bool>? answer = null;
        vm.PromptLegShot = (text, callback) =>
        {
            shown = text;
            answer = callback;
        };
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);

        Assert.Equal("Game Shot 2 darts - Jane Doe - 5 darts", shown);
        Assert.False(vm.IsDecisionVisible);
        Assert.Equal(1, vm.LegNumber);
        Assert.Equal<string>(["0", "56"], vm.Remaining);
        Assert.Equal(["60", "45"], vm.CompletedRows.Concat([vm.PendingRow]).SelectMany(r => r.Cells).Where(c => c.Length > 0).Take(2));

        answer!(true);

        Assert.Equal(2, vm.LegNumber);
        Assert.Equal<string>(["101", "101"], vm.Remaining);
        Assert.True(vm.CanEnterScores);
    }

    [Fact]
    public void Cancel_in_the_message_box_takes_the_finish_back()
    {
        var vm = Match(rules: GameRules.FromBestOf(3, startScore: 101).Value!);
        Action<bool>? answer = null;
        vm.PromptLegShot = (_, callback) => answer = callback;
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);

        answer!(false);

        Assert.Equal(1, vm.LegNumber);
        Assert.False(vm.HasLegShot);
    }

    [Fact]
    public void The_table_is_filled_with_empty_rows_down_to_a_chunk_of_thirty_rounds()
    {
        var vm = Match(rules: GameRules.FromBestOf(3, startScore: 501).Value!);

        Assert.Equal(1, vm.PendingRow.Round);
        Assert.Equal(2, vm.PlaceholderRows[0].Round);
        Assert.Equal(30, vm.PlaceholderRows[^1].Round);

        for (var i = 0; i < 22; i++)
        {
            Enter(vm, "1");
        }

        Assert.Equal(12, vm.PendingRow.Round);
        Assert.Equal(13, vm.PlaceholderRows[0].Round);
        Assert.Equal(30, vm.PlaceholderRows[^1].Round);

        for (var i = 0; i < 20; i++)
        {
            Enter(vm, "1");
        }

        Assert.Equal(22, vm.PendingRow.Round);
        Assert.Equal(23, vm.PlaceholderRows[0].Round);
        Assert.Equal(60, vm.PlaceholderRows[^1].Round);
    }

    [Fact]
    public void Cancel_at_the_game_shot_takes_the_finish_back_and_the_leg_runs_again()
    {
        var vm = Match(rules: GameRules.FromBestOf(3, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);

        Assert.True(vm.Choose(2));

        Assert.Null(vm.Decision);
        Assert.Equal(1, vm.LegNumber);
        Assert.True(vm.HasPendingCheckout || vm.CanEnterScores);
    }

    [Fact]
    public void The_last_leg_asks_too_and_shows_the_summary_only_after_OK()
    {
        var vm = Match(rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);

        Assert.True(vm.IsFinished);
        Assert.Equal(DecisionKind.LegShot, vm.Decision!.Kind);
        Assert.False(vm.IsSummaryVisible);

        Assert.True(vm.Choose(1));

        Assert.Null(vm.Decision);
        Assert.True(vm.IsSummaryVisible);
    }

    [Fact]
    public void Cancel_at_the_game_shot_of_the_last_leg_takes_the_finish_back()
    {
        var vm = Match(rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);

        Assert.True(vm.Choose(2));

        Assert.False(vm.IsFinished);
        Assert.Null(vm.Decision);
        Assert.False(vm.IsSummaryVisible);
    }

    // --- Starter ---

    [Fact]
    public void Before_the_start_the_question_is_who_throws_first_with_one_answer_per_player()
    {
        var vm = Match(started: false);

        var decision = vm.Decision!;

        Assert.Equal(DecisionKind.Starter, decision.Kind);
        Assert.Equal("Who throws first?", decision.Title);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. decision.Options.Select(o => o.Label)]);
        Assert.Equal<int>([1, 2], [.. decision.Options.Select(o => o.Number)]);
        Assert.All(decision.Options, o => Assert.True(o.IsEnabled));
        Assert.True(vm.HasDecision);
    }

    [Fact]
    public void The_key_of_a_player_starts_the_match_with_that_player_and_the_question_goes()
    {
        var vm = Match(started: false);

        vm.ChooseCommand.Execute(2);

        Assert.Equal(1, vm.SideToThrow);
        Assert.Null(vm.Decision);
        Assert.False(vm.HasDecision);
        Assert.True(vm.CanEnterScores);
    }

    [Fact]
    public void Three_players_have_three_answers()
    {
        var vm = Match(3, started: false);

        Assert.Equal(3, vm.Decision!.Options.Count);
        vm.Choose(3);

        Assert.Equal(2, vm.SideToThrow);
    }

    // --- Dart count ---

    [Fact]
    public void A_checkout_asks_for_one_two_or_three_darts_and_disables_the_impossible_ones()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");

        var decision = vm.Decision!;

        Assert.Equal(DecisionKind.CheckoutDarts, decision.Kind);
        Assert.Equal("With how many darts?", decision.Title);
        Assert.Equal<string>(["1 dart", "2 darts", "3 darts"], [.. decision.Options.Select(o => o.Label)]);
        Assert.Equal<bool>([false, true, true], [.. decision.Options.Select(o => o.IsEnabled)]);
    }

    [Fact]
    public void A_disabled_answer_does_nothing_and_says_why_an_enabled_one_finishes_the_leg()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");

        Assert.False(vm.Choose(1));
        Assert.NotEmpty(vm.Hint);
        Assert.True(vm.HasPendingCheckout);

        Assert.True(vm.Choose(2));

        Assert.False(vm.HasPendingCheckout);
        Assert.Equal(DecisionKind.LegShot, vm.Decision!.Kind);
        Assert.True(vm.Choose(1));
        Assert.Null(vm.Decision);
        Assert.Equal(2, vm.LegNumber);
    }

    [Fact]
    public void Esc_drops_the_dart_question_and_the_visits_before_it_stay()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");

        vm.UndoCommand.Execute(null);

        Assert.Null(vm.Decision);
        Assert.Single(vm.Rows);
        Assert.True(vm.CanEnterScores);
    }

    // --- Round limit ---

    private MatchViewModel AtRoundLimit()
    {
        var vm = Match(rules: GameRules.FromFirstTo(2, startScore: 301, maxRounds: 1).Value!);
        Enter(vm, "20");
        Enter(vm, "30");
        return vm;
    }

    [Fact]
    public void At_the_round_limit_the_question_is_who_won_the_leg_with_no_winner_as_the_last_answer()
    {
        var vm = AtRoundLimit();

        var decision = vm.Decision!;

        Assert.Equal(DecisionKind.RoundLimitWinner, decision.Kind);
        Assert.Equal("Who won the leg?", decision.Title);
        Assert.Equal<string>(["Jane Doe", "John Smith", "No winner"], [.. decision.Options.Select(o => o.Label)]);
    }

    [Fact]
    public void Naming_a_winner_decides_the_leg_and_the_next_one_begins()
    {
        var vm = AtRoundLimit();

        Assert.True(vm.Choose(2));

        Assert.Equal(LegEnd.RoundLimit, vm.Session.Snapshot.Legs[0].EndedBy);
        Assert.Equal(1, vm.Session.Snapshot.Legs[0].WinnerSide);
        Assert.Null(vm.Decision);
        Assert.Equal(2, vm.LegNumber);
        Assert.True(vm.CanEnterScores);
    }

    [Fact]
    public void No_winner_ends_the_leg_without_one()
    {
        var vm = AtRoundLimit();

        Assert.True(vm.Choose(3));

        Assert.Null(vm.Session.Snapshot.Legs[0].WinnerSide);
        Assert.Equal(LegEnd.RoundLimit, vm.Session.Snapshot.Legs[0].EndedBy);
        Assert.Null(vm.Decision);
    }

    [Fact]
    public void Esc_at_the_round_limit_takes_the_last_visit_back_and_the_question_goes()
    {
        var vm = AtRoundLimit();

        vm.UndoCommand.Execute(null);

        Assert.Null(vm.Decision);
        Assert.False(vm.IsAwaitingRoundLimitDecision);
        Assert.Equal(1, vm.SideToThrow);
    }

    // --- End of the match ---

    [Fact]
    public void Ending_the_match_asks_won_by_each_player_draw_or_abandoned()
    {
        var vm = Match();

        Assert.True(vm.RequestEndMatch());

        var decision = vm.Decision!;
        Assert.Equal(DecisionKind.EndMatch, decision.Kind);
        Assert.Equal("End match", decision.Title);
        Assert.Equal<string>(["Won by Jane Doe", "Won by John Smith", "Drawn", "Abandoned"], [.. decision.Options.Select(o => o.Label)]);
    }

    [Theory]
    [InlineData(1, OutcomeKind.Won, 0)]
    [InlineData(2, OutcomeKind.Won, 1)]
    [InlineData(3, OutcomeKind.Drawn, null)]
    [InlineData(4, OutcomeKind.Abandoned, null)]
    public void Every_answer_ends_the_match_as_it_says(int number, OutcomeKind kind, int? winner)
    {
        var vm = Match();
        Enter(vm, "60");
        vm.RequestEndMatch();

        Assert.True(vm.Choose(number));

        Assert.True(vm.IsFinished);
        Assert.Equal(kind, vm.Session.Snapshot.Result.Outcome.Kind);
        Assert.Equal(winner, vm.Session.Snapshot.Result.Outcome.WinnerSide);
        Assert.Null(vm.Decision);
    }

    [Fact]
    public void Three_players_have_five_answers_to_the_end_of_the_match()
    {
        var vm = Match(3);
        vm.RequestEndMatch();

        Assert.Equal(5, vm.Decision!.Options.Count);
        Assert.True(vm.Choose(3));
        Assert.Equal(2, vm.Session.Snapshot.Result.Outcome.WinnerSide);
    }

    [Fact]
    public void Esc_closes_the_question_about_the_end_without_ending_anything()
    {
        var vm = Match();
        Enter(vm, "60");
        vm.RequestEndMatch();

        vm.UndoCommand.Execute(null);

        Assert.Null(vm.Decision);
        Assert.Equal(MatchPhase.Running, vm.Phase);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public void The_end_can_be_asked_only_while_the_match_runs_and_no_other_question_is_open()
    {
        var setup = Match(started: false);
        Assert.False(setup.RequestEndMatchCommand.CanExecute(null));
        Assert.False(setup.RequestEndMatch());

        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        Assert.False(vm.RequestEndMatch());
        Assert.Equal(DecisionKind.CheckoutDarts, vm.Decision!.Kind);
    }

    [Fact]
    public void A_finished_match_asks_nothing_and_cannot_be_ended_again()
    {
        var vm = Match(rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.Choose(2);
        Assert.True(vm.Choose(1)); // Game Shot: OK

        Assert.True(vm.IsFinished);
        Assert.Null(vm.Decision);
        Assert.False(vm.RequestEndMatchCommand.CanExecute(null));
    }

    // --- The keys ---

    [Fact]
    public void The_choose_command_is_available_only_for_the_numbers_of_the_open_question()
    {
        var vm = Match(started: false);

        Assert.True(vm.ChooseCommand.CanExecute(1));
        Assert.True(vm.ChooseCommand.CanExecute(2));
        Assert.False(vm.ChooseCommand.CanExecute(3));
        Assert.False(vm.ChooseCommand.CanExecute(0));

        vm.Choose(1);
        Assert.False(vm.ChooseCommand.CanExecute(1));
        Assert.False(vm.Choose(1));
    }

    [Fact]
    public void Typing_digits_into_the_input_is_not_taken_as_an_answer_while_no_question_is_open()
    {
        var vm = Match();

        Assert.False(vm.ChooseCommand.CanExecute(1));
        vm.InputText = "60";
        Assert.True(vm.Submit());
        Assert.Single(vm.Rows);
    }

    // --- The window ---

    [Fact]
    public void The_window_has_the_template_for_the_question_and_answers_it_with_the_number_keys_and_leaves_them_to_the_input_otherwise()
    {
        var main = new MainViewModel();
        var vm = Match(started: false);
        main.SetMatch(vm);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(main);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                // The question is drawn by the template of the match; the window has the number keys.
                Assert.NotNull(window.TryFindResource(new System.Windows.DataTemplateKey(typeof(MatchViewModel))));
                using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("keys"));
                bool Press(System.Windows.Input.Key key)
                {
                    var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                    window.RaiseEvent(args);
                    return args.Handled;
                }

                // With the question open the number key answers it ...
                Assert.True(vm.HasDecision);
                Assert.True(Press(System.Windows.Input.Key.D1));
                Assert.False(vm.HasDecision);

                // ... and without one the digits belong to the input (they must not be swallowed).
                Assert.False(Press(System.Windows.Input.Key.D1));
                Assert.False(Press(System.Windows.Input.Key.NumPad4));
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
