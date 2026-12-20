using System.Net;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Wpf.Infrastructure;

namespace OdmpScore.Wpf.Tests;

// Real UDP on the loopback address, with an own port for each test; nothing leaves the computer.
public sealed class SettingsSyncServiceTests : IDisposable
{
    private const string Pass = "homenets";
    private readonly List<SettingsSyncService> _created = [];

    public void Dispose()
    {
        foreach (var s in _created)
        {
            s.Dispose();
        }
    }

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    private SettingsSyncService Make(int port, string device, Func<bool> receive, Func<string?> pass, List<(SharedSettings Settings, string Sender)> into, int sendPort = 0)
    {
        var service = new SettingsSyncService(
            port,
            pass,
            receive,
            () => device,
            (shared, sender) =>
            {
                lock (into)
                {
                    into.Add((shared, sender));
                }
            },
            targets: () => [new IPEndPoint(IPAddress.Loopback, sendPort == 0 ? port : sendPort)]);
        _created.Add(service);
        return service;
    }

    private static SharedSettings Shared(int start = 301) => SettingsSharing.From(AppSettings.Default with { Rules = new RuleDefaults(StartScore: start) });

    private static async Task<bool> WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(30);
        }

        return condition();
    }

    [Fact]
    public async Task A_board_that_accepts_settings_takes_over_what_another_sends()
    {
        var port = FreePort();
        var got = new List<(SharedSettings Settings, string Sender)>();
        var receiver = Make(port, "tafel-2", () => true, () => Pass, got);
        var sender = Make(0, "tafel-1", () => false, () => Pass, [], port);
        Assert.True(receiver.Start());

        var sent = await sender.SendAsync(Shared(), Pass);

        Assert.Equal(1, sent);
        Assert.True(await WaitFor(() => got.Count == 1));
        Assert.Equal(301, got[0].Settings.Rules.StartScore);
        Assert.Equal("tafel-1", got[0].Sender);
    }

    [Fact]
    public async Task A_board_with_receiving_switched_off_ignores_the_message()
    {
        var port = FreePort();
        var got = new List<(SharedSettings Settings, string Sender)>();
        var receiver = Make(port, "tafel-2", () => false, () => Pass, got);
        var sender = Make(0, "tafel-1", () => false, () => Pass, [], port);
        Assert.True(receiver.Start());

        await sender.SendAsync(Shared(), Pass);
        await Task.Delay(300);

        Assert.Empty(got);
    }

    [Fact]
    public async Task A_message_signed_with_another_passphrase_is_ignored()
    {
        var port = FreePort();
        var got = new List<(SharedSettings Settings, string Sender)>();
        var receiver = Make(port, "tafel-2", () => true, () => Pass, got);
        var sender = Make(0, "tafel-1", () => false, () => "fremdes-kennwort", [], port);
        Assert.True(receiver.Start());

        await sender.SendAsync(Shared(), "fremdes-kennwort");
        await Task.Delay(300);

        Assert.Empty(got);
    }

    [Fact]
    public async Task A_board_does_not_take_over_its_own_message()
    {
        var port = FreePort();
        var got = new List<(SharedSettings Settings, string Sender)>();
        var board = Make(port, "tafel-1", () => true, () => Pass, got);
        Assert.True(board.Start());

        await board.SendAsync(Shared(), Pass);
        await Task.Delay(300);

        Assert.Empty(got);
    }

    [Fact]
    public async Task Sending_without_a_usable_passphrase_sends_nothing()
    {
        var sender = Make(0, "tafel-1", () => false, () => null, [], FreePort());

        Assert.Equal(0, await sender.SendAsync(Shared(), "abc"));
    }

    [Fact]
    public async Task A_taken_port_is_reported_and_does_not_throw()
    {
        var port = FreePort();
        using var blocker = new System.Net.Sockets.UdpClient();
        blocker.ExclusiveAddressUse = true;
        blocker.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        var service = Make(port, "tafel-2", () => true, () => Pass, []);

        Assert.False(service.Start());
        Assert.False(service.IsListening);
        await Task.CompletedTask;
    }

    [Fact]
    public void Without_a_list_of_networks_the_general_broadcast_is_the_fallback()
    {
        var targets = SettingsSyncService.BroadcastTargets(SettingsSyncService.DefaultPort);

        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.Equal(SettingsSyncService.DefaultPort, t.Port));
    }
}
