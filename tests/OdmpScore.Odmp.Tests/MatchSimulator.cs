using OdmpScore.Core;
using OdmpScore.Core.Com;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;

namespace OdmpScore.Odmp.Tests;

/// <summary>Counts what the simulated matches exercised, so that a test can tell that it did not pass for nothing.</summary>
internal sealed class SimulationReport
{
    public int Matches { get; set; }

    public int Messages { get; set; }

    public int FinishedMatches { get; set; }

    public int Completed { get; set; }

    public int Corrected { get; set; }

    public int Updated { get; set; }

    public int MatchesWithSets { get; set; }

    public int MatchesWithComputer { get; set; }

    public int MatchesWithThreeSides { get; set; }

    public int MatchesWithHandicap { get; set; }

    public int MatchesAtResultLevel { get; set; }

    public int Busts { get; set; }

    public int Undos { get; set; }

    public int Edits { get; set; }

    public int RoundLimitDecisions { get; set; }

    public int RoundLimitWithoutWinner { get; set; }

    public int ManualEnds { get; set; }

    public int Draws { get; set; }

    public int CheckoutCancelled { get; set; }

    public int RestInNDarts { get; set; }

    public int ComputerTurns { get; set; }

    public int StatisticChecks { get; set; }

    public int RoundTrips { get; set; }

    public int CsvRoundTrips { get; set; }
}

internal sealed record SimulationResult(string Transcript, List<string> Failures);

/// <summary>
/// Plays random matches through a <see cref="MatchSession"/> (rules, two or three sides, computer opponents, handicaps,
/// busts, checkouts, round limit, undo, edits, manual end), maps every state to an ODMP message and checks it. Every
/// decision comes from one seeded generator, so a failing seed can be played again.
/// </summary>
internal static class MatchSimulator
{
    private static readonly string[] Names = ["Jane Doe", "John Smith", "Sam Spade", "Lena Walker"];

