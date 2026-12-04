using System.Globalization;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>How reading a resource went.</summary>
public enum ResourceStatus
{
    /// <summary>The whole list was read.</summary>
    Ok,

    /// <summary>The receiver does not list the resource in its capabilities: nothing was asked, hide the function.</summary>
    NotOffered,

    /// <summary>401 or 403: the token is not accepted (or not allowed to read).</summary>
    Unauthorized,

    /// <summary>No answer, an error status, or an answer that does not read as the resource.</summary>
    Failed,
}

/// <summary>The outcome of reading a resource: the list (empty unless <see cref="Status"/> is <see cref="ResourceStatus.Ok"/>) and why not.</summary>
public sealed record ResourceResult<T>(ResourceStatus Status, IReadOnlyList<T> Items, string? Detail = null)
{
    public bool IsOk => Status == ResourceStatus.Ok;
}

/// <summary>Which fixtures are wanted: a day or more (both ends inclusive, whole local days of <c>scheduled_at</c>).</summary>
public sealed record FixtureQuery(DateOnly? From = null, DateOnly? To = null);

/// <summary>
/// Reads the <c>players</c> and <c>fixtures</c> of the receiver (section 12): only if the capabilities list them,
/// page by page along <c>next</c>, and filters fixtures by day itself because a receiver may ignore <c>from</c> and <c>to</c>.
/// Everything read is data from the receiver: show it as plain text.
/// </summary>
public sealed class ResourceClient
{
    /// <summary>The most pages followed for one list.</summary>
    public const int MaxPages = 200;

    /// <summary>The most entries taken for one list.</summary>
    public const int MaxItems = 100_000;

    private readonly IResourceFetcher _fetcher;
    private readonly CapabilitiesProvider _capabilities;

    public ResourceClient(IResourceFetcher fetcher, CapabilitiesProvider capabilities)
    {
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(capabilities);
        _fetcher = fetcher;
        _capabilities = capabilities;
    }

    /// <summary>Whether the receiver offers <c>players</c> (only known capabilities count).</summary>
    public bool OffersPlayers => Offers("players");

    /// <summary>Whether the receiver offers <c>fixtures</c> (only known capabilities count).</summary>
    public bool OffersFixtures => Offers("fixtures");

    /// <summary>All players of the account, for name suggestions.</summary>
    public Task<ResourceResult<PlayerEntryDto>> GetPlayersAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<PlayerEntryDto, PlayersPageDto>("players", "v1/players", page => (page.Players, page.Next), cancellationToken);

    /// <summary>The fixtures nobody has taken, narrowed to the days of <paramref name="query"/> (also on this side).</summary>
    public async Task<ResourceResult<FixtureDto>> GetFixturesAsync(FixtureQuery? query = null, CancellationToken cancellationToken = default)
    {
        query ??= new FixtureQuery();
        var parameters = new List<string>();
        if (query.From is { } from)
        {
            parameters.Add("from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (query.To is { } to)
        {
            parameters.Add("to=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        var first = parameters.Count == 0 ? "v1/fixtures" : "v1/fixtures?" + string.Join('&', parameters);
        var result = await ReadAsync<FixtureDto, FixturesPageDto>("fixtures", first, page => (page.Fixtures, page.Next), cancellationToken).ConfigureAwait(false);
        return result.IsOk ? result with { Items = [.. result.Items.Where(f => InRange(f, query))] } : result;
    }

    /// <summary>Whether a fixture falls into the query; a fixture without a time is always wanted (it cannot be told).</summary>
    public static bool InRange(FixtureDto fixture, FixtureQuery query)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(query);
        if (fixture.ScheduledAt is not { } at)
        {
            return true;
        }

        var day = DateOnly.FromDateTime(at.DateTime);
        return (query.From is not { } from || day >= from) && (query.To is not { } to || day <= to);
    }

    private bool Offers(string resource)
    {
        var state = _capabilities.State;
        return state.IsKnown && state.Capabilities.Resources?.Contains(resource) == true;
    }

    private async Task<ResourceResult<TItem>> ReadAsync<TItem, TPage>(
        string resource,
        string first,
        Func<TPage, (IReadOnlyList<TItem> Items, string? Next)> unpack,
        CancellationToken cancellationToken)
        where TPage : class
    {
        if (!Offers(resource))
        {
            return new ResourceResult<TItem>(ResourceStatus.NotOffered, []);
        }

        var items = new List<TItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { first };
        var relative = first;

        for (var pages = 1; ; pages++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reply = await _fetcher.GetAsync(relative, cancellationToken).ConfigureAwait(false);
            if (reply is null)
            {
                return Fail<TItem>(ResourceStatus.Failed, "resource.no_answer");
            }

            switch (reply.Status)
            {
                case 200:
                    break;
                case 401 or 403:
                    return Fail<TItem>(ResourceStatus.Unauthorized, $"resource.http_{reply.Status}");
                default:
                    return Fail<TItem>(ResourceStatus.Failed, $"resource.http_{reply.Status}");
            }

            var read = reply.Body is null ? default : OdmpJson.Read<TPage>(reply.Body);
            if (!read.IsSuccess)
            {
                return Fail<TItem>(ResourceStatus.Failed, "resource.invalid");
            }

            var (pageItems, next) = unpack(read.Value!);
            items.AddRange(pageItems);
            if (items.Count > MaxItems)
            {
                return Fail<TItem>(ResourceStatus.Failed, "resource.too_many_items");
            }

            if (next is null)
            {
                return new ResourceResult<TItem>(ResourceStatus.Ok, items);
            }

            if (!IsRelativePath(next, resource) || !seen.Add(next))
            {
                return Fail<TItem>(ResourceStatus.Failed, "resource.bad_next");
            }

            if (pages >= MaxPages)
            {
                return Fail<TItem>(ResourceStatus.Failed, "resource.too_many_pages");
            }

            relative = next.TrimStart('/');
        }
    }

    // `next` is a path and query relative to the base URL of the same resource: never another host or resource.
    private static bool IsRelativePath(string next, string resource) =>
        next.StartsWith("/v1/" + resource, StringComparison.Ordinal)
        && !next.StartsWith("//", StringComparison.Ordinal)
        && !next.Contains('\\', StringComparison.Ordinal)
        && !next.Contains("://", StringComparison.Ordinal)
        && !next.Any(char.IsControl);

    private static ResourceResult<T> Fail<T>(ResourceStatus status, string detail) => new(status, [], detail);
}
