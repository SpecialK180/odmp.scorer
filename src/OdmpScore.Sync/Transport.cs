using System.Text;
using System.Text.Json;
using OdmpScore.Core;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>What became of one attempt to send a message (protocol section 13).</summary>
public enum SendKind
{
    /// <summary>A valid <c>ack</c>.</summary>
    Acknowledged,

    /// <summary>A <c>reject</c>, or one of 401/403/413/429 (the status is the code even without a body).</summary>
    Rejected,

    /// <summary>No usable answer (timeout, network fault, 408, 5xx, garbage): retry unchanged.</summary>
    NoAnswer,

    /// <summary>Any other status without a <c>reject</c> (400, 404, 405, 415, …): a setup fault, handled like <c>unauthorized</c>.</summary>
    SetupFault,
}

/// <summary>The outcome of sending one message. Texts of the receiver are data: show them, never interpret them.</summary>
public sealed record SendResult
{
    private SendResult(SendKind kind, AckDto? ack, RejectDto? reject, int? status, string? detail)
    {
        Kind = kind;
        Ack = ack;
        Reject = reject;
        Status = status;
        Detail = detail;
    }

    public SendKind Kind { get; }

    /// <summary>The answer, if <see cref="Kind"/> is <see cref="SendKind.Acknowledged"/>.</summary>
    public AckDto? Ack { get; }

    /// <summary>The reject, if <see cref="Kind"/> is <see cref="SendKind.Rejected"/>; <c>RetryAfter</c> is filled for <c>rate_limited</c> when the receiver said how long.</summary>
    public RejectDto? Reject { get; }

    /// <summary>The HTTP status, when there was an answer.</summary>
    public int? Status { get; }

    /// <summary>Why there was no answer, or what the setup fault was.</summary>
    public string? Detail { get; }

    public static SendResult Acknowledged(AckDto ack, int status = 200) => new(SendKind.Acknowledged, ack, null, status, null);

    public static SendResult Rejected(RejectDto reject, int? status = null) => new(SendKind.Rejected, null, reject, status, null);

    public static SendResult NoAnswer(string reason, int? status = null) => new(SendKind.NoAnswer, null, null, status, reason);

    public static SendResult SetupFault(int status, string detail) => new(SendKind.SetupFault, null, null, status, detail);
}

/// <summary>What became of a <c>player.create</c>: the stored player, a reject (e.g. <c>player_conflict</c>), or no usable answer.</summary>
public sealed record PlayerSendResult
{
    private PlayerSendResult(PlayerAckDto? ack, RejectDto? reject, int? status, string? detail)
    {
        Ack = ack;
        Reject = reject;
        Status = status;
        Detail = detail;
    }

    /// <summary>The <c>player.ack</c>, if the receiver stored or found the player.</summary>
    public PlayerAckDto? Ack { get; }

    /// <summary>The <c>reject</c> (also one made of 401/403/413/429 without a body).</summary>
    public RejectDto? Reject { get; }

    public int? Status { get; }

    /// <summary>Why there was no usable answer.</summary>
    public string? Detail { get; }

    public static PlayerSendResult Acknowledged(PlayerAckDto ack) => new(ack, null, 200, null);

    public static PlayerSendResult Rejected(RejectDto reject, int? status = null) => new(null, reject, status, null);

    public static PlayerSendResult Failed(string detail, int? status = null) => new(null, null, status, detail);
}

/// <summary>Asks the receiver to create a player (protocol section 12); the answer is read at once, there is no outbox.</summary>
public interface IPlayerSender
{
    /// <summary>Sends a serialized <c>player.create</c>; never throws except on cancellation.</summary>
    Task<PlayerSendResult> SendPlayerAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken);
}

/// <summary>Sends a serialized message to the receiver.</summary>
public interface IMessageSender
{
    /// <summary>Sends the bytes as they are (a sent message is immutable); never throws except on cancellation.</summary>
    Task<SendResult> SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken);
}

