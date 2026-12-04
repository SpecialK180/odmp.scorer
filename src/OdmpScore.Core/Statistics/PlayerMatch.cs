using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Statistics;

/// <summary>How a match ended for one player.</summary>
public enum PlayerMatchResult
{
    Won,
    Drawn,
    Lost,
}

/// <summary>
/// One match of a player, as the drill-down shows it: when, against whom (one entry per opposing side, a team's players joined by " &amp; "),
/// the result, the legs (own and of the other sides, in the order of the sides) and the player's figures of this one match.
/// </summary>
public sealed record PlayerMatch(
    MatchSnapshot Match,
    DateTimeOffset Played,
    IReadOnlyList<string> Opponents,
    PlayerMatchResult Result,
    int OwnLegs,
    IReadOnlyList<int> OpponentLegs,
    PlayerCareer Figures);