    public static SimulationResult Run(int seed, SimulationReport? report = null)
    {
        report ??= new SimulationReport();
        var rng = new Random(seed);
        var log = new List<string>();
        var failures = new List<string>();
        var transcript = new List<string>();
        var planner = new AimPlanner();

        var rules = RandomRules(rng);
        var sides = RandomSides(rng, rules);
        var clock = new FakeClock { Now = new DateTimeOffset(2026, 11, 12, 20, 0, 0, TimeSpan.FromHours(rng.Next(-5, 9))) };
        var changeStarter = rng.Next(2) == 0;
        var created = MatchSession.Create(rules, sides, changeStarter, clock, new SequenceIds());
        if (!created.IsSuccess)
        {
            failures.Add($"seed {seed}: the match could not be created: {created.Error.Code}");
            return new SimulationResult(string.Empty, failures);
        }

        var session = created.Value;
        var detail = rng.Next(10) == 0 ? MatchDetail.Result : MatchDetail.Visits;
        var metadata = new MatchMetadata(
            rng.Next(3) == 0 ? "League\tSouth – " + seed : null,
            rng.Next(4) == 0 ? $"{seed}" : null,
            rng.Next(5) == 0 ? "fx-" + seed : null,
            rng.Next(3) switch { 0 => true, 1 => false, _ => null });
        var source = new SourceInfo("1.0." + (seed % 10), rng.Next(2) == 0 ? "board-" + (seed % 7) : null);

        report.Matches++;
        report.MatchesWithSets += rules.SetsToWin is not null ? 1 : 0;
        report.MatchesWithComputer += sides.Any(s => s.IsComputer) ? 1 : 0;
        report.MatchesWithThreeSides += sides.Length == 3 ? 1 : 0;
        report.MatchesWithHandicap += sides.Any(s => s.StartScore is not null) ? 1 : 0;
        report.MatchesAtResultLevel += detail == MatchDetail.Result ? 1 : 0;

        MatchSnapshot? lastMapped = null;
        var revision = 0L;
        var completedSent = false;

        void Emit(string action)
        {
            var snapshot = session.Snapshot;
            if (ReferenceEquals(snapshot, lastMapped))
            {
                return;
            }

            lastMapped = snapshot;
            var type = OdmpMapper.TypeFor(snapshot, completedSent);
            var message = OdmpMapper.MapMatch(snapshot, detail, metadata, ++revision, clock.Now, source, type);
            if (snapshot.Phase == MatchPhase.Finished)
            {
                completedSent = true;
            }

            report.Messages++;
            report.Completed += type == OdmpTypes.MatchCompleted ? 1 : 0;
            report.Corrected += type == OdmpTypes.MatchCorrected ? 1 : 0;
            report.Updated += type == OdmpTypes.MatchUpdated ? 1 : 0;

            var validation = OdmpValidator.Validate(message);
            if (!validation.IsValid)
            {
                failures.Add($"seed {seed}, message {revision} ({type}) after '{action}': "
                    + string.Join("; ", validation.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}"))
                    + "\n  last actions: " + string.Join(" | ", log.TakeLast(8)));
                return;
            }

            var json = OdmpJson.Serialize(message);
            transcript.Add(json);

            // Every few messages: the written text reads back, is still valid and writes the same text again.
            if (revision % 7 == 0)
            {
                report.RoundTrips++;
                var back = OdmpJson.Read<Envelope<MatchDto>>(json);
                if (!back.IsSuccess || !OdmpValidator.Validate(back.Value).IsValid || OdmpJson.Serialize(back.Value) != json)
                {
                    failures.Add($"seed {seed}, message {revision}: the written message does not read back to the same valid message.");
                }
            }

            // The saved CSV of the state reads back to a match that maps to the very same message.
            if (revision % 4 == 0 || snapshot.Phase == MatchPhase.Finished)
            {
                report.CsvRoundTrips++;
                var csv = CsvImport.Parse(CsvExport.Build(snapshot, new CsvMatchInfo(metadata.Event, metadata.MatchNumber, metadata.FixtureId, metadata.Ranked, revision, changeStarter)));
                if (!csv.IsSuccess)
                {
                    failures.Add($"seed {seed}, message {revision}: the CSV does not read back: {csv.Error!.Code} {csv.Error.Message}");
                }
                else
                {
                    var info = csv.Value!.Info;
                    var again = OdmpMapper.MapMatch(csv.Value.Snapshot, detail, new MatchMetadata(info.Event, info.MatchNumber, info.FixtureId, info.Ranked), revision, clock.Now, source, type);
                    if (OdmpJson.Serialize(again) != json)
                    {
                        failures.Add($"seed {seed}, message {revision}: the match read back from the CSV maps to another message.");
                    }
                }
            }

            if (detail == MatchDetail.Visits && (revision % 5 == 0 || snapshot.Phase == MatchPhase.Finished))
            {
                report.StatisticChecks++;
                CompareStatistics(seed, revision, snapshot, message.Payload, failures);
            }
        }

        Emit("created");
        var starter = rng.Next(sides.Length);
        Do(log, $"start({starter})", session.Start(starter));
        Emit("start");

        for (var step = 0; step < 500 && session.Snapshot.Phase == MatchPhase.Running; step++)
        {
            clock.Now = clock.Now.AddSeconds(rng.Next(5, 90));
            Act(rng, session, planner, log, report);
            Emit(log.Count > 0 ? log[^1] : "-");
        }

        if (session.Snapshot.Phase == MatchPhase.Running && rng.Next(2) == 0)
        {
            Do(log, "end by hand (step limit)", session.EndMatch(RandomEnd(rng, sides.Length)));
            report.ManualEnds++;
            Emit("end by hand");
        }

        // After the end of a match: corrections of earlier visits, or the end is taken back and play goes on until
        // the match ends again (the messages after the first completion are corrections).
        for (var round = 0; round < 3 && session.Snapshot.Phase == MatchPhase.Finished && rng.Next(100) < 45; round++)
        {
            clock.Now = clock.Now.AddSeconds(rng.Next(5, 90));
            var withVisits = session.Snapshot.Legs.Select((leg, index) => (leg, index)).Where(pair => pair.leg.Visits.Count > 0).ToList();
            if (withVisits.Count > 0 && rng.Next(2) == 0)
            {
                var (leg, legIndex) = withVisits[rng.Next(withVisits.Count)];
                var visitIndex = rng.Next(leg.Visits.Count);
                var corrected = session.EditVisit(legIndex, visitIndex, rng.Next(0, 181));
                Do(log, $"correct leg {legIndex} visit {visitIndex}", corrected);
                report.Edits += corrected.Status == EntryStatus.Accepted ? 1 : 0;
                Emit("correction");
                continue;
            }

            var undone = session.Undo();
            Do(log, "undo the end", undone);
            report.Undos += undone.Status == EntryStatus.Accepted ? 1 : 0;
            Emit("undo the end");
            for (var step = 0; step < 300 && session.Snapshot.Phase == MatchPhase.Running; step++)
            {
                clock.Now = clock.Now.AddSeconds(rng.Next(5, 90));
                Act(rng, session, planner, log, report);
                Emit(log.Count > 0 ? log[^1] : "-");
            }

            if (session.Snapshot.Phase == MatchPhase.Running)
            {
                Do(log, "end by hand (after undo)", session.EndMatch(RandomEnd(rng, sides.Length)));
                report.ManualEnds++;
                Emit("end by hand");
            }
        }

        if (session.Snapshot.Phase == MatchPhase.Finished)
        {
            report.FinishedMatches++;
            report.Draws += session.Snapshot.Result.Outcome.Kind == OutcomeKind.Drawn ? 1 : 0;
        }

        return new SimulationResult(string.Join("\n", transcript), failures);
    }

