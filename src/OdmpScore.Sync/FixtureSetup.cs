using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Sync;

/// <summary>What playing a fixture needs: the rules, the sides and the data to send with every snapshot.</summary>
/// <param name="Rules">The rules of the fixture, or the fallback if it names none.</param>
/// <param name="Sides">The sides in the order of the fixture, with handicaps.</param>
/// <param name="Metadata"><c>fixture_id</c>, <c>event</c>, <c>match_number</c> and <c>ranked</c> as the fixture gives them.</param>
public sealed record FixtureMatch(GameRules Rules, IReadOnlyList<Side> Sides, MatchMetadata Metadata);

/// <summary>Turns a fixture of the receiver into the setup of a match.</summary>
public static class FixtureSetup
{
    /// <summary>
    /// Copies <c>fixture_id</c>, sides and rules of a fixture. A fixture without <c>game</c> uses <paramref name="fallbackRules"/>.
    /// Players are taken with name and <c>external_id</c>; a side has one player or, for doubles, two.
    /// </summary>
    public static Result<FixtureMatch> From(FixtureDto fixture, GameRules? fallbackRules = null)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        var rules = fallbackRules;
        if (fixture.Game is not null)
        {
            var made = Rules(fixture.Game);
            if (!made.IsSuccess)
            {
                return Result<FixtureMatch>.Fail("fixture.rules", $"The rules of the fixture do not work: {made.Error!.Message}");
            }

            rules = made.Value;
        }

        if (rules is null)
        {
            return Result<FixtureMatch>.Fail("fixture.no_rules", "The fixture names no rules and none were given.");
        }

        var ordered = fixture.Sides.OrderBy(s => s.Side).ToList();
        if (ordered.Count == 0 || ordered.Select((s, i) => s.Side == i + 1).Contains(false))
        {
            return Result<FixtureMatch>.Fail("fixture.sides", "The sides of the fixture are not numbered 1, 2, … without gaps.");
        }

        var sides = new List<Side>();
        foreach (var dto in ordered)
        {
            if (dto.Players.Count is < 1 or > Side.MaxPlayers)
            {
                return Result<FixtureMatch>.Fail("fixture.players_per_side", $"Side {dto.Side} of the fixture has {dto.Players.Count} players; the scorer plays one or two per side.");
            }

            var side = dto.Players.Count == 1
                ? Side.Human(dto.Players[0].Name, dto.StartScore, dto.Players[0].Id)
                : Side.Team(dto.Players[0].Name, dto.Players[1].Name, dto.StartScore, dto.Players[0].Id, dto.Players[1].Id);
            if (!side.IsSuccess)
            {
                return Result<FixtureMatch>.Fail(side.Error!.Code, side.Error.Message);
            }

            sides.Add(side.Value!);
        }

        var metadata = new MatchMetadata(fixture.Event, fixture.MatchNumber, fixture.FixtureId, fixture.Ranked);
        return Result<FixtureMatch>.Success(new FixtureMatch(rules, sides, metadata));
    }

    private static Result<GameRules> Rules(GameDto game)
    {
        var inRule = game.In switch
        {
            OdmpRules.Double => InRule.Double,
            OdmpRules.Master => InRule.Master,
            _ => InRule.Straight,
        };
        var outRule = game.Out switch
        {
            OdmpRules.Straight => OutRule.Straight,
            OdmpRules.Master => OutRule.Master,
            _ => OutRule.Double,
        };
        var bull = game.Bull == OdmpRules.Bull50And50 ? BullRule.FiftyFifty : BullRule.TwentyFiveFifty;
        var format = game.Format == OdmpRules.FirstTo ? MatchFormat.FirstTo : MatchFormat.BestOf;

        return GameRules.Create(game.StartScore, inRule, outRule, bull, format, game.LegsToWin, game.MaxLegs, game.SetsToWin, game.MaxRounds);
    }
}
