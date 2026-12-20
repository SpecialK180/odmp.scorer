using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class SettingsNetworkTests : IDisposable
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

    private SettingsViewModel Vm()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), machineName: "TESTPC");
        _created.Add(services);
        return new SettingsViewModel(services);
    }

    [Fact]
    public void The_network_options_are_saved_with_the_settings()
    {
        var vm = Vm();
        vm.SyncPassphrase = "  homenets ";
        vm.SyncReceive = true;

        var settings = vm.ToSettings();

        Assert.True(settings.SyncReceive);
        Assert.Equal("homenets", settings.SyncPassphrase);
    }

    [Fact]
    public void A_too_short_passphrase_is_an_error()
    {
        var vm = Vm();
        vm.SyncPassphrase = "abc";

        Assert.True(vm.Validate().ContainsKey(nameof(SettingsViewModel.SyncPassphrase)));
    }

    [Fact]
    public async Task Sending_hands_over_the_values_typed_in_the_dialog()
    {
        var vm = Vm();
        vm.StartScore = "301";
        vm.SyncPassphrase = "homenets";
        SharedSettings? sent = null;
        string? usedPassphrase = null;
        vm.SendToNetwork = (shared, passphrase) =>
        {
            sent = shared;
            usedPassphrase = passphrase;
            return Task.FromResult(2);
        };

        await vm.SendToNetworkCommand.ExecuteAsync(null);

        Assert.Equal(301, sent!.Rules.StartScore);
        Assert.Equal("homenets", usedPassphrase);
        Assert.Contains("2", vm.Status);
    }

    [Fact]
    public async Task Sending_needs_a_passphrase_and_valid_fields()
    {
        var vm = Vm();
        var calls = 0;
        vm.SendToNetwork = (_, _) =>
        {
            calls++;
            return Task.FromResult(1);
        };

        await vm.SendToNetworkCommand.ExecuteAsync(null);
        vm.SyncPassphrase = "homenets";
        vm.StartScore = "abc";
        await vm.SendToNetworkCommand.ExecuteAsync(null);

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Nothing_found_to_send_to_is_told()
    {
        var vm = Vm();
        vm.SyncPassphrase = "homenets";
        vm.SendToNetwork = (_, _) => Task.FromResult(0);

        await vm.SendToNetworkCommand.ExecuteAsync(null);

        Assert.Equal(Strings.Get("Settings.Net.NothingSent"), vm.Status);
    }

    [Fact]
    public void Shared_display_settings_reach_the_main_window_but_not_full_screen()
    {
        var main = new MainViewModel(new DisplaySettings(Fullscreen: true, ShowDebugStatus: true));

        main.ApplySharedDisplay(new DisplaySettings(
            FontSize: FontSizeStep.Large,
            Theme: ThemeChoice.Custom,
            ShowScoreTable: false,
            CustomColors: new Dictionary<string, string> { ["Accent"] = "#112233" },
            CustomBase: ThemeChoice.Dark));

        Assert.Equal(FontSizeStep.Large, main.FontSize);
        Assert.Equal(ThemeChoice.Custom, main.Theme);
        Assert.Equal(ThemeChoice.Dark, main.CustomBase);
        Assert.Equal("#112233", main.CustomColors!["Accent"]);
        Assert.False(main.ShowScoreTable);
        Assert.True(main.Fullscreen);
        Assert.True(main.ShowDebugStatus);
    }
}
