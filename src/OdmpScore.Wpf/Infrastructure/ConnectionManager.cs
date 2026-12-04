using System.Net.Http;
using OdmpScore.Core;
using OdmpScore.Odmp;
using OdmpScore.Sync;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>What applying the address of the settings came to: a connection, none (no address), or an error with its code.</summary>
public sealed record ConnectionStatus(bool IsConfigured, string? ErrorCode = null, string? ErrorMessage = null);

/// <summary>What a connection test found out.</summary>
public enum ConnectionOutcome
{
    /// <summary>The receiver answered with usable capabilities and speaks ODMP v1.</summary>
    Ok,
    NoAddress,
    InvalidAddress,
    NoToken,

    /// <summary>No answer: wrong address, no network, a timeout.</summary>
    Unreachable,

    /// <summary>The receiver refused the token (401 or 403).</summary>
    Unauthorized,

    /// <summary>An answer, but not the capabilities of a receiver (wrong path, wrong server).</summary>
    NotAReceiver,

    /// <summary>A receiver that does not list <c>odmp/1</c>.</summary>
    UnsupportedProtocol,
}

/// <summary>The result of "Verbindung testen": what it came to, a detail, and the capabilities if there were any.</summary>
public sealed record ConnectionTestResult(ConnectionOutcome Outcome, string? Detail = null, CapabilitiesDto? Capabilities = null)
{
    public bool IsOk => Outcome == ConnectionOutcome.Ok;
}

/// <summary>The token in memory: read from the store once, replaced when the operator enters a new one. Never printed.</summary>
public sealed class TokenHolder
{
    private volatile string? _token;

    public TokenHolder(string? token = null) => _token = token;

    public string? Token
    {
        get => _token;
        set => _token = value;
    }

    /// <inheritdoc/>
    public override string ToString() => _token is null ? "TokenHolder { none }" : "TokenHolder { *** }";
}

/// <summary>
/// The connection to the receiver as the rest of the program sees it: sends messages, reads capabilities and resources over the
/// current transport, which is rebuilt when the address in the settings changes. Without a usable address it answers "no answer"
/// (the outbox keeps the messages and tries again), so the game never depends on the setup.
/// </summary>
public sealed class ConnectionManager : IMessageSender, IPlayerSender, ICapabilitiesFetcher, IResourceFetcher
{
    private readonly HttpClient _client;
    private readonly IClock _clock;
    private readonly TokenHolder _token;
    private volatile OdmpHttpTransport? _transport;

    /// <param name="client">The one long-lived client (certificate checks on, no redirects).</param>
    public ConnectionManager(HttpClient client, IClock clock, TokenHolder token)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(token);
        _client = client;
        _clock = clock;
        _token = token;
    }

    /// <summary>Whether there is an address to talk to.</summary>
    public bool IsConfigured => _transport is not null;

    /// <summary>
    /// Takes the address from the settings: https only, plain http for localhost only if <paramref name="allowInsecureLocalhost"/>.
    /// A blank address clears the connection; a bad one clears it too and says why.
    /// </summary>
    public ConnectionStatus Apply(string? baseUrl, bool allowInsecureLocalhost, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            _transport = null;
            return new ConnectionStatus(false);
        }

        var endpoint = ReceiverEndpoint.Create(baseUrl, timeout, allowInsecureLocalhost);
        if (!endpoint.IsSuccess)
        {
            _transport = null;
            return new ConnectionStatus(false, endpoint.Error!.Code, endpoint.Error.Message);
        }

        _transport = new OdmpHttpTransport(_client, endpoint.Value!, () => _token.Token, _clock);
        return new ConnectionStatus(true);
    }

    /// <summary>
    /// Tries an address and a token, as typed in the settings and not yet saved: reads the capabilities and checks them. Changes nothing
    /// of the connection in use.
    /// </summary>
    public async Task<ConnectionTestResult> TestAsync(string? baseUrl, string? token, bool allowInsecureLocalhost, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new ConnectionTestResult(ConnectionOutcome.NoAddress);
        }

        var endpoint = ReceiverEndpoint.Create(baseUrl, TimeSpan.FromSeconds(10), allowInsecureLocalhost);
        if (!endpoint.IsSuccess)
        {
            return new ConnectionTestResult(ConnectionOutcome.InvalidAddress, endpoint.Error!.Message);
        }

        if (string.IsNullOrEmpty(token))
        {
            return new ConnectionTestResult(ConnectionOutcome.NoToken);
        }

        var transport = new OdmpHttpTransport(_client, endpoint.Value!, () => token, _clock);
        var fetch = await transport.FetchAsync(cancellationToken).ConfigureAwait(false);
        if (fetch.Body is null)
        {
            return fetch.Error switch
            {
                "capabilities.http_401" or "capabilities.http_403" => new ConnectionTestResult(ConnectionOutcome.Unauthorized, fetch.Error),
                "capabilities.network" => new ConnectionTestResult(ConnectionOutcome.Unreachable, fetch.Error),
                _ => new ConnectionTestResult(ConnectionOutcome.NotAReceiver, fetch.Error),
            };
        }

        var read = OdmpJson.Read<CapabilitiesDto>(fetch.Body);
        if (!read.IsSuccess)
        {
            return new ConnectionTestResult(ConnectionOutcome.NotAReceiver, "capabilities.invalid");
        }

        var caps = read.Value!;
        if (CapabilitiesProvider.Validate(caps) is { } problem)
        {
            return new ConnectionTestResult(ConnectionOutcome.NotAReceiver, problem);
        }

        return CapabilityChecker.SupportsProtocol(caps)
            ? new ConnectionTestResult(ConnectionOutcome.Ok, null, caps)
            : new ConnectionTestResult(ConnectionOutcome.UnsupportedProtocol, string.Join(", ", caps.Protocol), caps);
    }

    /// <inheritdoc/>
    public Task<SendResult> SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken) =>
        _transport is { } transport
            ? transport.SendAsync(message, cancellationToken)
            : Task.FromResult(SendResult.NoAnswer("transport.not_configured"));

    /// <inheritdoc/>
    public Task<PlayerSendResult> SendPlayerAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken) =>
        _transport is { } transport
            ? transport.SendPlayerAsync(message, cancellationToken)
            : Task.FromResult(PlayerSendResult.Failed("transport.not_configured"));

    /// <inheritdoc/>
    public Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken) =>
        _transport is { } transport
            ? transport.FetchAsync(cancellationToken)
            : Task.FromResult(CapabilitiesFetch.Failure("capabilities.not_configured"));

    /// <inheritdoc/>
    public Task<HttpReply?> GetAsync(string relative, CancellationToken cancellationToken) =>
        _transport is { } transport ? transport.GetAsync(relative, cancellationToken) : Task.FromResult<HttpReply?>(null);
}
