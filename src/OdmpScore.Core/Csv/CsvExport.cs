using System.Globalization;
using System.Text;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;

namespace OdmpScore.Core.Csv;

/// <summary>The data of a saved match that is not part of the game itself: what is sent along and where the revision counter stood.</summary>
/// <param name="Event">The event (league day, tournament).</param>
/// <param name="MatchNumber">The number of the match within the event.</param>
/// <param name="FixtureId">The fixture of the receiver this match plays.</param>
/// <param name="Ranked">Whether the match counts for the ranking, if said.</param>
/// <param name="LastRevision">The last revision sent for this match, if any.</param>
/// <param name="ChangeStarterAtNewSet">The rule of the match for the starter at a new set.</param>
/// <param name="RecordThrowers">The match records the first thrower of every team at every leg (doubles).</param>
public sealed record CsvMatchInfo(
    string? Event = null,
    string? MatchNumber = null,
    string? FixtureId = null,
    bool? Ranked = null,
    long? LastRevision = null,
    bool ChangeStarterAtNewSet = true,
    bool RecordThrowers = false);

/// <summary>
/// The CSV file of a match: sections with a marker line (<c>#META</c>, <c>#GAME</c>, <c>#SIDES</c>, <c>#LEGS</c>,
/// <c>#VISITS</c>, <c>#RESULT</c>, and <c>#STATS</c> for looking only), RFC 4180 escaping, CRLF. Written so that
/// <see cref="CsvImport.Parse"/> rebuilds the match without loss. Text that a spreadsheet would read as a formula
/// (it starts with <c>= + - @</c>, a tab, a carriage return or an apostrophe) is written with one apostrophe in front,
/// which the import takes off again. The caller adds the byte order mark when writing the file.
/// </summary>
public static class CsvExport
{
    /// <summary>The version of the format written into <c>#META</c>.</summary>
    public const int FormatVersion = 1;

    /// <summary>The first line of the format: the name and version row of <c>#META</c>.</summary>
    internal const string FormatName = "odmp_score_csv";

    public const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz";

