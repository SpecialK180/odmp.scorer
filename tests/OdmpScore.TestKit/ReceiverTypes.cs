using System.Text;
using OdmpScore.Core;

namespace OdmpScore.TestKit;

/// <summary>A clock the test moves by hand (also used by the receiver for its answers, its rate limit and the age check).</summary>
public sealed class ManualClock : IClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 11, 13, 9, 0, 0, TimeSpan.FromHours(1));

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A request to the receiver as the HTTPS binding sees it (protocol section 13), without the network.</summary>
/// <param name="Method"><c>POST</c> or <c>GET</c>.</param>
/// <param name="Path">The path below the base URL, e.g. <c>/v1/messages</c>.</param>
/// <param name="Authorization">The value of the <c>Authorization</c> header, or <c>null</c>.</param>
/// <param name="Body">The request body.</param>
public sealed record ReceiverRequest(string Method, string Path, string? Authorization, byte[] Body)
{
    /// <summary>A <c>POST /v1/messages</c> with a bearer token (none if <paramref name="token"/> is <c>null</c>).</summary>
    public static ReceiverRequest Post(string? token, byte[] body) =>
        new("POST", "/v1/messages", token is null ? null : "Bearer " + token, body);

    /// <summary>A <c>POST /v1/messages</c> with a text body (UTF-8 without byte order mark).</summary>
    public static ReceiverRequest Post(string? token, string json) => Post(token, new UTF8Encoding(false).GetBytes(json));

    public static ReceiverRequest Get(string? token, string path) =>
        new("GET", path, token is null ? null : "Bearer " + token, []);
}

/// <summary>
/// The answer of the receiver. <see cref="Lost"/>: nothing arrives (a timeout for the sender). <see cref="Delay"/>: how long
/// the answer is delayed, for the test to apply to its clock.
/// </summary>
public sealed record ReceiverResponse(
    int Status,
    string? Body,
    int? RetryAfter = null,
    bool Lost = false,
    TimeSpan Delay = default,
    string ContentType = "application/json; charset=utf-8")
{
    /// <summary>No answer at all.</summary>
    public static ReceiverResponse NoAnswer { get; } = new(0, null, Lost: true);
}

/// <summary>How a token is restricted (protocol section 4); a restricted operation is answered with <c>forbidden</c>.</summary>
/// <param name="AllowedTypes">The message types the token may send, or <c>null</c> for all.</param>
/// <param name="Device">The <c>source.device</c> the token is tied to, or <c>null</c> for any.</param>
/// <param name="ReadOnly">The token may read but not send.</param>
public sealed record TokenRestriction(IReadOnlyCollection<string>? AllowedTypes = null, string? Device = null, bool ReadOnly = false);

/// <summary>At most <paramref name="Requests"/> requests per token within <paramref name="Window"/>.</summary>
public sealed record RateLimit(int Requests, TimeSpan Window);

/// <summary>A fault the receiver shows for the next request(s) (see <see cref="FakeReceiver.Inject"/>).</summary>
public sealed class Fault
{
    private Fault(FaultKind kind, int status, string? body, TimeSpan delay)
    {
        Kind = kind;
        Status = status;
        Body = body;
        DelayTime = delay;
    }

    internal enum FaultKind
    {
        LoseRequest,
        LoseResponse,
        ServerError,
        Delay,
        Respond,
    }

    internal FaultKind Kind { get; }

    internal int Status { get; }

    internal string? Body { get; }

    internal TimeSpan DelayTime { get; }

    /// <summary>The request is processed but the answer never arrives.</summary>
    public static Fault LoseResponse() => new(FaultKind.LoseResponse, 0, null, TimeSpan.Zero);

    /// <summary>The request never reaches the receiver: nothing is processed, nothing answered.</summary>
    public static Fault LoseRequest() => new(FaultKind.LoseRequest, 0, null, TimeSpan.Zero);

    /// <summary>The receiver fails with a status (default 500) and no body; nothing is processed.</summary>
    public static Fault ServerError(int status = 500) => new(FaultKind.ServerError, status, null, TimeSpan.Zero);

    /// <summary>The request is processed and answered, but the answer is delayed.</summary>
    public static Fault Delay(TimeSpan delay) => new(FaultKind.Delay, 0, null, delay);

    /// <summary>The receiver answers with this status and body whatever was asked; nothing is processed.</summary>
    public static Fault Respond(int status, string? body) => new(FaultKind.Respond, status, body, TimeSpan.Zero);
}
