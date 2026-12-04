namespace OdmpScore.Odmp;

/// <summary>The protocol identifier (protocol section 5).</summary>
public static class OdmpProtocol
{
    public const string V1 = "odmp/1";
}

/// <summary>The message types (protocol section 6).</summary>
public static class OdmpTypes
{
    public const string MatchUpdated = "match.updated";
    public const string MatchCompleted = "match.completed";
    public const string MatchCorrected = "match.corrected";
    public const string MatchDeleted = "match.deleted";
    public const string PlayerCreate = "player.create";
    public const string Ack = "ack";
    public const string PlayerAck = "player.ack";
    public const string Reject = "reject";
}

/// <summary>The detail levels of a match (protocol section 8).</summary>
public static class OdmpDetailLevels
{
    public const string Result = "result";
    public const string Visits = "visits";
    public const string Throws = "throws";
}

/// <summary>The outcomes of a match (protocol section 7.5).</summary>
public static class OdmpOutcomes
{
    public const string InProgress = "in_progress";
    public const string Won = "won";
    public const string Drawn = "drawn";
    public const string Abandoned = "abandoned";
}

/// <summary>How a leg ended (protocol section 7.6).</summary>
public static class OdmpLegEnds
{
    public const string Checkout = "checkout";
    public const string RoundLimit = "round_limit";
    public const string Abandoned = "abandoned";
}

/// <summary>The values of the game rules (protocol section 7.2).</summary>
public static class OdmpRules
{
    public const string Straight = "straight";
    public const string Double = "double";
    public const string Master = "master";
    public const string Bull25And50 = "25_50";
    public const string Bull50And50 = "50_50";
    public const string BestOf = "best_of";
    public const string FirstTo = "first_to";
}

/// <summary>The error codes of the receiver (protocol section 10).</summary>
public static class OdmpErrorCodes
{
    public const string UnsupportedVersion = "unsupported_version";
    public const string UnsupportedCapability = "unsupported_capability";
    public const string UnsupportedRules = "unsupported_rules";
    public const string InvalidMessage = "invalid_message";
    public const string InconsistentResult = "inconsistent_result";
    public const string UnknownFixture = "unknown_fixture";
    public const string FixtureTaken = "fixture_taken";
    public const string UnknownPlayer = "unknown_player";
    public const string PlayerConflict = "player_conflict";
    public const string TooOld = "too_old";
    public const string TooLarge = "too_large";
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string RateLimited = "rate_limited";
}
