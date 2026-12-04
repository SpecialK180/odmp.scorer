using System.Globalization;
using System.Text;

namespace OdmpScore.Core.Domain;

/// <summary>
/// A player as identified by an optional external id or, without one, by name (protocol 7.4). With an id two players are the
/// same if the ids are equal; without one, if their names are equal after NFC normalisation, trimming, collapsing inner
/// whitespace and case folding.
/// </summary>
public sealed record PlayerRef
{
    public const int MaxNameLength = 80;
    public const int MaxExternalIdLength = 80;

    private readonly string _identity;

    private PlayerRef(string name, string identity, string? externalId)
    {
        Name = name;
        _identity = identity;
        ExternalId = externalId;
    }

    /// <summary>The display name, trimmed.</summary>
    public string Name { get; }

    /// <summary>The name compared as protocol 7.4 says: NFC, trimmed, inner whitespace collapsed, case folded.</summary>
    public string NameKey => BuildIdentity(Name);

    /// <summary>
    /// The id the receiver assigned to the player (sent as <c>id</c>, protocol 7.4 and section 12), or <c>null</c> if unknown.
    /// The name stays <c>ExternalId</c> for stored files; it is no longer the sender's own <c>external_id</c>.
    /// </summary>
    public string? ExternalId { get; }

    /// <summary>An id has 1–80 characters (code points), no control characters and no unpaired surrogates.</summary>
    public static bool IsValidExternalId(string? id)
    {
        if (string.IsNullOrEmpty(id) || !IsWellFormed(id))
        {
            return false;
        }

        if (HasControlCharacter(id))
        {
            return false;
        }

        return id.EnumerateRunes().Count() <= MaxExternalIdLength;
    }

    /// <summary>Creates a player; an invalid <paramref name="externalId"/> is dropped, the name is checked as before.</summary>
    public static Result<PlayerRef> Create(string? name, string? externalId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<PlayerRef>.Fail("player.name_empty", "A name must contain a non-whitespace character.");
        }

        if (HasControlCharacter(name))
        {
            return Result<PlayerRef>.Fail("player.name_control_character", "A name must not contain control characters.");
        }

        if (!IsWellFormed(name))
        {
            return Result<PlayerRef>.Fail("player.name_invalid_unicode", "A name must not contain unpaired surrogates.");
        }

        var trimmed = name.Trim();
        if (trimmed.EnumerateRunes().Count() > MaxNameLength)
        {
            return Result<PlayerRef>.Fail("player.name_too_long", $"A name has at most {MaxNameLength} characters.");
        }

        if (IsValidExternalId(externalId))
        {
            return Result<PlayerRef>.Success(new PlayerRef(trimmed, "id:" + externalId, externalId));
        }

        return Result<PlayerRef>.Success(new PlayerRef(trimmed, "name:" + BuildIdentity(trimmed), null));
    }

    public bool Equals(PlayerRef? other) => other is not null && string.Equals(_identity, other._identity, StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_identity);

    private static bool HasControlCharacter(string text)
    {
        foreach (var c in text)
        {
            if (c <= '\u001F' || c == '\u007F')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string BuildIdentity(string name)
    {
        var normalised = name.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(normalised.Length);
        var pendingSpace = false;
        foreach (var c in normalised)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        // Case folding: .NET has no full fold, so map the sharp s explicitly, then go through upper case
        // so that e.g. a final sigma folds like the others.
        var folded = builder.ToString().Replace("ß", "ss", StringComparison.Ordinal).Replace("ẞ", "ss", StringComparison.Ordinal);
        return folded.ToUpperInvariant().ToLowerInvariant();
    }
}
