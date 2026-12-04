using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public class CapabilitiesProviderTests
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    private readonly ManualClock _clock = new();
    private readonly FakeFetcher _fetcher = new();
    private readonly MemoryStore _store = new();

    private static string Json(Func<CapabilitiesDto, CapabilitiesDto>? edit = null)
    {
        var caps = FakeReceiver.DefaultCapabilities();
        return OdmpJson.Serialize(edit is null ? caps : edit(caps));
    }

    private CapabilitiesProvider Provider(string? edited = null) => new(_clock, _fetcher, _store, edited);

    // --- Defaults ---

    [Fact]
    public void Without_cache_the_built_in_defaults_are_used_and_nothing_is_known()
    {
        using var provider = Provider();

        Assert.Equal(CapabilitiesSource.Defaults, provider.State.Source);
        Assert.False(provider.State.IsKnown);
        Assert.True(provider.State.SupportsProtocol);
        Assert.Null(provider.State.FetchedAt);
        Assert.True(provider.IsDue);
    }

    [Fact]
    public void The_built_in_defaults_are_a_valid_cautious_document()
    {
        var caps = BuiltInDefaults.Capabilities();

        Assert.Null(CapabilitiesProvider.Validate(caps));
        Assert.Equal<string>(["odmp/1"], caps.Protocol);
        Assert.Equal(2, caps.Sides.Min);
        Assert.Equal(3, caps.Sides.Max);
        Assert.Equal(1, caps.PlayersPerSide.Max);
        Assert.Equal<string>(["result", "visits"], caps.DetailLevels);
        Assert.Null(caps.Rules.StartScores);
        Assert.Null(caps.Resources);
        Assert.Equal("visits", CapabilityChecker.ChooseDetailLevel(caps));
    }

    [Fact]
    public void A_ranked_match_message_fits_the_built_in_defaults()
    {
        Assert.Empty(CapabilityChecker.CheckMessage(BuiltInDefaults.Capabilities(), TestMessages.Completed()));
        Assert.Empty(CapabilityChecker.CheckMessage(BuiltInDefaults.Capabilities(), TestMessages.Completed(sides: 3)));
    }

    [Fact]
    public void Edited_defaults_replace_the_built_in_ones_when_valid()
    {
        using var provider = Provider(Json(c => c with { DetailLevels = ["result"] }));

        Assert.Equal<string>(["result"], provider.State.Capabilities.DetailLevels);
        Assert.Equal(CapabilitiesSource.Defaults, provider.State.Source);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"protocol\":[]}")]
    public void Broken_edited_defaults_fall_back_to_the_built_in_ones(string edited)
    {
        using var provider = Provider(edited);

        Assert.Equal<string>(["result", "visits"], provider.State.Capabilities.DetailLevels);
    }

    // --- Cache ---

    [Fact]
    public void A_cached_document_is_used_at_start_and_is_not_due_within_a_day()
    {
        _store.Saved = new CachedCapabilities(Json(c => c with { DetailLevels = ["result"] }), _clock.Now - TimeSpan.FromHours(3));

        using var provider = Provider();

        Assert.Equal(CapabilitiesSource.Cache, provider.State.Source);
        Assert.True(provider.State.IsKnown);
        Assert.Equal<string>(["result"], provider.State.Capabilities.DetailLevels);
        Assert.False(provider.IsDue);

        _clock.Advance(TimeSpan.FromHours(21));
        Assert.True(provider.IsDue);
    }

    [Fact]
    public void A_broken_cache_is_ignored()
    {
        _store.Saved = new CachedCapabilities("{broken", _clock.Now);

        using var provider = Provider();

        Assert.Equal(CapabilitiesSource.Defaults, provider.State.Source);
    }

    // --- Refresh ---

    [Fact]
    public async Task A_valid_answer_replaces_the_state_saves_the_cache_and_raises_Changed()
    {
        using var provider = Provider();
        var changes = 0;
        provider.Changed += (_, _) => changes++;
        var body = Json(c => c with { DetailLevels = ["result"] });
        _fetcher.Enqueue(CapabilitiesFetch.Success(body));

        var ok = await provider.RefreshAsync();

        Assert.True(ok);
        Assert.Equal(CapabilitiesSource.Receiver, provider.State.Source);
        Assert.Equal(_clock.Now, provider.State.FetchedAt);
        Assert.Null(provider.State.LastError);
        Assert.Equal<string>(["result"], provider.State.Capabilities.DetailLevels);
        Assert.Equal(1, _store.Saves);
        Assert.Equal(body, _store.Saved!.Json);
        Assert.Equal(1, changes);
        Assert.False(provider.IsDue);
    }

    [Fact]
    public async Task A_failed_fetch_keeps_the_last_valid_state_and_records_the_error()
    {
        _store.Saved = new CachedCapabilities(Json(c => c with { DetailLevels = ["result"] }), _clock.Now - Day);
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Failure("offline"));

        var ok = await provider.RefreshAsync();

        Assert.False(ok);
        Assert.Equal(CapabilitiesSource.Cache, provider.State.Source);
        Assert.Equal<string>(["result"], provider.State.Capabilities.DetailLevels);
        Assert.Equal("offline", provider.State.LastError);
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public async Task A_failed_fetch_is_retried_after_fifteen_minutes_not_before()
    {
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Failure("offline"));
        await provider.RefreshAsync();

        Assert.False(provider.IsDue);
        _clock.Advance(TimeSpan.FromMinutes(14));
        Assert.False(provider.IsDue);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(provider.IsDue);
    }

    [Fact]
    public async Task A_network_exception_counts_as_a_failure()
    {
        using var provider = Provider();
        _fetcher.BeforeAnswer = () => throw new HttpRequestException("down");

        var ok = await provider.RefreshAsync();

        Assert.False(ok);
        Assert.Equal("capabilities.network", provider.State.LastError);
    }

    [Fact]
    public async Task A_cancelled_fetch_is_not_a_failure()
    {
        using var provider = Provider();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.RefreshAsync(cts.Token));
    }

    [Theory]
    [InlineData("not json", "capabilities.invalid")]
    [InlineData("{\"protocol\":[\"odmp/1\"]}", "capabilities.invalid")]
    public async Task An_unreadable_answer_is_a_failure_and_is_not_cached(string body, string error)
    {
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Success(body));

        Assert.False(await provider.RefreshAsync());

        Assert.Equal(error, provider.State.LastError);
        Assert.Equal(0, _store.Saves);
        Assert.Equal(CapabilitiesSource.Defaults, provider.State.Source);
    }

    [Fact]
    public async Task A_document_that_would_stall_the_sender_is_refused()
    {
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json(c => c with { Sides = new CountRangeDto(1) })));
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json(c => c with { MessageTypes = [] })));
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json(c => c with { Limits = new LimitsDto(10, null) })));

        Assert.False(await provider.RefreshAsync());
        Assert.Equal("capabilities.sides", provider.State.LastError);
        Assert.False(await provider.RefreshAsync());
        Assert.Equal("capabilities.empty_lists", provider.State.LastError);
        Assert.False(await provider.RefreshAsync());
        Assert.Equal("capabilities.limits", provider.State.LastError);
        Assert.Equal(0, _store.Saves);
    }

    [Fact]
    public async Task A_receiver_that_does_not_speak_odmp_1_is_known_but_unsupported()
    {
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json(c => c with { Protocol = ["odmp/2"] })));

        Assert.True(await provider.RefreshAsync());

        Assert.True(provider.State.IsKnown);
        Assert.False(provider.State.SupportsProtocol);
    }

    // --- When due ---

    [Fact]
    public async Task RefreshIfDue_fetches_only_when_due()
    {
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json()));

        Assert.True(await provider.RefreshIfDueAsync());
        Assert.True(await provider.RefreshIfDueAsync());
        Assert.Equal(1, _fetcher.Calls);

        _clock.Advance(Day);
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json()));
        Assert.True(await provider.RefreshIfDueAsync());
        Assert.Equal(2, _fetcher.Calls);
    }

    [Fact]
    public async Task Invalidate_makes_the_next_check_due_even_after_success()
    {
        using var provider = Provider();
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json()));
        await provider.RefreshAsync();
        Assert.False(provider.IsDue);

        provider.Invalidate();

        Assert.True(provider.IsDue);
    }

    [Fact]
    public async Task Concurrent_checks_fetch_once()
    {
        using var provider = Provider();
        var release = new TaskCompletionSource();
        _fetcher.BeforeAnswer = () => release.Task;
        _fetcher.Enqueue(CapabilitiesFetch.Success(Json()));

        var first = provider.RefreshIfDueAsync();
        var second = provider.RefreshIfDueAsync();
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, _fetcher.Calls);
    }

    // --- Against the receiver ---

    private sealed class ReceiverFetcher(FakeReceiver receiver, string token) : ICapabilitiesFetcher
    {
        public Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken)
        {
            var response = receiver.Handle(ReceiverRequest.Get(token, "/v1/capabilities"));
            return Task.FromResult(response.Status == 200
                ? CapabilitiesFetch.Success(response.Body!)
                : CapabilitiesFetch.Failure($"http_{response.Status}"));
        }
    }

    [Fact]
    public async Task The_document_of_the_fake_receiver_is_read_back_unchanged()
    {
        var receiver = new FakeReceiver(_clock);
        receiver.AddToken("t", "acc");
        receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["result", "visits"] };
        using var provider = new CapabilitiesProvider(_clock, new ReceiverFetcher(receiver, "t"), _store);

        Assert.True(await provider.RefreshAsync());

        Assert.Equal(OdmpJson.Serialize(receiver.Capabilities), OdmpJson.Serialize(provider.State.Capabilities));
    }

    [Fact]
    public async Task A_refused_token_is_a_failure_and_the_defaults_stay()
    {
        var receiver = new FakeReceiver(_clock);
        using var provider = new CapabilitiesProvider(_clock, new ReceiverFetcher(receiver, "wrong"), _store);

        Assert.False(await provider.RefreshAsync());

        Assert.Equal("http_401", provider.State.LastError);
        Assert.Equal(CapabilitiesSource.Defaults, provider.State.Source);
    }
}