    // --- Random setup ---

    private static GameRules RandomRules(Random rng)
    {
        var startScore = new[] { 101, 201, 301, 501, 701 }[rng.Next(5)];
        var legsToWin = rng.Next(1, 4);
        var result = GameRules.Create(
            startScore,
            (InRule)rng.Next(3),
            (OutRule)rng.Next(3),
            rng.Next(2) == 0 ? BullRule.TwentyFiveFifty : BullRule.FiftyFifty,
            rng.Next(2) == 0 ? MatchFormat.BestOf : MatchFormat.FirstTo,
            legsToWin,
            rng.Next(5) == 0 ? rng.Next(1, legsToWin * 2 + 2) : null,
            rng.Next(10) < 3 ? rng.Next(1, 3) : null,
            rng.Next(10) < 3 ? rng.Next(4, 16) : null);
        return result.Value!;
    }

    private static Side[] RandomSides(Random rng, GameRules rules)
    {
        var count = rng.Next(5) == 0 ? 3 : 2;
        var usedLevels = new HashSet<int>();
        var sides = new Side[count];
        for (var i = 0; i < count; i++)
        {
            int? handicap = rng.Next(8) == 0 ? rng.Next(Math.Max(2, rules.StartScore / 2), rules.StartScore * 2) : null;
            var level = rng.Next(1, 13);
            sides[i] = rng.Next(4) == 0 && usedLevels.Add(level)
                ? Side.Computer(level, handicap).Value!
                : Side.Human(Names[i], handicap).Value!;
        }

        return sides;
    }

    private static MatchOutcome RandomEnd(Random rng, int sideCount) => rng.Next(3) switch
    {
        0 => MatchOutcome.Won(rng.Next(sideCount)),
        1 => MatchOutcome.Drawn,
        _ => MatchOutcome.Abandoned,
    };

    // --- One random action ---

    private static void Act(Random rng, MatchSession session, IAimPlanner planner, List<string> log, SimulationReport report)
    {
        var snapshot = session.Snapshot;
        var roll = rng.Next(100);

        if (snapshot.SideToThrow is not { } side)
        {
            // Waiting for the winner of a leg that reached the round limit.
            var winner = rng.Next(4) == 0 ? (int?)null : rng.Next(snapshot.Sides.Count);
            var resolved = session.ResolveRoundLimit(winner);
            Do(log, $"round limit winner {(winner is { } w ? $"{w}" : "none")}", resolved);
            report.RoundLimitDecisions++;
            report.RoundLimitWithoutWinner += winner is null ? 1 : 0;
            return;
        }

        if (roll < 3)
        {
            var undone = session.Undo();
            Do(log, "undo", undone);
            report.Undos += undone.Status == EntryStatus.Accepted ? 1 : 0;
            return;
        }

        if (roll < 6 && snapshot.Legs.Count > 0)
        {
            var legIndex = rng.Next(snapshot.Legs.Count);
            var leg = snapshot.Legs[legIndex];
            if (leg.Visits.Count > 0)
            {
                var visitIndex = rng.Next(leg.Visits.Count);
                var result = rng.Next(5) == 0
                    ? session.EditVisitAsBust(legIndex, visitIndex)
                    : session.EditVisit(legIndex, visitIndex, rng.Next(0, 181), rng.Next(3) == 0 ? rng.Next(1, 4) : null);
                Do(log, $"edit leg {legIndex} visit {visitIndex}", result);
                report.Edits += result.Status == EntryStatus.Accepted ? 1 : 0;
                return;
            }
        }

        if (roll == 6)
        {
            Do(log, "end by hand", session.EndMatch(RandomEnd(rng, snapshot.Sides.Count)));
            report.ManualEnds++;
            return;
        }

        if (snapshot.Sides[side].IsComputer)
        {
            var played = session.PlayComTurn(new SeededRandom(rng.Next()), planner);
            Do(log, $"computer turn side {side}", played);
            report.ComputerTurns++;
            report.Busts += played.ComTurn is { IsBust: true } ? 1 : 0;
            return;
        }

        HumanVisit(rng, session, side, log, report);
    }

