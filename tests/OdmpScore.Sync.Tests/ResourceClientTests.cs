using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public sealed class ResourceClientTests : IDisposable
{
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<IDisposable> _disposables = [];
    private string? _token = "tok";

    public ResourceClientTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("tok", "acc");
        _receiver.AddToken("other", "acc2");
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }
    }

    private StubHandler? Handler { get; set; }

    private ResourceClient Client(IResourceFetcher? fetcher = null, bool knownCapabilities = true)
    {
        Handler = Handlers.For(_receiver);
        var transport = new OdmpHttpTransport(new HttpClient(Handler), ReceiverEndpoint.Create("https://scores.example/").Value!, () => _token, _clock);
        var caps = new CapabilitiesProvider(_clock, transport, new MemoryStore());
        _disposables.Add(caps);
        if (knownCapabilities)
        {
            Assert.True(caps.RefreshAsync().GetAwaiter().GetResult());
        }

        return new ResourceClient(fetcher ?? transport, caps);
    }

    private static FixtureDto Fixture(string id, DateTimeOffset? at = null, string? ev = null) => new(
        id,
        [new SideDto(1, [new PlayerDto("Jane Doe")]), new SideDto(2, [new PlayerDto("John Smith")])],
        at,
        ev,
        "12",
        true,
        new GameDto(501, "straight", "double", "25_50", "best_of", 3, null, null, null));

    private sealed class ScriptedFetcher(Func<string, int, HttpReply?> answer) : IResourceFetcher
    {
        public List<string> Asked { get; } = [];

        public Task<HttpReply?> GetAsync(string relative, CancellationToken cancellationToken)
        {
            Asked.Add(relative);
            return Task.FromResult(answer(relative, Asked.Count));
        }
    }

    private static HttpReply Players(string? next, params string[] names) =>
        new(200, OdmpJson.Serialize(new PlayersPageDto([.. names.Select(n => new PlayerEntryDto(n))], next)));

    // --- Players ---

    [Fact]
    public async Task Players_are_read_with_their_identity()
    {
        _receiver.AddPlayer("acc", "Jane Doe", "p-1001", "scorer-7", "example-sender");
        _receiver.AddPlayer("acc", "John Smith");

        var result = await Client().GetPlayersAsync();

        Assert.True(result.IsOk);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. result.Items.Select(p => p.Name)]);
        Assert.Equal("p-1001", result.Items[0].Id);
        Assert.Equal("scorer-7", result.Items[0].ExternalId);
        Assert.Equal("example-sender", result.Items[0].Client);
        Assert.Null(result.Items[1].Id);
        Assert.Null(result.Items[1].ExternalId);
        var seen = Assert.Single(Handler!.Requests, r => r.Uri.AbsolutePath == "/v1/players");
        Assert.Equal("Bearer tok", seen.Authorization);
    }

    [Fact]
    public async Task Players_are_limited_to_the_account_of_the_token()
    {
        _receiver.AddPlayer("acc", "Jane Doe");
        _receiver.AddPlayer("acc2", "Sam Spade");

        var result = await Client().GetPlayersAsync();

        Assert.Equal<string>(["Jane Doe"], [.. result.Items.Select(p => p.Name)]);
    }

    [Fact]
    public async Task Pages_are_followed_along_next_until_the_last()
    {
        _receiver.ResourcePageSize = 2;
        for (var i = 1; i <= 5; i++)
        {
            _receiver.AddPlayer("acc", $"Player {i}");
        }

        var result = await Client().GetPlayersAsync();

        Assert.True(result.IsOk);
        Assert.Equal(5, result.Items.Count);
        Assert.Equal<string>(["/v1/players", "/v1/players", "/v1/players"], [.. Handler!.Requests.Where(r => r.Uri.AbsolutePath == "/v1/players").Select(r => r.Uri.AbsolutePath)]);
        Assert.Equal<string>(["", "?page=2", "?page=3"], [.. Handler.Requests.Where(r => r.Uri.AbsolutePath == "/v1/players").Select(r => r.Uri.Query)]);
    }

    [Fact]
    public async Task An_empty_list_is_a_result_too()
    {
        var result = await Client().GetPlayersAsync();

        Assert.True(result.IsOk);
        Assert.Empty(result.Items);
    }

    // --- Only when offered ---

    [Fact]
    public async Task A_resource_the_receiver_does_not_list_is_not_asked_for()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Resources = ["fixtures"] };
        var client = Client();

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.NotOffered, result.Status);
        Assert.False(client.OffersPlayers);
        Assert.True(client.OffersFixtures);
        Assert.DoesNotContain(Handler!.Requests, r => r.Uri.AbsolutePath == "/v1/players");
    }

    [Fact]
    public async Task Without_known_capabilities_nothing_is_offered()
    {
        _receiver.AddPlayer("acc", "Jane Doe");
        var client = Client(knownCapabilities: false);

        Assert.False(client.OffersPlayers);
        Assert.False(client.OffersFixtures);
        Assert.Equal(ResourceStatus.NotOffered, (await client.GetPlayersAsync()).Status);
        Assert.Equal(ResourceStatus.NotOffered, (await client.GetFixturesAsync()).Status);
    }

    [Fact]
    public async Task A_receiver_without_resources_offers_none()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Resources = null };

        var client = Client();

        Assert.False(client.OffersPlayers);
        Assert.Equal(ResourceStatus.NotOffered, (await client.GetFixturesAsync()).Status);
    }

    // --- Failures ---

    [Fact]
    public async Task A_refused_token_is_reported_as_unauthorized()
    {
        var client = Client();
        _token = "wrong";

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Unauthorized, result.Status);
        Assert.Equal("resource.http_401", result.Detail);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task A_forbidden_token_is_unauthorized_too()
    {
        var client = Client(new ScriptedFetcher((_, _) => new HttpReply(403, null)));

        Assert.Equal(ResourceStatus.Unauthorized, (await client.GetPlayersAsync()).Status);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(429)]
    public async Task Another_status_is_a_failure_with_the_status(int status)
    {
        var client = Client(new ScriptedFetcher((_, _) => new HttpReply(status, null)));

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Failed, result.Status);
        Assert.Equal($"resource.http_{status}", result.Detail);
    }

    [Fact]
    public async Task No_answer_is_a_failure()
    {
        var client = Client(new ScriptedFetcher((_, _) => null));

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Failed, result.Status);
        Assert.Equal("resource.no_answer", result.Detail);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"players\":[{}]}")]
    [InlineData("{\"players\":[{\"name\":5}]}")]
    [InlineData("[]")]
    public async Task An_answer_that_is_not_the_resource_is_a_failure(string body)
    {
        var client = Client(new ScriptedFetcher((_, _) => new HttpReply(200, body)));

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Failed, result.Status);
        Assert.Equal("resource.invalid", result.Detail);
    }

    [Fact]
    public async Task A_failure_on_a_later_page_gives_no_partial_list()
    {
        var client = Client(new ScriptedFetcher((_, n) => n == 1 ? Players("/v1/players?page=2", "A") : new HttpReply(500, null)));

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Failed, result.Status);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Unknown_members_in_a_page_are_ignored()
    {
        var client = Client(new ScriptedFetcher((_, _) => new HttpReply(200, "{\"players\":[{\"name\":\"A\",\"rating\":1500}],\"total\":1}")));

        var result = await client.GetPlayersAsync();

        Assert.True(result.IsOk);
        Assert.Equal("A", Assert.Single(result.Items).Name);
    }

    // --- Following next safely ---

    [Theory]
    [InlineData("https://evil.example/v1/players?page=2")]
    [InlineData("//evil.example/v1/players")]
    [InlineData("/v1/fixtures?page=2")]
    [InlineData("v1/players?page=2")]
    [InlineData("/v1/players\\..\\x")]
    [InlineData("/v1/players?x=http://evil.example/")]
    [InlineData("/v1/players\n?page=2")]
    public async Task A_next_that_leaves_the_resource_or_the_base_is_refused(string next)
    {
        var fetcher = new ScriptedFetcher((_, n) => n == 1 ? Players(next, "A") : Players(null, "B"));
        var client = Client(fetcher);

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Failed, result.Status);
        Assert.Equal("resource.bad_next", result.Detail);
        Assert.Single(fetcher.Asked);
    }

    [Fact]
    public async Task A_next_pointing_back_is_a_loop_and_ends_the_reading()
    {
        var fetcher = new ScriptedFetcher((_, _) => Players("/v1/players?page=2", "A"));
        var client = Client(fetcher);

        var result = await client.GetPlayersAsync();

        Assert.Equal(ResourceStatus.Failed, result.Status);
        Assert.Equal("resource.bad_next", result.Detail);
        Assert.Equal(2, fetcher.Asked.Count);
    }

    [Fact]
    public async Task An_endless_list_stops_after_the_page_limit()
    {
        var fetcher = new ScriptedFetcher((_, n) => Players($"/v1/players?page={n + 1}", "A"));
        var client = Client(fetcher);

        var result = await client.GetPlayersAsync();

        Assert.Equal("resource.too_many_pages", result.Detail);
        Assert.Equal(ResourceClient.MaxPages, fetcher.Asked.Count);
    }

    [Fact]
    public async Task A_next_is_asked_relative_to_the_base_url_with_a_path()
    {
        var handler = Handlers.Status(200, OdmpJson.Serialize(new PlayersPageDto([new PlayerEntryDto("A")], null)));
        var transport = new OdmpHttpTransport(new HttpClient(handler), ReceiverEndpoint.Create("https://scores.example/odmp").Value!, () => "tok", _clock);
        var caps = new CapabilitiesProvider(_clock, new ScriptedCaps(), new MemoryStore());
        _disposables.Add(caps);
        await caps.RefreshAsync();

        await new ResourceClient(transport, caps).GetPlayersAsync();

        Assert.Equal("https://scores.example/odmp/v1/players", handler.Requests[0].Uri.AbsoluteUri);
    }

    private sealed class ScriptedCaps : ICapabilitiesFetcher
    {
        public Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken) =>
            Task.FromResult(CapabilitiesFetch.Success(OdmpJson.Serialize(FakeReceiver.DefaultCapabilities())));
    }

    // --- Fixtures ---

    [Fact]
    public async Task Fixtures_are_read_with_sides_and_rules()
    {
        _receiver.AddFixture(Fixture("fx-1", new DateTimeOffset(2026, 11, 12, 20, 30, 0, TimeSpan.FromHours(1)), "League"));

        var result = await Client().GetFixturesAsync();

        Assert.True(result.IsOk);
        var fixture = Assert.Single(result.Items);
        Assert.Equal("fx-1", fixture.FixtureId);
        Assert.Equal("League", fixture.Event);
        Assert.Equal(2, fixture.Sides.Count);
        Assert.Equal("John Smith", fixture.Sides[1].Players[0].Name);
        Assert.Equal(3, fixture.Game!.LegsToWin);
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 20, 30, 0, TimeSpan.FromHours(1)), fixture.ScheduledAt);
    }

    [Fact]
    public async Task A_fixture_taken_by_a_match_leaves_the_list_and_returns_when_the_match_is_withdrawn()
    {
        _receiver.AddFixture(Fixture("fx-1"));
        _receiver.AddFixture(Fixture("fx-2"));
        var client = Client();
        var transport = new OdmpHttpTransport(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);

        await transport.SendAsync(TestMessages.Bytes(TestMessages.Updated(fixtureId: "fx-1")), default);
        Assert.Equal<string>(["fx-2"], [.. (await client.GetFixturesAsync()).Items.Select(f => f.FixtureId)]);

        await transport.SendAsync(TestMessages.Bytes(TestMessages.Deleted(2)), default);
        Assert.Equal<string>(["fx-1", "fx-2"], [.. (await client.GetFixturesAsync()).Items.Select(f => f.FixtureId).Order()]);
    }

    [Fact]
    public async Task Fixtures_ask_for_a_range_of_days_and_are_paged()
    {
        _receiver.ResourcePageSize = 1;
        var day = new DateTimeOffset(2026, 11, 12, 20, 0, 0, TimeSpan.FromHours(1));
        _receiver.AddFixture(Fixture("fx-1", day));
        _receiver.AddFixture(Fixture("fx-2", day.AddHours(1)));
        _receiver.AddFixture(Fixture("fx-3", day.AddDays(5)));

        var result = await Client().GetFixturesAsync(new FixtureQuery(new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 13)));

        Assert.Equal<string>(["fx-1", "fx-2"], [.. result.Items.Select(f => f.FixtureId)]);
        var asked = Handler!.Requests.Where(r => r.Uri.AbsolutePath == "/v1/fixtures").Select(r => r.Uri.Query).ToList();
        Assert.Equal("?from=2026-11-12&to=2026-11-13", asked[0]);
        Assert.Contains("page=2", asked[1], StringComparison.Ordinal);
        Assert.Contains("from=2026-11-12", asked[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_receiver_that_ignores_the_range_is_filtered_by_the_client()
    {
        _receiver.HonoursDateFilter = false;
        var day = new DateTimeOffset(2026, 11, 12, 23, 30, 0, TimeSpan.FromHours(1));
        _receiver.AddFixture(Fixture("late-on-12th", day));
        _receiver.AddFixture(Fixture("on-13th", day.AddHours(1)));
        _receiver.AddFixture(Fixture("on-20th", day.AddDays(8)));
        _receiver.AddFixture(Fixture("unscheduled"));

        var result = await Client().GetFixturesAsync(new FixtureQuery(new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 12)));

        // The whole local day of scheduled_at counts, as written with its offset; a fixture without a time cannot be told apart.
        Assert.Equal<string>(["late-on-12th", "unscheduled"], [.. result.Items.Select(f => f.FixtureId).Order()]);
    }

    [Fact]
    public void The_range_has_open_ends_and_covers_whole_days()
    {
        var evening = Fixture("a", new DateTimeOffset(2026, 11, 12, 23, 59, 0, TimeSpan.FromHours(1)));

        Assert.True(ResourceClient.InRange(evening, new FixtureQuery()));
        Assert.True(ResourceClient.InRange(evening, new FixtureQuery(new DateOnly(2026, 11, 12))));
        Assert.True(ResourceClient.InRange(evening, new FixtureQuery(null, new DateOnly(2026, 11, 12))));
        Assert.False(ResourceClient.InRange(evening, new FixtureQuery(new DateOnly(2026, 11, 13))));
        Assert.False(ResourceClient.InRange(evening, new FixtureQuery(null, new DateOnly(2026, 11, 11))));
        Assert.True(ResourceClient.InRange(Fixture("none"), new FixtureQuery(new DateOnly(2030, 1, 1))));
    }

    [Fact]
    public async Task A_fixture_without_sides_is_not_a_fixture()
    {
        var client = Client(new ScriptedFetcher((_, _) => new HttpReply(200, "{\"fixtures\":[{\"fixture_id\":\"x\"}]}")));

        Assert.Equal("resource.invalid", (await client.GetFixturesAsync()).Detail);
    }

    [Fact]
    public async Task Cancelling_a_read_is_a_cancellation()
    {
        var client = Client();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetPlayersAsync(cts.Token));
    }
}
