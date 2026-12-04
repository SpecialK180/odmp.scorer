using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class CompositionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<AppServices> _created = [];

    public void Dispose()
    {
        foreach (var s in _created)
        {
            s.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(string Url, string? Auth)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }

    private readonly RecordingHandler _handler = new();

    private AppServices Create(string machine = "TESTPC")
    {
        var services = AppComposition.Create(new StoragePaths(_dir), _handler, machine);
        _created.Add(services);
        return services;
    }

    // --- Building the parts ---

    [Fact]
    public void The_program_is_built_from_the_files_with_factory_settings_when_there_are_none()
    {
        var services = Create();

        Assert.Equal(StoreStatus.Missing, services.SettingsLoad.Status);
        Assert.Equal(TokenStatus.Missing, services.TokenLoad.Status);
        Assert.Null(services.TokenHolder.Token);
        Assert.Equal(501, services.Settings.RuleDefaults.StartScore);
        Assert.False(services.Connection.IsConfigured);
        Assert.NotNull(services.Sync);
        Assert.NotNull(services.Outbox);
        Assert.NotNull(services.Sessions);
        Assert.NotNull(services.History);
        Assert.NotNull(services.Csv);
        Assert.Equal(_dir, services.Paths.Root);
    }

    [Fact]
    public void The_default_capabilities_are_copied_for_editing_and_used_while_the_receiver_is_unknown()
    {
        var services = Create();

        Assert.True(File.Exists(services.Paths.CapabilitiesDefaults));
        Assert.Null(services.DefaultsLoad.Problem);
        Assert.Equal(CapabilitiesSource.Defaults, services.Capabilities.State.Source);
        Assert.False(services.Capabilities.State.IsKnown);
    }

    [Fact]
    public void An_edited_defaults_file_is_used_at_the_next_start()
    {
        Create().Dispose();
        var text = File.ReadAllText(Path.Combine(_dir, "capabilities.defaults.json")).Replace("\"visits\"", "\"throws\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_dir, "capabilities.defaults.json"), text);

        var again = Create();

        Assert.Equal<string>(["result", "throws"], again.Capabilities.State.Capabilities.DetailLevels);
    }

    [Fact]
    public void The_device_name_is_the_one_set_or_made_of_the_machine_name()
    {
        var services = Create("MY-VERY-LONG-MACHINE-NAME-THAT-GOES-ON-AND-ON-FOREVER");

        Assert.Equal(40, services.Device.Length);
        services.UpdateSettings(services.Settings with { Device = "board-1" });
        Assert.Equal("board-1", services.Device);
    }

    [Fact]
    public void The_version_of_the_program_is_a_version_number()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", AppServices.Version);
    }

    // --- The connection ---

    [Fact]
    public async Task Without_an_address_nothing_is_sent_and_every_try_is_no_answer()
    {
        var services = Create();

        var result = await services.Connection.SendAsync(new byte[] { 1 }, default);
        var fetch = await services.Connection.FetchAsync(default);
        var reply = await services.Connection.GetAsync("v1/players", default);

        Assert.Equal(SendKind.NoAnswer, result.Kind);
        Assert.Equal("transport.not_configured", result.Detail);
        Assert.Equal("capabilities.not_configured", fetch.Error);
        Assert.Null(reply);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task An_address_in_the_settings_connects_and_the_token_goes_into_the_header()
    {
        var services = Create();

        Assert.True(services.UpdateSettings(services.Settings with { BaseUrl = "https://scores.example/odmp" }).IsSaved);
        Assert.True(services.Connection.IsConfigured);
        Assert.True(services.UpdateToken("tok-123").IsSaved);
        await services.Connection.FetchAsync(default);

        var request = Assert.Single(_handler.Requests);
        Assert.Equal("https://scores.example/odmp/v1/capabilities", request.Url);
        Assert.Equal("Bearer tok-123", request.Auth);
    }

    [Fact]
    public void An_address_that_is_not_https_is_refused_and_the_connection_is_cleared()
    {
        var services = Create();
        services.UpdateSettings(services.Settings with { BaseUrl = "https://scores.example/" });
        Assert.True(services.Connection.IsConfigured);

        services.UpdateSettings(services.Settings with { BaseUrl = "http://scores.example/" });
        var status = services.ApplyConnection();

        Assert.False(status.IsConfigured);
        Assert.Equal("endpoint.scheme", status.ErrorCode);
        Assert.False(services.Connection.IsConfigured);
    }

    [Fact]
    public async Task A_new_address_asks_for_the_capabilities_again()
    {
        var services = Create();
        Assert.True(services.Capabilities.IsDue);
        await services.Capabilities.RefreshAsync();

        services.UpdateSettings(services.Settings with { BaseUrl = "https://other.example/" });

        Assert.True(services.Capabilities.IsDue);
    }

    // --- The token ---

    [Fact]
    public void A_token_is_saved_protected_and_found_again_after_a_restart()
    {
        var first = Create();
        Assert.True(first.UpdateToken("tok-abc.DEF_123").IsSaved);
        first.Dispose();

        var second = Create();

        Assert.Equal(TokenStatus.Ok, second.TokenLoad.Status);
        Assert.Equal("tok-abc.DEF_123", second.TokenHolder.Token);
        Assert.DoesNotContain("tok-abc", File.ReadAllText(Path.Combine(_dir, "token.bin"), System.Text.Encoding.Latin1), StringComparison.Ordinal);
    }

    [Fact]
    public void A_token_that_cannot_be_used_is_refused_and_the_old_one_stays()
    {
        var services = Create();
        services.UpdateToken("good-token");

        var saved = services.UpdateToken("bad token\r\nX-Evil: 1");

        Assert.False(saved.IsSaved);
        Assert.Equal("good-token", services.TokenHolder.Token);
    }

    [Fact]
    public void The_token_holder_never_prints_the_token()
    {
        Assert.Equal("TokenHolder { *** }", new TokenHolder("secret").ToString());
        Assert.Equal("TokenHolder { none }", new TokenHolder().ToString());
    }

    // --- Settings, clock, services ---

    [Fact]
    public void New_settings_are_saved_and_found_again_after_a_restart()
    {
        var first = Create();
        first.UpdateSettings(first.Settings with { BaseUrl = "https://scores.example/", HistoryLimit = 25 });
        first.Dispose();

        var second = Create();

        Assert.Equal("https://scores.example/", second.Settings.BaseUrl);
        Assert.Equal(25, second.Settings.HistoryLimit);
        Assert.True(second.Connection.IsConfigured);
    }

    [Fact]
    public void The_clock_follows_the_time_zone_of_the_settings()
    {
        var services = Create();
        services.UpdateSettings(services.Settings with { TimeZoneId = "UTC" });
        Assert.Equal(TimeSpan.Zero, services.Clock.Now.Offset);

        services.UpdateSettings(services.Settings with { TimeZoneId = "Mars/Olympus" });

        Assert.Equal(DateTimeOffset.Now.Offset, services.Clock.Now.Offset);
    }

    [Fact]
    public void The_csv_store_follows_the_directory_of_the_settings()
    {
        var services = Create();
        var target = Path.Combine(_dir, "my csv");

        services.UpdateSettings(services.Settings with { Csv = new CsvSettings(true, target) });

        Assert.Equal(target, services.Csv.Directory);
    }

    [Fact]
    public void Ids_are_unique_and_random_numbers_are_in_range()
    {
        var services = Create();

        Assert.NotEqual(services.Ids.NewId(), services.Ids.NewId());
        Assert.All(Enumerable.Range(0, 200), _ => Assert.InRange(services.Random.NextInt(5), 0, 4));
        Assert.InRange(services.Random.NextDouble(), 0.0, 0.999999);
    }

    [Fact]
    public void A_damaged_settings_file_does_not_stop_the_start()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ broken");

        var services = Create();

        Assert.Equal(StoreStatus.Corrupt, services.SettingsLoad.Status);
        Assert.Equal(AppSettings.Default.ComputerThrowPauseMs, services.Settings.ComputerThrowPauseMs);
    }
}

