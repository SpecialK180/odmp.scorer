using Xunit.Abstractions;

namespace OdmpScore.Odmp.Tests;

public class SimulationTests(ITestOutputHelper output)
{
    private const int Matches = 1200;

    // The simulation of all matches runs once; the tests below read its outcome.
    private static readonly Lazy<(SimulationReport Report, List<string> Failures)> All = new(Simulate);

    private static (SimulationReport Report, List<string> Failures) Simulate()
    {
        var report = new SimulationReport();
        var failures = new List<string>();
        for (var seed = 1; seed <= Matches; seed++)
        {
            failures.AddRange(MatchSimulator.Run(seed, report).Failures.Take(3));
        }

        return (report, failures);
    }

    private static string Describe(SimulationReport r) =>
        $"matches {r.Matches} (finished {r.FinishedMatches}, sets {r.MatchesWithSets}, computer {r.MatchesWithComputer}, three sides {r.MatchesWithThreeSides}, "
        + $"handicap {r.MatchesWithHandicap}, result level {r.MatchesAtResultLevel}), messages {r.Messages} (updated {r.Updated}, completed {r.Completed}, corrected {r.Corrected}), "
        + $"busts {r.Busts}, undos {r.Undos}, edits {r.Edits}, round limit decisions {r.RoundLimitDecisions} (without winner {r.RoundLimitWithoutWinner}), "
        + $"manual ends {r.ManualEnds}, draws {r.Draws}, cancelled checkouts {r.CheckoutCancelled}, rest in n darts {r.RestInNDarts}, computer turns {r.ComputerTurns}, "
        + $"statistic checks {r.StatisticChecks}, round trips {r.RoundTrips}";

    [Fact]
    public void Random_matches_always_give_valid_messages_and_statistics_that_a_receiver_derives_alike()
    {
        var (report, failures) = All.Value;
        output.WriteLine(Describe(report));

        Assert.True(report.Matches >= 1000);
        Assert.True(failures.Count == 0, $"{failures.Count} deviations, the first ones:\n" + string.Join("\n", failures.Take(5)));
    }

    [Fact]
    public void The_simulation_exercises_what_it_claims_to_test()
    {
        var r = All.Value.Report;

        Assert.True(r.Matches >= 1000, "matches");
        Assert.True(r.FinishedMatches >= 400, $"finished matches {r.FinishedMatches}");
        Assert.True(r.Messages >= 20000, $"messages {r.Messages}");
        Assert.True(r.Completed >= 400, $"completed {r.Completed}");
        Assert.True(r.Corrected >= 20, $"corrected {r.Corrected}");
        Assert.True(r.Updated >= 10000, $"updated {r.Updated}");
        Assert.True(r.MatchesWithSets >= 200, $"sets {r.MatchesWithSets}");
        Assert.True(r.MatchesWithComputer >= 200, $"computer {r.MatchesWithComputer}");
        Assert.True(r.MatchesWithThreeSides >= 100, $"three sides {r.MatchesWithThreeSides}");
        Assert.True(r.MatchesWithHandicap >= 100, $"handicap {r.MatchesWithHandicap}");
        Assert.True(r.MatchesAtResultLevel >= 50, $"result level {r.MatchesAtResultLevel}");
        Assert.True(r.Busts >= 1000, $"busts {r.Busts}");
        Assert.True(r.Undos >= 200, $"undos {r.Undos}");
        Assert.True(r.Edits >= 100, $"edits {r.Edits}");
        Assert.True(r.RoundLimitDecisions >= 30, $"round limit decisions {r.RoundLimitDecisions}");
        Assert.True(r.RoundLimitWithoutWinner >= 5, $"round limit without winner {r.RoundLimitWithoutWinner}");
        Assert.True(r.ManualEnds >= 50, $"manual ends {r.ManualEnds}");
        Assert.True(r.Draws >= 5, $"draws {r.Draws}");
        Assert.True(r.CheckoutCancelled >= 10, $"cancelled checkouts {r.CheckoutCancelled}");
        Assert.True(r.RestInNDarts >= 50, $"rest in n darts {r.RestInNDarts}");
        Assert.True(r.ComputerTurns >= 1000, $"computer turns {r.ComputerTurns}");
        Assert.True(r.StatisticChecks >= 3000, $"statistic checks {r.StatisticChecks}");
        Assert.True(r.RoundTrips >= 2000, $"round trips {r.RoundTrips}");
        Assert.True(r.CsvRoundTrips >= 3000, $"CSV round trips {r.CsvRoundTrips}");
    }