    /// <summary>The text of the file for a match.</summary>
    public static string Build(MatchSnapshot snapshot, CsvMatchInfo? info = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        info ??= new CsvMatchInfo();
        var rules = snapshot.Rules;
        var sb = new StringBuilder();

        void Row(params string[] cells) => sb.Append(string.Join(',', cells)).Append("\r\n");
        static string T(string? text) => CsvText.Field(text);
        static string N(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        static string B(bool? value) => value is null ? string.Empty : value.Value ? "true" : "false";
        static string At(DateTimeOffset? time) => time?.ToString(TimeFormat, CultureInfo.InvariantCulture) ?? string.Empty;

        Row("#META");
        Row(FormatName, FormatVersion.ToString(CultureInfo.InvariantCulture));
        Row("match_id", snapshot.MatchId.ToString("D"));
        Row("played_at", At(snapshot.PlayedAt));
        Row("ended_at", At(snapshot.EndedAt));
        Row("event", T(info.Event));
        Row("match_number", T(info.MatchNumber));
        Row("fixture_id", T(info.FixtureId));
        Row("ranked", B(info.Ranked));
        Row("last_revision", info.LastRevision?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        Row("change_starter_at_new_set", B(info.ChangeStarterAtNewSet));
        Row("record_throwers", B(info.RecordThrowers));

        Row("#GAME");
        Row("start_score", N(rules.StartScore));
        Row("in", CsvText.InName(rules.In));
        Row("out", CsvText.OutName(rules.Out));
        Row("bull", rules.Bull == BullRule.FiftyFifty ? "50_50" : "25_50");
        Row("format", rules.Format == MatchFormat.FirstTo ? "first_to" : "best_of");
        Row("legs_to_win", N(rules.LegsToWin));
        Row("max_legs", N(rules.MaxLegs));
        Row("sets_to_win", N(rules.SetsToWin));
        Row("max_rounds", N(rules.MaxRounds));

        Row("#SIDES");
        Row("side", "name", "computer_level", "start_score", "partner", "external_id", "partner_external_id");
        for (var i = 0; i < snapshot.Sides.Count; i++)
        {
            var side = snapshot.Sides[i];
            Row(
                N(i + 1),
                T(side.Players[0].Name),
                N(side.ComputerLevel),
                N(side.StartScore),
                T(side.IsTeam ? side.Players[1].Name : null),
                T(side.Players[0].ExternalId),
                T(side.IsTeam ? side.Players[1].ExternalId : null));
        }

        Row("#LEGS");
        Row("leg_index", "leg", "set", "starter_side", "winner_side", "ended_by", "throwers");
        for (var i = 0; i < snapshot.Legs.Count; i++)
        {
            var leg = snapshot.Legs[i];
            Row(N(i + 1), N(leg.Number), N(leg.Set), N(leg.StarterSide + 1), N(leg.WinnerSide + 1), leg.EndedBy is { } end ? CsvText.EndName(end) : string.Empty, leg.ThrowerStarts is { } starts ? string.Join('/', starts.Select(s => N(s + 1))) : string.Empty);
        }

        Row("#VISITS");
        Row("leg_index", "seq", "side", "player", "score", "remaining", "bust", "darts_thrown");
        for (var i = 0; i < snapshot.Legs.Count; i++)
        {
            var visits = snapshot.Legs[i].Visits;
            for (var v = 0; v < visits.Count; v++)
            {
                var visit = visits[v];
                Row(N(i + 1), N(v + 1), N(visit.SideIndex + 1), T(visit.Player?.Name), N(visit.Score), N(visit.Remaining), B(visit.Bust), N(visit.DartsThrown));
            }
        }

        var result = snapshot.Result;
        Row("#RESULT");
        Row("outcome", CsvText.OutcomeName(result.Outcome.Kind));
        Row("winner_side", N(result.Outcome.WinnerSide + 1));
        Row(["legs", .. result.Legs.Select(l => N(l))]);
        if (result.Sets is { } sets)
        {
            Row(["sets", .. sets.Select(l => N(l))]);
        }

        // For looking at only: the import ignores it.
        var sideCount = snapshot.Sides.Count;
        var visitStats = StatisticsCalculator.ForMatch(snapshot.Legs, sideCount);
        var finishStats = FinishStatisticsCalculator.ForMatch(snapshot.Legs, sideCount);
        Row("#STATS");
        Row("side", "name", "visits", "darts", "points", "average", "first_9", "tons", "tons_100_139", "tons_140_179", "tons_180", "high_visit", "checkouts", "high_finish", "winning_average", "best_leg", "worst_leg", "darts_per_won_leg", "legs_won", "keep_percent", "break_percent");
        for (var i = 0; i < sideCount; i++)
        {
            var v = visitStats[i];
            var f = finishStats[i];
            Row(
                N(i + 1),
                T(snapshot.Sides[i].Name),
                N(v.Visits),
                N(v.Darts),
                N(v.Points),
                D(v.ThreeDartAverage),
                D(v.First9Average),
                N(v.Tons),
                N(v.Tons100To139),
                N(v.Tons140To179),
                N(v.Tons180),
                N(v.HighVisit),
                N(f.Checkouts),
                N(f.HighFinish),
                D(f.WinningAverage),
                N(f.BestLegDarts),
                N(f.WorstLegDarts),
                D(f.DartsPerWonLeg),
                N(f.LegsWon),
                D(f.KeepPercent),
                D(f.BreakPercent));
        }

        return sb.ToString();
    }

    /// <summary>The name of the file for a match: <c>{yyyyMMdd}_{HHmmss}_{first eight characters of the match id}.csv</c>, in the time of the place where it was played.</summary>
    public static string FileName(MatchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{snapshot.PlayedAt:yyyyMMdd}_{snapshot.PlayedAt:HHmmss}_{snapshot.MatchId.ToString("N")[..8]}.csv");
    }

    private static string D(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
}

/// <summary>Text rules of the CSV format: escaping, the guard against formulas, and the names of enum values.</summary>
internal static class CsvText
{
    /// <summary>A text field: guarded against formulas and quoted if it needs to be (RFC 4180).</summary>
    public static string Field(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var guarded = text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\'' ? "'" + text : text;
        return guarded.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + guarded.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : guarded;
    }

    /// <summary>The text as the writer meant it: one leading apostrophe (the guard) is removed.</summary>
    public static string Unguard(string text) => text.StartsWith('\'') ? text[1..] : text;

    public static string InName(InRule rule) => rule switch
    {
        InRule.Double => "double",
        InRule.Master => "master",
        _ => "straight",
    };

    public static string OutName(OutRule rule) => rule switch
    {
        OutRule.Straight => "straight",
        OutRule.Master => "master",
        _ => "double",
    };

    public static string EndName(LegEnd end) => end switch
    {
        LegEnd.Checkout => "checkout",
        LegEnd.RoundLimit => "round_limit",
        _ => "abandoned",
    };

    public static string OutcomeName(OutcomeKind kind) => kind switch
    {
        OutcomeKind.Won => "won",
        OutcomeKind.Drawn => "drawn",
        OutcomeKind.Abandoned => "abandoned",
        _ => "in_progress",
    };
}
