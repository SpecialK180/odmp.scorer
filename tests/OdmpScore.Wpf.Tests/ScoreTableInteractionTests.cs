using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.Input;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>Redo, the starter and the changing of a score by clicking the cells, the "First" mark of the statistics.</summary>
public sealed class ScoreTableInteractionTests : IDisposable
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

    private MatchViewModel NewMatch(bool started = true)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 501).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata());
        _disposables.Add(vm);
        if (started)
        {
            vm.Start(0);
        }

        return vm;
    }

    private static void Throw(MatchViewModel vm, params int[] scores)
    {
        foreach (var score in scores)
        {
            vm.InputText = score.ToString(System.Globalization.CultureInfo.InvariantCulture);
            vm.Submit();
        }
    }

    [Fact]
    public void Redo_brings_back_the_visit_that_was_taken_back()
    {
        var vm = NewMatch();
        Throw(vm, 60, 45);

        Assert.True(vm.Undo());
        Assert.True(vm.Undo());
        Assert.Empty(vm.Rows);

        Assert.True(vm.Redo());
        Assert.True(vm.Redo());

        Assert.Equal<string>(["441", "456"], [.. vm.Remaining]);
        Assert.False(vm.Redo());
        Assert.Equal("There is nothing to restore.", vm.Hint);
    }

    [Fact]
    public void Redo_is_a_key_of_the_shortcuts_and_works_through_the_dispatcher()
    {
        Assert.Contains(DefaultShortcuts.Create(), b => b.Action == ShortcutAction.Redo && b.Key == new ShortcutKey("Y", Ctrl: true));

        var main = new MainViewModel();
        var vm = NewMatch();
        main.SetMatch(vm);
        Throw(vm, 60);
        var dispatcher = new ShortcutDispatcher(main, DefaultShortcuts.Create);

        Assert.True(dispatcher.Execute(new ShortcutKey("Z", Ctrl: true)));
        Assert.Empty(vm.Rows);
        Assert.True(dispatcher.Execute(new ShortcutKey("Y", Ctrl: true)));

        Assert.Equal("441", vm.Remaining[0]);
    }

    [Fact]
    public void Clicking_a_score_once_opens_it_for_a_change()
    {
        var vm = NewMatch();
        Throw(vm, 60, 45);

        Assert.True(vm.ClickCell(0, 0, 0));

        Assert.True(vm.HasCursor);
        Assert.True(vm.IsEditingCell);
        Assert.Equal("60", vm.InputText);
        Assert.True(vm.Rows[0].Items![0].IsEditing);
        Assert.False(vm.Rows[0].Items![1].IsEditing);

        vm.InputText = "100";
        Assert.True(vm.Submit());

        Assert.False(vm.IsEditingCell);
        Assert.Equal("401", vm.Remaining[0]);
    }

    [Fact]
    public void Clicking_another_cell_while_changing_one_closes_the_first_and_opens_the_other()
    {
        var vm = NewMatch();
        Throw(vm, 60, 45);
        vm.ClickCell(0, 0, 0);

        Assert.True(vm.ClickCell(0, 0, 1));

        Assert.True(vm.IsEditingCell);
        Assert.False(vm.Rows[0].Items![0].IsEditing);
        Assert.True(vm.Rows[0].Items![1].IsEditing);
        Assert.Equal("45", vm.InputText);
        Assert.Equal("441", vm.Remaining[0]);
    }

    [Fact]
    public void Clicking_the_first_score_cell_before_the_first_dart_chooses_the_starter()
    {
        var vm = NewMatch(started: false);
        Assert.True(vm.IsAwaitingStarter);

        Assert.True(vm.ClickCell(vm.PendingRow.Items![1].Leg, vm.PendingRow.Items![1].Round, 1));

        Assert.False(vm.IsAwaitingStarter);
        Assert.Equal(1, vm.SideToThrow);
    }

    [Fact]
    public void The_statistics_mark_the_side_that_began_the_leg()
    {
        var vm = NewMatch(started: false);
        Assert.All(vm.Panels, p => Assert.False(p.IsStarter));

        vm.Start(1);

        Assert.Equal<bool>([false, true], [.. vm.Panels.Select(p => p.IsStarter)]);
    }

    [Fact]
    public void The_starter_can_be_changed_by_clicking_another_cell_until_the_first_visit()
    {
        var vm = NewMatch();
        Assert.Equal(0, vm.SideToThrow);
        var cell = vm.PendingRow.Items![1];

        Assert.True(vm.ClickCell(cell.Leg, cell.Round, 1));

        Assert.Equal(1, vm.SideToThrow);
        Assert.Equal<bool>([false, true], [.. vm.Panels.Select(p => p.IsStarter)]);

        Throw(vm, 60);
        var after = vm.PendingRow.Items![0];
        Assert.False(vm.ClickCell(after.Leg, after.Round, 0));
        Assert.Equal(1, vm.Session.Snapshot.CurrentLeg!.StarterSide);
    }

    [Fact]
    public void Left_score_takes_the_typed_number_as_the_rest_and_works_out_the_score()
    {
        var vm = NewMatch();
        vm.InputText = "441";

        Assert.True(vm.ToggleLeftScore());

        Assert.Equal("441", vm.Remaining[0]);
        Assert.Equal("60", vm.Rows[0].Items![0].Text);
        Assert.Equal(string.Empty, vm.InputText);
        Assert.False(vm.IsEditingCell);
    }

    [Fact]
    public void Left_score_with_a_number_larger_than_the_rest_is_refused_and_does_not_stay_on()
    {
        var vm = NewMatch();
        vm.InputText = "600";

        Assert.False(vm.ToggleLeftScore());

        Assert.Equal("501", vm.Remaining[0]);
        Assert.Equal(string.Empty, vm.InputText);
        Throw(vm, 60);
        Assert.Equal("441", vm.Remaining[0]);
    }

    [Fact]
    public void A_refused_left_score_in_switched_on_mode_does_not_turn_later_entries_into_rests()
    {
        var vm = NewMatch();
        Assert.True(vm.ToggleLeftScore());
        vm.InputText = "100";
        Assert.False(vm.Submit());

        Assert.True(vm.EnterValue(60));

        Assert.Equal("441", vm.Remaining[0]);
    }

    [Fact]
    public void Shortcuts_ignore_a_switched_on_left_score_mode()
    {
        var vm = NewMatch();
        Assert.True(vm.ToggleLeftScore());

        Assert.True(vm.EnterValue(60));

        Assert.Equal("441", vm.Remaining[0]);
    }

    [Fact]
    public void Left_score_without_a_typed_number_still_switches_the_mode_on_for_the_next_one()
    {
        var vm = NewMatch();

        Assert.True(vm.ToggleLeftScore());
        vm.InputText = "441";
        Assert.True(vm.Submit());

        Assert.Equal("441", vm.Remaining[0]);
    }

    [Fact]
    public void With_sets_the_header_shows_the_sets_and_the_legs_of_the_set_being_played()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var sides = new[] { Side.Human("A").Value!, Side.Human("B").Value! };
        var rules = GameRules.FromFirstTo(2, startScore: 40, setsToWin: 2).Value!;
        var vm = new MatchViewModel(services, MatchSession.Create(rules, sides, true, services.Clock, services.Ids).Value!, new MatchMetadata());
        _disposables.Add(vm);
        Assert.Equal(string.Empty, vm.SetLegsText);

        vm.Start(0);
        Assert.Equal("0 : 0", vm.ScoreText);
        Assert.Equal("Legs 0 : 0", vm.SetLegsText);

        vm.CheckoutRemaining(1);
        Assert.Equal("0 : 0", vm.ScoreText);
        Assert.Equal("Legs 1 : 0", vm.SetLegsText);

        var main = new MainViewModel();
        main.SetMatch(vm);
        Assert.Equal("Legs 1 : 0", main.SetLegsText);
        Assert.True(main.HasSetLegs);
    }

    [Fact]
    public void Rest_in_darts_with_a_selected_cell_corrects_that_cell_not_the_thrower_to_throw()
    {
        var vm = NewMatch();
        Throw(vm, 180, 26, 180, 26, 81, 26, 30);

        Assert.True(vm.SelectCell(0, 3, 0));
        Assert.True(vm.CheckoutRemaining(2));

        Assert.False(vm.HasCursor);
        Assert.Equal(MatchPhase.Finished, vm.Phase);
        var last = vm.Session.Snapshot.Legs[0].Visits[^1];
        Assert.Equal((0, 60, 2), (last.SideIndex, last.Score, last.DartsThrown));
    }

    [Fact]
    public void Typing_the_rest_into_the_last_cell_ends_the_leg_and_asks_for_the_darts()
    {
        var vm = NewMatch();
        Throw(vm, 180, 26, 180, 26, 81, 26, 30);

        Assert.True(vm.ClickCell(0, 3, 0));
        vm.InputText = "60";
        Assert.True(vm.Submit());

        Assert.True(vm.HasPendingCheckout);
        Assert.False(vm.HasCursor);
        Assert.True(vm.ConfirmCheckout(2));
        Assert.Equal(MatchPhase.Finished, vm.Phase);
        var last = vm.Session.Snapshot.Legs[0].Visits[^1];
        Assert.Equal((0, 60, 2), (last.SideIndex, last.Score, last.DartsThrown));
    }

    [Fact]
    public void Rest_in_darts_with_a_selected_cell_that_cannot_finish_changes_nothing()
    {
        var vm = NewMatch();
        Throw(vm, 180, 26, 180, 26, 81, 26, 30);

        Assert.True(vm.SelectCell(0, 3, 0));
        Assert.False(vm.CheckoutRemaining(1));

        Assert.Equal(MatchPhase.Running, vm.Phase);
        Assert.Equal(30, vm.Session.Snapshot.Legs[0].Visits[^1].Score);
    }

    [Fact]
    public void Rest_in_darts_with_a_selected_checkout_cell_changes_its_dart_count()
    {
        var vm = NewMatch();
        Throw(vm, 180, 26, 180, 26, 81, 26);
        vm.CheckoutRemaining(3);

        Assert.True(vm.SelectCell(0, 3, 0));
        Assert.True(vm.CheckoutRemaining(2));

        Assert.Equal(2, vm.Session.Snapshot.Legs[0].Visits[^1].DartsThrown);
    }

    [Fact]
    public void Without_sets_there_is_no_line_with_the_legs_of_the_set()
    {
        var vm = NewMatch();

        Assert.Equal(string.Empty, vm.SetLegsText);
    }

    [Theory]
    [InlineData("60", true)]
    [InlineData("T20+d10+5", true)]
    [InlineData("", true)]
    [InlineData("S20", false)]
    [InlineData("12 3", false)]
    [InlineData("a", false)]
    [InlineData("-5", false)]
    [InlineData("1,5", false)]
    public void Only_digits_t_d_and_plus_may_be_typed_in_a_visit(string text, bool allowed)
    {
        Assert.Equal(allowed, OdmpScore.Wpf.Views.ScoreInputFilter.IsAllowed(text));
        Assert.Equal(allowed ? text : OdmpScore.Wpf.Views.ScoreInputFilter.Clean(text), OdmpScore.Wpf.Views.ScoreInputFilter.Clean(text));
    }

    [Fact]
    public void Pasted_text_keeps_only_what_may_be_typed()
    {
        Assert.Equal("T20+5", OdmpScore.Wpf.Views.ScoreInputFilter.Clean("T20 + 5!"));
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

    private static void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));

    [Fact]
    public void The_statistics_window_lists_every_figure_and_all_or_none_ticks_them_at_once()
    {
        var main = new MainViewModel();
        Sta(() =>
        {
            var window = new OdmpScore.Wpf.Views.StatisticsWindow(main);
            Pump();
            var list = (System.Windows.Controls.ItemsControl)window.FindName("ChoiceList");
            Assert.Equal(main.StatisticChoices.Count, list.Items.Count);

            main.SetAllStatisticsCommand.Execute(false);
            Assert.All(main.StatisticChoices, c => Assert.False(c.IsSelected));
            main.SetAllStatisticsCommand.Execute(true);
            Assert.All(main.StatisticChoices, c => Assert.True(c.IsSelected));
        });
    }

    [Fact]
    public void The_menu_opens_the_statistics_window_through_the_command()
    {
        var main = new MainViewModel();
        var opened = 0;
        main.OpenStatistics = () => opened++;

        main.OpenStatisticsCommand.Execute(null);

        Assert.Equal(1, opened);
    }

    [Fact]
    public void The_name_field_of_a_player_takes_at_most_80_characters()
    {
        Sta(() =>
        {
            var combo = new System.Windows.Controls.ComboBox { IsEditable = true };
            OdmpScore.Wpf.Views.EditableComboLimit.SetMaxLength(combo, 80);
            var window = new System.Windows.Window { Content = combo };
            window.Show();
            Pump();

            var box = (System.Windows.Controls.TextBox)combo.Template.FindName("PART_EditableTextBox", combo);
            Assert.Equal(80, box.MaxLength);
            window.Close();
        });
    }

    [Fact]
    public void The_footer_stays_silent_while_the_receiver_is_not_available()
    {
        var main = new MainViewModel();
        Assert.False(main.ShowStatusText);

        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var status = new SyncStatusViewModel(services);
        _disposables.Add(status);
        main.SetSync(status);

        Assert.Equal(SyncState.NotConfigured, status.State);
        Assert.False(main.ShowStatusText);
        Assert.False(main.ShowStatusRow);
    }
}
