using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.TestKit;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>
/// End to end: the program's own parts (match, outbox, sender) against the receiver over a real HTTP
/// connection on the loopback address, with whole games: offline phase and restart, change of token, correction after the end of
/// the match, a changed earlier visit, and the computer opponent.
/// </summary>
public sealed class EndToEndTests : IDisposable
{
    private const string Account = "acc";
    private const string Good = "good-token";
    private static readonly Guid MatchId = Guid.Parse("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-e2e-" + Guid.NewGuid().ToString("N"));
    private readonly FakeReceiver _receiver = new(new RealClock());
    private readonly FakeReceiverServer _server;
    private readonly List<IDisposable> _disposables = [];

    public EndToEndTests()
    {
        _receiver.AddToken(Good, Account);
        _server = new FakeReceiverServer(_receiver);
        _disposables.Add(_server);
    }

    public void Dispose()
    {
        foreach (var d in Enumerable.Reverse(_disposables))
        {
            d.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class RealClock : IClock
    {
        public DateTimeOffset Now => DateTimeOffset.Now;
    }

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    // Runs what is queued right away, one after the other: the pauses of the computer opponent take no time.
    private sealed class DrainScheduler : IPauseScheduler
    {
        private readonly Queue<Action> _queue = new();

        public IDisposable Schedule(TimeSpan delay, Action action)
        {
            _queue.Enqueue(action);
            return new Handle();
        }

        public void Drain()
        {
            for (var i = 0; i < 10_000 && _queue.TryDequeue(out var next); i++)
            {
                next();
            }
        }

        private sealed class Handle : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private AppServices Services(string token = Good, IPauseScheduler? scheduler = null, IRandom? random = null)
    {
        var services = AppComposition.Create(new StoragePaths(_dir), null, "TESTPC", scheduler, random);
        _disposables.Add(services);
        Assert.True(services.UpdateSettings(services.Settings with { BaseUrl = _server.BaseUri.AbsoluteUri }).IsSaved);
        Assert.True(services.UpdateToken(token).IsSaved);
        return services;
    }

    private MatchViewModel NewMatch(AppServices services, params Side[] sides)
    {
        if (sides.Length == 0)
        {
            sides = [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!];
        }

        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 101).Value!, sides, true, services.Clock, new FixedId(MatchId)).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata());
        _disposables.Add(vm);
        Assert.True(vm.Start(0));
        return vm;
    }

    private static void Enter(MatchViewModel vm, string text)
    {
        vm.InputText = text;
        Assert.True(vm.Submit(), vm.Hint);
    }

