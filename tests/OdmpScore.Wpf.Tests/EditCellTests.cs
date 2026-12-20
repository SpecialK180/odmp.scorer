using OdmpScore.Odmp;
using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class EditCellTests : IDisposable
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
        GameRules? rules = null,
        AppServices? services = null,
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

    [Fact]
    public void The_cursor_starts_at_the_last_visit_and_moves_over_the_cells_with_a_visit()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "26");

        Assert.True(vm.MoveCursor(-1, 0));
        Assert.True(vm.Rows[1].Items![0].IsSelected);
        Assert.True(vm.HasCursor);
        Assert.True(vm.Rows[1].Items![0].IsSelected);
        Assert.False(vm.MoveCursor(0, 1));
        Assert.True(vm.MoveCursor(-1, 0));
        Assert.True(vm.Rows[0].Items![0].IsSelected);
        Assert.True(vm.MoveCursor(0, 1));
        Assert.True(vm.Rows[0].Items![1].IsSelected);
        Assert.False(vm.MoveCursor(0, 1));
        Assert.False(vm.MoveCursor(-1, 0));
    }

    [Fact]
    public void Enter_opens_the_cell_and_a_new_score_replaces_the_visit_and_recomputes_the_rest()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "26");
        vm.SelectCell(0, 0, 0);

        Assert.True(vm.Submit());
        Assert.True(vm.IsEditingCell);
        Assert.Equal("60", vm.InputText);
        vm.InputText = "55";
        Assert.True(vm.Submit());

        Assert.False(vm.IsEditingCell);
        Assert.Equal<string>(["20", "56"], vm.Remaining);
        Assert.Equal("55", vm.Rows[0].Cells[0]);
        Assert.False(vm.HasCursor);
    }

    [Fact]
    public void An_edit_the_rules_refuse_stays_open_with_the_reason_and_changes_nothing()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "26");
        vm.SelectCell(0, 0, 0);
        vm.Submit();
        vm.InputText = "100";

        Assert.False(vm.Submit());

        Assert.True(vm.IsEditingCell);
        Assert.NotEmpty(vm.Hint);
        Assert.Equal<string>(["15", "56"], vm.Remaining);
        Assert.Equal("60", vm.Rows[0].Cells[0]);
    }

    [Fact]
    public void Esc_closes_the_open_cell_then_the_cursor_and_only_then_takes_a_visit_back()
    {
        var vm = Match();
        Enter(vm, "60");
        Enter(vm, "45");
        vm.SelectCell(0, 0, 0);
        vm.Submit();

        Assert.True(vm.Undo());
        Assert.False(vm.IsEditingCell);
        Assert.True(vm.HasCursor);
        Assert.Equal(string.Empty, vm.InputText);
        Assert.True(vm.Undo());
        Assert.False(vm.HasCursor);
        Assert.Equal<string>(["41", "56"], vm.Remaining);
        Assert.True(vm.Undo());
        Assert.Equal<string>(["41", "101"], vm.Remaining);
    }

    [Fact]
    public void Typing_a_score_while_a_cell_is_selected_enters_it_as_a_new_visit()
    {
        var vm = Match();
        Enter(vm, "60");
        vm.SelectCell(0, 0, 0);

        Assert.True(Enter(vm, "45"));

        Assert.False(vm.HasCursor);
        Assert.Equal<string>(["41", "56"], vm.Remaining);
    }

    [Fact]
    public void A_cell_of_an_earlier_leg_can_be_reached_and_is_shown()
    {
        var vm = Match(GameRules.FromFirstTo(2, startScore: 101).Value!);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        vm.ConfirmCheckout(2);
        Enter(vm, "30");
        Assert.Equal(2, vm.ShownLegNumber);

        Assert.True(vm.MoveCursor(-1, 0)); // starts at the last visit
        Assert.True(vm.MoveCursor(-1, 0)); // up out of the first row: into the leg before

        Assert.Equal(1, vm.ShownLegNumber);
        Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.SelectCell(0, 0, 0));
        vm.Submit();
        vm.InputText = "70";
        Assert.False(vm.Submit());
        Assert.True(vm.IsEditingCell);
    }

    [Fact]
    public void Cells_without_a_visit_cannot_be_selected()
    {
        var vm = Match();
        Enter(vm, "60");

        Assert.False(vm.SelectCell(0, 0, 1));
        Assert.False(vm.SelectCell(0, 5, 0));
        Assert.False(vm.HasCursor);
    }

    [Fact]
    public void The_cursor_keys_are_shortcuts_with_Ctrl_and_arrows()
    {
        var main = new MainViewModel();
        var dispatcher = new OdmpScore.Wpf.Input.ShortcutDispatcher(main, DefaultShortcuts.Create);

        Assert.False(dispatcher.Execute(new ShortcutKey("Up", Ctrl: true)));
        Assert.Contains(DefaultShortcuts.Create(), b => b.Action == ShortcutAction.CursorLeft && b.Key == new ShortcutKey("Left", Ctrl: true));
    }
}