/// <summary>The status and body of a <c>GET</c>; a fetcher returns <c>null</c> when nothing usable arrived.</summary>
public sealed record HttpReply(int Status, string? Body);

/// <summary>Reads a path of the receiver (relative to the base URL); implemented by the HTTP transport.</summary>
public interface IResourceFetcher
{
    /// <summary>Asks for <paramref name="relative"/> (no leading slash, may carry a query); <c>null</c> if there was no answer.</summary>
    Task<HttpReply?> GetAsync(string relative, CancellationToken cancellationToken);
}

/// <summary>Where the receiver is and how long to wait for it.</summary>
public sealed record ReceiverEndpoint
{
    /// <summary>The default time to wait for an answer.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private ReceiverEndpoint(Uri baseUri, TimeSpan timeout)
    {
        BaseUri = baseUri;
        Timeout = timeout;
    }

    /// <summary>The base URL, always ending in a slash.</summary>
    public Uri BaseUri { get; }

    public TimeSpan Timeout { get; }

    /// <summary>
    /// Checks a base URL: <c>https</c> only, with a host, without user info, query or fragment. Plain <c>http</c> is accepted
    /// only for <c>localhost</c> and only when <paramref name="allowInsecureLocalhost"/> is set (developer switch).
    /// </summary>
    public static Result<ReceiverEndpoint> Create(string? url, TimeSpan? timeout = null, bool allowInsecureLocalhost = false)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            return Result<ReceiverEndpoint>.Fail("endpoint.url", "The address of the receiver is not a valid URL.");
        }

        var secure = uri.Scheme == Uri.UriSchemeHttps;
        var local = uri.Scheme == Uri.UriSchemeHttp && allowInsecureLocalhost && uri.IsLoopback;
        if (!secure && !local)
        {
            return Result<ReceiverEndpoint>.Fail("endpoint.scheme", "The address of the receiver must start with https://.");
        }

        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return Result<ReceiverEndpoint>.Fail("endpoint.url", "The address must not contain user info, a query or a fragment.");
        }

        var time = timeout ?? DefaultTimeout;
        if (time <= TimeSpan.Zero)
        {
            return Result<ReceiverEndpoint>.Fail("endpoint.timeout", "The timeout must be positive.");
        }

        var text = uri.AbsoluteUri;
        var normalised = new Uri(text.EndsWith('/') ? text : text + "/");
        return Result<ReceiverEndpoint>.Success(new ReceiverEndpoint(normalised, time));
    }
}

/// <summary>
/// The HTTPS binding of ODMP (section 13): sends messages and reads capabilities. Uses one long-lived <see cref="HttpClient"/>
/// (certificate checks on, no redirects to be followed by the client) and puts the token only into the <c>Authorization</c>
/// header of each request: it is never logged, never part of a result and never part of a message.
/// </summary>
public sealed class OdmpHttpTransport : IMessageSender, IPlayerSender, ICapabilitiesFetcher, IResourceFetcher
{
    private const int MaxResponseBytes = 1 << 20;
    private const int MaxTextLength = 500;

    private readonly HttpClient _client;
    private readonly ReceiverEndpoint _endpoint;
    private readonly Func<string?> _token;
    private readonly IClock _clock;

    /// <param name="client">Long-lived; its own timeout is not used, the endpoint's is.</param>
    /// <param name="endpoint">The checked base URL.</param>
    /// <param name="token">Reads the current token, or <c>null</c> if none is set.</param>
    /// <param name="clock">Resolves a <c>Retry-After</c> given as a date.</param>
    public OdmpHttpTransport(HttpClient client, ReceiverEndpoint endpoint, Func<string?> token, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(clock);
        _client = client;
        _endpoint = endpoint;
        _token = token;
        _clock = clock;
    }