    // Erika finishes with 41 in two darts: 60 - 45 - 41.
    private static void PlayToTheEnd(MatchViewModel vm)
    {
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "41");
        Assert.True(vm.ConfirmCheckout(2));
        Assert.True(vm.IsFinished);
    }

    // Ticks until nothing waits any more (the first retry after a failure comes after about a second).
    private static async Task DeliverAsync(AppServices services, int seconds = 6)
    {
        using var pump = new SyncPump(services);
        for (var i = 0; i < seconds * 4 && services.Outbox.Items.Count > 0; i++)
        {
            await pump.RunOnceAsync();
            if (services.Outbox.Items.Count > 0)
            {
                await Task.Delay(250);
            }
        }
    }

    private StoredMatch Stored() => _receiver.Find(Account, MatchId.ToString("D")) ?? throw new Xunit.Sdk.XunitException("The receiver has no such match.");

    [DebugOnlyFact]
    public async Task A_whole_game_reaches_the_receiver_over_http()
    {
        _server.Start();
        var services = Services();
        var vm = NewMatch(services);

        PlayToTheEnd(vm);
        await DeliverAsync(services);

        Assert.Empty(services.Outbox.Items);
        Assert.Equal("match.completed", Stored().LastType);
        Assert.True(_server.RequestCount > 0);
    }

    [DebugOnlyFact]
    public async Task A_game_played_offline_survives_a_restart_and_is_sent_when_the_receiver_is_back()
    {
        var offline = Services();
        var vm = NewMatch(offline);
        PlayToTheEnd(vm);
        await DeliverAsync(offline, 1);
        Assert.NotEmpty(offline.Outbox.Items);
        Assert.Null(_receiver.Find(Account, MatchId.ToString("D")));
        vm.Dispose();
        offline.Dispose();

        _server.Start();
        var restarted = Services();
        Assert.NotEmpty(restarted.Outbox.Items);
        await DeliverAsync(restarted);

        Assert.Empty(restarted.Outbox.Items);
        Assert.Equal("match.completed", Stored().LastType);
    }

    [DebugOnlyFact]
    public async Task A_refused_token_stops_the_sending_until_a_new_token_is_saved()
    {
        _server.Start();
        var services = Services(token: "wrong-token");
        var vm = NewMatch(services);
        PlayToTheEnd(vm);

        await DeliverAsync(services, 1);

        Assert.NotEmpty(services.Outbox.Items);
        Assert.Null(_receiver.Find(Account, MatchId.ToString("D")));

        Assert.True(services.UpdateToken(Good).IsSaved);
        await DeliverAsync(services);

        Assert.Empty(services.Outbox.Items);
        Assert.Equal("match.completed", Stored().LastType);
    }

    [DebugOnlyFact]
    public async Task A_correction_after_the_end_of_the_match_is_sent_as_a_new_revision()
    {
        _server.Start();
        var services = Services();
        var vm = NewMatch(services);
        PlayToTheEnd(vm);
        await DeliverAsync(services);
        var before = Stored().Revision;

        // The loser's first visit was 45, not 50.
        Assert.Equal(EntryStatus.Accepted, vm.Session.EditVisit(0, 1, 50).Status);
        await DeliverAsync(services);

        Assert.True(Stored().Revision > before);
        Assert.Equal("match.corrected", Stored().LastType);
    }

    [DebugOnlyFact]
    public async Task A_changed_earlier_visit_during_the_match_is_sent_with_the_next_revision()
    {
        _server.Start();
        var services = Services();
        var vm = NewMatch(services);
        Enter(vm, "60");
        Enter(vm, "45");
        Enter(vm, "26");
        await DeliverAsync(services);
        var before = Stored().Revision;

        Assert.True(vm.SelectCell(0, 0, 0));
        Assert.True(vm.Submit());
        vm.InputText = "55";
        Assert.True(vm.Submit());
        await DeliverAsync(services);

        Assert.Equal<string>(["20", "56"], vm.Remaining);
        Assert.True(Stored().Revision > before);
        Assert.False(Stored().Withdrawn);
    }

    [DebugOnlyFact]
    public async Task A_game_between_two_computer_opponents_is_played_by_the_timer_and_arrives_as_unranked()
    {
        _server.Start();
        var scheduler = new DrainScheduler();
        var services = Services(scheduler: scheduler, random: new SeededRandom(7));
        var vm = NewMatch(services, Side.Computer(12).Value!, Side.Computer(11).Value!);

        scheduler.Drain();
        await DeliverAsync(services);

        Assert.True(vm.IsFinished);
        Assert.Empty(services.Outbox.Items);
        var stored = Stored();
        Assert.Equal("match.completed", stored.LastType);
        Assert.Contains("COM Level", stored.Latest!.Payload.Sides[0].Players[0].Name, StringComparison.Ordinal);
    }

    // Plays the dialog "New match" as the operator does: reads the list, fills the form, starts, and starts the match with side 0.
    private async Task<(MatchViewModel Match, string MatchId)> StartFromDialogAsync(AppServices services, Action<NewGameViewModel> fill)
    {
        var dialog = new NewGameViewModel(services);
        await dialog.LoadFromReceiverAsync();
        fill(dialog);
        var result = dialog.Start() ?? throw new Xunit.Sdk.XunitException(string.Join(" ", dialog.Errors));
        var vm = new MatchViewModel(services, result.Session, result.Metadata);
        _disposables.Add(vm);
        Assert.True(vm.Start(0));
        return (vm, result.Session.Snapshot.MatchId.ToString("D"));
    }

    [DebugOnlyFact]
    public async Task Match_with_listed_players_sends_ids_and_the_board()
    {
        _receiver.AddPlayer(Account, "Lena Walker", "p-1");
        _receiver.AddPlayer(Account, "Sam Spade", "p-2");
        _server.Start();
        var services = Services();
        Assert.True(services.UpdateSettings(services.Settings with { Device = "Board 1" }).IsSaved);

        var (vm, id) = await StartFromDialogAsync(services, d =>
        {
            d.Slots[0].Name = "lena walker";
            d.Slots[1].Name = "Sam Spade";
        });
        Enter(vm, "60");
        await DeliverAsync(services);

        var latest = _receiver.Find(Account, id)!.Latest!;
        Assert.Equal("Board 1", latest.Source.Device);
        Assert.Equal<string>(["p-1", "p-2"], [.. latest.Payload.Sides.Select(s => s.Players[0].Id!)]);
    }

    [DebugOnlyFact]
    public async Task Doubles_with_recorded_throwers_send_the_id_of_the_thrower_in_every_visit()
    {
        _receiver.AddPlayer(Account, "Lena Walker", "p-1");
        _receiver.AddPlayer(Account, "Sam Spade", "p-2");
        _receiver.AddPlayer(Account, "Anna Arm", "p-3");
        _server.Start();
        var services = Services();

        var (vm, id) = await StartFromDialogAsync(services, d =>
        {
            d.Doubles = true;
            d.RecordThrowers = true;
            d.Slots[0].Name = "Lena Walker";
            d.Slots[0].Partner = "Sam Spade";
            d.Slots[1].Name = "Anna Arm";
            d.Slots[1].Partner = "Ben Leg";
        });
        Assert.True(vm.PickThrower(1));
        Assert.True(vm.PickThrower(1));
        Enter(vm, "60");
        Enter(vm, "45");
        await DeliverAsync(services);

        var payload = _receiver.Find(Account, id)!.Latest!.Payload;
        Assert.Equal("p-1 p-2", string.Join(" ", payload.Sides[0].Players.Select(p => p.Id ?? "-")));
        Assert.Equal("p-3 -", string.Join(" ", payload.Sides[1].Players.Select(p => p.Id ?? "-")));
        var visits = payload.Legs![0].Visits;
        Assert.Equal("p-2", visits[0].Player!.Id);
        Assert.Null(visits[1].Player!.Id);
        Assert.Equal("Ben Leg", visits[1].Player!.Name);
    }

    [DebugOnlyFact]
    public async Task Match_with_a_typed_unknown_name_is_accepted_without_an_id_for_that_player()
    {
        _receiver.AddPlayer(Account, "Lena Walker", "p-1");
        _server.Start();
        var services = Services();

        var (vm, id) = await StartFromDialogAsync(services, d =>
        {
            d.Slots[0].Name = "Lena Walker";
            d.Slots[1].Name = "Guest New";
        });
        Enter(vm, "60");
        await DeliverAsync(services);

        Assert.Empty(services.Outbox.Items);
        var sides = _receiver.Find(Account, id)!.Latest!.Payload.Sides;
        Assert.Equal("p-1", sides[0].Players[0].Id);
        Assert.Null(sides[1].Players[0].Id);
        Assert.Equal("Guest New", sides[1].Players[0].Name);
    }
}
