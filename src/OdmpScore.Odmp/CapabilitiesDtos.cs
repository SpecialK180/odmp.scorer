using System.Text.Json.Serialization;

namespace OdmpScore.Odmp;

// The capabilities document of protocol section 11 (GET /v1/capabilities). The conventions of Dtos.cs apply.

/// <summary>A smallest and largest number; <see cref="Min"/> defaults to 1 when it is missing.</summary>
public sealed record CountRangeDto(
    int Max,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Min = null);

/// <summary>What the receiver accepts of the rules (<c>rules</c>).</summary>
/// <param name="StartScores">The accepted start scores for <c>game</c> and sides; <c>null</c> for 2–9999.</param>
/// <param name="In">Accepted values of <c>in</c>.</param>
/// <param name="Out">Accepted values of <c>out</c>.</param>
/// <param name="Bull">Accepted values of <c>bull</c>.</param>
/// <param name="Sets">Whether <c>sets_to_win</c> may be non-null.</param>
/// <param name="MaxLegs">Whether <c>max_legs</c> may be non-null.</param>
/// <param name="MaxRounds">Whether <c>max_rounds</c> may be non-null.</param>
/// <param name="Handicap">Whether sides may carry their own <c>start_score</c>.</param>
public sealed record RuleCapabilitiesDto(
    IReadOnlyList<int>? StartScores,
    IReadOnlyList<string> In,
    IReadOnlyList<string> Out,
    IReadOnlyList<string> Bull,
    bool Sets,
    bool MaxLegs,
    bool MaxRounds,
    bool Handicap);

/// <summary>The limits of the receiver; <see cref="MaxAgeDays"/> is <c>null</c> for no limit.</summary>
public sealed record LimitsDto(int MaxMessageBytes, int? MaxAgeDays);

/// <summary>What the receiver wants of players (<c>players</c>): <see cref="IdRequired"/> if every player of a match needs an <c>id</c>.</summary>
public sealed record PlayerCapabilitiesDto(bool IdRequired);

/// <summary>The document a receiver answers with at <c>GET /v1/capabilities</c>.</summary>
public sealed record CapabilitiesDto(
    IReadOnlyList<string> Protocol,
    IReadOnlyList<string> MessageTypes,
    IReadOnlyList<string> DetailLevels,
    CountRangeDto Sides,
    CountRangeDto PlayersPerSide,
    RuleCapabilitiesDto Rules,
    LimitsDto Limits,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Resources = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PlayerCapabilitiesDto? Players = null);
