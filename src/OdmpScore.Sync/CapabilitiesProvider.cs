using OdmpScore.Core;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>The answer to a capabilities request: a body, or the reason there is none.</summary>
public sealed record CapabilitiesFetch(string? Body, string? Error)
{
    public static CapabilitiesFetch Success(string body) => new(body, null);

    public static CapabilitiesFetch Failure(string reason) => new(null, reason);
}

/// <summary>Asks the receiver for <c>GET /v1/capabilities</c>; implemented by the HTTP transport.</summary>
public interface ICapabilitiesFetcher
{
    Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken);
}

/// <summary>The last valid capabilities document and when it was fetched.</summary>
public sealed record CachedCapabilities(string Json, DateTimeOffset FetchedAt);

/// <summary>Keeps the last valid capabilities across restarts; implemented by storage.</summary>
public interface ICapabilitiesStore
{
    CachedCapabilities? Load();

    void Save(CachedCapabilities cached);
}

/// <summary>Where the capabilities in use come from.</summary>
public enum CapabilitiesSource
{
    /// <summary>The built-in (or edited) defaults: nothing is known about the receiver.</summary>
    Defaults,

    /// <summary>A document fetched earlier and kept.</summary>
    Cache,

    /// <summary>A document fetched in this run.</summary>
    Receiver,
}

/// <summary>The capabilities in use, where they come from and the last failure to refresh them.</summary>
public sealed record CapabilitiesState(CapabilitiesDto Capabilities, CapabilitiesSource Source, DateTimeOffset? FetchedAt, string? LastError)
{
    /// <summary>Whether the document describes the receiver (not just the defaults).</summary>
    public bool IsKnown => Source != CapabilitiesSource.Defaults;

    /// <summary>Whether the receiver speaks ODMP v1.</summary>
    public bool SupportsProtocol => CapabilityChecker.SupportsProtocol(Capabilities);
}

/// <summary>The defaults used before a receiver has answered.</summary>
public static class BuiltInDefaults
{
    private const string ResourceSuffix = "capabilities.defaults.json";