    private static void HumanVisit(Random rng, MatchSession session, int side, List<string> log, SimulationReport report)
    {
        var leg = session.Snapshot.CurrentLeg!;
        var remaining = leg.Remaining[side];
        var rules = session.Snapshot.Rules;
        var roll = rng.Next(100);

        if (roll < 8)
        {
            Do(log, $"bust side {side}", session.EnterBust());
            report.Busts++;
            return;
        }

        if (roll < 13)
        {
            var darts = rng.Next(1, 4);
            Do(log, $"rest in {darts} darts side {side}", session.CheckoutRemaining(darts));
            report.RestInNDarts++;
            return;
        }

        var finishable = CheckoutRules.PossibleCheckoutDartCounts(remaining, rules.Out, rules.Bull).Count > 0;
        int score;
        if (remaining <= 180 && finishable && rng.Next(100) < 35)
        {
            score = remaining;
        }
        else if (rng.Next(100) < 10)
        {
            score = 0;
        }
        else
        {
            score = Math.Min(remaining, rng.Next(15, 130));
        }

        var entered = session.EnterScore(score);
        Do(log, $"score {score} side {side}", entered);
        if (entered.Status == EntryStatus.CheckoutCandidate)
        {
            if (rng.Next(10) == 0)
            {
                session.CancelCheckout();
                log.Add("cancel checkout");
                report.CheckoutCancelled++;
                return;
            }

            var darts = entered.CheckoutDartCounts[rng.Next(entered.CheckoutDartCounts.Count)];
            Do(log, $"confirm checkout with {darts} darts", session.ConfirmCheckout(darts));
        }
        else if (entered.Status == EntryStatus.Rejected)
        {
            // What the operator would do: use the bust key.
            Do(log, $"bust side {side} (after rejection)", session.EnterBust());
            report.Busts++;
        }
    }

    private static void Do(List<string> log, string what, SessionResult result) =>
        log.Add($"{what} -> {result.Status}{(result.Rejection is null ? string.Empty : " " + result.Rejection.Code)}");

    // --- The scorer's statistics against what a receiver derives from the message ---

    private static void CompareStatistics(int seed, long revision, MatchSnapshot snapshot, MatchDto match, List<string> failures)
    {
        var visitStats = StatisticsCalculator.ForMatch(snapshot.Legs, snapshot.Sides.Count);
        var finishStats = FinishStatisticsCalculator.ForMatch(snapshot.Legs, snapshot.Sides.Count);

        for (var side = 0; side < snapshot.Sides.Count; side++)
        {
            var local = visitStats[side];
            var localFinish = finishStats[side];
            var derived = MessageStatistics.From(match, side + 1);
            var mismatches = new List<string>();

            void Same<T>(string name, T expected, T actual)
            {
                if (!Equals(expected, actual))
                {
                    mismatches.Add($"{name}: scorer {expected}, receiver {actual}");
                }
            }

            void Close(string name, double? expected, double? actual)
            {
                if (expected is null != actual is null || (expected is { } e && Math.Abs(e - actual!.Value) > 1e-9))
                {
                    mismatches.Add($"{name}: scorer {expected}, receiver {actual}");
                }
            }

            Same("visits", local.Visits, derived.Visits);
            Same("darts", local.Darts, derived.Darts);
            Same("points", local.Points, derived.Points);
            Close("3-dart average", local.ThreeDartAverage, derived.Average);
            Close("first nine", local.First9Average, derived.FirstNine);
            Same("tons", local.Tons, derived.Tons);
            Same("high visit", local.HighVisit, derived.HighVisit);
            Same("checkouts", localFinish.Checkouts, derived.Checkouts);
            Same("high finish", localFinish.HighFinish, derived.HighFinish);
            Same("best leg", localFinish.BestLegDarts, derived.BestLeg);
            Same("worst leg", localFinish.WorstLegDarts, derived.WorstLeg);
            Close("darts per won leg", localFinish.DartsPerWonLeg, derived.DartsPerWonLeg);
            Close("winning average", localFinish.WinningAverage, derived.WinningAverage);

            if (mismatches.Count > 0)
            {
                failures.Add($"seed {seed}, message {revision}, side {side + 1}: " + string.Join("; ", mismatches));
            }
        }
    }
}
