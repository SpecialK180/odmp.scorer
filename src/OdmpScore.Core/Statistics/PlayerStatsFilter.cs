using System.Text.RegularExpressions;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Statistics;

/// <summary>How the matches of a player are summed up: all in one row, or one row per calendar year, month or day.</summary>
public enum PlayerGrouping
{
    None,
    Year,
    Month,
    Day,
}

/// <summary>Which matches count: all, only singles (every side is one player) or only doubles (a side is a team).</summary>
public enum PlayerMatchKind
{
    All,
    Singles,
    Doubles,
}

/// <summary>
/// Narrows the matches a player's figures are made of. Every member that is <c>null</c> or empty lets everything pass.
/// A name pattern is one name, a comma separated list of names, or a name with <c>*</c> as wildcard; case does not matter.
/// <see cref="Kind"/> tells singles from doubles. The dates are inclusive and meant as the calendar day of the match; the start score has to match exactly.
/// </summary>
/// <param name="Player">Only these players get a row.</param>
/// <param name="Opponent">Only matches against these opponents count (for a player: some player of another side matches).</param>
public sealed record PlayerStatsFilter(string? Player = null, string? Opponent = null, DateOnly? From = null, DateOnly? To = null, int? StartScore = null, PlayerMatchKind Kind = PlayerMatchKind.All)
{
    /// <summary>Lets everything pass.</summary>
    public static PlayerStatsFilter None { get; } = new();

    /// <summary>Whether the match as a whole is of the kind, in the date range and has the start score.</summary>
    public bool IncludesMatch(MatchSnapshot match)
    {
        ArgumentNullException.ThrowIfNull(match);
        var day = PlayerCareerCalculator.DayOf(match);
        var doubles = match.Sides.Any(side => side.Players.Count > 1);
        if ((Kind == PlayerMatchKind.Singles && doubles) || (Kind == PlayerMatchKind.Doubles && !doubles))
        {
            return false;
        }

        return (From is null || day >= From) && (To is null || day <= To) && (StartScore is null || match.Rules.StartScore == StartScore);
    }

    /// <summary>Whether <paramref name="player"/> of side <paramref name="side"/> gets figures from the match (name and opponent patterns).</summary>
    public bool IncludesPlayer(MatchSnapshot match, int side, PlayerRef player)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(player);
        if (!IsMatch(Player, player.Name))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(Opponent))
        {
            return true;
        }

        return match.Sides.Where((_, index) => index != side).SelectMany(s => s.Players).Any(p => IsMatch(Opponent, p.Name));
    }

    /// <summary>Whether <paramref name="name"/> fits <paramref name="pattern"/> (comma list, <c>*</c> wildcard, case-insensitive; empty pattern fits all).</summary>
    public static bool IsMatch(string? pattern, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return true;
        }

        foreach (var part in pattern.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var regex = "^" + Regex.Escape(part).Replace("\\*", ".*", StringComparison.Ordinal) + "$";
            if (Regex.IsMatch(name.Trim(), regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline))
            {
                return true;
            }
        }

        return false;
    }
}
