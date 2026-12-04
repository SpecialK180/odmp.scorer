using OdmpScore.Odmp;
using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Core;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class ComputerOpponentTests : IDisposable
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

    public sealed class FakeScheduler : IPauseScheduler
    {
        private sealed class Handle(FakeScheduler owner, Action action, TimeSpan delay) : IDisposable
        {
            public Action Action { get; } = action;

            public TimeSpan Delay { get; } = delay;

            public void Dispose() => owner._pending.Remove(this);
        }

        private readonly List<Handle> _pending = [];

        public IReadOnlyCollection<object> Pending => _pending;

        public TimeSpan? LastDelay { get; private set; }

        public IDisposable Schedule(TimeSpan delay, Action action)
        {
            var handle = new Handle(this, action, delay);
            _pending.Add(handle);
            LastDelay = delay;
            return handle;
        }

        public void RunNext()
        {
            var next = _pending[0];
            _pending.RemoveAt(0);
            next.Action();
        }
    }

    // Every dart hits its target: the computer throws 180 with the fallback target T20.
    private sealed class PerfectRandom : IRandom
    {
        public double NextDouble() => 0.0;

        public int NextInt(int maxExclusive) => 0;
    }

    private readonly FakeScheduler _scheduler = new();

    private AppServices Services()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC", _scheduler, new PerfectRandom());
        _disposables.Add(services);
        return services;
    }

    // Side 0 is a person, side 1 the computer (level 12).
    private MatchViewModel Match(int starter, AppServices? services = null)
    {
        services ??= Services();
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Computer(12).Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 501).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata(Event: "League"));
        _disposables.Add(vm);
        Assert.True(vm.Start(starter));
        return vm;
    }

    private static bool Enter(MatchViewModel vm, string text)
    {
        vm.InputText = text;
        return vm.Submit();
    }

    [Fact]
    public void The_computer_throws_one_dart_per_pause_and_the_visit_is_recorded_after_the_last()
    {
        var vm = Match(starter: 1);

        Assert.Single(_scheduler.Pending);
        Assert.True(vm.IsComputerThrowing);
        _scheduler.RunNext();
        Assert.Equal("T20", vm.ComputerDartsText);
        Assert.Empty(vm.Rows);
        _scheduler.RunNext();
        _scheduler.RunNext();
        Assert.Equal("T20 · T20 · T20", vm.ComputerDartsText);
        Assert.Empty(vm.Rows);

        _scheduler.RunNext();

        Assert.Equal("180", vm.Rows[0].Cells[1]);
        Assert.Equal<string>(["501", "321"], vm.Remaining);
        Assert.Equal(string.Empty, vm.ComputerDartsText);
        Assert.False(vm.IsComputerThrowing);
        Assert.True(vm.CanEnterScores);
        Assert.Empty(_scheduler.Pending);
    }

    [Fact]
    public void The_pause_between_darts_comes_from_the_settings()
    {
        var services = Services();
        var vm = Match(starter: 1, services);

        Assert.Equal(TimeSpan.FromMilliseconds(services.Settings.ComputerThrowPauseMs), _scheduler.LastDelay);
        Assert.NotNull(vm);
    }

    [Fact]
    public void After_a_visit_of_the_person_the_computer_throws_and_input_is_blocked_meanwhile()
    {
        var vm = Match(starter: 0);

        Assert.True(Enter(vm, "60"));

        Assert.True(vm.IsComputerThrowing);
        Assert.False(vm.CanEnterScores);
        Assert.False(Enter(vm, "45"));
        Assert.Single(_scheduler.Pending);
    }

    [Fact]
    public void Stopping_asks_first_and_the_computer_waits_while_the_question_is_open()
    {
        var vm = Match(starter: 1);
        _scheduler.RunNext();

        Assert.True(vm.RequestAbortComputer());

        Assert.Equal(DecisionKind.AbortComputer, vm.Decision!.Kind);
        Assert.Empty(_scheduler.Pending);
        Assert.Equal(string.Empty, vm.ComputerDartsText);
    }

    [Fact]
    public void Answering_weiterwerfen_or_pressing_Esc_lets_the_computer_start_its_visit_again()
    {
        var vm = Match(starter: 1);
        vm.RequestAbortComputer();

        Assert.True(vm.Choose(2));
        Assert.Single(_scheduler.Pending);
        Assert.Null(vm.Decision);
        vm.RequestAbortComputer();
        Assert.True(vm.Undo());

        Assert.Single(_scheduler.Pending);
        Assert.True(vm.IsComputerThrowing);
    }

    [Fact]
    public void Answering_anhalten_stops_the_computer_and_the_visit_can_be_entered_by_hand()
    {
        var vm = Match(starter: 1);
        vm.RequestAbortComputer();

        Assert.True(vm.Choose(1));

        Assert.True(vm.IsComputerStopped);
        Assert.False(vm.IsComputerThrowing);
        Assert.Empty(_scheduler.Pending);
        Assert.True(vm.CanEnterScores);
        Assert.True(Enter(vm, "26"));
        Assert.Equal<string>(["501", "475"], vm.Remaining);
        Assert.False(vm.IsComputerStopped);
        Assert.Empty(_scheduler.Pending);
    }

    [Fact]
    public void A_stopped_computer_goes_on_with_a_new_visit_when_resumed()
    {
        var vm = Match(starter: 1);
        vm.RequestAbortComputer();
        vm.Choose(1);

        Assert.True(vm.ResumeComputer());

        Assert.True(vm.IsComputerThrowing);
        Assert.Single(_scheduler.Pending);
    }

    [Fact]
    public void Undo_after_the_computers_visit_takes_it_back_and_the_computer_throws_again()
    {
        var vm = Match(starter: 1);
        for (var i = 0; i < 4; i++)
        {
            _scheduler.RunNext();
        }

        Assert.Equal<string>(["501", "321"], vm.Remaining);
        Assert.True(vm.Undo());

        Assert.Equal<string>(["501", "501"], vm.Remaining);
        Assert.Single(_scheduler.Pending);
    }

    [Fact]
    public void Disposing_the_match_cancels_the_pending_dart()
    {
        var vm = Match(starter: 1);

        vm.Dispose();

        Assert.Empty(_scheduler.Pending);
    }
}