    // The check has teeth: valid messages of the simulation, changed in one place, are caught with the right code.
    [Fact]
    public void Messages_of_the_simulation_that_are_changed_on_purpose_are_refused()
    {
        var caught = new Dictionary<string, int>();

        void Expect(string what, Envelope<MatchDto> message, string code)
        {
            var result = OdmpValidator.Validate(message);
            Assert.True(result.First?.Code == code, $"{what}: expected {code}, got {result.First?.Code ?? "valid"}");
            caught[what] = caught.GetValueOrDefault(what) + 1;
        }

        for (var seed = 1; seed <= 150; seed++)
        {
            var lines = MatchSimulator.Run(seed).Transcript.Split('\n');
            for (var i = 0; i < lines.Length; i += Math.Max(1, lines.Length / 4))
            {
                var read = OdmpJson.Read<Envelope<MatchDto>>(lines[i]);
                Assert.True(read.IsSuccess, $"{read.Error}");
                var message = read.Value;
                var match = message.Payload;

                Expect("revision 0", message with { Payload = match with { Revision = 0 } }, OdmpErrorCodes.InvalidMessage);

                Expect(
                    "same player twice",
                    message with { Payload = match with { Sides = [.. match.Sides.Select((side, index) => index == 1 ? side with { Players = match.Sides[0].Players } : side)] } },
                    OdmpErrorCodes.InvalidMessage);

                var finished = match.Result.Outcome != "in_progress";
                Expect(
                    finished ? "end time missing" : "end time in a running match",
                    message with { Payload = match with { EndedAt = finished ? null : match.PlayedAt } },
                    OdmpErrorCodes.InconsistentResult);

                if (match.Legs?.FirstOrDefault(leg => leg.Visits.Count > 0) is { } leg)
                {
                    var legs = match.Legs.Select(l => l == leg ? l with { Visits = [l.Visits[0] with { Remaining = l.Visits[0].Remaining + 1 }, .. l.Visits.Skip(1)] } : l).ToList();
                    Expect("remaining score changed", message with { Payload = match with { Legs = legs } }, OdmpErrorCodes.InconsistentResult);
                }

                if (match.Result.Outcome == "won")
                {
                    Expect("won without a winner", message with { Payload = match with { Result = match.Result with { WinnerSide = null } } }, OdmpErrorCodes.InconsistentResult);
                }
            }
        }

        output.WriteLine(string.Join(", ", caught.Select(pair => $"{pair.Key}: {pair.Value}")));
        Assert.True(caught.Values.Sum() >= 800);
        Assert.Contains("remaining score changed", caught.Keys);
        Assert.Contains("won without a winner", caught.Keys);
    }

    [Fact]
    public void The_same_seed_plays_the_same_match_and_another_seed_another()
    {
        var first = MatchSimulator.Run(42);
        var again = MatchSimulator.Run(42);
        var other = MatchSimulator.Run(43);

        Assert.NotEmpty(first.Transcript);
        Assert.Equal(first.Transcript, again.Transcript);
        Assert.NotEqual(first.Transcript, other.Transcript);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(99)]
    [InlineData(2024)]
    public void A_single_seed_can_be_played_again_for_diagnosis(int seed)
    {
        var result = MatchSimulator.Run(seed);

        Assert.Empty(result.Failures);
        Assert.NotEmpty(result.Transcript);
    }
}