public class MainWindowTests
{
    private static readonly string[] ZoneNames = ["HeaderZone", "RemainingZone", "LeftStatisticsZone", "ScoreTableZone", "RightStatisticsZone", "FooterZone"];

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
        if (failure is not null)
        {
            throw new InvalidOperationException("The window test failed.", failure);
        }
    }

    // Bindings of a window that is not shown are set up when the dispatcher gets to it.
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));

    private static MainWindow Show(MainViewModel vm)
    {
        var window = new MainWindow(vm);
        Pump();
        window.Measure(new Size(1280, 720));
        window.Arrange(new Rect(0, 0, 1280, 720));
        window.UpdateLayout();
        return window;
    }

    [Fact]
    public void The_window_loads_and_the_middle_row_gets_the_20_60_20_columns()
    {
        Sta(() =>
        {
            var window = Show(new MainViewModel());
            var middle = (Grid)window.FindName("MiddleRow");

            Assert.Equal(3, middle.ColumnDefinitions.Count);
            Assert.Equal(new GridLength(20, GridUnitType.Star), middle.ColumnDefinitions[0].Width);
            Assert.Equal(new GridLength(60, GridUnitType.Star), middle.ColumnDefinitions[1].Width);
            Assert.Equal(new GridLength(20, GridUnitType.Star), middle.ColumnDefinitions[2].Width);
        });
    }

    [Fact]
    public void Hiding_a_zone_collapses_it_and_gives_its_room_to_the_score_table()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = Show(vm);
            var middle = (Grid)window.FindName("MiddleRow");

            vm.ShowLeftStatistics = false;
            vm.ShowFooter = false;
            Pump();
            window.UpdateLayout();

            Assert.Equal(Visibility.Collapsed, ((UIElement)window.FindName("LeftStatisticsZone")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((UIElement)window.FindName("FooterZone")).Visibility);
            Assert.Equal(new GridLength(0), middle.ColumnDefinitions[0].Width);
            Assert.Equal(new GridLength(80, GridUnitType.Star), middle.ColumnDefinitions[1].Width);
        });
    }

    [Fact]
    public void Every_zone_can_be_hidden_on_its_own()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = Show(vm);
            vm.ShowHeader = vm.ShowRemainingRow = vm.ShowLeftStatistics = vm.ShowScoreTable = vm.ShowRightStatistics = vm.ShowFooter = false;
            Pump();
            window.UpdateLayout();

            Assert.All(ZoneNames, n => Assert.Equal(Visibility.Collapsed, ((UIElement)window.FindName(n)).Visibility));
        });
    }

    [Fact]
    public void Three_players_replace_the_side_statistics_by_lines_in_the_remaining_cards()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = Show(vm);
            var left = (UIElement)window.FindName("LeftStatisticsZone");
            var right = (UIElement)window.FindName("RightStatisticsZone");
            Assert.Equal(Visibility.Visible, left.Visibility);
            Assert.Equal(Visibility.Visible, right.Visibility);

            vm.SetPlayers(["Jane Doe", "John Smith", "Sam Spade"]);
            Pump();
            window.UpdateLayout();

            Assert.Equal(Visibility.Collapsed, left.Visibility);
            Assert.Equal(Visibility.Collapsed, right.Visibility);
        });
    }

    [Fact]
    public void The_text_size_follows_the_step_and_the_title_is_german()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = Show(vm);
            Assert.Equal(18, window.FontSize);

            vm.FontSize = FontSizeStep.Large;
            Pump();

            Assert.Equal(24, window.FontSize);
            Assert.Equal("OdmpScore", window.Title);
        });
    }

    [Fact]
    public void Fullscreen_removes_the_border_and_maximises()
    {
        Sta(() =>
        {
            var vm = new MainViewModel();
            var window = Show(vm);

            vm.Fullscreen = true;
            Pump();

            Assert.Equal(WindowStyle.None, window.WindowStyle);
            Assert.Equal(WindowState.Maximized, window.WindowState);
        });
    }
}
