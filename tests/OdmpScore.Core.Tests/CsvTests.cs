using System.Globalization;
using System.Text;
using System.Text.Json;
using OdmpScore.Core.Com;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class CsvTests
{
    private static readonly Guid Id = Guid.Parse("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

    private static readonly int[] StartScores = [101, 301, 501];

    private readonly FakeClock _clock = new();

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private MatchSession New(GameRules? rules = null, Side[]? sides = null, bool changeStarter = true) =>
        MatchSession.Create(
            rules ?? GameRules.FromFirstTo(1, startScore: 101).Value!,
            sides ?? [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            changeStarter,
            _clock,
            new FixedId(Id)).Value!;

    private static string Picture(MatchSnapshot snapshot) => JsonSerializer.Serialize(snapshot);

    private void Advance(int seconds = 30) => _clock.Advance(TimeSpan.FromSeconds(seconds));

    private static CsvImportResult RoundTrip(MatchSnapshot snapshot, CsvMatchInfo? info = null)
    {
        var text = CsvExport.Build(snapshot, info);
        var result = CsvImport.Parse(text);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value!;
    }

    private static void AssertRoundTrip(MatchSession session, CsvMatchInfo? info = null)
    {
        var back = RoundTrip(session.Snapshot, info);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.Equal(info ?? new CsvMatchInfo(), back.Info);
    }

    // The match: 501, A throws 100, 140, 180 and checks out 81 with the third dart; B throws 60 each time.
    private MatchSession Example()
    {
        var session = New(GameRules.FromFirstTo(1, startScore: 501).Value!);
        session.Start(0);
        foreach (var (a, b) in new[] { (100, 60), (140, 60), (180, 60) })
        {
            Advance();
            session.EnterScore(a);
            session.EnterScore(b);
        }

        Advance();
        Assert.Equal(EntryStatus.CheckoutCandidate, session.EnterScore(81).Status);
        session.ConfirmCheckout(3);
        return session;
    }

    private static List<string> Lines(string csv) => [.. csv.Split("\r\n")];

    private static List<string> Section(string csv, string name)
    {
        var lines = Lines(csv);
        var start = lines.IndexOf(name);
        Assert.True(start >= 0, $"section {name} not found");
        return [.. lines.Skip(start + 1).TakeWhile(l => !l.StartsWith('#') && l.Length > 0)];
    }

    // --- The text of the file ---

    [Fact]
    public void The_file_has_the_sections_in_order_and_ends_with_a_line_break()
    {
        var csv = CsvExport.Build(Example().Snapshot);

        var markers = Lines(csv).Where(l => l.StartsWith('#')).ToList();

        Assert.Equal<string>(["#META", "#GAME", "#SIDES", "#LEGS", "#VISITS", "#RESULT", "#STATS"], markers);
        Assert.EndsWith("\r\n", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n", csv.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.False(csv.StartsWith('﻿'));
    }

    [Fact]
    public void The_meta_section_has_the_format_version_the_ids_and_the_times()
    {
        var session = Example();

        var meta = Section(CsvExport.Build(session.Snapshot, new CsvMatchInfo("League", "7", "fx-1", true, 12, false)), "#META");

        Assert.Equal("odmp_score_csv,1", meta[0]);
        Assert.Contains("match_id,6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55", meta);
        Assert.Contains("played_at,2026-11-12T20:31:07+01:00", meta);
        Assert.Contains($"ended_at,{session.Snapshot.EndedAt!.Value.ToString(CsvExport.TimeFormat, CultureInfo.InvariantCulture)}", meta);
        Assert.Contains("event,League", meta);
        Assert.Contains("match_number,7", meta);
        Assert.Contains("fixture_id,fx-1", meta);
        Assert.Contains("ranked,true", meta);
        Assert.Contains("last_revision,12", meta);
        Assert.Contains("change_starter_at_new_set,false", meta);
    }

    [Fact]
    public void The_game_sides_legs_visits_and_result_are_written_as_rows()
    {
        var csv = CsvExport.Build(Example().Snapshot);

        Assert.Equal<string>(["start_score,501", "in,straight", "out,double", "bull,25_50", "format,first_to", "legs_to_win,1", "max_legs,", "sets_to_win,", "max_rounds,"], Section(csv, "#GAME"));
        Assert.Equal<string>(["side,name,computer_level,start_score,partner,external_id,partner_external_id", "1,Jane Doe,,,,,", "2,John Smith,,,,,"], Section(csv, "#SIDES"));
        Assert.Equal<string>(["leg_index,leg,set,starter_side,winner_side,ended_by,throwers", "1,1,,1,1,checkout,"], Section(csv, "#LEGS"));
        var visits = Section(csv, "#VISITS");
        Assert.Equal("leg_index,seq,side,player,score,remaining,bust,darts_thrown", visits[0]);
        Assert.Equal("1,1,1,Jane Doe,100,401,false,3", visits[1]);
        Assert.Equal("1,2,2,John Smith,60,441,false,3", visits[2]);
        Assert.Equal("1,7,1,Jane Doe,81,0,false,3", visits[7]);
        Assert.Equal<string>(["outcome,won", "winner_side,1", "legs,1,0"], Section(csv, "#RESULT"));
    }

    [Fact]
    public void Csv_export_writes_empty_id_cells_for_players_without_id()
    {
        var sides = new[] { Side.Human("Jane Doe", null, "p-1").Value!, Side.Team("John Smith", "Lena Test", null, null, "p-3").Value!, Side.Computer(3).Value! };

        var rows = Section(CsvExport.Build(New(sides: sides).Snapshot), "#SIDES");

        Assert.Equal<string>(
            ["side,name,computer_level,start_score,partner,external_id,partner_external_id", "1,Jane Doe,,,,p-1,", "2,John Smith,,,Lena Test,,p-3", "3,COM Level 3,3,,,,"],
            rows);
    }

    [Fact]
    public void Csv_roundtrip_keeps_player_ids()
    {
        var sides = new[] { Side.Human("Jane Doe", null, "p-1").Value!, Side.Team("John Smith", "Lena Test", 301, "=p,2", "p-3").Value!, Side.Human("Otto Sample").Value! };
        var session = New(GameRules.FromFirstTo(1, startScore: 301).Value!, sides);
        session.Start(0);

        var back = RoundTrip(session.Snapshot);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.Equal("p-1", back.Snapshot.Sides[0].Players[0].ExternalId);
        Assert.Equal("=p,2", back.Snapshot.Sides[1].Players[0].ExternalId);
        Assert.Equal("p-3", back.Snapshot.Sides[1].Players[1].ExternalId);
        Assert.Null(back.Snapshot.Sides[2].Players[0].ExternalId);
    }

    [Fact]
    public void Csv_roundtrip_with_ids_and_recorded_throwers_finds_the_throwers_by_name()
    {
        var sides = new[] { Side.Team("Jane Doe", "Jack Sample", null, "p-1", "p-2").Value!, Side.Team("John Smith", "Lena Test", null, "p-3", null).Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 101).Value!, sides, true, _clock, new FixedId(Id), recordThrowers: true).Value!;
        session.Start(0);
        session.ChooseThrowers([1, 0]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(30);
        session.EnterScore(20);

        var info = new CsvMatchInfo(RecordThrowers: true);
        var back = RoundTrip(session.Snapshot, info);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        var visits = back.Snapshot.Legs[0].Visits;
        Assert.Equal("p-2", visits[0].Player!.ExternalId);
        Assert.Equal("p-3", visits[1].Player!.ExternalId);
        Assert.Equal("p-1", visits[2].Player!.ExternalId);
        Assert.Null(visits[3].Player!.ExternalId);
    }

    [Fact]
    public void The_stats_section_follows_the_worked_example_of_the_spec()
    {
        var stats = Section(CsvExport.Build(Example().Snapshot), "#STATS");

        var header = stats[0].Split(',');
        var a = stats[1].Split(',');
        var b = stats[2].Split(',');
        string Cell(string[] row, string column) => row[Array.IndexOf(header, column)];

        Assert.Equal("125.25", Cell(a, "average"));
        Assert.Equal("140", Cell(a, "first_9"));
        Assert.Equal("3", Cell(a, "tons"));
        Assert.Equal("81", Cell(a, "high_finish"));
        Assert.Equal("12", Cell(a, "best_leg"));
        Assert.Equal("4", Cell(a, "visits"));
        Assert.Equal("12", Cell(a, "darts"));
        Assert.Equal("60", Cell(b, "average"));
        Assert.Equal(string.Empty, Cell(b, "winning_average"));
        Assert.Equal(string.Empty, Cell(b, "best_leg"));
    }

    [Fact]
    public void Numbers_use_the_invariant_culture_whatever_the_machine_uses()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var csv = CsvExport.Build(Example().Snapshot);

            Assert.Contains("125.25", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("125,25", csv, StringComparison.Ordinal);
            Assert.True(CsvImport.Parse(csv).IsSuccess);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void The_file_name_is_the_local_time_of_the_start_and_the_short_match_id()
    {
        Assert.Equal("20261112_203107_6f1d2c9a.csv", CsvExport.FileName(New().Snapshot));
    }

    [Fact]
    public void A_match_in_another_time_zone_keeps_its_offset_in_the_file_and_the_name()
    {
        _clock.Now = new DateTimeOffset(2026, 3, 1, 23, 59, 59, TimeSpan.FromHours(-5));
        var session = New();

        Assert.Equal("20260301_235959_6f1d2c9a.csv", CsvExport.FileName(session.Snapshot));
        Assert.Contains("played_at,2026-03-01T23:59:59-05:00", CsvExport.Build(session.Snapshot), StringComparison.Ordinal);
        Assert.Equal(session.Snapshot.PlayedAt, RoundTrip(session.Snapshot).Snapshot.PlayedAt);
        Assert.Equal(TimeSpan.FromHours(-5), RoundTrip(session.Snapshot).Snapshot.PlayedAt.Offset);
    }

    // --- Escaping ---

    [Fact]
    public void A_comma_a_quotation_mark_and_a_line_break_in_a_text_are_quoted()
    {
        var sides = new[] { Side.Human("Meier, Erika \"Eri\"").Value!, Side.Human("John Smith").Value! };
        var session = New(sides: sides);
        session.Start(0);
        session.EnterScore(60);

        var csv = CsvExport.Build(session.Snapshot, new CsvMatchInfo(Event: "League, South\r\nMatchday 4 \"A\""));

        Assert.Contains("1,\"Meier, Erika \"\"Eri\"\"\",,", csv, StringComparison.Ordinal);
        Assert.Contains("event,\"League, South\r\nMatchday 4 \"\"A\"\"\"", csv, StringComparison.Ordinal);
        var back = CsvImport.Parse(csv).Value!;
        Assert.Equal("Meier, Erika \"Eri\"", back.Snapshot.Sides[0].Name);
        Assert.Equal("League, South\r\nMatchday 4 \"A\"", back.Info.Event);
        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
    }

    [Theory]
    [InlineData("=SUM(A1)")]
    [InlineData("+1")]
    [InlineData("-2+3")]
    [InlineData("@cmd")]
    [InlineData("'quoted")]
    [InlineData("'=twice")]
    public void A_text_a_spreadsheet_would_read_as_a_formula_is_guarded_and_comes_back_unchanged(string name)
    {
        var sides = new[] { Side.Human(name).Value!, Side.Human("John Smith").Value! };
        var session = New(sides: sides);
        session.Start(0);
        session.EnterScore(60);
        var written = sides[0].Name;

        var csv = CsvExport.Build(session.Snapshot, new CsvMatchInfo(Event: written));

        Assert.Contains("'" + written, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(",=SUM", csv, StringComparison.Ordinal);
        var back = CsvImport.Parse(csv).Value!;
        Assert.Equal(written, back.Snapshot.Sides[0].Name);
        Assert.Equal(written, back.Info.Event);
        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
    }

    [Fact]
    public void Letters_of_all_scripts_survive()
    {
        var sides = new[] { Side.Human("Ärger Öztürk-Strauß").Value!, Side.Human("山田 太郎 😀").Value! };
        var session = New(sides: sides);
        session.Start(1);
        session.EnterScore(45);

        AssertRoundTrip(session);
    }

    // --- Round trips: the match comes back as it was ---

    [Fact]
    public void A_finished_match_comes_back_unchanged()
    {
        AssertRoundTrip(Example(), new CsvMatchInfo("League", "12", "fx-2026", true, 9, true));
    }

    [Fact]
    public void A_running_match_comes_back_with_its_running_leg()
    {
        var session = New(GameRules.FromBestOf(3, startScore: 301).Value!);
        session.Start(1);
        session.EnterScore(60);
        session.EnterBust();
        session.EnterScore(100);

        var back = RoundTrip(session.Snapshot);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.Equal(MatchPhase.Running, back.Snapshot.Phase);
        Assert.Equal(session.Snapshot.SideToThrow, back.Snapshot.SideToThrow);
        Assert.Equal(session.Snapshot.CurrentLeg!.Remaining, back.Snapshot.CurrentLeg!.Remaining);
    }

    [Fact]
    public void A_match_that_was_set_up_but_not_started_comes_back()
    {
        var session = New();

        var back = RoundTrip(session.Snapshot);

        Assert.Equal(MatchPhase.Setup, back.Snapshot.Phase);
        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
    }

    [Fact]
    public void A_match_with_a_new_leg_without_visits_comes_back()
    {
        var session = New(GameRules.FromBestOf(3, startScore: 101).Value!);
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        AssertRoundTrip(session);
        Assert.Equal(MatchPhase.Running, session.Snapshot.Phase);
        Assert.Empty(session.Snapshot.Legs[^1].Visits);
    }

    [Fact]
    public void Sets_and_the_starter_rule_come_back()
    {
        var rules = GameRules.FromFirstTo(2, startScore: 101, setsToWin: 2).Value!;
        var session = New(rules, changeStarter: false);
        session.Start(0);
        for (var leg = 0; leg < 3; leg++)
        {
            var starter = session.Snapshot.CurrentLeg!.StarterSide;
            session.EnterScore(60);
            session.EnterScore(45);
            if (starter == 0)
            {
                session.CheckoutRemaining(2);
            }
            else
            {
                session.CheckoutRemaining(2);
            }
        }

        var back = RoundTrip(session.Snapshot, new CsvMatchInfo(ChangeStarterAtNewSet: false));

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.False(back.Info.ChangeStarterAtNewSet);
        Assert.NotNull(back.Snapshot.Result.Sets);
    }

    [Fact]
    public void Busts_corrections_and_undone_steps_come_back_as_the_visits_that_stand()
    {
        var session = New(GameRules.FromFirstTo(2, startScore: 301).Value!);
        session.Start(0);
        session.EnterScore(60);
        session.EnterBust();
        session.EnterScore(100);
        session.EnterScore(26);
        session.Undo();
        session.EditVisit(0, 0, 45);
        session.EditVisitAsBust(0, 3);

        var back = RoundTrip(session.Snapshot);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.Contains(back.Snapshot.Legs[0].Visits, v => v.Bust && v.Score == 0 && v.DartsThrown == 3);
    }

    [Fact]
    public void A_leg_decided_at_the_round_limit_comes_back_with_and_without_a_winner()
    {
        foreach (var winner in new int?[] { 1, null })
        {
            var rules = GameRules.FromFirstTo(2, startScore: 301, maxRounds: 1).Value!;
            var session = New(rules);
            session.Start(0);
            session.EnterScore(20);
            session.EnterScore(30);
            session.ResolveRoundLimit(winner);

            AssertRoundTrip(session);
            Assert.Equal(LegEnd.RoundLimit, session.Snapshot.Legs[0].EndedBy);
        }
    }

    [Fact]
    public void A_match_waiting_for_the_round_limit_decision_comes_back()
    {
        var session = New(GameRules.FromFirstTo(2, startScore: 301, maxRounds: 1).Value!);
        session.Start(0);
        session.EnterScore(20);
        session.EnterScore(30);

        var back = RoundTrip(session.Snapshot);

        Assert.True(back.Snapshot.IsAwaitingRoundLimitDecision);
        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_match_ended_by_hand_comes_back(int kind)
    {
        var session = New(GameRules.FromFirstTo(2, startScore: 301).Value!);
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        Advance(600);
        session.EndMatch(kind switch { 0 => MatchOutcome.Won(1), 1 => MatchOutcome.Drawn, _ => MatchOutcome.Abandoned });

        var back = RoundTrip(session.Snapshot);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.Equal(LegEnd.Abandoned, back.Snapshot.Legs[^1].EndedBy);
        Assert.Equal(session.Snapshot.EndedAt, back.Snapshot.EndedAt);
    }

    [Fact]
    public void Computer_sides_handicaps_and_three_sides_come_back()
    {
        var sides = new[] { Side.Human("Jane Doe", 401).Value!, Side.Computer(7).Value!, Side.Human("Sam Spade").Value! };
        var session = New(GameRules.FromFirstTo(1, startScore: 301, inRule: InRule.Double, outRule: OutRule.Master, bull: BullRule.FiftyFifty).Value!, sides);
        session.Start(2);
        var planner = new AimPlanner();
        for (var i = 0; i < 8 && session.Snapshot.Phase == MatchPhase.Running; i++)
        {
            var side = session.Snapshot.SideToThrow!.Value;
            if (sides[side].IsComputer)
            {
                session.PlayComTurn(new SeededRandom(i + 1), planner);
            }
            else
            {
                session.EnterScore(40 + i);
            }
        }

        var back = RoundTrip(session.Snapshot);

        Assert.Equal(Picture(session.Snapshot), Picture(back.Snapshot));
        Assert.Equal(7, back.Snapshot.Sides[1].ComputerLevel);
        Assert.Equal(401, back.Snapshot.Sides[0].StartScore);
        Assert.Equal(InRule.Double, back.Snapshot.Rules.In);
        Assert.Equal(OutRule.Master, back.Snapshot.Rules.Out);
        Assert.Equal(BullRule.FiftyFifty, back.Snapshot.Rules.Bull);
    }

    [Fact]
    public void The_optional_data_and_the_revision_come_back_and_an_empty_text_means_none()
    {
        var session = Example();

        Assert.Equal(new CsvMatchInfo("Pokal", "3", "fx-9", false, 77, true), RoundTrip(session.Snapshot, new CsvMatchInfo("Pokal", "3", "fx-9", false, 77, true)).Info);
        Assert.Equal(new CsvMatchInfo(), RoundTrip(session.Snapshot).Info);
        Assert.Null(RoundTrip(session.Snapshot, new CsvMatchInfo(Event: string.Empty)).Info.Event);
        Assert.Null(RoundTrip(session.Snapshot, new CsvMatchInfo(Ranked: null)).Info.Ranked);
    }

    [Fact]
    public void Many_random_matches_come_back_unchanged_at_every_stage()
    {
        var planner = new AimPlanner();
        var steps = 0;
        var phases = new HashSet<MatchPhase>();
        var failures = new List<string>();

        for (var seed = 1; seed <= 120 && failures.Count == 0; seed++)
        {
            var rng = new Random(seed);
            var clock = new FakeClock();
            var rules = GameRules.Create(
                StartScores[rng.Next(StartScores.Length)],
                (InRule)rng.Next(3),
                (OutRule)rng.Next(3),
                rng.Next(2) == 0 ? BullRule.TwentyFiveFifty : BullRule.FiftyFifty,
                rng.Next(2) == 0 ? MatchFormat.BestOf : MatchFormat.FirstTo,
                rng.Next(1, 3),
                rng.Next(6) == 0 ? 4 : null,
                rng.Next(4) == 0 ? 2 : null,
                rng.Next(3) == 0 ? rng.Next(3, 8) : null).Value!;
            var sides = rng.Next(4) == 0
                ? new[] { Side.Computer(rng.Next(1, 13)).Value!, Side.Human("Max, \"Mäx\" Smith").Value!, Side.Human("Sam Spade").Value! }
                : [Side.Human("Jane Doe").Value!, rng.Next(3) == 0 ? Side.Computer(7, rng.Next(2) == 0 ? 301 : null).Value! : Side.Human("=John Smith", rng.Next(5) == 0 ? 401 : null).Value!];
            var live = MatchSession.Create(rules, sides, rng.Next(2) == 0, clock, new FixedId(Id)).Value!;
            var info = new CsvMatchInfo(rng.Next(2) == 0 ? "League, \"South\"" : null, null, rng.Next(2) == 0 ? "fx-" + seed : null, rng.Next(3) switch { 0 => true, 1 => false, _ => null }, rng.Next(2) == 0 ? seed : null, live.ChangeStarterAtNewSet);
            Check(live, info, seed, -1, failures, phases);
            live.Start(rng.Next(sides.Length));

            for (var step = 0; step < 70 && failures.Count == 0; step++)
            {
                clock.Advance(TimeSpan.FromSeconds(rng.Next(5, 120)));
                SessionJournalTests.RandomStep(rng, live, planner);
                steps++;
                Check(live, info, seed, step, failures, phases);
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.True(steps > 5000, $"{steps} steps");
        Assert.Contains(MatchPhase.Setup, phases);
        Assert.Contains(MatchPhase.Running, phases);
        Assert.Contains(MatchPhase.Finished, phases);
    }

    private static void Check(MatchSession live, CsvMatchInfo info, int seed, int step, List<string> failures, HashSet<MatchPhase> phases)
    {
        phases.Add(live.Snapshot.Phase);
        var result = CsvImport.Parse(CsvExport.Build(live.Snapshot, info));
        if (!result.IsSuccess)
        {
            failures.Add($"seed {seed} step {step}: {result.Error!.Code} {result.Error!.Message}");
        }
        else if (Picture(result.Value!.Snapshot) != Picture(live.Snapshot) || result.Value.Info != info with { Event = info.Event })
        {
            failures.Add($"seed {seed} step {step}: the imported match differs ({live.Snapshot.Phase}).");
        }
    }

    // --- Reading: the shape of the file ---

    private string ValidCsv() => CsvExport.Build(Example().Snapshot);

    [Fact]
    public void A_byte_order_mark_and_plain_line_feeds_are_accepted()
    {
        var csv = ValidCsv();

        Assert.True(CsvImport.Parse("﻿" + csv).IsSuccess);
        Assert.True(CsvImport.Parse(csv.Replace("\r\n", "\n", StringComparison.Ordinal)).IsSuccess);
        Assert.True(CsvImport.Parse(csv.TrimEnd()).IsSuccess);
    }

    [Fact]
    public void The_stats_and_sections_the_import_does_not_know_are_ignored()
    {
        var session = Example();
        var csv = CsvExport.Build(session.Snapshot);
        var tampered = csv.Replace("125.25", "999", StringComparison.Ordinal) + "#FUTURE\r\nanything,1,2\r\n";

        var result = CsvImport.Parse(tampered);

        Assert.True(result.IsSuccess);
        Assert.Equal(Picture(session.Snapshot), Picture(result.Value!.Snapshot));
    }

    [Fact]
    public void Blank_lines_and_rows_before_the_first_section_are_ignored()
    {
        var csv = "some preface\r\n\r\n" + ValidCsv().Replace("#GAME\r\n", "\r\n#GAME\r\n", StringComparison.Ordinal);

        Assert.True(CsvImport.Parse(csv).IsSuccess);
    }

    [Fact]
    public void Columns_may_come_in_another_order_and_extra_columns_are_ignored()
    {
        var csv = ValidCsv().Replace("partner_external_id\r\n", "partner_external_id,note\r\n", StringComparison.Ordinal)
            .Replace("1,Jane Doe,,,,,\r\n", "1,Jane Doe,,,,,x\r\n", StringComparison.Ordinal)
            .Replace("2,John Smith,,,,,\r\n", "2,John Smith,,,,,x\r\n", StringComparison.Ordinal);
        Assert.Contains("partner_external_id,note", csv, StringComparison.Ordinal);
        Assert.Contains(",x\r\n", csv, StringComparison.Ordinal);

        Assert.True(CsvImport.Parse(csv).IsSuccess);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("#META\r\nodmp_score_csv,1\r\n")]
    public void A_file_that_is_not_a_saved_match_is_refused(string text)
    {
        var result = CsvImport.Parse(text);

        Assert.False(result.IsSuccess);
        Assert.StartsWith("csv.", result.Error!.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void A_format_version_this_program_does_not_know_is_refused_with_its_own_code()
    {
        var result = CsvImport.Parse(ValidCsv().Replace("odmp_score_csv,1", "odmp_score_csv,2", StringComparison.Ordinal));

        Assert.Equal("csv.version", result.Error!.Code);
    }

    [Fact]
    public void A_missing_format_row_or_section_is_refused()
    {
        Assert.Equal("csv.format", CsvImport.Parse(ValidCsv().Replace("odmp_score_csv,1\r\n", string.Empty, StringComparison.Ordinal)).Error!.Code);
        Assert.Equal("csv.format", CsvImport.Parse(ValidCsv().Replace("#VISITS", "#VISITZ", StringComparison.Ordinal)).Error!.Code);
    }

    [Fact]
    public void A_section_that_appears_twice_or_a_key_that_appears_twice_is_refused()
    {
        Assert.Equal("csv.format", CsvImport.Parse(ValidCsv() + "#GAME\r\nstart_score,301\r\n").Error!.Code);
        Assert.Equal("csv.format", CsvImport.Parse(ValidCsv().Replace("in,straight\r\n", "in,straight\r\nin,double\r\n", StringComparison.Ordinal)).Error!.Code);
    }

    [Fact]
    public void A_quote_that_is_not_closed_or_in_the_wrong_place_is_refused_with_the_line()
    {
        var open = CsvImport.Parse(ValidCsv().Replace("event,", "event,\"open", StringComparison.Ordinal));
        var inside = CsvImport.Parse(ValidCsv().Replace("event,", "event,ab\"c", StringComparison.Ordinal));
        var after = CsvImport.Parse(ValidCsv().Replace("event,", "event,\"a\"b", StringComparison.Ordinal));

        Assert.Equal("csv.format", open.Error!.Code);
        Assert.Equal("csv.format", inside.Error!.Code);
        Assert.Equal("csv.format", after.Error!.Code);
        Assert.Contains("Line ", inside.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_header_without_a_required_column_is_refused()
    {
        var result = CsvImport.Parse(ValidCsv().Replace("leg_index,leg,set,starter_side,winner_side,ended_by", "leg_index,leg,set,starter_side,winner_side", StringComparison.Ordinal));

        Assert.Equal("csv.format", result.Error!.Code);
        Assert.Contains("ended_by", result.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_too_large_is_refused()
    {
        var result = CsvImport.Parse(new string('x', CsvImport.MaxChars + 1));

        Assert.Equal("csv.too_large", result.Error!.Code);
    }

    // --- Reading: fields ---

    [Theory]
    [InlineData("match_id,6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55", "match_id,not-an-id")]
    [InlineData("played_at,2026-11-12T20:31:07+01:00", "played_at,yesterday")]
    [InlineData("played_at,2026-11-12T20:31:07+01:00", "played_at,2026-11-12T20:31:07")]
    [InlineData("ranked,", "ranked,maybe")]
    [InlineData("start_score,501", "start_score,five")]
    [InlineData("start_score,501", "start_score,1")]
    [InlineData("in,straight", "in,sideways")]
    [InlineData("out,double", "out,never")]
    [InlineData("bull,25_50", "bull,30_60")]
    [InlineData("format,first_to", "format,whatever")]
    [InlineData("last_revision,", "last_revision,-3")]
    public void A_field_with_a_value_that_makes_no_sense_is_refused(string good, string bad)
    {
        var csv = ValidCsv();
        Assert.Contains(good, csv, StringComparison.Ordinal);

        var result = CsvImport.Parse(csv.Replace(good, bad, StringComparison.Ordinal));

        Assert.False(result.IsSuccess);
        Assert.Equal("csv.field", result.Error!.Code);
    }

    [Fact]
    public void Sides_must_be_numbered_in_order_and_computer_names_must_fit_their_level()
    {
        var csv = CsvExport.Build(New(sides: [Side.Human("Jane Doe").Value!, Side.Computer(5).Value!]).Snapshot);

        Assert.Equal("csv.field", CsvImport.Parse(csv.Replace("\r\n2,COM Level 5,5,", "\r\n3,COM Level 5,5,", StringComparison.Ordinal)).Error!.Code);
        Assert.Equal("csv.field", CsvImport.Parse(csv.Replace("COM Level 5,5,", "Somebody,5,", StringComparison.Ordinal)).Error!.Code);
        Assert.Equal("csv.field", CsvImport.Parse(csv.Replace("COM Level 5,5,", "COM Level 5,99,", StringComparison.Ordinal)).Error!.Code);
    }

    // --- Reading: consistency ---

    [Fact]
    public void A_visit_that_does_not_follow_from_the_ones_before_is_refused()
    {
        var csv = ValidCsv();

        var result = CsvImport.Parse(csv.Replace("1,1,1,Jane Doe,100,401,false,3", "1,1,1,Jane Doe,100,400,false,3", StringComparison.Ordinal));

        Assert.StartsWith("csv.", result.Error!.Code, StringComparison.Ordinal);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void A_changed_score_that_breaks_the_arithmetic_of_the_leg_is_refused_as_inconsistent()
    {
        var csv = ValidCsv();

        var result = CsvImport.Parse(csv.Replace("1,3,1,Jane Doe,140,261,false,3", "1,3,1,Jane Doe,141,260,false,3", StringComparison.Ordinal));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void The_player_of_a_visit_must_be_the_player_of_its_side()
    {
        var result = CsvImport.Parse(ValidCsv().Replace("1,2,2,John Smith,60", "1,2,2,Jane Doe,60", StringComparison.Ordinal));

        Assert.Equal("csv.inconsistent", result.Error!.Code);
    }

    [Fact]
    public void The_sides_must_throw_in_turn()
    {
        var result = CsvImport.Parse(ValidCsv().Replace("1,2,2,John Smith,60,441", "1,2,1,Jane Doe,60,341", StringComparison.Ordinal));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void The_visits_must_be_numbered_in_order_and_belong_to_a_leg()
    {
        Assert.Equal("csv.field", CsvImport.Parse(ValidCsv().Replace("1,2,2,John Smith", "1,5,2,John Smith", StringComparison.Ordinal)).Error!.Code);
        Assert.Equal("csv.field", CsvImport.Parse(ValidCsv().Replace("1,2,2,John Smith", "9,2,2,John Smith", StringComparison.Ordinal)).Error!.Code);
        Assert.Equal("csv.field", CsvImport.Parse(ValidCsv().Replace("1,2,2,John Smith", "1,2,7,John Smith", StringComparison.Ordinal)).Error!.Code);
    }

    [Fact]
    public void A_recorded_winner_that_the_legs_do_not_give_is_refused()
    {
        Assert.False(CsvImport.Parse(ValidCsv().Replace("outcome,won\r\nwinner_side,1", "outcome,won\r\nwinner_side,2", StringComparison.Ordinal)).IsSuccess);
        Assert.False(CsvImport.Parse(ValidCsv().Replace("outcome,won", "outcome,drawn", StringComparison.Ordinal)).IsSuccess);
        Assert.False(CsvImport.Parse(ValidCsv().Replace("outcome,won\r\nwinner_side,1", "outcome,in_progress\r\nwinner_side,", StringComparison.Ordinal)).IsSuccess);
    }

    [Fact]
    public void The_legs_won_per_side_must_match_the_legs()
    {
        var result = CsvImport.Parse(ValidCsv().Replace("legs,1,0", "legs,0,1", StringComparison.Ordinal));

        Assert.Equal("csv.inconsistent", result.Error!.Code);
    }

    [Fact]
    public void A_finished_match_needs_its_end_time_and_a_running_one_has_none()
    {
        var finished = ValidCsv();
        var endedLine = Lines(finished).Single(l => l.StartsWith("ended_at,", StringComparison.Ordinal));

        Assert.Equal("csv.field", CsvImport.Parse(finished.Replace(endedLine, "ended_at,", StringComparison.Ordinal)).Error!.Code);

        var running = New();
        running.Start(0);
        var csv = CsvExport.Build(running.Snapshot).Replace("ended_at,", "ended_at,2026-11-12T21:00:00+01:00", StringComparison.Ordinal);
        Assert.Null(CsvImport.Parse(csv).Value!.Snapshot.EndedAt);
    }

    [Fact]
    public void A_leg_marked_as_a_checkout_without_one_is_refused()
    {
        var running = New();
        running.Start(0);
        running.EnterScore(60);
        var csv = CsvExport.Build(running.Snapshot);
        var lastLeg = Lines(csv).Single(l => l.StartsWith("1,1,,1,,", StringComparison.Ordinal));

        var result = CsvImport.Parse(csv.Replace(lastLeg, "1,1,,1,1,checkout", StringComparison.Ordinal));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void A_running_leg_that_is_not_the_last_is_refused()
    {
        var session = New(GameRules.FromBestOf(3, startScore: 101).Value!);
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);
        var csv = CsvExport.Build(session.Snapshot);

        var result = CsvImport.Parse(csv.Replace("1,1,,1,1,checkout", "1,1,,1,,", StringComparison.Ordinal));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void A_match_that_is_not_over_but_has_no_running_leg_is_refused()
    {
        var session = New(GameRules.FromBestOf(3, startScore: 101).Value!);
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);
        var csv = CsvExport.Build(session.Snapshot);
        var lines = Lines(csv);
        var secondLeg = lines.Single(l => l.StartsWith("2,2,,", StringComparison.Ordinal));

        Assert.False(CsvImport.Parse(csv.Replace(secondLeg + "\r\n", string.Empty, StringComparison.Ordinal)).IsSuccess);
    }

    [Fact]
    public void The_text_of_an_error_names_the_line_and_never_throws()
    {
        var csv = ValidCsv();
        var bad = csv.Replace("start_score,501", "start_score,xx", StringComparison.Ordinal);

        var result = CsvImport.Parse(bad);

        Assert.Matches(@"^Line \d+: ", result.Error!.Message);
        foreach (var garbage in new[] { "#META\r\n,,,\r\n", "#META\r\n\"", new string('"', 50), "#GAME\r\n#GAME", "\0\0\0", "#META\r\nodmp_score_csv,1\r\nmatch_id,\r\n" })
        {
            Assert.False(CsvImport.Parse(garbage).IsSuccess);
        }
    }

    [Fact]
    public void Bytes_that_were_cut_off_never_make_a_wrong_match()
    {
        var session = Example();
        var csv = CsvExport.Build(session.Snapshot);
        var original = Picture(session.Snapshot);

        for (var cut = 0; cut < csv.Length; cut += 7)
        {
            var result = CsvImport.Parse(csv[..cut]);
            if (result.IsSuccess)
            {
                // A cut inside #STATS (or at a line end after #RESULT) loses nothing that matters.
                Assert.Equal(original, Picture(result.Value!.Snapshot));
            }
        }
    }

    [Fact]
    public void The_written_file_can_be_saved_with_a_byte_order_mark_and_read_as_utf8()
    {
        var session = Example();
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(CsvExport.Build(session.Snapshot))).ToArray();

        var text = new UTF8Encoding(true).GetString(bytes);

        Assert.Equal(Picture(session.Snapshot), Picture(CsvImport.Parse(text).Value!.Snapshot));
    }
}
