namespace OdmpScore.Core.Domain;

/// <summary>
/// One side of a match: a human, a pair of humans (doubles) or a computer opponent (level 1–12), optionally with its own start
/// score (handicap). The side's position in the match (its index) is not part of the side itself.
/// </summary>
public sealed record Side
{
    public const int MinComputerLevel = 1;
    public const int MaxComputerLevel = 12;

    /// <summary>The most players a side has: a doubles team.</summary>
    public const int MaxPlayers = 2;

    private Side(IReadOnlyList<PlayerRef> players, int? computerLevel, int? startScore)
    {
        Players = players;
        ComputerLevel = computerLevel;
        StartScore = startScore;
    }

    /// <summary>The players of the side: one, or two for a team. The order is the order of the names, not a throwing order.</summary>
    public IReadOnlyList<PlayerRef> Players { get; }

    /// <summary>The computer level 1–12, or <c>null</c> for a human.</summary>
    public int? ComputerLevel { get; }

    /// <summary>Handicap start score, or <c>null</c> for the start score of the game.</summary>
    public int? StartScore { get; }

    public bool IsComputer => ComputerLevel is not null;

    /// <summary>Two players throw for this side (doubles).</summary>
    public bool IsTeam => Players.Count > 1;

    /// <summary>What is shown for the side: the name, or the names of a team joined by <c> / </c>.</summary>
    public string Name => string.Join(" / ", Players.Select(p => p.Name));

    public static Result<Side> Human(string? name, int? startScore = null, string? externalId = null)
    {
        var player = PlayerRef.Create(name, externalId);
        if (!player.IsSuccess)
        {
            return Result<Side>.Fail(player.Error.Code, player.Error.Message);
        }

        return WithStartScore([player.Value], null, startScore);
    }

    /// <summary>A doubles team of two different humans.</summary>
    public static Result<Side> Team(
        string? first,
        string? second,
        int? startScore = null,
        string? firstExternalId = null,
        string? secondExternalId = null)
    {
        var a = PlayerRef.Create(first, firstExternalId);
        if (!a.IsSuccess)
        {
            return Result<Side>.Fail(a.Error.Code, a.Error.Message);
        }

        var b = PlayerRef.Create(second, secondExternalId);
        if (!b.IsSuccess)
        {
            return Result<Side>.Fail(b.Error.Code, b.Error.Message);
        }

        if (a.Value.Equals(b.Value))
        {
            return Result<Side>.Fail("side.team_same_player", "The two players of a team must differ.");
        }

        return WithStartScore([a.Value, b.Value], null, startScore);
    }

    /// <summary>A computer opponent, named <c>COM Level N</c>.</summary>
    public static Result<Side> Computer(int level, int? startScore = null)
    {
        if (level is < MinComputerLevel or > MaxComputerLevel)
        {
            return Result<Side>.Fail("side.computer_level", $"Computer level must be {MinComputerLevel}-{MaxComputerLevel}.");
        }

        var player = PlayerRef.Create($"COM Level {level}");
        return WithStartScore([player.Value!], level, startScore);
    }

    public bool Equals(Side? other) =>
        other is not null
        && ComputerLevel == other.ComputerLevel
        && StartScore == other.StartScore
        && Players.SequenceEqual(other.Players);

    public override int GetHashCode() => HashCode.Combine(Players[0], Players.Count, ComputerLevel, StartScore);

    private static Result<Side> WithStartScore(PlayerRef[] players, int? computerLevel, int? startScore)
    {
        if (startScore is < GameRules.MinStartScore or > GameRules.MaxStartScore)
        {
            return Result<Side>.Fail("side.start_score", $"Start score must be {GameRules.MinStartScore}-{GameRules.MaxStartScore}.");
        }

        return Result<Side>.Success(new Side(Array.AsReadOnly(players), computerLevel, startScore));
    }
}
