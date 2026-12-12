using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>
/// Hands settings over the home network: sends them as one UDP broadcast and listens for those of the other boards. A message is
/// believed only if it is signed with the passphrase of the boards (<see cref="SettingsSharing"/>); receiving can be switched off.
/// Nothing in here throws at the program: a port that is taken or a network that is down only means nothing is received or sent.
/// </summary>
public sealed class SettingsSyncService : IDisposable
{
    /// <summary>The UDP port the boards listen on.</summary>
    public const int DefaultPort = 45454;

    private readonly int _port;
    private readonly Func<string?> _passphrase;
    private readonly Func<bool> _receiveEnabled;
    private readonly Func<string> _device;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<SharedSettings, string> _received;
    private readonly Action<string>? _log;
    private readonly Func<IReadOnlyList<IPEndPoint>> _targets;
    private readonly Dictionary<Guid, long> _lastSeen = [];
    private readonly CancellationTokenSource _stop = new();
    private UdpClient? _listener;

    /// <param name="port">The UDP port to listen on and to send to.</param>
    /// <param name="passphrase">The passphrase now saved (a message is only read when one is set).</param>
    /// <param name="receiveEnabled">Whether messages are taken over.</param>
    /// <param name="device">The device name sent along, so the operator sees where the settings came from.</param>
    /// <param name="received">Called (on a background thread) with settings that were received and their sender.</param>
    /// <param name="targets">Where to send; by default the broadcast address of every network of this computer.</param>
    public SettingsSyncService(
        int port,
        Func<string?> passphrase,
        Func<bool> receiveEnabled,
        Func<string> device,
        Action<SharedSettings, string> received,
        Func<DateTimeOffset>? now = null,
        Func<IReadOnlyList<IPEndPoint>>? targets = null,
        Action<string>? log = null)
    {
        _port = port;
        _passphrase = passphrase;
        _receiveEnabled = receiveEnabled;
        _device = device;
        _received = received;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _targets = targets ?? (() => BroadcastTargets(port));
        _log = log;
    }

    /// <summary>Identifies this running program, so it does not take over its own broadcast.</summary>
    public Guid Origin { get; } = Guid.NewGuid();

    /// <summary>Whether the port is open for listening.</summary>
    public bool IsListening => _listener is not null;

    /// <summary>The port in use (useful when 0 was asked for).</summary>
    public int Port => (_listener?.Client.LocalEndPoint as IPEndPoint)?.Port ?? _port;

    /// <summary>Opens the port and starts listening. Returns <c>false</c> if the port cannot be used (taken by another program, no network).</summary>
    public bool Start()
    {
        if (_listener is not null)
        {
            return true;
        }

        UdpClient client;
        try
        {
            client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
        }
        catch (SocketException ex)
        {
            _log?.Invoke($"Settings sharing: port {_port} cannot be opened ({ex.SocketErrorCode}).");
            return false;
        }

        _listener = client;
        var token = _stop.Token;
        _ = Task.Run(() => ListenAsync(client, token));
        return true;
    }

    /// <summary>Sends the settings to the other boards. Returns how many networks the message went to (0: nothing was sent).</summary>
    public async Task<int> SendAsync(SharedSettings settings, string passphrase, CancellationToken cancellationToken = default)
    {
        if (!SettingsSharing.IsUsablePassphrase(passphrase))
        {
            return 0;
        }

        var message = SettingsSharing.Pack(settings, passphrase, Origin, _device(), _now());
        var sent = 0;
        using var client = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        foreach (var target in _targets())
        {
            try
            {
                await client.SendAsync(message, target, cancellationToken).ConfigureAwait(false);
                sent++;
            }
            catch (SocketException ex)
            {
                _log?.Invoke($"Settings sharing: sending to {target} failed ({ex.SocketErrorCode}).");
            }
        }

        return sent;
    }

    /// <summary>The broadcast address of every network of this computer that is up (and not the loopback).</summary>
    public static IReadOnlyList<IPEndPoint> BroadcastTargets(int port)
    {
        var result = new List<IPEndPoint>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                    {
                        continue;
                    }

                    var address = unicast.Address.GetAddressBytes();
                    var mask = unicast.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++)
                    {
                        broadcast[i] = (byte)(address[i] | ~mask[i]);
                    }

                    var endpoint = new IPEndPoint(new IPAddress(broadcast), port);
                    if (!result.Contains(endpoint))
                    {
                        result.Add(endpoint);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No list of networks: the general broadcast below is still tried.
        }

        if (result.Count == 0)
        {
            result.Add(new IPEndPoint(IPAddress.Broadcast, port));
        }

        return result;
    }

    private async Task ListenAsync(UdpClient client, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult datagram;
            try
            {
                datagram = await client.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // A reset of the network or an ICMP answer to an earlier send: go on listening.
                continue;
            }

            try
            {
                Handle(datagram.Buffer);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log?.Invoke($"Settings sharing: a message could not be handled ({ex.GetType().Name}).");
            }
        }
    }

    private void Handle(byte[] data)
    {
        var passphrase = _passphrase();
        if (!_receiveEnabled() || !SettingsSharing.IsUsablePassphrase(passphrase))
        {
            return;
        }

        var message = SettingsSharing.Unpack(data, passphrase!, Origin, _now());
        if (message.Outcome != SharingOutcome.Ok || message.Settings is null)
        {
            if (message.Outcome is SharingOutcome.WrongSignature or SharingOutcome.Expired)
            {
                _log?.Invoke($"Settings sharing: a message from '{message.Sender}' was not taken over ({message.Outcome}).");
            }

            return;
        }

        // A message that was heard twice (two networks) or played back later is not applied again.
        lock (_lastSeen)
        {
            if (_lastSeen.TryGetValue(message.Origin, out var last) && message.SentAtMs <= last)
            {
                return;
            }

            _lastSeen[message.Origin] = message.SentAtMs;
        }

        _received(message.Settings, message.Sender);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Dispose();
        _listener = null;
        _stop.Dispose();
    }
}
