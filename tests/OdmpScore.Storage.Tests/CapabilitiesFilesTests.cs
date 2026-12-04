using System.Text;
using OdmpScore.Odmp;
using OdmpScore.Sync;
using OdmpScore.TestKit;

namespace OdmpScore.Storage.Tests;

public sealed class CapabilitiesFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private StoragePaths Paths => new(_dir);

    private sealed class Fetcher(Func<CapabilitiesFetch> answer) : ICapabilitiesFetcher
    {
        public int Calls { get; private set; }

        public Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(answer());
        }
    }

    private static string Json(Func<CapabilitiesDto, CapabilitiesDto>? edit = null)
    {
        var caps = FakeReceiver.DefaultCapabilities();
        return OdmpJson.Serialize(edit is null ? caps : edit(caps));
    }

    // --- The cache ---

    [Fact]
    public void Without_a_file_there_is_no_cache()
    {
        Assert.Null(new FileCapabilitiesStore(Paths).Load());
    }

    [Fact]
    public void The_cache_survives_a_round_trip_with_the_exact_text_and_time()
    {
        var text = Json(c => c with { DetailLevels = ["result"] });
        var when = new DateTimeOffset(2026, 11, 13, 8, 30, 0, TimeSpan.FromHours(1));
        var store = new FileCapabilitiesStore(Paths);

        store.Save(new CachedCapabilities(text, when));
        var back = new FileCapabilitiesStore(Paths).Load();

        Assert.True(store.LastResult!.IsSaved);
        Assert.Equal(text, back!.Json);
        Assert.Equal(when, back.FetchedAt);
        Assert.Contains("\"schema_version\": 1", File.ReadAllText(Paths.Capabilities), StringComparison.Ordinal);
    }

    [Fact]
    public void A_damaged_cache_is_set_aside_and_means_no_cache()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Capabilities, "{ broken");

        Assert.Null(new FileCapabilitiesStore(Paths).Load());

        Assert.True(File.Exists(Paths.Capabilities + ".corrupt"));
    }

    [Fact]
    public void A_cache_of_a_newer_version_is_ignored_and_never_overwritten()
    {
        Directory.CreateDirectory(_dir);
        const string newer = "{ \"schema_version\": 4, \"json\": \"{}\" }";
        File.WriteAllText(Paths.Capabilities, newer);
        var store = new FileCapabilitiesStore(Paths);

        Assert.Null(store.Load());
        store.Save(new CachedCapabilities(Json(), _clock.Now));

        Assert.Equal(SaveStatus.BlockedByNewerVersion, store.LastResult!.Status);
        Assert.Equal(newer, File.ReadAllText(Paths.Capabilities));
    }

    [Fact]
    public void A_failing_disk_does_not_throw()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Capabilities, "x");
        using var held = new FileStream(Paths.Capabilities, FileMode.Open, FileAccess.Read, FileShare.None);
        var store = new FileCapabilitiesStore(Paths);

        store.Save(new CachedCapabilities(Json(), _clock.Now));

        Assert.Equal(SaveStatus.Failed, store.LastResult!.Status);
    }

    [Fact]
    public async Task The_provider_keeps_what_the_receiver_said_across_a_restart()
    {
        var text = Json(c => c with { DetailLevels = ["result"], Resources = ["players"] });
        using (var first = new CapabilitiesProvider(_clock, new Fetcher(() => CapabilitiesFetch.Success(text)), new FileCapabilitiesStore(Paths)))
        {
            Assert.True(await first.RefreshAsync());
        }

        _clock.Advance(TimeSpan.FromHours(3));
        var offline = new Fetcher(() => CapabilitiesFetch.Failure("offline"));
        using var second = new CapabilitiesProvider(_clock, offline, new FileCapabilitiesStore(Paths));

        Assert.Equal(CapabilitiesSource.Cache, second.State.Source);
        Assert.True(second.State.IsKnown);
        Assert.Equal<string>(["result"], second.State.Capabilities.DetailLevels);
        Assert.Equal<string>(["players"], second.State.Capabilities.Resources!);
        Assert.False(second.IsDue);
        Assert.Equal(0, offline.Calls);
    }

    [Fact]
    public async Task A_cache_that_is_a_day_old_is_used_and_asked_again()
    {
        using (var first = new CapabilitiesProvider(_clock, new Fetcher(() => CapabilitiesFetch.Success(Json())), new FileCapabilitiesStore(Paths)))
        {
            await first.RefreshAsync();
        }

        _clock.Advance(TimeSpan.FromHours(25));
        var newer = Json(c => c with { Sides = new CountRangeDto(4, 2) });
        using var second = new CapabilitiesProvider(_clock, new Fetcher(() => CapabilitiesFetch.Success(newer)), new FileCapabilitiesStore(Paths));

        Assert.Equal(CapabilitiesSource.Cache, second.State.Source);
        Assert.True(second.IsDue);
        await second.RefreshIfDueAsync();
        Assert.Equal(CapabilitiesSource.Receiver, second.State.Source);
        Assert.Equal(4, new FileCapabilitiesStore(Paths).Load() is { } c ? OdmpJson.Read<CapabilitiesDto>(c.Json).Value!.Sides.Max : 0);
    }

    // --- The editable defaults ---

    [Fact]
    public void On_the_first_start_the_built_in_defaults_are_copied_once_and_never_overwritten()
    {
        Assert.True(CapabilitiesDefaultsFile.EnsureCopied(Paths));
        Assert.Equal(BuiltInDefaults.Json(), File.ReadAllText(Paths.CapabilitiesDefaults));

        File.WriteAllText(Paths.CapabilitiesDefaults, Json(c => c with { DetailLevels = ["result"] }));
        Assert.False(CapabilitiesDefaultsFile.EnsureCopied(Paths));

        Assert.Contains("\"detail_levels\":[\"result\"]", File.ReadAllText(Paths.CapabilitiesDefaults), StringComparison.Ordinal);
    }

    [Fact]
    public void The_copy_is_utf8_without_a_byte_order_mark_and_leaves_no_temporary_file()
    {
        CapabilitiesDefaultsFile.EnsureCopied(Paths);

        var bytes = File.ReadAllBytes(Paths.CapabilitiesDefaults);

        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Paths.CapabilitiesDefaults)!, Path.GetFileName(Paths.CapabilitiesDefaults) + ".*tmp"));
    }

    [Fact]
    public void The_copied_defaults_load_and_are_valid()
    {
        CapabilitiesDefaultsFile.EnsureCopied(Paths);

        var load = CapabilitiesDefaultsFile.Load(Paths);

        Assert.Null(load.Problem);
        Assert.NotNull(load.Json);
        using var provider = new CapabilitiesProvider(_clock, new Fetcher(() => CapabilitiesFetch.Failure("x")), new FileCapabilitiesStore(Paths), load.Json);
        Assert.Equal(CapabilitiesSource.Defaults, provider.State.Source);
        Assert.Equal<string>(["result", "visits"], provider.State.Capabilities.DetailLevels);
    }

    [Fact]
    public void An_edited_file_is_used_while_the_receiver_is_unknown()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.CapabilitiesDefaults, Json(c => c with { DetailLevels = ["result"] }));

        var load = CapabilitiesDefaultsFile.Load(Paths);
        using var provider = new CapabilitiesProvider(_clock, new Fetcher(() => CapabilitiesFetch.Failure("x")), new FileCapabilitiesStore(Paths), load.Json);

        Assert.Equal<string>(["result"], provider.State.Capabilities.DetailLevels);
        Assert.False(provider.State.IsKnown);
    }

    [Fact]
    public void Without_the_file_nothing_is_edited_and_nothing_is_wrong()
    {
        var load = CapabilitiesDefaultsFile.Load(Paths);

        Assert.Null(load.Json);
        Assert.Null(load.Problem);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{ \"protocol\": [] }")]
    public void A_file_that_cannot_be_used_is_reported_and_left_as_it_is(string content)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.CapabilitiesDefaults, content);

        var load = CapabilitiesDefaultsFile.Load(Paths);

        Assert.Null(load.Json);
        Assert.False(string.IsNullOrEmpty(load.Problem));
        Assert.Equal(content, File.ReadAllText(Paths.CapabilitiesDefaults));
    }

    [Fact]
    public void A_file_that_parses_but_would_stall_the_sender_is_reported()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.CapabilitiesDefaults, Json(c => c with { Sides = new CountRangeDto(1) }));

        var load = CapabilitiesDefaultsFile.Load(Paths);

        Assert.Null(load.Json);
        Assert.Contains("capabilities.sides", load.Problem!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_huge_file_is_not_read()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.CapabilitiesDefaults, new string(' ', (1 << 20) + 10), Encoding.UTF8);

        var load = CapabilitiesDefaultsFile.Load(Paths);

        Assert.Null(load.Json);
        Assert.Contains("too large", load.Problem!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_with_a_byte_order_mark_still_reads()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.CapabilitiesDefaults, Json(), new UTF8Encoding(true));

        var load = CapabilitiesDefaultsFile.Load(Paths);

        Assert.Null(load.Problem);
        Assert.NotNull(load.Json);
    }

    [Fact]
    public void If_the_copy_cannot_be_written_the_start_goes_on()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "sub"), "a file where the directory would be");
        var paths = new StoragePaths(Path.Combine(_dir, "sub"));

        Assert.False(CapabilitiesDefaultsFile.EnsureCopied(paths));
        Assert.Null(CapabilitiesDefaultsFile.Load(paths).Json);
    }
}
