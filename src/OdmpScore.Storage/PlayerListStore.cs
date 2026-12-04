using System.Security.Cryptography;
using System.Text;
using OdmpScore.Core.Domain;

namespace OdmpScore.Storage;

/// <summary>The player list as <c>players.json</c> holds it: valid only for the receiver (base URL and token) that <paramref name="ScopeKey"/> stands for.</summary>
public sealed record StoredPlayerList(string ScopeKey, DateTimeOffset LoadedAt, IReadOnlyList<KnownPlayer> Players)
{
    public const int SchemaVersion = 1;
}

/// <summary>
/// The last player list loaded from the receiver (<c>players.json</c>). It is only used for the same base URL and the
/// same token; the token itself is never written, only a hash of both.
/// </summary>
public sealed class PlayerListStore
{
    private readonly VersionedJsonFile<StoredPlayerList> _file;

    public PlayerListStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _file = new VersionedJsonFile<StoredPlayerList>(paths.Players, StoredPlayerList.SchemaVersion);
    }

    /// <summary>The scope of a list: SHA-256 (upper-case hex) over the base URL without surrounding spaces and trailing slash, a line feed and the token.</summary>
    public static string ScopeKey(string? baseUrl, string? token)
    {
        var url = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url + "\n" + (token ?? string.Empty))));
    }

    /// <summary>Replaces the file with <paramref name="players"/>; a failure is in the result and never stops the program (the list is only a convenience).</summary>
    public SaveResult Save(string scopeKey, DateTimeOffset loadedAt, IEnumerable<KnownPlayer> players)
    {
        ArgumentException.ThrowIfNullOrEmpty(scopeKey);
        ArgumentNullException.ThrowIfNull(players);
        return _file.Save(new StoredPlayerList(scopeKey, loadedAt, [.. players]));
    }

    /// <summary>
    /// The saved players if they belong to <paramref name="scopeKey"/>; empty if there is no file, it is damaged (set aside), newer than
    /// this program knows, or from another receiver or token.
    /// </summary>
    public IReadOnlyList<KnownPlayer> Load(string scopeKey)
    {
        var read = _file.Load();
        return read.IsOk && string.Equals(read.Value!.ScopeKey, scopeKey, StringComparison.Ordinal) ? read.Value.Players : [];
    }
}
