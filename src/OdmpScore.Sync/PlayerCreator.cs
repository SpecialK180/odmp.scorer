using System.Security.Cryptography;
using System.Text;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>How a request to create a player ended.</summary>
public enum PlayerCreateStatus
{
    /// <summary>The receiver stored the player (<c>created: true</c>).</summary>
    Created,

    /// <summary>The receiver already had this player for this sender and answered with it (<c>created: false</c>).</summary>
    Existing,

    /// <summary><c>player_conflict</c>: another player carries the name; <see cref="PlayerCreateResult.Conflicts"/> names them.</summary>
    Conflict,

    /// <summary>The name is not valid, or the receiver does not take <c>player.create</c>: nothing was sent.</summary>
    NotPossible,

    /// <summary>The receiver refused (any other reject): <see cref="PlayerCreateResult.Code"/> says why.</summary>
    Rejected,

    /// <summary>No usable answer: nothing is known; the same request may be sent again.</summary>
    NoAnswer,
}

/// <summary>The outcome of creating a player. <see cref="Player"/> is the stored one (its name is the one to use from now on).</summary>
public sealed record PlayerCreateResult(
    PlayerCreateStatus Status,
    PlayerEntryDto? Player = null,
    IReadOnlyList<PlayerEntryDto>? Conflicts = null,
    string? Code = null,
    string? Message = null)
{
    public bool IsOk => Status is PlayerCreateStatus.Created or PlayerCreateStatus.Existing;
}

/// <summary>
/// Asks the receiver to create a player (<c>player.create</c>, protocol section 12). The <c>external_id</c> is derived from the name,
/// so a request sent again after a lost answer finds the player instead of creating it twice (creation is idempotent).
/// </summary>
public sealed class PlayerCreator
{
    private readonly IPlayerSender _sender;
    private readonly CapabilitiesProvider _capabilities;
    private readonly IClock _clock;
    private readonly Func<SourceInfo> _source;

    public PlayerCreator(IPlayerSender sender, CapabilitiesProvider capabilities, IClock clock, Func<SourceInfo> source)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(source);
        _sender = sender;
        _capabilities = capabilities;
        _clock = clock;
        _source = source;
    }

    /// <summary>Whether the receiver takes <c>player.create</c> (only known capabilities count).</summary>
    public bool IsOffered
    {
        get
        {
            var state = _capabilities.State;
            return state.IsKnown && CapabilityChecker.SupportsType(state.Capabilities, OdmpTypes.PlayerCreate);
        }
    }

    /// <summary>The <c>external_id</c> for a name: the same for names that are the same player (protocol 7.4), 1–80 characters.</summary>
    public static string ExternalIdFor(PlayerRef player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(player.NameKey));
        return "scorer-" + Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }

    /// <summary>Creates the player named <paramref name="name"/>, or finds the one this sender created before.</summary>
    public async Task<PlayerCreateResult> CreateAsync(string? name, CancellationToken cancellationToken = default)
    {
        var player = PlayerRef.Create(name);
        if (!player.IsSuccess)
        {
            return new PlayerCreateResult(PlayerCreateStatus.NotPossible, Code: player.Error.Code);
        }

        if (!IsOffered)
        {
            return new PlayerCreateResult(PlayerCreateStatus.NotPossible, Code: "player.not_offered");
        }

        var message = OdmpMapper.MapPlayerCreate(player.Value.Name, ExternalIdFor(player.Value), _clock.Now, _source());
        if (!OdmpValidator.Validate(message).IsValid)
        {
            return new PlayerCreateResult(PlayerCreateStatus.NotPossible, Code: "player.invalid");
        }

        var reply = await _sender.SendPlayerAsync(OdmpJson.SerializeToUtf8Bytes(message), cancellationToken).ConfigureAwait(false);
        if (reply.Ack is { } ack)
        {
            return new PlayerCreateResult(ack.Created ? PlayerCreateStatus.Created : PlayerCreateStatus.Existing, ack.Player);
        }

        if (reply.Reject is { } reject)
        {
            return reject.Code == OdmpErrorCodes.PlayerConflict
                ? new PlayerCreateResult(PlayerCreateStatus.Conflict, Conflicts: reject.Players ?? [], Code: reject.Code, Message: reject.Message)
                : new PlayerCreateResult(PlayerCreateStatus.Rejected, Code: reject.Code, Message: reject.Message);
        }

        return new PlayerCreateResult(PlayerCreateStatus.NoAnswer, Code: reply.Detail);
    }
}
