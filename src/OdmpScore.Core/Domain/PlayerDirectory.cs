namespace OdmpScore.Core.Domain;

/// <summary>A player known from an earlier game or a list: the name and, if known, the id in the receiving system.</summary>
public sealed record KnownPlayer(string Name, string? ExternalId);

/// <summary>Known players with their ids; finds the id of a name by the protocol identity of names.</summary>
public sealed class PlayerDirectory
{
    private readonly List<KnownPlayer> _players;

    public PlayerDirectory(IEnumerable<KnownPlayer> players)
    {
        _players = [.. players.Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))];
    }

    /// <summary>The entries in input order, without <c>null</c> entries and entries with an empty name.</summary>
    public IReadOnlyList<KnownPlayer> Players => _players;

    /// <summary>The first valid id of an entry whose name is the same player as <paramref name="name"/>, otherwise <c>null</c>.</summary>
    public string? FindExternalId(string? name)
    {
        var wanted = PlayerRef.Create(name);
        if (!wanted.IsSuccess)
        {
            return null;
        }

        foreach (var known in _players)
        {
            if (!PlayerRef.IsValidExternalId(known.ExternalId))
            {
                continue;
            }

            var candidate = PlayerRef.Create(known.Name);
            if (candidate.IsSuccess && candidate.Value.Equals(wanted.Value))
            {
                return known.ExternalId;
            }
        }

        return null;
    }

    /// <summary>A directory with <paramref name="more"/> appended after the existing entries.</summary>
    public PlayerDirectory With(IEnumerable<KnownPlayer> more) => new(_players.Concat(more));
}
