using OdmpScore.Odmp;

namespace OdmpScore.TestKit;

/// <summary>
/// Turns an applied ODMP message into the lines of a live scoreboard (for <c>tools/FakeReceiverHost</c>): the remaining scores of all
/// sides while the match runs, the outcome when it ends. Texts are German like the program's.
/// </summary>
public static class LiveScoreboard
{
    /// <summary>The lines to show for a message; the first line carries the news, later lines add detail.</summary>
    public static IReadOnlyList<string> Describe(AppliedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Type == OdmpTypes.MatchDeleted)
        {
            return [$"Match {Short(message.MatchId)} deleted (revision {message.Revision})"];
        }

        if (message.Match is not { } envelope)
        {
            return [$"{message.Type} Match {Short(message.MatchId)} Revision {message.Revision}"];
        }

        var match = envelope.Payload;
        return match.Result.Outcome == OdmpOutcomes.InProgress
            ? [Running(message.Revision, match)]
            : Finished(message, match);
    }

    /// <summary>The names of a side's players, joined with <c>/</c>.</summary>
    public static string SideName(SideDto side)
    {
        ArgumentNullException.ThrowIfNull(side);
        return string.Join(" / ", side.Players.Select(p => p.Name));
    }

    /// <summary>
    /// The score a side has left in the running (last) leg: after its latest visit, else its start score.
    /// <c>null</c> if the message has no visits (detail level <c>result</c>).
    /// </summary>
    public static int? Remaining(MatchDto match, SideDto side)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(side);
        if (match.Legs is not { Count: > 0 } legs)
        {
            return null;
        }

        var visit = legs[^1].Visits.LastOrDefault(v => v.Side == side.Side);
        return visit?.Remaining ?? side.StartScore ?? match.Game.StartScore;
    }

    private static string Running(long revision, MatchDto match)
    {
        var board = match.Legs is { Count: > 0 }
            ? string.Join(" : ", match.Sides.Select(s => $"{SideName(s)} {Remaining(match, s)}"))
            : string.Join(" : ", match.Sides.Select(SideName)) + " (no remaining score, detail level result)";
        return $"r{revision,-3} {board}   [{Standing(match)}]{LastThrow(match)}";
    }

    private static List<string> Finished(AppliedMessage message, MatchDto match)
    {
        var result = match.Result;
        var names = match.Sides.Select(SideName).ToList();
        var correction = message.Type == OdmpTypes.MatchCorrected ? " (corrected)" : string.Empty;
        var score = $"{string.Join(":", result.Sets ?? result.Legs)}{(result.Sets is null ? " Legs" : " Sets")}";

        var headline = result.Outcome switch
        {
            OdmpOutcomes.Won when result.WinnerSide is { } winner && winner >= 1 && winner <= names.Count =>
                $"MATCH OVER{correction}: {names[winner - 1]} wins {score}",
            OdmpOutcomes.Drawn => $"MATCH OVER{correction}: drawn {score}",
            OdmpOutcomes.Abandoned => $"MATCH ABANDONED{correction} at {score}",
            _ => $"MATCH OVER{correction}: {result.Outcome} {score}",
        };

        var lines = new List<string> { $"r{message.Revision,-3} {headline}", $"     {string.Join(" : ", names)}   [{Standing(match)}]" };
        if (result.SetScores is { } setScores)
        {
            lines.Add($"     Legs per set: {string.Join(", ", setScores.Select(s => string.Join(":", s)))}");
        }

        return lines;
    }

    // "Legs 1:0" or, with sets, "Sets 1:0, Legs 2:1"; the running leg's number when there are visits.
    private static string Standing(MatchDto match)
    {
        var result = match.Result;
        var text = result.Sets is { } sets
            ? $"Sets {string.Join(":", sets)}, Legs {string.Join(":", result.Legs)}"
            : $"Legs {string.Join(":", result.Legs)}";
        return result.Outcome == OdmpOutcomes.InProgress && match.Legs is { Count: > 0 } legs ? $"{text}, Leg {legs[^1].Leg}" : text;
    }

    private static string LastThrow(MatchDto match)
    {
        if (match.Legs is not { Count: > 0 } legs || legs[^1].Visits.Count == 0)
        {
            return string.Empty;
        }

        var visit = legs[^1].Visits[^1];
        var side = match.Sides.FirstOrDefault(s => s.Side == visit.Side);
        if (side is null)
        {
            return string.Empty;
        }

        var who = visit.Player?.Name ?? SideName(side);
        var what = visit.Bust ? "Bust" : visit.Score.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"   Last: {who} {what}{(visit.Open == true ? " (open)" : string.Empty)}";
    }

    private static string Short(string matchId) => matchId.Length > 8 ? matchId[..8] : matchId;
}
