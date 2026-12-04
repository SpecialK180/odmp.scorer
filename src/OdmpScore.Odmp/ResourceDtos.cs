using System.Text.Json.Serialization;

namespace OdmpScore.Odmp;

// The resources of protocol section 12 (GET /v1/players, GET /v1/fixtures). The conventions of Dtos.cs apply.

/// <summary>
/// A player the receiver knows. <see cref="Id"/> is the identifier the receiver assigned; <see cref="ExternalId"/> and
/// <see cref="Client"/> appear together for players a sender created or linked.
/// </summary>
public sealed record PlayerEntryDto(
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExternalId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Client = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null);

/// <summary>One page of <c>players</c>; <see cref="Next"/> is the opaque path and query of the next page, relative to the base URL.</summary>
public sealed record PlayersPageDto(
    IReadOnlyList<PlayerEntryDto> Players,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next = null);

/// <summary>A scheduled match nobody has taken yet; a sender playing it copies <see cref="FixtureId"/>, the sides and the rules.</summary>
public sealed record FixtureDto(
    string FixtureId,
    IReadOnlyList<SideDto> Sides,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ScheduledAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Event = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchNumber = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Ranked = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GameDto? Game = null);

/// <summary>One page of <c>fixtures</c>.</summary>
public sealed record FixturesPageDto(
    IReadOnlyList<FixtureDto> Fixtures,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next = null);
