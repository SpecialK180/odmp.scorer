using System.Globalization;
using System.Net.Http.Headers;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public class TransportTests
{
    private const string Token = "s3cret-token-value";

    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private string? _token = Token;

    public TransportTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken(Token, "acc");
    }

    private static ReceiverEndpoint Endpoint(string url = "https://scores.example/", TimeSpan? timeout = null) =>
        ReceiverEndpoint.Create(url, timeout).Value!;

    private OdmpHttpTransport Transport(HttpMessageHandler handler, ReceiverEndpoint? endpoint = null) =>
        new(new HttpClient(handler), endpoint ?? Endpoint(), () => _token, _clock);

    private static Task<SendResult> Send(OdmpHttpTransport transport, byte[]? body = null, CancellationToken ct = default) =>
        transport.SendAsync(body ?? TestMessages.Bytes(TestMessages.Completed()), ct);

    private string RejectBody(string code, string message, int? retryAfter = null) =>
        OdmpJson.Serialize(new Envelope<RejectDto>(OdmpProtocol.V1, OdmpTypes.Reject, _clock.Now, new SourceDto("receiver", "1"), new RejectDto(code, message, retryAfter)));

    // --- The endpoint ---

    [Theory]
    [InlineData("https://scores.example", "https://scores.example/")]
    [InlineData("https://scores.example/", "https://scores.example/")]
    [InlineData("https://scores.example/odmp", "https://scores.example/odmp/")]
    [InlineData("  https://scores.example:8443/api/ ", "https://scores.example:8443/api/")]
    public void An_https_address_is_accepted_and_ends_in_a_slash(string input, string expected)
    {
        var result = ReceiverEndpoint.Create(input);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value!.BaseUri.AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(15), result.Value.Timeout);
    }

    [Theory]
    [InlineData(null, "endpoint.url")]
    [InlineData("", "endpoint.url")]
    [InlineData("scores.example", "endpoint.url")]
    [InlineData("http://scores.example/", "endpoint.scheme")]
    [InlineData("ftp://scores.example/", "endpoint.scheme")]
    [InlineData("http://localhost:8080/", "endpoint.scheme")]
    [InlineData("https://user:pw@scores.example/", "endpoint.url")]
    [InlineData("https://scores.example/?x=1", "endpoint.url")]
    [InlineData("https://scores.example/#top", "endpoint.url")]
    public void Anything_but_a_plain_https_address_is_refused(string? input, string code)
    {
        var result = ReceiverEndpoint.Create(input);

        Assert.False(result.IsSuccess);
        Assert.Equal(code, result.Error.Code);
    }

    [Fact]
    public void Plain_http_is_possible_only_for_localhost_with_the_developer_switch()
    {
        Assert.True(ReceiverEndpoint.Create("http://localhost:8080/", null, allowInsecureLocalhost: true).IsSuccess);
        Assert.True(ReceiverEndpoint.Create("http://127.0.0.1/", null, allowInsecureLocalhost: true).IsSuccess);
        Assert.False(ReceiverEndpoint.Create("http://scores.example/", null, allowInsecureLocalhost: true).IsSuccess);
        Assert.False(ReceiverEndpoint.Create("http://localhost.evil.example/", null, allowInsecureLocalhost: true).IsSuccess);
    }

    [Fact]
    public void The_timeout_must_be_positive()
    {
        Assert.False(ReceiverEndpoint.Create("https://scores.example/", TimeSpan.Zero).IsSuccess);
        Assert.Equal(TimeSpan.FromSeconds(3), ReceiverEndpoint.Create("https://scores.example/", TimeSpan.FromSeconds(3)).Value!.Timeout);
    }

    // --- What goes on the wire ---

    [Fact]
    public async Task A_message_is_posted_unchanged_with_bearer_token_and_content_type()
    {
        var handler = Handlers.For(_receiver);
        var body = TestMessages.Bytes(TestMessages.Completed());

        await Send(Transport(handler), body);

        var seen = Assert.Single(handler.Requests);
        Assert.Equal("POST", seen.Method);
        Assert.Equal("https://scores.example/v1/messages", seen.Uri.AbsoluteUri);
        Assert.Equal("Bearer " + Token, seen.Authorization);
        Assert.Equal("application/json; charset=utf-8", seen.ContentType);
        Assert.Equal(body, seen.Body);
    }

    [Fact]
    public async Task A_base_url_with_a_path_keeps_its_path()
    {
        var handler = Handlers.Status(200);
        var transport = Transport(handler, Endpoint("https://scores.example/odmp"));

        await Send(transport);
        await transport.FetchAsync(default);

        Assert.Equal("https://scores.example/odmp/v1/messages", handler.Requests[0].Uri.AbsoluteUri);
        Assert.Equal("https://scores.example/odmp/v1/capabilities", handler.Requests[1].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Without_a_token_nothing_is_sent()
    {
        var handler = Handlers.For(_receiver);
        var transport = Transport(handler);
        _token = null;

        var result = await Send(transport);
        var fetch = await transport.FetchAsync(default);

        Assert.Empty(handler.Requests);
        Assert.Equal(SendKind.Rejected, result.Kind);
        Assert.Equal(OdmpErrorCodes.Unauthorized, result.Reject!.Code);
        Assert.Null(fetch.Body);
    }

    // --- Answers of a receiver ---

    [Fact]
    public async Task An_ack_is_an_acknowledgement_with_stale_and_revision()
    {
        var result = await Send(Transport(Handlers.For(_receiver)));

        Assert.Equal(SendKind.Acknowledged, result.Kind);
        Assert.False(result.Ack!.Stale);
        Assert.Equal(1, result.Ack.Revision);
        Assert.Equal(200, result.Status);
    }

    [Fact]
    public async Task A_stale_ack_is_passed_on_with_the_revision_of_the_receiver()
    {
        var transport = Transport(Handlers.For(_receiver));
        await Send(transport, TestMessages.Bytes(TestMessages.Updated(revision: 5)));

        var result = await Send(transport, TestMessages.Bytes(TestMessages.Completed(revision: 3)));

        Assert.Equal(SendKind.Acknowledged, result.Kind);
        Assert.True(result.Ack!.Stale);
        Assert.Equal(5, result.Ack.Revision);
    }

    [Fact]
    public async Task A_reject_in_a_200_gives_code_and_message()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["result"] };

        var result = await Send(Transport(Handlers.For(_receiver)));

        Assert.Equal(SendKind.Rejected, result.Kind);
        Assert.Equal(OdmpErrorCodes.UnsupportedCapability, result.Reject!.Code);
        Assert.False(string.IsNullOrWhiteSpace(result.Reject.Message));
        Assert.Equal(200, result.Status);
    }

    [Fact]
    public async Task A_wrong_token_is_unauthorized_and_no_token_is_in_the_result()
    {
        _token = "wrong-token-value";

        var result = await Send(Transport(Handlers.For(_receiver)));

        Assert.Equal(SendKind.Rejected, result.Kind);
        Assert.Equal(OdmpErrorCodes.Unauthorized, result.Reject!.Code);
        Assert.Equal(401, result.Status);
        Assert.DoesNotContain("wrong-token-value", result.Reject.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, result.Reject.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restricted_token_is_forbidden()
    {
        _receiver.AddToken("read-only", "acc", new TokenRestriction(ReadOnly: true));
        _token = "read-only";

        var result = await Send(Transport(Handlers.For(_receiver)));

        Assert.Equal(OdmpErrorCodes.Forbidden, result.Reject!.Code);
        Assert.Equal(403, result.Status);
    }

    [Fact]
    public async Task A_message_that_is_too_large_is_too_large()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Limits = new LimitsDto(1024, null) };

        var result = await Send(Transport(Handlers.For(_receiver)), new byte[2048]);

        Assert.Equal(OdmpErrorCodes.TooLarge, result.Reject!.Code);
        Assert.Equal(413, result.Status);
    }

    [Fact]
    public async Task Rate_limiting_gives_the_wait_of_the_retry_after_header()
    {
        _receiver.RateLimit = new RateLimit(1, TimeSpan.FromSeconds(30));
        var transport = Transport(Handlers.For(_receiver));
        await Send(transport);

        var result = await Send(transport);

        Assert.Equal(SendKind.Rejected, result.Kind);
        Assert.Equal(OdmpErrorCodes.RateLimited, result.Reject!.Code);
        Assert.Equal(429, result.Status);
        Assert.InRange(result.Reject.RetryAfter ?? 0, 1, 30);
    }

    [Fact]
    public async Task A_retry_after_as_a_date_is_converted_to_seconds()
    {
        var handler = Handlers.Status(429, null, m => m.Headers.RetryAfter = new RetryConditionHeaderValue(_clock.Now.AddSeconds(42)));

        var result = await Send(Transport(handler));

        Assert.Equal(42, result.Reject!.RetryAfter);
    }

    [Fact]
    public async Task A_retry_after_in_the_body_is_used_if_there_is_no_header()
    {
        var result = await Send(Transport(Handlers.Status(429, RejectBody(OdmpErrorCodes.RateLimited, "slow down", 7))));

        Assert.Equal(7, result.Reject!.RetryAfter);
        Assert.Equal("slow down", result.Reject.Message);
    }

    [Theory]
    [InlineData(401, OdmpErrorCodes.Unauthorized)]
    [InlineData(403, OdmpErrorCodes.Forbidden)]
    [InlineData(413, OdmpErrorCodes.TooLarge)]
    [InlineData(429, OdmpErrorCodes.RateLimited)]
    public async Task The_status_is_the_code_even_without_a_body(int status, string code)
    {
        foreach (var body in new string?[] { null, string.Empty, "not json", "{}" })
        {
            var result = await Send(Transport(Handlers.Status(status, body)));

            Assert.Equal(SendKind.Rejected, result.Kind);
            Assert.Equal(code, result.Reject!.Code);
            Assert.Null(result.Reject.RetryAfter);
            Assert.False(string.IsNullOrWhiteSpace(result.Reject.Message));
        }
    }

    [Fact]
    public async Task For_401_the_status_wins_over_a_body_with_another_code()
    {
        var result = await Send(Transport(Handlers.Status(401, RejectBody(OdmpErrorCodes.InvalidMessage, "odd"))));

        Assert.Equal(OdmpErrorCodes.Unauthorized, result.Reject!.Code);
        Assert.Equal("odd", result.Reject.Message);
    }

    // --- No answer ---

    [Fact]
    public async Task A_lost_answer_or_request_is_no_answer()
    {
        var transport = Transport(Handlers.For(_receiver));

        _receiver.Inject(Fault.LoseResponse());
        var lostAnswer = await Send(transport);
        _receiver.Inject(Fault.LoseRequest());
        var lostRequest = await Send(transport);

        Assert.Equal(SendKind.NoAnswer, lostAnswer.Kind);
        Assert.Equal(SendKind.NoAnswer, lostRequest.Kind);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task A_timeout_status_or_server_error_is_no_answer(int status)
    {
        var result = await Send(Transport(Handlers.Status(status)));

        Assert.Equal(SendKind.NoAnswer, result.Kind);
        Assert.Equal(status, result.Status);
    }

    [Theory]
    [InlineData("Müll")]
    [InlineData("{}")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"protocol\":\"odmp/1\",\"type\":\"match.completed\",\"sent_at\":\"2026-11-12T20:00:00+01:00\",\"source\":{\"client\":\"r\",\"version\":\"1\"},\"payload\":{}}")]
    [InlineData("{\"protocol\":\"odmp/1\",\"type\":\"ack\",\"sent_at\":\"2026-11-12T20:00:00+01:00\",\"source\":{\"client\":\"r\",\"version\":\"1\"},\"payload\":{\"stale\":false}}")]
    [InlineData("{\"protocol\":\"odmp/1\",\"type\":\"ack\",\"sent_at\":\"2026-11-12T20:00:00+01:00\",\"source\":{\"client\":\"r\",\"version\":\"1\"},\"payload\":{\"stale\":false,\"revision\":0}}")]
    public async Task A_200_without_a_valid_ack_or_reject_is_no_answer(string body)
    {
        var result = await Send(Transport(Handlers.Status(200, body)));

        Assert.Equal(SendKind.NoAnswer, result.Kind);
        Assert.Equal(200, result.Status);
    }

    [Fact]
    public async Task A_network_fault_is_no_answer()
    {
        Assert.Equal(SendKind.NoAnswer, (await Send(Transport(Handlers.Throwing(new HttpRequestException("dns"))))).Kind);
        Assert.Equal(SendKind.NoAnswer, (await Send(Transport(Handlers.Throwing(new IOException("reset"))))).Kind);
    }

    [Fact]
    public async Task Waiting_too_long_is_no_answer()
    {
        var result = await Send(Transport(Handlers.Hanging(), Endpoint(timeout: TimeSpan.FromMilliseconds(60))));

        Assert.Equal(SendKind.NoAnswer, result.Kind);
    }

    [Fact]
    public async Task Cancelling_is_not_an_answer_but_a_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(Transport(Handlers.Hanging()), null, cts.Token));
    }

    // --- Setup faults ---

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(415)]
    [InlineData(302)]
    public async Task Any_other_status_without_a_reject_is_a_setup_fault_with_the_status(int status)
    {
        var result = await Send(Transport(Handlers.Status(status)));

        Assert.Equal(SendKind.SetupFault, result.Kind);
        Assert.Equal(status, result.Status);
        Assert.Contains(status.ToString(CultureInfo.InvariantCulture), result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_status_with_a_valid_reject_is_that_reject()
    {
        var result = await Send(Transport(Handlers.Status(400, RejectBody(OdmpErrorCodes.InvalidMessage, "bad json"))));

        Assert.Equal(SendKind.Rejected, result.Kind);
        Assert.Equal(OdmpErrorCodes.InvalidMessage, result.Reject!.Code);
        Assert.Equal(400, result.Status);
    }

    // --- Reading answers defensively ---

    [Fact]
    public async Task Unknown_members_and_another_protocol_version_in_an_answer_are_ignored()
    {
        const string body = "{\"protocol\":\"odmp/9\",\"type\":\"ack\",\"sent_at\":\"2026-11-12T20:00:00+01:00\",\"source\":{\"client\":\"r\",\"version\":\"1\",\"x\":1},\"payload\":{\"stale\":true,\"revision\":4,\"extra\":[1]},\"more\":null}";

        var result = await Send(Transport(Handlers.Status(200, body)));

        Assert.Equal(SendKind.Acknowledged, result.Kind);
        Assert.True(result.Ack!.Stale);
        Assert.Equal(4, result.Ack.Revision);
    }

    [Fact]
    public async Task A_long_message_of_the_receiver_is_cut()
    {
        var result = await Send(Transport(Handlers.Status(200, RejectBody(OdmpErrorCodes.InvalidMessage, new string('x', 5000)))));

        Assert.Equal(500, result.Reject!.Message.Length);
    }

    [Fact]
    public async Task A_huge_body_does_not_hide_the_status()
    {
        var result = await Send(Transport(Handlers.Status(401, new string('x', 2_000_000))));

        Assert.Equal(OdmpErrorCodes.Unauthorized, result.Reject!.Code);
    }

    // --- Capabilities ---

    [Fact]
    public async Task Capabilities_are_fetched_with_get_and_token()
    {
        var handler = Handlers.For(_receiver);

        var fetch = await Transport(handler).FetchAsync(default);

        var seen = Assert.Single(handler.Requests);
        Assert.Equal("GET", seen.Method);
        Assert.Equal("/v1/capabilities", seen.Uri.AbsolutePath);
        Assert.Equal("Bearer " + Token, seen.Authorization);
        Assert.Equal(OdmpJson.Serialize(_receiver.Capabilities), fetch.Body);
    }

    [Fact]
    public async Task A_failed_capabilities_fetch_says_why()
    {
        _token = "wrong";

        Assert.Equal("capabilities.http_401", (await Transport(Handlers.For(_receiver)).FetchAsync(default)).Error);
        Assert.Equal("capabilities.http_404", (await Transport(Handlers.Status(404)).FetchAsync(default)).Error);
        Assert.Equal("capabilities.network", (await Transport(Handlers.Throwing(new HttpRequestException("x"))).FetchAsync(default)).Error);
    }

    [Fact]
    public async Task The_provider_reads_capabilities_through_the_transport()
    {
        using var provider = new CapabilitiesProvider(_clock, Transport(Handlers.For(_receiver)), new MemoryStore());

        Assert.True(await provider.RefreshAsync());

        Assert.Equal(CapabilitiesSource.Receiver, provider.State.Source);
    }

    [Fact]
    public async Task The_token_is_read_once_per_request_so_a_change_meanwhile_cannot_empty_the_header()
    {
        var reads = 0;
        var handler = Handlers.For(_receiver);
        var transport = new OdmpHttpTransport(new HttpClient(handler), Endpoint(), () => ++reads == 1 ? Token : null, _clock);

        await Send(transport);

        Assert.Equal(1, reads);
        Assert.Equal("Bearer " + Token, Assert.Single(handler.Requests).Authorization);
    }
}
