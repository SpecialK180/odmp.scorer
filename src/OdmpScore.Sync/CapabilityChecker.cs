using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>One thing the receiver does not accept; <paramref name="Member"/> names it like ODMP errors do.</summary>
public sealed record CapabilityViolation(string Code, string Member, string Message);

/// <summary>Tells, from the capabilities of a receiver, what it will accept. Sender-side counterpart of the receiver's checks.</summary>
public static class CapabilityChecker
{
    /// <summary>Whether the receiver speaks ODMP v1.</summary>
    public static bool SupportsProtocol(CapabilitiesDto caps)
    {
        ArgumentNullException.ThrowIfNull(caps);
        return caps.Protocol.Contains(OdmpProtocol.V1);
    }

    /// <summary>Whether the receiver takes messages of this type.</summary>
    public static bool SupportsType(CapabilitiesDto caps, string type)
    {
        ArgumentNullException.ThrowIfNull(caps);
        return caps.MessageTypes.Contains(type);
    }

    /// <summary>The richest detail level the scorer can send and the receiver takes: visits, else result, else none.</summary>
    public static string? ChooseDetailLevel(CapabilitiesDto caps)
    {
        ArgumentNullException.ThrowIfNull(caps);
        if (caps.DetailLevels.Contains(OdmpDetailLevels.Visits))
        {
            return OdmpDetailLevels.Visits;
        }

        return caps.DetailLevels.Contains(OdmpDetailLevels.Result) ? OdmpDetailLevels.Result : null;
    }

    /// <summary>Checks the rules and sides of a match about to be played.</summary>
    public static IReadOnlyList<CapabilityViolation> CheckSetup(CapabilitiesDto caps, GameRules rules, IReadOnlyList<Side> sides)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(sides);
        return Check(caps, OdmpMapper.MapGame(rules), OdmpMapper.MapSides(sides, rules), "");
    }

    /// <summary>Checks a built message: its type, its detail level and its rules and sides.</summary>
    public static IReadOnlyList<CapabilityViolation> CheckMessage(CapabilitiesDto caps, Envelope<MatchDto> message)
    {
        ArgumentNullException.ThrowIfNull(caps);
        ArgumentNullException.ThrowIfNull(message);

        var result = new List<CapabilityViolation>();
        if (!SupportsType(caps, message.Type))
        {
            result.Add(new CapabilityViolation(OdmpErrorCodes.UnsupportedCapability, "type", $"The receiver does not take '{message.Type}'."));
        }

        var match = message.Payload;
        if (!caps.DetailLevels.Contains(match.DetailLevel))
        {
            result.Add(new CapabilityViolation(OdmpErrorCodes.UnsupportedCapability, "payload.detail_level", $"The receiver does not take the detail level '{match.DetailLevel}'."));
        }

        result.AddRange(Check(caps, match.Game, match.Sides, "payload."));
        return result;
    }

    /// <summary>Checks a deletion: only its type must be listed.</summary>
    public static IReadOnlyList<CapabilityViolation> CheckDeletion(CapabilitiesDto caps, Envelope<DeletionDto> message)
    {
        ArgumentNullException.ThrowIfNull(caps);
        ArgumentNullException.ThrowIfNull(message);
        return SupportsType(caps, message.Type)
            ? []
            : [new CapabilityViolation(OdmpErrorCodes.UnsupportedCapability, "type", $"The receiver does not take '{message.Type}'.")];
    }

    private static List<CapabilityViolation> Check(CapabilitiesDto caps, GameDto game, IReadOnlyList<SideDto> sides, string prefix)
    {
        ArgumentNullException.ThrowIfNull(caps);
        var rules = caps.Rules;
        var result = new List<CapabilityViolation>();

        void Rule(string member, string message) =>
            result.Add(new CapabilityViolation(OdmpErrorCodes.UnsupportedRules, prefix + member, message));

        bool ScoreOk(int score) => rules.StartScores is { } listed ? listed.Contains(score) : score is >= 2 and <= 9999;

        if (!rules.In.Contains(game.In))
        {
            Rule("game.in", $"The receiver does not take '{game.In}' as in rule.");
        }

        if (!rules.Out.Contains(game.Out))
        {
            Rule("game.out", $"The receiver does not take '{game.Out}' as out rule.");
        }

        if (!rules.Bull.Contains(game.Bull))
        {
            Rule("game.bull", $"The receiver does not take the bull rule '{game.Bull}'.");
        }

        if (!ScoreOk(game.StartScore))
        {
            Rule("game.start_score", $"The receiver does not take the start score {game.StartScore}.");
        }

        if (game.SetsToWin is not null && !rules.Sets)
        {
            Rule("game.sets_to_win", "The receiver does not take sets.");
        }

        if (game.MaxLegs is not null && !rules.MaxLegs)
        {
            Rule("game.max_legs", "The receiver does not take a leg limit.");
        }

        if (game.MaxRounds is not null && !rules.MaxRounds)
        {
            Rule("game.max_rounds", "The receiver does not take a round limit.");
        }

        if (sides.Count < (caps.Sides.Min ?? 1) || sides.Count > caps.Sides.Max)
        {
            Rule("sides", $"The receiver does not take {sides.Count} sides.");
        }

        for (var i = 0; i < sides.Count; i++)
        {
            var side = sides[i];
            if (side.Players.Count < (caps.PlayersPerSide.Min ?? 1) || side.Players.Count > caps.PlayersPerSide.Max)
            {
                Rule($"sides[{i}].players", $"The receiver does not take {side.Players.Count} players per side.");
            }

            if (side.StartScore is { } handicap && (!rules.Handicap || !ScoreOk(handicap)))
            {
                Rule($"sides[{i}].start_score", "The receiver does not take this handicap.");
            }
        }

        return result;
    }
}
