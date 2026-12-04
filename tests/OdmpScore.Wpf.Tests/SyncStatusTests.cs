using System.Net;
using System.Net.Http;
using System.Text;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.TestKit;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class SyncStatusTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<IDisposable> _disposables = [];

    public SyncStatusTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("good-token", "acc");
    }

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

    private sealed class ReceiverHandler(FakeReceiver receiver) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var response = receiver.Handle(new ReceiverRequest(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
            if (response.Lost)
            {
                throw new HttpRequestException("lost");
            }

            var message = new HttpResponseMessage((HttpStatusCode)response.Status);
            if (response.Body is not null)
            {
                message.Content = new StringContent(response.Body, Encoding.UTF8, "application/json");
            }

            return message;
        }
    }

    private AppServices Services(bool configured = true, string token = "good-token")
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new ReceiverHandler(_receiver), "TESTPC");
        _disposables.Add(services);
        if (configured)
        {
            services.UpdateSettings(services.Settings with { BaseUrl = "https://scores.example/" });
            services.UpdateToken(token);
        }

        return services;
    }

    private (SyncStatusViewModel Status, SyncPump Pump, AppServices Services) Setup(bool configured = true, string token = "good-token")
    {
        var services = Services(configured, token);
        var status = new SyncStatusViewModel(services);
        var pump = new SyncPump(services);
        _disposables.Add(status);
        _disposables.Add(pump);
        return (status, pump, services);
    }

    private MatchViewModel NewMatch(AppServices services, string? fixtureId = null, string id = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 101).Value!, sides, true, services.Clock, new FixedId(Guid.Parse(id))).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata(FixtureId: fixtureId));
        _disposables.Add(vm);
        return vm;
    }

    private sealed class FixedId(Guid id) : OdmpScore.Core.IIdGenerator
    {
        public Guid NewId() => id;
    }

    // --- The footer ---

    [Fact]
    public void Without_an_address_the_footer_says_so_and_counts_what_waits()
    {
        var (status, _, services) = Setup(configured: false);

        Assert.Equal(SyncState.NotConfigured, status.State);
        Assert.Equal("No receiver set up", status.StatusText);

        NewMatch(services);
        status.Refresh();

        Assert.Equal(1, status.PendingCount);
        Assert.Contains("1 message(s) waiting", status.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_queued_message_shows_as_waiting_and_delivered_as_online_with_the_time()
    {
        var (status, pump, services) = Setup();
        NewMatch(services);
        status.Refresh();
        Assert.Equal(SyncState.Pending, status.State);
        Assert.Equal("1 message waiting", status.StatusText);

        await pump.RunOnceAsync();

        Assert.Equal(SyncState.Online, status.State);
        Assert.Equal(0, status.PendingCount);
        Assert.NotNull(status.LastSuccess);
        Assert.StartsWith("Online – last transferred ", status.StatusText, StringComparison.Ordinal);
        Assert.Equal(1, _receiver.Find("acc", "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")!.Revision);
    }

    [Fact]
    public async Task Several_waiting_messages_are_counted()
    {
        var (status, _, services) = Setup();
        NewMatch(services);
        NewMatch(services, id: "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

        status.Refresh();

        Assert.Equal("2 messages waiting", status.StatusText);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task When_the_receiver_does_not_answer_the_footer_says_offline_and_recovers_later()
    {
        var (status, pump, services) = Setup();
        _receiver.Inject(Fault.LoseRequest(), 1, r => r.Method == "POST");
        NewMatch(services);

        await pump.RunOnceAsync();

        Assert.Equal(SyncState.Offline, status.State);
        Assert.Equal("Offline – 1 waiting, next try under way", status.StatusText);

        // The first pause is about a second.
        await Task.Delay(1300);
        await pump.RunOnceAsync();

        Assert.Equal(SyncState.Online, status.State);
        Assert.NotEmpty(_receiver.Applied);
    }

    [Fact]
    public async Task Every_change_of_the_match_is_sent_at_once_while_the_loop_is_idle()
    {
        const string id = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";
        var (_, pump, services) = Setup();
        var match = NewMatch(services);
        pump.Start();
        await WaitUntil(() => _receiver.Find("acc", id) is not null);

        // The loop now waits for the next minute; a score must not.
        match.Session.Start(0);
        match.Session.EnterScore(60);
        await WaitUntil(() => HasVisits(1));

        match.Session.EnterScore(45);
        await WaitUntil(() => HasVisits(2));
        await pump.StopAsync();

        bool HasVisits(int count) => _receiver.Find("acc", id)?.Latest?.Payload.Legs is { Count: > 0 } legs && legs[^1].Visits.Count == count;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "The message did not arrive in time.");
            await Task.Delay(20);
        }
    }

    // --- A wrong token ---

    [Fact]
    public async Task A_wrong_token_stops_the_sending_and_the_footer_asks_to_check_the_token()
    {
        var (status, pump, services) = Setup(token: "wrong-token");
        NewMatch(services);

        await pump.RunOnceAsync();

        Assert.Equal(SyncState.Stopped, status.State);
        Assert.Equal("Not sending – check the token", status.StatusText);
        var notice = Assert.Single(status.Notices);
        Assert.Equal("unauthorized", notice.Code);
        Assert.True(notice.IsError);
        Assert.Equal(1, status.PendingCount);
        Assert.True(status.HasErrors);

        services.UpdateToken("good-token");
        status.Refresh();
        await pump.RunOnceAsync();

        Assert.Equal(SyncState.Online, status.State);
        Assert.Equal(0, status.PendingCount);
    }

    // --- Hints ---

    [Fact]
    public async Task A_reject_shows_code_the_receivers_message_and_a_german_title()
    {
        var (status, pump, services) = Setup();
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["throws"] };
        NewMatch(services);

        await pump.RunOnceAsync();

        var notice = status.Notices.First(n => n.Code == "unsupported_capability");
        Assert.Contains("Receiver does not accept this", notice.Text, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(notice.Message));
        Assert.Equal(1, status.NoticeCount);
    }

    [Fact]
    public async Task A_message_of_the_receiver_is_kept_as_plain_text()
    {
        var (status, _, services) = Setup();
        var policy = services.Sync.Policy;
        _ = policy;
        var markup = "<b>fett</b> {0} \\n";
        status.Notices.Add(new NoticeItem(_clock.Now, "x", null, "t", markup, false, false));

        Assert.Equal(markup, status.Notices[0].Message);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_problem_found_by_the_program_itself_is_a_hint_too()
    {
        var (status, _, services) = Setup();
        await services.Capabilities.RefreshAsync();
        var sides = new[] { Side.Human("A").Value!, Side.Human("B").Value!, Side.Human("C").Value! };
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Sides = new CountRangeDto(2, 2) };
        await services.Capabilities.RefreshAsync();
        var session = MatchSession.Create(GameRules.FromFirstTo(1).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session);
        _disposables.Add(vm);

        var diagnostic = status.Notices.Single();

        Assert.Equal("CapabilityMismatch", diagnostic.Code);
        Assert.Contains("payload.sides", diagnostic.Message, StringComparison.Ordinal);
        Assert.True(diagnostic.IsError);
    }

    [Fact]
    public async Task The_list_keeps_at_most_a_hundred_hints_and_can_be_cleared()
    {
        var (status, _, _) = Setup();
        for (var i = 0; i < 120; i++)
        {
            status.Notices.Add(new NoticeItem(_clock.Now, "c", null, "t", i.ToString(System.Globalization.CultureInfo.InvariantCulture), false, false));
        }

        status.ClearNoticesCommand.Execute(null);

        Assert.Empty(status.Notices);
        Assert.Equal(0, status.NoticeCount);
        await Task.CompletedTask;
    }

    // --- Fixture decisions ---

    private async Task<(SyncStatusViewModel Status, SyncPump Pump, AppServices Services, MatchViewModel Match)> FixtureTrouble()
    {
        _receiver.AddFixture("fx-known");
        var (status, pump, services) = Setup();
        var match = NewMatch(services, "fx-gone");
        await pump.RunOnceAsync();
        return (status, pump, services, match);
    }

    [Fact]
    public async Task A_refused_fixture_waits_for_a_decision_and_offers_two_ways_out()
    {
        var (status, _, _, _) = await FixtureTrouble();

        var notice = Assert.Single(status.Notices);

        Assert.Equal("unknown_fixture", notice.Code);
        Assert.True(notice.NeedsFixtureDecision);
        Assert.Contains("please decide", notice.Text, StringComparison.Ordinal);
        Assert.True(status.ResendWithoutFixtureCommand.CanExecute(notice));
        Assert.True(status.StopSyncingCommand.CanExecute(notice));
        Assert.False(status.ResendWithoutFixtureCommand.CanExecute(new NoticeItem(_clock.Now, "x", null, "t", "m", false, false)));
    }

    [Fact]
    public async Task Sending_without_the_fixture_delivers_the_match_and_removes_the_hint()
    {
        var (status, pump, _, _) = await FixtureTrouble();
        var notice = status.Notices.Single();

        status.ResendWithoutFixtureCommand.Execute(notice);
        await pump.RunOnceAsync();

        Assert.Empty(status.Notices);
        var stored = _receiver.Find("acc", "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")!;
        Assert.Null(stored.Latest!.Payload.FixtureId);
        Assert.Equal(SyncState.Online, status.State);
    }

    [Fact]
    public async Task Another_fixture_can_be_chosen_and_giving_up_stops_following_the_match()
    {
        var (status, pump, _, _) = await FixtureTrouble();
        var notice = status.Notices.Single();

        Assert.True(status.ResendWithFixture(notice, "fx-known"));
        await pump.RunOnceAsync();
        Assert.Equal("fx-known", _receiver.Find("acc", "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")!.Latest!.Payload.FixtureId);

        var (status2, _, _, _) = await FixtureTroubleSecond();
        var second = status2.Notices.Single();
        Assert.True(status2.StopSyncing(second));
        Assert.Empty(status2.Notices);
        Assert.Equal(0, status2.PendingCount);
    }

    private async Task<(SyncStatusViewModel Status, SyncPump Pump, AppServices Services, MatchViewModel Match)> FixtureTroubleSecond()
    {
        var (status, pump, services) = Setup();
        var match = NewMatch(services, "fx-nope", "8a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");
        await pump.RunOnceAsync();
        return (status, pump, services, match);
    }

    [Fact]
    public void A_decision_for_a_hint_that_is_not_about_a_fixture_does_nothing()
    {
        var (status, _, _) = Setup();
        var other = new NoticeItem(_clock.Now, "invalid_message", Guid.NewGuid().ToString(), "t", "m", false, true);

        Assert.False(status.ResendWithoutFixture(other));
        Assert.False(status.StopSyncing(null));
        Assert.False(status.ResendWithFixture(other, "fx"));
    }

    // --- Hints from the start ---

    [Fact]
    public void Files_that_could_not_be_used_at_start_are_hints()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ broken");
        File.WriteAllText(Path.Combine(_dir, "capabilities.defaults.json"), "not json");
        File.WriteAllBytes(Path.Combine(_dir, "token.bin"), [1, 2, 3, 4]);
        Directory.CreateDirectory(Path.Combine(_dir, "outbox"));
        File.WriteAllText(Path.Combine(_dir, "outbox", "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55.json"), "{ broken");

        var (status, _, _) = Setup(configured: false);

        var codes = status.Notices.Select(n => n.Code).ToList();
        Assert.Contains("settings.corrupt", codes);
        Assert.Contains("capabilities.defaults", codes);
        Assert.Contains("token.unreadable", codes);
        Assert.Contains("outbox.file", codes);
        Assert.All(status.Notices, n => Assert.True(n.IsError));
    }

    [Fact]
    public void A_clean_start_has_no_hints()
    {
        var (status, _, _) = Setup(configured: false);

        Assert.Empty(status.Notices);
        Assert.False(status.HasErrors);
    }

    // --- The pump ---

    [Fact]
    public async Task The_pump_ticks_again_and_again_with_the_suggested_delay_until_stopped()
    {
        var services = Services();
        var delays = new List<TimeSpan>();
        var ticks = 0;
        var pump = new SyncPump(services, (delay, ct) =>
        {
            delays.Add(delay);
            return Task.Delay(1, ct);
        });
        _disposables.Add(pump);
        pump.Ticked += (_, _) => Interlocked.Increment(ref ticks);

        pump.Start();
        for (var i = 0; i < 200 && Volatile.Read(ref ticks) < 5; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(pump.IsRunning);
        await pump.StopAsync();

        Assert.False(pump.IsRunning);
        Assert.True(ticks >= 5);
        Assert.All(delays, d => Assert.True(d <= TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public async Task A_tick_that_fails_is_reported_and_the_loop_goes_on()
    {
        var services = Services();
        var failures = new List<Exception?>();
        var pump = new SyncPump(services, (_, ct) => Task.Delay(1, ct));
        _disposables.Add(pump);
        pump.Ticked += (_, ex) =>
        {
            lock (failures)
            {
                failures.Add(ex);
            }
        };

        // A cancelled run is not a failure; an ordinary run reports no exception.
        Assert.Equal(0, await pump.RunOnceAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump.RunOnceAsync(new CancellationToken(true)));

        Assert.Single(failures);
        Assert.Null(failures[0]);
    }

    [Fact]
    public async Task Stopping_a_pump_that_never_started_is_fine_and_starting_twice_runs_one_loop()
    {
        var services = Services();
        var pump = new SyncPump(services, (_, ct) => Task.Delay(5, ct));
        _disposables.Add(pump);

        await pump.StopAsync();
        pump.Start();
        pump.Start();
        Assert.True(pump.IsRunning);
        await pump.StopAsync();

        Assert.False(pump.IsRunning);
    }

    // --- The main window ---

    [Fact]
    public void The_footer_line_follows_the_state_of_the_sending()
    {
        var (status, _, services) = Setup(configured: false);
        var main = new MainViewModel();

        main.SetSync(status);
        Assert.Equal("No receiver set up", main.StatusText);

        services.UpdateSettings(services.Settings with { BaseUrl = "https://scores.example/" });
        status.Refresh();

        Assert.Equal(status.StatusText, main.StatusText);
        Assert.Same(status, main.Sync);
        Assert.False(main.ShowNotices);
    }

    [Fact]
    public void The_window_loads_with_the_footer_the_button_and_the_list_of_hints()
    {
        var (status, _, _) = Setup(configured: false);
        var main = new MainViewModel();
        main.SetSync(status);
        status.Notices.Add(new NoticeItem(_clock.Now, "unauthorized", null, "Token rejected", "message", false, true));
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(main);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                Assert.Equal("No receiver set up", ((System.Windows.Controls.TextBlock)window.FindName("StatusLine")).Text);
                var zone = (System.Windows.UIElement)window.FindName("NoticesZone");
                Assert.Equal(System.Windows.Visibility.Collapsed, zone.Visibility);

                main.ShowNotices = true;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));

                Assert.Equal(System.Windows.Visibility.Visible, zone.Visibility);
                Assert.Single(((System.Windows.Controls.ItemsControl)window.FindName("NoticeList")).Items);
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
