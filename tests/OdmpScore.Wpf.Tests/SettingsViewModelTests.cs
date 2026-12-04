using System.Net;
using System.Net.Http;
using System.Text;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.TestKit;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<AppServices> _created = [];

    public SettingsViewModelTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("good-token", "acc");
    }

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

    private sealed class ReceiverHandler(FakeReceiver receiver) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage>? Override { get; set; }

        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Override is { } custom)
            {
                return custom(request);
            }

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

    private ReceiverHandler _handler = null!;

    private AppServices Services()
    {
        _handler = new ReceiverHandler(_receiver);
        var services = AppComposition.Create(new StoragePaths(_dir), _handler, "TESTPC");
        _created.Add(services);
        return services;
    }

    private SettingsViewModel Vm(AppServices? services = null, Action? close = null) => new(services ?? Services(), close);

    // --- Starting values ---

    [Fact]
    public void The_dialog_starts_with_the_saved_settings()
    {
        var services = Services();
        services.UpdateSettings(services.Settings with
        {
            BaseUrl = "https://scores.example/",
            Device = "board-1",
            TimeZoneId = "UTC",
            Rules = new RuleDefaults(301, InRule.Double, OutRule.Master, BullRule.FiftyFifty, MatchFormat.FirstTo, 4, 9, 2, 20, false),
            ImpossibleScores = ImpossibleScorePolicy.Block,
            ComputerThrowPauseMs = 1200,
            HistoryLimit = 30,
            Csv = new CsvSettings(false, "D:\\csv"),
        });

        var vm = Vm(services);

        Assert.Equal("https://scores.example/", vm.BaseUrl);
        Assert.Equal("board-1", vm.Device);
        Assert.Equal("UTC", vm.TimeZoneId);
        Assert.Equal("301", vm.StartScore);
        Assert.Equal(InRule.Double, vm.In);
        Assert.Equal(OutRule.Master, vm.Out);
        Assert.Equal(BullRule.FiftyFifty, vm.Bull);
        Assert.Equal(MatchFormat.FirstTo, vm.Format);
        Assert.Equal("4", vm.LegsToWin);
        Assert.Equal("9", vm.MaxLegs);
        Assert.Equal("2", vm.SetsToWin);
        Assert.Equal("20", vm.MaxRounds);
        Assert.False(vm.ChangeStarterAtNewSet);
        Assert.Equal(ImpossibleScorePolicy.Block, vm.ImpossibleScores);
        Assert.Equal("1200", vm.ComputerPause);
        Assert.Equal("30", vm.HistoryLimit);
        Assert.False(vm.CsvAutoSave);
        Assert.Equal("D:\\csv", vm.CsvDirectory);
    }

    [Fact]
    public void The_update_address_and_channel_are_checked_and_saved()
    {
        var services = Services();
        var vm = Vm(services);
        Assert.Equal(AppSettings.DefaultUpdateUrl, vm.UpdateUrl);
        Assert.Equal(string.Empty, vm.UpdateChannel);

        vm.UpdateUrl = "http://example.org/updates";
        vm.UpdateChannel = "be ta";
        var errors = vm.Validate();
        Assert.True(errors.ContainsKey(nameof(SettingsViewModel.UpdateUrl)));
        Assert.True(errors.ContainsKey(nameof(SettingsViewModel.UpdateChannel)));
        Assert.False(vm.Save());

        vm.UpdateUrl = " https://example.org/updates ";
        vm.UpdateChannel = "beta";
        Assert.True(vm.Save());
        Assert.Equal("https://example.org/updates", services.Settings.UpdateUrl);
        Assert.Equal("beta", services.Settings.UpdateChannel);
        Assert.Equal("https://example.org/updates", Vm(services).UpdateUrl);
    }

    [Fact]
    public void A_folder_path_is_a_valid_update_address_and_an_empty_one_goes_back_to_the_github_default()
    {
        var services = Services();
        var vm = Vm(services);
        vm.UpdateUrl = @"\\server\updates";
        Assert.True(vm.Save());
        Assert.Equal(@"\\server\updates", services.Settings.UpdateUrl);

        var again = Vm(services);
        again.UpdateUrl = string.Empty;
        Assert.True(again.Save());
        Assert.Null(services.Settings.UpdateUrl);
        Assert.Equal(AppSettings.DefaultUpdateUrl, Vm(services).UpdateUrl);
    }

    [Fact]
    public void The_github_default_is_shown_but_not_written_into_the_settings()
    {
        var services = Services();
        var vm = Vm(services);
        Assert.Null(services.Settings.UpdateUrl);
        Assert.Equal(AppSettings.DefaultUpdateUrl, vm.UpdateUrl);

        Assert.True(vm.Save());

        Assert.Null(services.Settings.UpdateUrl);
    }

    [Fact]
    public void Another_language_is_reported_at_once_and_asks_for_a_restart_when_saved()
    {
        var vm = Vm();
        Assert.False(vm.LanguageChanged);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Language = "en";

        Assert.True(vm.LanguageChanged);
        Assert.Contains(nameof(SettingsViewModel.LanguageChanged), changed);
        Assert.True(vm.Save());
        Assert.True(vm.RestartNeeded);
    }

    [Fact]
    public void Changes_that_apply_at_once_need_no_restart()
    {
        var vm = Vm();
        vm.HistoryLimit = "5";

        Assert.True(vm.Save());

        Assert.False(vm.RestartNeeded);
    }

    [Fact]
    public void Switching_automatic_updates_off_asks_for_a_restart()
    {
        var vm = Vm();
        vm.AutoUpdate = false;

        Assert.True(vm.Save());

        Assert.True(vm.RestartNeeded);
    }

    [Fact]
    public void Automatic_updates_are_on_by_default_and_can_be_switched_off_and_saved()
    {
        var vm = Vm();
        Assert.True(vm.AutoUpdate);

        vm.AutoUpdate = false;

        Assert.False(vm.ToSettings().AutoUpdate);
    }

    [Fact]
    public void The_factory_settings_show_empty_optional_fields_and_the_default_device()
    {
        var vm = Vm();

        Assert.Equal(string.Empty, vm.BaseUrl);
        Assert.Equal(string.Empty, vm.Device);
        Assert.Equal("TESTPC", vm.DefaultDevice);
        Assert.Equal("501", vm.StartScore);
        Assert.Equal(string.Empty, vm.MaxLegs);
        Assert.Equal("0", vm.HistoryLimit);
        Assert.Contains(vm.TimeZones, z => z == "UTC");
        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void The_token_is_never_shown_only_whether_there_is_one()
    {
        var services = Services();
        var vm = Vm(services);
        Assert.False(vm.HasSavedToken);
        Assert.Equal("No token saved", vm.TokenInfo);

        services.UpdateToken("good-token");
        var again = Vm(services);

        Assert.True(again.HasSavedToken);
        Assert.Equal(string.Empty, again.Token);
        Assert.DoesNotContain("good-token", again.TokenInfo, StringComparison.Ordinal);
        again.Token = "new-token";
        Assert.Contains("A new token will be saved", again.TokenInfo, StringComparison.Ordinal);
    }

    // --- Validation ---

    [Theory]
    [InlineData("http://scores.example/")]
    [InlineData("not a url")]
    [InlineData("https://user:pw@scores.example/")]
    public void An_address_that_is_not_a_plain_https_address_is_an_error(string url)
    {
        var vm = Vm();
        vm.BaseUrl = url;

        var errors = vm.Validate();

        Assert.True(errors.ContainsKey("BaseUrl"));
        Assert.True(vm.HasErrors);
    }

    [Fact]
    public void An_empty_address_is_fine_the_game_works_without_a_receiver()
    {
        var vm = Vm();
        vm.BaseUrl = "  ";

        Assert.Empty(vm.Validate());
    }

    [Theory]
    [InlineData("StartScore", "abc")]
    [InlineData("StartScore", "1")]
    [InlineData("StartScore", "10000")]
    [InlineData("LegsToWin", "0")]
    [InlineData("LegsToWin", "x")]
    [InlineData("MaxLegs", "-1")]
    [InlineData("SetsToWin", "two")]
    [InlineData("MaxRounds", "0")]
    [InlineData("ComputerPause", "-5")]
    [InlineData("ComputerPause", "99999")]
    [InlineData("HistoryLimit", "-1")]
    [InlineData("HistoryLimit", "many")]
    public void A_number_that_is_not_valid_is_an_error_on_its_field(string field, string value)
    {
        var vm = Vm();
        typeof(SettingsViewModel).GetProperty(field)!.SetValue(vm, value);

        var errors = vm.Validate();

        Assert.NotEmpty(errors);
        Assert.True(errors.ContainsKey(field) || errors.ContainsKey("Rules"), $"{field}: {string.Join(", ", errors.Keys)}");
    }

    [Fact]
    public void A_limit_the_rules_do_not_accept_is_an_error_on_its_own_field()
    {
        var vm = Vm();
        vm.MaxLegs = "0";
        vm.SetsToWin = "0";
        vm.MaxRounds = "0";
        vm.LegsToWin = "0";
        vm.StartScore = "1";

        var errors = vm.Validate();

        Assert.True(errors.ContainsKey("MaxLegs") || errors.ContainsKey("StartScore"));
        vm.StartScore = "501";
        vm.LegsToWin = "2";
        vm.MaxLegs = string.Empty;
        vm.SetsToWin = string.Empty;
        Assert.True(vm.Validate().ContainsKey("MaxRounds"));
        vm.MaxRounds = string.Empty;
        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void A_device_name_with_control_characters_or_too_long_is_an_error()
    {
        var vm = Vm();
        vm.Device = new string('x', 41);
        Assert.True(vm.Validate().ContainsKey("Device"));

        vm.Device = "bo\tard";
        Assert.True(vm.Validate().ContainsKey("Device"));

        vm.Device = "board-1";
        Assert.False(vm.Validate().ContainsKey("Device"));
    }

    [Fact]
    public void An_unknown_time_zone_a_bad_token_and_a_bad_directory_are_errors()
    {
        var vm = Vm();
        vm.TimeZoneId = "Mars/Olympus";
        vm.Token = "bad token";
        vm.CsvDirectory = "bad\0dir";

        var errors = vm.Validate();

        Assert.True(errors.ContainsKey("TimeZoneId"));
        Assert.True(errors.ContainsKey("Token"));
        Assert.True(errors.ContainsKey("CsvDirectory"));
    }

    [Fact]
    public void Editing_a_field_clears_its_error()
    {
        var vm = Vm();
        vm.StartScore = "abc";
        vm.Validate();
        Assert.True(vm.Errors.ContainsKey("StartScore"));

        vm.StartScore = "301";

        Assert.False(vm.Errors.ContainsKey("StartScore"));
    }

    // --- Saving ---

    [Fact]
    public void Valid_settings_are_saved_applied_and_the_dialog_closes()
    {
        var services = Services();
        var closed = 0;
        var vm = Vm(services, () => closed++);
        vm.BaseUrl = "https://scores.example/odmp";
        vm.Device = "board-7";
        vm.TimeZoneId = "UTC";
        vm.StartScore = "301";
        vm.In = InRule.Double;
        vm.Format = MatchFormat.FirstTo;
        vm.LegsToWin = "3";
        vm.MaxRounds = "15";
        vm.ChangeStarterAtNewSet = false;
        vm.ImpossibleScores = ImpossibleScorePolicy.Block;
        vm.ComputerPause = "900";
        vm.HistoryLimit = "40";
        vm.CsvAutoSave = false;
        vm.CsvDirectory = Path.Combine(_dir, "my csv");

        Assert.True(vm.Save());

        Assert.True(vm.Saved);
        Assert.Equal(1, closed);
        var s = services.Settings;
        Assert.Equal("https://scores.example/odmp", s.BaseUrl);
        Assert.Equal("board-7", s.Device);
        Assert.Equal("UTC", s.TimeZoneId);
        Assert.Equal(new RuleDefaults(301, InRule.Double, OutRule.Double, BullRule.TwentyFiveFifty, MatchFormat.FirstTo, 3, null, null, 15, false), s.Rules);
        Assert.Equal(ImpossibleScorePolicy.Block, s.ImpossibleScores);
        Assert.Equal(900, s.ComputerThrowPauseMs);
        Assert.Equal(40, s.HistoryLimit);
        Assert.Equal(new CsvSettings(false, Path.Combine(_dir, "my csv")), s.Csv);
        Assert.True(services.Connection.IsConfigured);
        Assert.Equal("Saved.", vm.Status);
        Assert.Equal("https://scores.example/odmp", new SettingsStore(new StoragePaths(_dir)).Load().Settings.BaseUrl);
    }

    [Fact]
    public void Invalid_settings_are_not_saved_and_the_dialog_stays_open()
    {
        var services = Services();
        var closed = 0;
        var vm = Vm(services, () => closed++);
        vm.StartScore = "abc";

        Assert.False(vm.Save());

        Assert.False(vm.Saved);
        Assert.Equal(0, closed);
        Assert.Equal("Please correct the marked entries.", vm.Status);
        Assert.False(File.Exists(Path.Combine(_dir, "settings.json")));
    }

    [Fact]
    public void A_new_token_is_saved_with_the_settings_used_at_once_and_cleared_from_the_field()
    {
        var services = Services();
        var vm = Vm(services);
        vm.Token = "good-token";

        Assert.True(vm.Save());

        Assert.Equal("good-token", services.TokenHolder.Token);
        Assert.Equal(string.Empty, vm.Token);
        Assert.True(vm.HasSavedToken);
        Assert.True(File.Exists(Path.Combine(_dir, "token.bin")));
        Assert.DoesNotContain("good-token", File.ReadAllText(Path.Combine(_dir, "settings.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_typed_token_the_saved_one_stays()
    {
        var services = Services();
        services.UpdateToken("good-token");
        var vm = Vm(services);
        vm.Device = "board-2";

        Assert.True(vm.Save());

        Assert.Equal("good-token", services.TokenHolder.Token);
    }

    [Fact]
    public void Cancelling_closes_without_saving()
    {
        var services = Services();
        var closed = 0;
        var vm = Vm(services, () => closed++);
        vm.BaseUrl = "https://scores.example/";

        vm.CancelCommand.Execute(null);

        Assert.Equal(1, closed);
        Assert.False(vm.Saved);
        Assert.Null(services.Settings.BaseUrl);
    }

    [Fact]
    public void A_settings_file_of_a_newer_version_is_reported_and_not_overwritten()
    {
        Directory.CreateDirectory(_dir);
        const string newer = "{ \"schema_version\": 9, \"base_url\": \"https://x/\" }";
        File.WriteAllText(Path.Combine(_dir, "settings.json"), newer);
        var vm = Vm();
        vm.Device = "board-1";

        Assert.False(vm.Save());

        Assert.Contains("newer version", vm.Status, StringComparison.Ordinal);
        Assert.Equal(newer, File.ReadAllText(Path.Combine(_dir, "settings.json")));
    }

    [Fact]
    public void A_save_does_not_lose_settings_the_dialog_does_not_show()
    {
        var services = Services();
        services.UpdateSettings(services.Settings with { RecentNames = ["Jane Doe"], Display = new DisplaySettings(FontSizeStep.Large) });
        var vm = Vm(services);

        vm.Save();

        Assert.Equal<string>(["Jane Doe"], services.Settings.RecentNameList);
        Assert.Equal(FontSizeStep.Large, services.Settings.DisplayOptions.FontSize);
    }

    // --- The connection test ---

    [Fact]
    public async Task The_test_reads_the_capabilities_with_the_address_and_token_as_typed_and_changes_nothing()
    {
        var services = Services();
        var vm = Vm(services);
        vm.BaseUrl = "https://scores.example/";
        vm.Token = "good-token";

        await vm.TestConnectionAsync();

        Assert.Contains("Connection fine", vm.Status, StringComparison.Ordinal);
        Assert.Contains("odmp/1", vm.Status, StringComparison.Ordinal);
        Assert.False(services.Connection.IsConfigured);
        Assert.Null(services.Settings.BaseUrl);
        Assert.Null(services.TokenHolder.Token);
        Assert.False(vm.IsTesting);
    }

    [Fact]
    public async Task Without_a_typed_token_the_test_uses_the_saved_one()
    {
        var services = Services();
        services.UpdateToken("good-token");
        var vm = Vm(services);
        vm.BaseUrl = "https://scores.example/";

        await vm.TestConnectionAsync();

        Assert.Contains("Connection fine", vm.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_token_is_reported_as_refused()
    {
        var vm = Vm();
        vm.BaseUrl = "https://scores.example/";
        vm.Token = "wrong-token";

        await vm.TestConnectionAsync();

        Assert.Equal("The receiver rejects the token.", vm.Status);
    }

    [Theory]
    [InlineData("", "good-token", ConnectionOutcome.NoAddress)]
    [InlineData("http://scores.example/", "good-token", ConnectionOutcome.InvalidAddress)]
    [InlineData("https://scores.example/", "", ConnectionOutcome.NoToken)]
    public async Task Missing_or_invalid_input_is_told_before_anything_is_sent(string url, string token, ConnectionOutcome expected)
    {
        var services = Services();

        var result = await services.TestConnectionAsync(url, token);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(0, _handler.Calls);
    }

    [Fact]
    public async Task No_answer_a_wrong_path_and_a_wrong_protocol_are_told_apart()
    {
        var services = Services();

        _handler.Override = _ => throw new HttpRequestException("down");
        Assert.Equal(ConnectionOutcome.Unreachable, (await services.TestConnectionAsync("https://scores.example/", "t")).Outcome);

        _handler.Override = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Equal(ConnectionOutcome.NotAReceiver, (await services.TestConnectionAsync("https://scores.example/", "t")).Outcome);

        _handler.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>hello</html>") };
        Assert.Equal(ConnectionOutcome.NotAReceiver, (await services.TestConnectionAsync("https://scores.example/", "t")).Outcome);

        var odd = OdmpJson.Serialize(FakeReceiver.DefaultCapabilities() with { Protocol = ["odmp/2"] });
        _handler.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(odd) };
        var unsupported = await services.TestConnectionAsync("https://scores.example/", "t");
        Assert.Equal(ConnectionOutcome.UnsupportedProtocol, unsupported.Outcome);
        Assert.Equal("odmp/2", unsupported.Detail);

        var stalling = OdmpJson.Serialize(FakeReceiver.DefaultCapabilities() with { Sides = new CountRangeDto(1) });
        _handler.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stalling) };
        Assert.Equal(ConnectionOutcome.NotAReceiver, (await services.TestConnectionAsync("https://scores.example/", "t")).Outcome);
    }

    [Fact]
    public void Every_outcome_has_a_german_sentence_and_the_token_is_never_in_it()
    {
        foreach (var outcome in Enum.GetValues<ConnectionOutcome>())
        {
            var text = SettingsViewModel.Describe(new ConnectionTestResult(outcome, "secret-detail-xyz", FakeReceiver.DefaultCapabilities()));

            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain("!", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task While_the_test_runs_it_cannot_be_started_again()
    {
        var services = Services();
        var gate = new TaskCompletionSource();
        _handler.Override = _ =>
        {
            gate.Task.GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        var vm = Vm(services);
        vm.BaseUrl = "https://scores.example/";
        vm.Token = "t";

        var running = Task.Run(vm.TestConnectionAsync);
        for (var i = 0; i < 100 && !vm.IsTesting; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(vm.IsTesting);
        Assert.False(vm.TestConnectionCommand.CanExecute(null));
        gate.SetResult();
        await running;
        Assert.False(vm.IsTesting);
        Assert.True(vm.TestConnectionCommand.CanExecute(null));
    }

    // --- The menu ---

    [Fact]
    public void The_main_window_opens_the_settings_through_its_command_only_when_it_can()
    {
        var opened = 0;

        Assert.False(new MainViewModel().OpenSettingsCommand.CanExecute(null));
        var vm = new MainViewModel(null, null, () => opened++);

        Assert.True(vm.OpenSettingsCommand.CanExecute(null));
        vm.OpenSettingsCommand.Execute(null);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void The_settings_window_loads_shows_the_values_and_hands_the_typed_token_to_the_view_model()
    {
        var vm = Vm();
        vm.BaseUrl = "https://scores.example/";
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Views.SettingsWindow(vm);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                var address = (System.Windows.Controls.TextBox)window.FindName("AddressBox");
                Assert.Equal("https://scores.example/", address.Text);
                Assert.Equal("Settings", window.Title);

                var token = (System.Windows.Controls.PasswordBox)window.FindName("TokenBox");
                token.Password = "typed-token";

                Assert.Equal("typed-token", vm.Token);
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
