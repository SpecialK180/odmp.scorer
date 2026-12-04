using System.Net;
using System.Net.Http.Headers;
using System.Text;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

internal sealed record SeenRequest(string Method, Uri Uri, string? Authorization, string? ContentType, byte[] Body);

/// <summary>An <see cref="HttpMessageHandler"/> that answers from a function and records what it was asked.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, byte[], CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    public List<SeenRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        Requests.Add(new SeenRequest(
            request.Method.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.ToString(),
            body));
        return await answer(request, body, cancellationToken);
    }
}

internal static class Handlers
{
    /// <summary>Lets a <see cref="FakeReceiver"/> answer; a lost answer becomes a network fault.</summary>
    public static StubHandler For(FakeReceiver receiver) => new((request, body, _) =>
    {
        var auth = request.Headers.Authorization?.ToString();
        var response = receiver.Handle(new ReceiverRequest(request.Method.Method, request.RequestUri!.PathAndQuery, auth, body));
        if (response.Lost)
        {
            throw new HttpRequestException("connection lost");
        }

        var message = new HttpResponseMessage((HttpStatusCode)response.Status);
        if (response.Body is not null)
        {
            message.Content = new StringContent(response.Body, Encoding.UTF8, "application/json");
        }

        if (response.RetryAfter is { } seconds)
        {
            message.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }

        return Task.FromResult(message);
    });

    public static StubHandler Throwing(Exception exception) => new((_, _, _) => throw exception);

    /// <summary>Never answers; ends only when cancelled.</summary>
    public static StubHandler Hanging() => new(async (_, _, token) =>
    {
        await Task.Delay(Timeout.Infinite, token);
        return new HttpResponseMessage();
    });

    public static StubHandler Status(int status, string? body = null, Action<HttpResponseMessage>? edit = null) => new((_, _, _) =>
    {
        var message = new HttpResponseMessage((HttpStatusCode)status);
        if (body is not null)
        {
            message.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        edit?.Invoke(message);
        return Task.FromResult(message);
    });
}
