using System.Text.Json;
using System.Text.Json.Serialization;

namespace OdmpScore.Odmp;

// The data types of the protocol (sections 5-7). Conventions:
//  - A member without a default value is required when reading. If its type is nullable it must be present but may
//    be null ("or null" in the protocol; always written as an explicit null).
//  - A member with "= null" is optional: it may be absent when reading and is left out when writing if it is null.
//  - Protocol words (type, in, out, outcome, sector, ...) stay strings, so that an unknown value reaches the
//    validator, which refuses it with the right error code.
//  - Sides, players and legs are numbered from 1 as on the wire; the domain's zero-based indexes are mapped by the
//    mapper.

/// <summary>Who sent a message (<c>source</c>).</summary>
public sealed record SourceDto(
    string Client,
    string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Device = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? System = null);

/// <summary>The envelope of every message, with the payload of the message type (<see cref="JsonElement"/> for the raw payload).</summary>
public sealed record Envelope<TPayload>(
    string Protocol,
    string Type,
    DateTimeOffset SentAt,
    SourceDto Source,
    TPayload Payload);

/// <summary>The game rules (<c>game</c>); all members are present, the optional limits as explicit nulls.</summary>
public sealed record GameDto(
    int StartScore,
    string In,
    string Out,
    string Bull,
    string Format,
    int LegsToWin,
    int? MaxLegs,
    int? SetsToWin,
    int? MaxRounds);

/// <summary>A player of a side; <see cref="Id"/> is the identifier the receiver assigned (protocol 7.4, section 12).</summary>
public sealed record PlayerDto(
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExternalId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null);

/// <summary>A reference to a player in a visit or a checkout statistic: by id, external id or name (as in <c>sides</c>).</summary>
public sealed record PlayerRefDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExternalId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null);

/// <summary>A side: one player, or a group of players throwing in turns.</summary>
public sealed record SideDto(
    int Side,
    IReadOnlyList<PlayerDto> Players,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StartScore = null);

/// <summary>The result of a match (<c>result</c>); the set members are <c>null</c> without sets.</summary>
public sealed record ResultDto(
    string Outcome,
    int? WinnerSide,
    IReadOnlyList<int> Legs,
    IReadOnlyList<int>? Sets,
    IReadOnlyList<IReadOnlyList<int>>? SetScores,
    IReadOnlyList<int?>? SetWinners);

/// <summary>One dart of a visit (detail level <c>throws</c>, optional at <c>visits</c>).</summary>
public sealed record DartDto(
    int Score,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sector = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<double>? Coordinates = null);

/// <summary>One visit (turn) of a side.</summary>
public sealed record VisitDto(
    int Side,
    int Score,
    int Remaining,
    bool Bust,
    int DartsThrown,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PlayerRefDto? Player = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DartDto>? Darts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Open = null);

/// <summary>One leg with its visits; <c>set</c>, <c>winner_side</c> and <c>ended_by</c> are explicit nulls when they do not apply.</summary>
public sealed record LegDto(
    int Leg,
    int? Set,
    int StarterSide,
    int? WinnerSide,
    string? EndedBy,
    IReadOnlyList<VisitDto> Visits);

/// <summary>Checkout attempts and hits of a player or a side (protocol section 7.7; the scorer does not send them).</summary>
public sealed record CheckoutStatDto(
    int CheckoutAttempts,
    int CheckoutHits,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PlayerRefDto? Player = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Side = null);

/// <summary>
/// The payload of <c>match.updated</c>, <c>match.completed</c> and <c>match.corrected</c>: the complete match at one
/// point in time. <see cref="MatchId"/> is kept as text so that the validator can judge its format.
/// </summary>
public sealed record MatchDto(
    string MatchId,
    long Revision,
    DateTimeOffset PlayedAt,
    string DetailLevel,
    GameDto Game,
    IReadOnlyList<SideDto> Sides,
    ResultDto Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Event = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchNumber = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FixtureId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Ranked = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LegDto>? Legs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CheckoutStatDto>? CheckoutStats = null);

/// <summary>The payload of <c>match.deleted</c>.</summary>
public sealed record DeletionDto(string MatchId, long Revision);

/// <summary>The payload of the receiver's <c>ack</c>.</summary>
public sealed record AckDto(bool Stale, long Revision);

/// <summary>
/// The payload of the receiver's <c>reject</c>; <see cref="RetryAfter"/> (seconds) accompanies <c>rate_limited</c>,
/// <see cref="Players"/> accompanies <c>player_conflict</c>.
/// </summary>
public sealed record RejectDto(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetryAfter = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PlayerEntryDto>? Players = null);

/// <summary>The payload of <c>player.create</c> (protocol section 12): both members are required.</summary>
public sealed record PlayerCreateDto(string Name, string ExternalId);

/// <summary>The payload of the receiver's <c>player.ack</c>: the stored player, and whether it was created now.</summary>
public sealed record PlayerAckDto(bool Created, PlayerEntryDto Player);