    /// <summary>The JSON text of the built-in defaults.</summary>
    public static string Json()
    {
        var assembly = typeof(BuiltInDefaults).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(ResourceSuffix, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("The built-in capabilities are missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The built-in defaults, parsed.</summary>
    public static CapabilitiesDto Capabilities()
    {
        var read = OdmpJson.Read<CapabilitiesDto>(Json());
        return read.IsSuccess && CapabilitiesProvider.Validate(read.Value!) is null
            ? read.Value!
            : throw new InvalidOperationException("The built-in capabilities are not valid.");
    }
}

/// <summary>
/// Holds the capabilities of the receiver: starts from the defaults (or the cache), refreshes them once a day
/// and after a failure sooner, and keeps the last valid document when a refresh fails.
/// </summary>
public sealed class CapabilitiesProvider : IDisposable
{
    private static readonly TimeSpan DefaultRefresh = TimeSpan.FromHours(24);
    private static readonly TimeSpan DefaultRetry = TimeSpan.FromMinutes(15);

    private readonly IClock _clock;
    private readonly ICapabilitiesFetcher _fetcher;
    private readonly ICapabilitiesStore _store;
    private readonly TimeSpan _refreshInterval;
    private readonly TimeSpan _retryInterval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CapabilitiesState _state;
    private DateTimeOffset? _lastAttempt;
    private bool _lastAttemptFailed;

    public CapabilitiesProvider(
        IClock clock,
        ICapabilitiesFetcher fetcher,
        ICapabilitiesStore store,
        string? editedDefaultsJson = null,
        TimeSpan? refreshInterval = null,
        TimeSpan? retryInterval = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(store);
        _clock = clock;
        _fetcher = fetcher;
        _store = store;
        _refreshInterval = refreshInterval ?? DefaultRefresh;
        _retryInterval = retryInterval ?? DefaultRetry;
        _state = Initial(store, editedDefaultsJson);
    }

    /// <inheritdoc/>
    public void Dispose() => _gate.Dispose();

    /// <summary>Raised after a refresh changed the capabilities in use.</summary>
    public event EventHandler? Changed;

    /// <summary>The capabilities in use right now.</summary>
    public CapabilitiesState State => Volatile.Read(ref _state);

    /// <summary>Whether a refresh is due: never fetched, or the last one is older than the interval.</summary>
    public bool IsDue
    {
        get
        {
            var state = State;
            var now = _clock.Now;
            if (_lastAttemptFailed && _lastAttempt is { } attempt)
            {
                return now - attempt >= _retryInterval;
            }

            return state.FetchedAt is not { } fetched || now - fetched >= _refreshInterval;
        }
    }

    /// <summary>Forgets that the capabilities are fresh (receiver or token changed): the next check is due.</summary>
    public void Invalidate()
    {
        _lastAttempt = null;
        _lastAttemptFailed = false;
        var state = State;
        Volatile.Write(ref _state, state with { FetchedAt = null });
    }

    /// <summary>Fetches the capabilities now; returns whether a valid document was received.</summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RefreshLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Fetches the capabilities if a refresh is due; returns whether the state is usable (a refresh succeeded or none was needed).</summary>
    public async Task<bool> RefreshIfDueAsync(CancellationToken cancellationToken = default)
    {
        if (!IsDue)
        {
            return true;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have refreshed while this one waited.
            return !IsDue || await RefreshLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Why a document is not usable, or <c>null</c> if it is. Guards against a document that would stall the sender.</summary>
    public static string? Validate(CapabilitiesDto caps)
    {
        ArgumentNullException.ThrowIfNull(caps);
        if (caps.Protocol.Count == 0 || caps.MessageTypes.Count == 0)
        {
            return "capabilities.empty_lists";
        }

        if (caps.Sides.Max < 2 || (caps.Sides.Min ?? 1) > caps.Sides.Max)
        {
            return "capabilities.sides";
        }

        if (caps.PlayersPerSide.Max < 1 || (caps.PlayersPerSide.Min ?? 1) > caps.PlayersPerSide.Max)
        {
            return "capabilities.players_per_side";
        }

        if (caps.Limits.MaxMessageBytes < 1024)
        {
            return "capabilities.limits";
        }

        return null;
    }

    private async Task<bool> RefreshLockedAsync(CancellationToken cancellationToken)
    {
        var now = _clock.Now;
        _lastAttempt = now;

        CapabilitiesFetch fetch;
        try
        {
            fetch = await _fetcher.FetchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException)
        {
            fetch = CapabilitiesFetch.Failure("capabilities.network");
        }

        if (fetch.Body is null)
        {
            return Fail(fetch.Error ?? "capabilities.unavailable");
        }

        var read = OdmpJson.Read<CapabilitiesDto>(fetch.Body);
        if (!read.IsSuccess)
        {
            return Fail("capabilities.invalid");
        }

        var problem = Validate(read.Value!);
        if (problem is not null)
        {
            return Fail(problem);
        }

        _lastAttemptFailed = false;
        _store.Save(new CachedCapabilities(fetch.Body, now));
        Volatile.Write(ref _state, new CapabilitiesState(read.Value!, CapabilitiesSource.Receiver, now, null));
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool Fail(string error)
    {
        _lastAttemptFailed = true;
        Volatile.Write(ref _state, State with { LastError = error });
        return false;
    }

    private static CapabilitiesState Initial(ICapabilitiesStore store, string? editedDefaultsJson)
    {
        var cached = store.Load();
        if (cached is not null)
        {
            var read = OdmpJson.Read<CapabilitiesDto>(cached.Json);
            if (read.IsSuccess && Validate(read.Value!) is null)
            {
                return new CapabilitiesState(read.Value!, CapabilitiesSource.Cache, cached.FetchedAt, null);
            }
        }

        if (editedDefaultsJson is not null)
        {
            var read = OdmpJson.Read<CapabilitiesDto>(editedDefaultsJson);
            if (read.IsSuccess && Validate(read.Value!) is null)
            {
                return new CapabilitiesState(read.Value!, CapabilitiesSource.Defaults, null, null);
            }
        }

        return new CapabilitiesState(BuiltInDefaults.Capabilities(), CapabilitiesSource.Defaults, null, null);
    }
}
