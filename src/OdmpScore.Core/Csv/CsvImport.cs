using System.Globalization;
using System.Text;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Csv;

/// <summary>A match read from a CSV file: its state and the data of <see cref="CsvMatchInfo"/>.</summary>
public sealed record CsvImportResult(MatchSnapshot Snapshot, CsvMatchInfo Info);

/// <summary>
/// Reads the CSV file of a match back into a <see cref="MatchSnapshot"/>. Nothing is taken on trust: every leg is
/// played again visit by visit and must give the recorded remaining scores, the standing must give the recorded result,
/// and an end by hand is accepted only where the legs do not already decide the match. The section <c>#STATS</c> and
/// sections it does not know are ignored. Errors name the line.
/// </summary>
public static class CsvImport
{
    /// <summary>The longest file that is read, in characters.</summary>
    public const int MaxChars = 16 << 20;

    private const int MaxRecords = 200_000;

    private sealed record Rec(int Line, List<string> Fields)
    {
        public string this[int index] => index < Fields.Count ? Fields[index] : string.Empty;
    }

    private sealed class ImportException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    /// <summary>Reads the text of a file (a leading byte order mark is ignored).</summary>
    public static Result<CsvImportResult> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return Result<CsvImportResult>.Success(Read(text));
        }
        catch (ImportException ex)
        {
            return Result<CsvImportResult>.Fail(ex.Code, ex.Message);
        }
    }

    private static ImportException Error(string code, int line, string message) => new(code, line > 0 ? $"Line {line}: {message}" : message);

    private static CsvImportResult Read(string text)
    {
        if (text.Length > MaxChars)
        {
            throw Error("csv.too_large", 0, "The file is too large.");
        }

        var sections = Sections(Records(text.TrimStart('﻿')));
        var meta = Required(sections, "#META");
        var game = Required(sections, "#GAME");

        var version = meta.FirstOrDefault(r => r[0] == CsvExport.FormatName)
            ?? throw Error("csv.format", 0, "The file is not a saved match (no format row in #META).");
        if (Int(version, 1, "format version") != CsvExport.FormatVersion)
        {
            throw Error("csv.version", version.Line, $"The format version '{version[1]}' is not supported.");
        }

        var m = Pairs(meta);
        var matchId = Guid.TryParseExact(m.Get("match_id"), "D", out var id)
            ? id
            : throw Error("csv.field", m.LineOf("match_id"), "match_id is not a match id.");
        var playedAt = Time(m, "played_at") ?? throw Error("csv.field", m.LineOf("played_at"), "played_at is missing.");
        var endedAt = Time(m, "ended_at");
        var changeStarter = Bool(m, "change_starter_at_new_set") ?? true;
        var recordThrowers = Bool(m, "record_throwers") ?? false;
        var info = new CsvMatchInfo(
            Text(m.Get("event")),
            Text(m.Get("match_number")),
            Text(m.Get("fixture_id")),
            Bool(m, "ranked"),
            Long(m, "last_revision"),
            changeStarter,
            recordThrowers);

        var rules = Rules(Pairs(game), game);
        var sides = Sides(Required(sections, "#SIDES"));
        var legRows = Table(Required(sections, "#LEGS"), "leg_index", "leg", "set", "starter_side", "winner_side", "ended_by");
        var visitRows = Table(Required(sections, "#VISITS"), "leg_index", "seq", "side", "player", "score", "remaining", "bust", "darts_thrown");
        var result = Pairs(Required(sections, "#RESULT"));

        var (finishedLegs, current, position) = Legs(rules, sides, legRows, visitRows);
        var all = current is null ? finishedLegs : [.. finishedLegs, current.ToLeg(position!.Number, position.Set).Value!];
        var standing = MatchProgress.Evaluate(rules, sides.Count, all);
        if (!standing.IsSuccess)
        {
            throw Error("csv.inconsistent", 0, $"The legs do not make a match: {standing.Error.Message}");
        }

        var outcome = Outcome(result, standing.Value, sides.Count);
        CheckLegCounts(result, standing.Value.LegsWon);

        MatchPhase phase;
        if (outcome.IsFinished)
        {
            if (current is not null)
            {
                throw Error("csv.inconsistent", 0, "A finished match has no running leg.");
            }

            if (endedAt is null)
            {
                throw Error("csv.field", m.LineOf("ended_at"), "A finished match needs ended_at.");
            }

            phase = MatchPhase.Finished;
        }
        else if (all.Count == 0)
        {
            phase = MatchPhase.Setup;
            endedAt = null;
        }
        else if (current is null)
        {
            throw Error("csv.inconsistent", 0, "A match that is not over has a running leg.");
        }
        else
        {
            phase = MatchPhase.Running;
            endedAt = null;
        }

        var snapshot = SnapshotComposer.Compose(matchId, playedAt, endedAt, rules, sides, phase, finishedLegs, current, position, outcome, recordThrowers && sides.Any(s => s.IsTeam));
        return snapshot.IsSuccess
            ? new CsvImportResult(snapshot.Value!, info)
            : throw Error("csv.inconsistent", 0, snapshot.Error.Message);
    }

    // --- Records (RFC 4180) and sections ---

    private static List<Rec> Records(string text)
    {
        var records = new List<Rec>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var line = 1;
        var startLine = 1;
        var quoted = false;
        var wasQuoted = false;
        var any = false;

        void EndField()
        {
            fields.Add(field.ToString());
            field.Clear();
            wasQuoted = false;
        }

        void EndRecord()
        {
            EndField();
            if (fields.Count > 1 || fields[0].Length > 0 || any)
            {
                records.Add(new Rec(startLine, [.. fields]));
                if (records.Count > MaxRecords)
                {
                    throw Error("csv.too_large", 0, "The file has too many lines.");
                }
            }

            fields.Clear();
            any = false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    if (c == '\n')
                    {
                        line++;
                    }

                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0 && !wasQuoted:
                    quoted = true;
                    wasQuoted = true;
                    any = true;
                    break;
                case '"':
                    throw Error("csv.format", line, "A quotation mark inside a field that is not quoted.");
                case ',':
                    any = true;
                    EndField();
                    break;
                case '\r':
                    break;
                case '\n':
                    EndRecord();
                    line++;
                    startLine = line;
                    break;
                default:
                    if (wasQuoted)
                    {
                        throw Error("csv.format", line, "Text after the closing quotation mark of a field.");
                    }

                    field.Append(c);
                    break;
            }
        }

        if (quoted)
        {
            throw Error("csv.format", startLine, "A quoted field is not closed.");
        }

        if (field.Length > 0 || fields.Count > 0 || any)
        {
            EndRecord();
        }

        return records;
    }

    private static Dictionary<string, List<Rec>> Sections(List<Rec> records)
    {
        var sections = new Dictionary<string, List<Rec>>(StringComparer.Ordinal);
        List<Rec>? current = null;
        foreach (var record in records)
        {
            if (record.Fields.Count == 1 && record[0].StartsWith('#'))
            {
                var name = record[0].Trim().ToUpperInvariant();
                if (!sections.TryAdd(name, current = []))
                {
                    throw Error("csv.format", record.Line, $"The section {name} appears twice.");
                }

                continue;
            }

            // Rows before the first marker are not part of any section and are ignored.
            current?.Add(record);
        }

        return sections;
    }

    private static List<Rec> Required(Dictionary<string, List<Rec>> sections, string name) =>
        sections.TryGetValue(name, out var rows) ? rows : throw Error("csv.format", 0, $"The section {name} is missing.");

    // --- Key/value sections ---

    private sealed class KeyValues(Dictionary<string, Rec> rows)
    {
        public string Get(string key) => rows.TryGetValue(key, out var r) ? r[1] : string.Empty;

        public int LineOf(string key) => rows.TryGetValue(key, out var r) ? r.Line : 0;

        public List<string> Rest(string key) => rows.TryGetValue(key, out var r) ? [.. r.Fields.Skip(1)] : [];
    }

    private static KeyValues Pairs(List<Rec> rows)
    {
        var map = new Dictionary<string, Rec>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!map.TryAdd(row[0], row))
            {
                throw Error("csv.format", row.Line, $"'{row[0]}' appears twice.");
            }
        }

        return new KeyValues(map);
    }

    private static string? Text(string value) => value.Length == 0 ? null : CsvText.Unguard(value);

    private static DateTimeOffset? Time(KeyValues m, string key)
    {
        var value = m.Get(key);
        if (value.Length == 0)
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(value, CsvExport.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw Error("csv.field", m.LineOf(key), $"{key} is not a time with an offset.");
    }

    private static bool? Bool(KeyValues m, string key) => m.Get(key) switch
    {
        "" => null,
        "true" => true,
        "false" => false,
        _ => throw Error("csv.field", m.LineOf(key), $"{key} must be true or false."),
    };

    private static long? Long(KeyValues m, string key)
    {
        var value = m.Get(key);
        if (value.Length == 0)
        {
            return null;
        }

        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 0
            ? number
            : throw Error("csv.field", m.LineOf(key), $"{key} must be a whole number.");
    }

    private static int Int(Rec row, int index, string what) =>
        int.TryParse(row[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw Error("csv.field", row.Line, $"{what} must be a whole number, found '{row[index]}'.");

    private static int? OptionalInt(Rec row, int index, string what) => row[index].Length == 0 ? null : Int(row, index, what);

    // --- Game and sides ---

    private static GameRules Rules(KeyValues g, List<Rec> rows)
    {
        int Number(string key) =>
            int.TryParse(g.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : throw Error("csv.field", g.LineOf(key), $"{key} must be a whole number.");

        int? Optional(string key) => g.Get(key).Length == 0 ? null : Number(key);

        var inRule = g.Get("in") switch
        {
            "straight" => InRule.Straight,
            "double" => InRule.Double,
            "master" => InRule.Master,
            var other => throw Error("csv.field", g.LineOf("in"), $"'{other}' is not an in rule."),
        };
        var outRule = g.Get("out") switch
        {
            "straight" => OutRule.Straight,
            "double" => OutRule.Double,
            "master" => OutRule.Master,
            var other => throw Error("csv.field", g.LineOf("out"), $"'{other}' is not an out rule."),
        };
        var bull = g.Get("bull") switch
        {
            "25_50" => BullRule.TwentyFiveFifty,
            "50_50" => BullRule.FiftyFifty,
            var other => throw Error("csv.field", g.LineOf("bull"), $"'{other}' is not a bull rule."),
        };
        var format = g.Get("format") switch
        {
            "best_of" => MatchFormat.BestOf,
            "first_to" => MatchFormat.FirstTo,
            var other => throw Error("csv.field", g.LineOf("format"), $"'{other}' is not a format."),
        };

        var rules = GameRules.Create(Number("start_score"), inRule, outRule, bull, format, Number("legs_to_win"), Optional("max_legs"), Optional("sets_to_win"), Optional("max_rounds"));
        return rules.IsSuccess ? rules.Value! : throw Error("csv.field", rows.FirstOrDefault()?.Line ?? 0, $"The rules do not work: {rules.Error.Message}");
    }

    private static List<Side> Sides(List<Rec> rows)
    {
        var table = Table(rows, "side", "name", "computer_level", "start_score");
        var sides = new List<Side>();
        for (var i = 0; i < table.Count; i++)
        {
            var row = table[i].Row;
            if (Int(row, table[i].Col("side"), "side") != i + 1)
            {
                throw Error("csv.field", row.Line, "The sides must be numbered 1, 2, … in order.");
            }

            var name = CsvText.Unguard(row[table[i].Col("name")]);
            var level = OptionalInt(row, table[i].Col("computer_level"), "computer_level");
            var start = OptionalInt(row, table[i].Col("start_score"), "start_score");
            var partner = Cell(table[i], "partner");
            var externalId = Cell(table[i], "external_id");
            var partnerExternalId = Cell(table[i], "partner_external_id");
            if (level is not null && partner.Length > 0)
            {
                throw Error("csv.field", row.Line, "A computer side has no partner.");
            }

            var side = level is { } l ? Side.Computer(l, start) : partner.Length > 0 ? Side.Team(name, partner, start, NullIfEmpty(externalId), NullIfEmpty(partnerExternalId)) : Side.Human(name, start, NullIfEmpty(externalId));
            if (!side.IsSuccess)
            {
                throw Error("csv.field", row.Line, $"The side cannot be used: {side.Error.Message}");
            }

            if (level is not null && side.Value!.Name != name)
            {
                throw Error("csv.field", row.Line, "The name of a computer side must be COM Level N.");
            }

            sides.Add(side.Value!);
        }

        return sides;
    }

    // The text of an optional column; empty if the file does not have it.
    private static string Cell(TableRow row, string column) => row.Columns.ContainsKey(column) ? CsvText.Unguard(row.Get(column)) : string.Empty;

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    // --- Tables ---

    private sealed record TableRow(Rec Row, Dictionary<string, int> Columns)
    {
        public int Col(string name) => Columns[name];

        public string Get(string name) => Row[Columns[name]];
    }

    private static List<TableRow> Table(List<Rec> rows, params string[] required)
    {
        if (rows.Count == 0)
        {
            throw Error("csv.format", 0, "A section has no header row.");
        }

        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < rows[0].Fields.Count; i++)
        {
            columns.TryAdd(rows[0][i].Trim(), i);
        }

        foreach (var name in required.Where(n => !columns.ContainsKey(n)))
        {
            throw Error("csv.format", rows[0].Line, $"The column '{name}' is missing.");
        }

        return [.. rows.Skip(1).Select(r => new TableRow(r, columns))];
    }

    // --- Legs ---

    private static (List<Leg> Finished, LegState? Current, LegPosition? Position) Legs(
        GameRules rules,
        List<Side> sides,
        List<TableRow> legRows,
        List<TableRow> visitRows)
    {
        var visitsByLeg = new Dictionary<int, List<TableRow>>();
        foreach (var row in visitRows)
        {
            var index = Int(row.Row, row.Col("leg_index"), "leg_index");
            if (index < 1 || index > legRows.Count)
            {
                throw Error("csv.field", row.Row.Line, "A visit belongs to a leg that does not exist.");
            }

            if (!visitsByLeg.TryGetValue(index, out var list))
            {
                visitsByLeg[index] = list = [];
            }

            list.Add(row);
        }

        var finished = new List<Leg>();
        LegState? current = null;
        LegPosition? position = null;
        for (var i = 0; i < legRows.Count; i++)
        {
            var row = legRows[i];
            var line = row.Row.Line;
            if (Int(row.Row, row.Col("leg_index"), "leg_index") != i + 1)
            {
                throw Error("csv.field", line, "The legs must be numbered 1, 2, … in order.");
            }

            var number = Int(row.Row, row.Col("leg"), "leg");
            var set = OptionalInt(row.Row, row.Col("set"), "set");
            var starter = Int(row.Row, row.Col("starter_side"), "starter_side") - 1;
            var winner = OptionalInt(row.Row, row.Col("winner_side"), "winner_side") - 1;
            var endedBy = row.Get("ended_by") switch
            {
                "" => (LegEnd?)null,
                "checkout" => LegEnd.Checkout,
                "round_limit" => LegEnd.RoundLimit,
                "abandoned" => LegEnd.Abandoned,
                var other => throw Error("csv.field", line, $"'{other}' is not a way a leg ends."),
            };

            if (starter < 0 || starter >= sides.Count || (winner is { } w && (w < 0 || w >= sides.Count)))
            {
                throw Error("csv.field", line, "A side of the leg is not a side of the match.");
            }

            var throwerStarts = ReadThrowerStarts(row, sides, line);
            var visits = ReadVisits(sides, visitsByLeg.GetValueOrDefault(i + 1) ?? []);
            var state = Replay(rules, sides, starter, throwerStarts, visits, line);

            if (endedBy is null)
            {
                if (i != legRows.Count - 1)
                {
                    throw Error("csv.inconsistent", line, "Only the last leg can be running.");
                }

                if (state.IsFinished || winner is not null)
                {
                    throw Error("csv.inconsistent", line, "The visits end the leg but it is recorded as running.");
                }

                current = state;
                position = new LegPosition(number, set, false);
                continue;
            }

            if (endedBy == LegEnd.RoundLimit)
            {
                if (!state.IsAwaitingRoundLimitDecision)
                {
                    throw Error("csv.inconsistent", line, "The visits do not reach the round limit.");
                }

                var decided = state.ResolveRoundLimit(winner);
                if (decided.Status != EntryStatus.Accepted)
                {
                    throw Error("csv.inconsistent", line, "The winner of the round-limit leg is not valid.");
                }

                state = decided.State;
            }
            else if (endedBy == LegEnd.Checkout && (state.EndedBy != LegEnd.Checkout || state.WinnerSide != winner))
            {
                throw Error("csv.inconsistent", line, "The visits do not end the leg by a checkout of the recorded winner.");
            }
            else if (endedBy == LegEnd.Abandoned && state.IsFinished)
            {
                throw Error("csv.inconsistent", line, "The visits end the leg but it is recorded as abandoned.");
            }

            var leg = Leg.Create(number, set, starter, state.Visits, winner, endedBy, throwerStarts);
            if (!leg.IsSuccess)
            {
                throw Error("csv.inconsistent", line, $"The leg is not valid: {leg.Error.Message}");
            }

            finished.Add(leg.Value!);
        }

        return (finished, current, position);
    }

    // The first thrower of every side in this leg, 1-based and separated by '/' ("1/2"); empty when the throwers are not recorded.
    private static List<int>? ReadThrowerStarts(TableRow row, List<Side> sides, int line)
    {
        var text = row.Columns.ContainsKey("throwers") ? row.Get("throwers").Trim() : string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        var parts = text.Split('/');
        var starts = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
            {
                throw Error("csv.field", line, $"throwers must be whole numbers separated by '/', found '{text}'.");
            }

            starts.Add(number - 1);
        }

        if (starts.Count != sides.Count || Enumerable.Range(0, sides.Count).Any(i => starts[i] >= sides[i].Players.Count))
        {
            throw Error("csv.field", line, "throwers names a player that the sides do not have.");
        }

        return starts;
    }

    // The protocol identity by name only (PlayerRef.Equals goes by id for a player that has one).
    private static bool SameName(PlayerRef player, PlayerRef named) => PlayerRef.Create(player.Name).Value!.Equals(named);

    private static List<Visit> ReadVisits(List<Side> sides, List<TableRow> rows)
    {
        var visits = new List<Visit>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var line = row.Row.Line;
            if (Int(row.Row, row.Col("seq"), "seq") != i + 1)
            {
                throw Error("csv.field", line, "The visits of a leg must be numbered 1, 2, … in order.");
            }

            var side = Int(row.Row, row.Col("side"), "side") - 1;
            if (side < 0 || side >= sides.Count)
            {
                throw Error("csv.field", line, "A visit belongs to a side that does not exist.");
            }

            // The thrower is empty for a team whose throwers are not recorded; otherwise it is a player of the side.
            PlayerRef? thrower = null;
            var playerText = CsvText.Unguard(row.Get("player"));
            if (playerText.Length > 0)
            {
                // The file names the thrower, not the id: take the player of the side with that name, so the id stays.
                var named = PlayerRef.Create(playerText);
                thrower = named.IsSuccess ? sides[side].Players.FirstOrDefault(p => SameName(p, named.Value!)) : null;
                if (thrower is null)
                {
                    throw Error("csv.inconsistent", line, "The player of the visit is not a player of its side.");
                }
            }

            var bust = row.Get("bust") switch
            {
                "true" => true,
                "false" => false,
                _ => throw Error("csv.field", line, "bust must be true or false."),
            };

            var visit = Visit.Create(
                side,
                thrower,
                Int(row.Row, row.Col("score"), "score"),
                Int(row.Row, row.Col("remaining"), "remaining"),
                bust,
                Int(row.Row, row.Col("darts_thrown"), "darts_thrown"));
            visits.Add(visit.IsSuccess ? visit.Value! : throw Error("csv.field", line, $"The visit is not valid: {visit.Error.Message}"));
        }

        return visits;
    }

    // Plays the visits again; every recorded remaining score must come out, and the sides must throw in turn.
    private static LegState Replay(GameRules rules, List<Side> sides, int starter, List<int>? throwerStarts, List<Visit> visits, int line)
    {
        var start = LegState.Start(rules, sides, starter, throwerStarts);
        if (!start.IsSuccess)
        {
            throw Error("csv.inconsistent", line, $"The leg cannot start: {start.Error.Message}");
        }

        var state = start.Value!;
        for (var i = 0; i < visits.Count; i++)
        {
            var visit = visits[i];
            if (state.SideToThrow != visit.SideIndex)
            {
                throw Error("csv.inconsistent", line, $"Visit {i + 1} is not by the side whose turn it is.");
            }

            var entry = visit.Bust
                ? state.EnterBust()
                : visit.Remaining == 0
                    ? state.CheckoutRemaining(visit.DartsThrown)
                    : state.EnterScore(visit.Score);
            if (entry.Status != EntryStatus.Accepted || !entry.State.Visits[^1].Equals(visit))
            {
                throw Error("csv.inconsistent", line, $"Visit {i + 1} does not follow from the visits before it.");
            }

            state = entry.State;
        }

        return state;
    }

    // --- The result ---

    private static MatchOutcome Outcome(KeyValues result, MatchStanding standing, int sideCount)
    {
        var recorded = result.Get("outcome");
        int? winner = result.Get("winner_side").Length == 0
            ? null
            : int.TryParse(result.Get("winner_side"), NumberStyles.None, CultureInfo.InvariantCulture, out var w)
                ? w - 1
                : throw Error("csv.field", result.LineOf("winner_side"), "winner_side must be a whole number.");

        MatchOutcome stated = recorded switch
        {
            "in_progress" when winner is null => MatchOutcome.InProgress,
            "drawn" when winner is null => MatchOutcome.Drawn,
            "abandoned" when winner is null => MatchOutcome.Abandoned,
            "won" when winner is { } side && side >= 0 && side < sideCount => MatchOutcome.Won(side),
            _ => throw Error("csv.field", result.LineOf("outcome"), "The outcome and winner_side do not fit each other."),
        };

        if (standing.Outcome.IsFinished)
        {
            // Decided by the legs: the file must say the same.
            return Same(stated, standing.Outcome)
                ? stated
                : throw Error("csv.inconsistent", result.LineOf("outcome"), "The recorded outcome differs from what the legs give.");
        }

        // Not decided by the legs: running, or ended by hand (won, drawn, abandoned).
        return stated;
    }

    private static bool Same(MatchOutcome a, MatchOutcome b) => a.Kind == b.Kind && a.WinnerSide == b.WinnerSide;

    private static void CheckLegCounts(KeyValues result, IReadOnlyList<int> legsWon)
    {
        // Only the row of legs per side is compared; a file without it is accepted.
        if (result.LineOf("legs") == 0)
        {
            return;
        }

        var counts = result.Rest("legs").Select(t => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToList();
        if (!counts.SequenceEqual(legsWon))
        {
            throw Error("csv.inconsistent", result.LineOf("legs"), "The legs won per side differ from what the legs give.");
        }
    }
}