    /// <inheritdoc/>
    public async Task<SendResult> SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        var token = _token();
        if (string.IsNullOrEmpty(token))
        {
            return SendResult.Rejected(new RejectDto(OdmpErrorCodes.Unauthorized, "No token is set."));
        }

        var raw = await ExchangeAsync(HttpMethod.Post, "v1/messages", message, token, cancellationToken).ConfigureAwait(false);
        return raw is null ? SendResult.NoAnswer("transport.no_response") : Classify(raw);
    }

    /// <inheritdoc/>
    public async Task<PlayerSendResult> SendPlayerAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        var token = _token();
        if (string.IsNullOrEmpty(token))
        {
            return PlayerSendResult.Rejected(new RejectDto(OdmpErrorCodes.Unauthorized, "No token is set."));
        }

        var raw = await ExchangeAsync(HttpMethod.Post, "v1/messages", message, token, cancellationToken).ConfigureAwait(false);
        if (raw is null)
        {
            return PlayerSendResult.Failed("transport.no_response");
        }

        var answer = ReadAnswer(raw.Body);
        switch (raw.Status)
        {
            case 200:
                return answer switch
                {
                    { PlayerAck: { } ack } => PlayerSendResult.Acknowledged(ack),
                    { Reject: { } reject } => PlayerSendResult.Rejected(Trim(reject), 200),
                    _ => PlayerSendResult.Failed("transport.invalid_answer", 200),
                };
            case 401 or 403 or 413 or 429:
                var rejected = Classify(raw).Reject;
                return rejected is null ? PlayerSendResult.Failed("transport.invalid_answer", raw.Status) : PlayerSendResult.Rejected(rejected, raw.Status);
            case 408 or >= 500 and <= 599:
                return PlayerSendResult.Failed("transport.http_" + raw.Status, raw.Status);
        }

        return answer.Reject is { } other
            ? PlayerSendResult.Rejected(Trim(other), raw.Status)
            : PlayerSendResult.Failed($"transport.http_{raw.Status}", raw.Status);
    }

    /// <inheritdoc/>
    public async Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken)
    {
        var token = _token();
        if (string.IsNullOrEmpty(token))
        {
            return CapabilitiesFetch.Failure("capabilities.no_token");
        }

        var raw = await ExchangeAsync(HttpMethod.Get, "v1/capabilities", default, token, cancellationToken).ConfigureAwait(false);
        if (raw is null)
        {
            return CapabilitiesFetch.Failure("capabilities.network");
        }

        return raw.Status == 200 && raw.Body is not null
            ? CapabilitiesFetch.Success(raw.Body)
            : CapabilitiesFetch.Failure($"capabilities.http_{raw.Status}");
    }

    /// <inheritdoc/>
    public async Task<HttpReply?> GetAsync(string relative, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(relative);
        var token = _token();
        if (string.IsNullOrEmpty(token))
        {
            return new HttpReply(401, null);
        }

        var raw = await ExchangeAsync(HttpMethod.Get, relative, default, token, cancellationToken).ConfigureAwait(false);
        return raw is null ? null : new HttpReply(raw.Status, raw.Body);
    }

    private sealed record RawResponse(int Status, string? Body, int? RetryAfterSeconds);

    // Null: nothing usable arrived (network fault, timeout). A cancellation by the caller is passed on. The token is the one the caller
    // checked, read once: a token changed or removed meanwhile does not turn into an empty "Bearer " header.
    private async Task<RawResponse?> ExchangeAsync(HttpMethod method, string path, ReadOnlyMemory<byte> body, string token, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_endpoint.Timeout);
        try
        {
            using var request = new HttpRequestMessage(method, new Uri(_endpoint.BaseUri, path));
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            if (method == HttpMethod.Post)
            {
                request.Content = new ReadOnlyMemoryContent(body);
                request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=utf-8");
            }

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var retryAfter = RetryAfterSeconds(response);

            string? text = null;
            try
            {
                await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false);
                text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                // The status still tells what the receiver meant; the body is lost or too large.
            }

            return new RawResponse(status, text, retryAfter);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private int? RetryAfterSeconds(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return (int)Math.Clamp(Math.Ceiling(delta.TotalSeconds), 0, int.MaxValue);
        }

        if (header?.Date is { } date)
        {
            return (int)Math.Clamp(Math.Ceiling((date - _clock.Now).TotalSeconds), 0, int.MaxValue);
        }

        return null;
    }

    private static SendResult Classify(RawResponse raw)
    {
        var status = raw.Status;
        var answer = ReadAnswer(raw.Body);

        switch (status)
        {
            case 200:
                return answer switch
                {
                    { Ack: { } ack } => SendResult.Acknowledged(ack, status),
                    { Reject: { } reject } => SendResult.Rejected(Trim(reject), status),
                    _ => SendResult.NoAnswer("transport.invalid_answer", status),
                };
            case 401:
                return StatusReject(OdmpErrorCodes.Unauthorized, "The receiver refused the token.", answer, null, status);
            case 403:
                return StatusReject(OdmpErrorCodes.Forbidden, "The token may not do this.", answer, null, status);
            case 413:
                return StatusReject(OdmpErrorCodes.TooLarge, "The receiver refused the message as too large.", answer, null, status);
            case 429:
                return StatusReject(OdmpErrorCodes.RateLimited, "Too many requests.", answer, raw.RetryAfterSeconds, status);
            case 408 or >= 500 and <= 599:
                return SendResult.NoAnswer("transport.http_" + status, status);
        }

        return answer.Reject is { } other
            ? SendResult.Rejected(Trim(other), status)
            : SendResult.SetupFault(status, $"The receiver answered with HTTP {status}.");
    }

    // The status is the code, a body (if valid) only adds the message and, for rate_limited, the wait.
    private static SendResult StatusReject(string code, string fallback, Answer answer, int? headerRetryAfter, int status)
    {
        var body = answer.Reject;
        var message = string.IsNullOrWhiteSpace(body?.Message) ? fallback : Limit(body.Message);
        int? retry = code == OdmpErrorCodes.RateLimited ? headerRetryAfter ?? body?.RetryAfter : null;
        return SendResult.Rejected(new RejectDto(code, message, retry), status);
    }

    private static RejectDto Trim(RejectDto reject) => reject with { Message = Limit(reject.Message) };

    private static string Limit(string text) => text.Length <= MaxTextLength ? text : text[..MaxTextLength];

    private sealed record Answer(AckDto? Ack, RejectDto? Reject, PlayerAckDto? PlayerAck = null);

    // A stored player needs the id the receiver assigned; the sender uses it from now on.
    private static bool IsUsable(PlayerAckDto ack) => !string.IsNullOrEmpty(ack.Player.Id) && !string.IsNullOrWhiteSpace(ack.Player.Name);

    // Defensive: unknown members are ignored and the protocol member is not checked; only type and payload count.
    private static Answer ReadAnswer(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return new Answer(null, null);
        }

        var envelope = OdmpJson.Read<Envelope<JsonElement>>(body);
        if (!envelope.IsSuccess)
        {
            return new Answer(null, null);
        }

        var message = envelope.Value!;
        return message.Type switch
        {
            OdmpTypes.Ack => new Answer(OdmpJson.ReadPayload<AckDto>(message.Payload) is { IsSuccess: true } ack && ack.Value!.Revision >= 1 ? ack.Value : null, null),
            OdmpTypes.Reject => new Answer(null, OdmpJson.ReadPayload<RejectDto>(message.Payload) is { IsSuccess: true } reject ? reject.Value : null),
            OdmpTypes.PlayerAck => new Answer(null, null, OdmpJson.ReadPayload<PlayerAckDto>(message.Payload) is { IsSuccess: true } stored && IsUsable(stored.Value!) ? stored.Value : null),
            _ => new Answer(null, null),
        };
    }
}
