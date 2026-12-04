namespace OdmpScore.Core.Domain;

/// <summary>When darts start to score: from the first dart, after a double, after a double or treble.</summary>
public enum InRule
{
    Straight,
    Double,
    Master,
}

/// <summary>What finishes a leg: any dart, a double, a double or treble.</summary>
public enum OutRule
{
    Straight,
    Double,
    Master,
}

/// <summary>Bull values: <c>25_50</c> (25 single, Bull double 50) or <c>50_50</c> (both 50, both doubles).</summary>
public enum BullRule
{
    TwentyFiveFifty,
    FiftyFifty,
}

/// <summary>Whether the match was agreed as "best of N" or "first to N".</summary>
public enum MatchFormat
{
    BestOf,
    FirstTo,
}

/// <summary>
/// The agreed game format, one to one the ODMP <c>game</c> object.
/// Instances are created through the factories, which check the value ranges.
/// </summary>
public sealed record GameRules
{
    public const int MinStartScore = 2;
    public const int MaxStartScore = 9999;

    private GameRules(
        int startScore,
        InRule inRule,
        OutRule outRule,
        BullRule bull,
        MatchFormat format,
        int legsToWin,
        int? maxLegs,
        int? setsToWin,
        int? maxRounds)
    {
        StartScore = startScore;
        In = inRule;
        Out = outRule;
        Bull = bull;
        Format = format;
        LegsToWin = legsToWin;
        MaxLegs = maxLegs;
        SetsToWin = setsToWin;
        MaxRounds = maxRounds;
    }

    public int StartScore { get; }

    public InRule In { get; }

    public OutRule Out { get; }

    public BullRule Bull { get; }

    public MatchFormat Format { get; }

    /// <summary>Legs to win the match, or a set if <see cref="SetsToWin"/> is set.</summary>
    public int LegsToWin { get; }

    /// <summary>Legs after which the match ends regardless, or <c>null</c>.</summary>
    public int? MaxLegs { get; }

    public int? SetsToWin { get; }

    /// <summary>Round limit per leg, or <c>null</c>.</summary>
    public int? MaxRounds { get; }

    public static Result<GameRules> Create(
        int startScore,
        InRule inRule,
        OutRule outRule,
        BullRule bull,
        MatchFormat format,
        int legsToWin,
        int? maxLegs = null,
        int? setsToWin = null,
        int? maxRounds = null)
    {
        if (startScore is < MinStartScore or > MaxStartScore)
        {
            return Result<GameRules>.Fail("game.start_score", $"Start score must be {MinStartScore}-{MaxStartScore}.");
        }

        if (!Enum.IsDefined(inRule))
        {
            return Result<GameRules>.Fail("game.in", "Unknown in rule.");
        }

        if (!Enum.IsDefined(outRule))
        {
            return Result<GameRules>.Fail("game.out", "Unknown out rule.");
        }

        if (!Enum.IsDefined(bull))
        {
            return Result<GameRules>.Fail("game.bull", "Unknown bull rule.");
        }

        if (!Enum.IsDefined(format))
        {
            return Result<GameRules>.Fail("game.format", "Unknown match format.");
        }

        if (legsToWin < 1)
        {
            return Result<GameRules>.Fail("game.legs_to_win", "Legs to win must be at least 1.");
        }

        if (maxLegs is < 1)
        {
            return Result<GameRules>.Fail("game.max_legs", "Maximum legs must be at least 1.");
        }

        if (setsToWin is < 1)
        {
            return Result<GameRules>.Fail("game.sets_to_win", "Sets to win must be at least 1.");
        }

        if (maxRounds is < 1)
        {
            return Result<GameRules>.Fail("game.max_rounds", "Round limit must be at least 1.");
        }

        return Result<GameRules>.Success(
            new GameRules(startScore, inRule, outRule, bull, format, legsToWin, maxLegs, setsToWin, maxRounds));
    }

    /// <summary>Best of <paramref name="n"/>: <c>legs_to_win = floor(n/2) + 1</c>.</summary>
    public static Result<GameRules> FromBestOf(
        int n,
        int startScore = 501,
        InRule inRule = InRule.Straight,
        OutRule outRule = OutRule.Double,
        BullRule bull = BullRule.TwentyFiveFifty,
        int? maxLegs = null,
        int? setsToWin = null,
        int? maxRounds = null)
    {
        if (n < 1)
        {
            return Result<GameRules>.Fail("game.legs_to_win", "Best of N needs N of at least 1.");
        }

        return Create(startScore, inRule, outRule, bull, MatchFormat.BestOf, (n / 2) + 1, maxLegs, setsToWin, maxRounds);
    }

    /// <summary>First to <paramref name="n"/>: <c>legs_to_win = n</c>.</summary>
    public static Result<GameRules> FromFirstTo(
        int n,
        int startScore = 501,
        InRule inRule = InRule.Straight,
        OutRule outRule = OutRule.Double,
        BullRule bull = BullRule.TwentyFiveFifty,
        int? maxLegs = null,
        int? setsToWin = null,
        int? maxRounds = null)
    {
        return Create(startScore, inRule, outRule, bull, MatchFormat.FirstTo, n, maxLegs, setsToWin, maxRounds);
    }
}
