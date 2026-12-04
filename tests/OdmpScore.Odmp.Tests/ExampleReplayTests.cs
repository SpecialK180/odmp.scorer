using System.Text.Json;
using System.Text.Json.Nodes;
using OdmpScore.Core.Domain;

namespace OdmpScore.Odmp.Tests;

/// <summary>
/// Golden tests: a protocol example is played again through a <see cref="MatchSession"/> (visit by visit, with the
/// commands of the scorer), mapped by <see cref="OdmpMapper"/> and compared with the example itself. The example is
/// taken at the detail level <c>visits</c> (its darts are left out), which is what the scorer sends.
/// </summary>
public class ExampleReplayTests
{
    // The examples a scorer can play again: the order of play, the starters and the commands are the scorer's own.
    // Left out on purpose (the scorer never produces them):
    //  - bogey-checkout-169, single-checkout-under-double-out, round-limit-leg-shorter-than-max-rounds,
    //    impossible-dart-score-23, out-of-turn, leg-after-match-decided: moves the rules of the scorer do not allow;
    //  - max-legs-below-legs-to-win, max-legs-with-sets: play more legs than max_legs, the scorer ends the match there;
    //  - 10-sets-first-to-2: the opener of the sets changes irregularly (same, then another), no single option fits;
    //  - vectors with checkout_stats, doubles (several players per side), open visits, result-only and deletions.
    private static readonly string[] Replayable =
    [
        "accepted/drawn-with-fewer-legs.json",
        "accepted/impossible-visit-score-179.json",
        "valid/01-singles-501-throws-sectors.json",
        "valid/03-singles-501-visits.json",
        "valid/07-three-sides.json",
        "valid/08-301-double-in-double-out.json",
        "valid/08b-301-double-in-scores-only.json",
        "valid/09-master-in-out-bull-50-50.json",
        "valid/11-best-of-6-drawn.json",
        "valid/12-round-limit.json",
        "valid/13-abandoned.json",
        "valid/14-handicap.json",
        "valid/15-straight-out-101.json",
        "valid/16-fixture-ranked-local-time.json",
        "valid/17-won-after-retirement-mid-leg.json",
        "valid/18-created-before-first-dart.json",
        "valid/19-sets-in-progress.json",
        "valid/20-live-1-updated-after-1-visits.json",
        "valid/20-live-2-updated-after-2-visits.json",
        "valid/20-live-3-updated-after-10-visits.json",
        "valid/20-live-4-updated-after-40-visits.json",
        "valid/20-live-5-completed.json",
        "valid/20-live-6-corrected-name.json",
    ];

    public static IEnumerable<object[]> Examples() => Replayable.Select(file => new object[] { file });

    private sealed record Replayed(MatchSnapshot Snapshot, MatchMetadata Metadata, long Revision, SourceInfo Source, string Type, DateTimeOffset SentAt);

    private static DateTimeOffset Time(JsonNode? node) => JsonSerializer.Deserialize<DateTimeOffset>(node!.ToJsonString(), OdmpJson.Options);

    private static void Accepted(SessionResult result, string what)
    {
        Assert.True(result.Status == EntryStatus.Accepted, $"{what}: {result.Rejection?.Code} {result.Rejection?.Message}");
    }

    private static Replayed Replay(string file)
    {
        var example = JsonNode.Parse(ExampleFiles.Read(file))!;
        var payload = example["payload"]!;
        var game = payload["game"]!;

        var rules = GameRules.Create(
            game["start_score"]!.GetValue<int>(),
            game["in"]!.GetValue<string>() switch { "double" => InRule.Double, "master" => InRule.Master, _ => InRule.Straight },
            game["out"]!.GetValue<string>() switch { "double" => OutRule.Double, "master" => OutRule.Master, _ => OutRule.Straight },
            game["bull"]!.GetValue<string>() == "50_50" ? BullRule.FiftyFifty : BullRule.TwentyFiveFifty,
            game["format"]!.GetValue<string>() == "best_of" ? MatchFormat.BestOf : MatchFormat.FirstTo,
            game["legs_to_win"]!.GetValue<int>(),
            (int?)game["max_legs"],
            (int?)game["sets_to_win"],
            (int?)game["max_rounds"]).Value!;

        var sides = payload["sides"]!.AsArray()
            .Select(side => Side.Human(side!["players"]![0]!["name"]!.GetValue<string>(), (int?)side["start_score"]).Value!)
            .ToArray();

        var legs = payload["legs"]?.AsArray() ?? [];

        // "Starter changes at a new set": read from the example itself (does the opener of the next set change?).
        var changeStarter = true;
        if (rules.SetsToWin is not null)
        {
            var openers = legs.Where(leg => leg!["leg"]!.GetValue<int>() == 1).Select(leg => leg!["starter_side"]!.GetValue<int>()).ToList();
            if (openers.Count >= 2)
            {
                changeStarter = openers[1] != openers[0];
            }
        }

        var clock = new FakeClock { Now = Time(payload["played_at"]) };
        var session = MatchSession.Create(rules, sides, changeStarter, clock, new FixedIds(Guid.Parse(payload["match_id"]!.GetValue<string>()))).Value!;
        if (payload["ended_at"] is { } endedAt)
        {
            clock.Now = Time(endedAt);
        }

        if (legs.Count > 0)
        {
            Accepted(session.Start(legs[0]!["starter_side"]!.GetValue<int>() - 1), $"{file}: Start");
        }

        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i]!;
            var visits = leg["visits"]!.AsArray();
            for (var j = 0; j < visits.Count; j++)
            {
                var visit = visits[j]!;
                var where = $"{file}: leg {i + 1} visit {j + 1}";
                Assert.Equal(visit["side"]!.GetValue<int>() - 1, session.Snapshot.SideToThrow);

                var result = visit["bust"]!.GetValue<bool>() ? session.EnterBust()
                    : visit["remaining"]!.GetValue<int>() == 0 ? session.CheckoutRemaining(visit["darts_thrown"]!.GetValue<int>())
                    : session.EnterScore(visit["score"]!.GetValue<int>());
                Accepted(result, where);
            }

            if (leg["ended_by"]?.GetValue<string>() == "round_limit")
            {
                Accepted(session.ResolveRoundLimit((int?)leg["winner_side"] - 1), $"{file}: round limit of leg {i + 1}");
            }
        }

        var outcome = payload["result"]!["outcome"]!.GetValue<string>();
        if (outcome != "in_progress" && session.Snapshot.Phase != MatchPhase.Finished)
        {
            var end = outcome switch
            {
                "won" => MatchOutcome.Won(payload["result"]!["winner_side"]!.GetValue<int>() - 1),
                "drawn" => MatchOutcome.Drawn,
                _ => MatchOutcome.Abandoned,
            };
            Accepted(session.EndMatch(end), $"{file}: end of the match");
        }

        var metadata = new MatchMetadata(
            payload["event"]?.GetValue<string>(),
            payload["match_number"]?.GetValue<string>(),
            payload["fixture_id"]?.GetValue<string>(),
            payload["ranked"]?.GetValue<bool>());
        var source = new SourceInfo(example["source"]!["version"]!.GetValue<string>(), example["source"]!["device"]?.GetValue<string>());
        return new Replayed(
            session.Snapshot,
            metadata,
            payload["revision"]!.GetValue<long>(),
            source,
            example["type"]!.GetValue<string>(),
            Time(example["sent_at"]));
    }

    // The expected payload: the example at the level the scorer sends, with times in one canonical form.
    private static JsonNode? Expected(JsonNode payload)
    {
        var copy = payload.DeepClone();
        copy["detail_level"] = OdmpDetailLevels.Visits;
        foreach (var leg in copy["legs"]?.AsArray() ?? [])
        {
            foreach (var visit in leg!["visits"]!.AsArray())
            {
                visit!.AsObject().Remove("darts");
            }
        }

        return Canonical(copy);
    }

    private static JsonNode? Canonical(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (name, value) in obj)
                {
                    copy[name] = name is "played_at" or "ended_at" ? JsonValue.Create(OdmpJson.Serialize(Time(value)).Trim('"')) : Canonical(value);
                }

                return copy;
            case JsonArray array:
                return new JsonArray(array.Select(Canonical).ToArray());
            default:
                return node?.DeepClone();
        }
    }

    // A running match whose last leg ended: the scorer opens the next leg at once because its starter is known
    //, the example stops after the checkout. Such a trailing empty running leg is not a difference.
    private static JsonNode? WithoutExtraEmptyLeg(JsonNode? actual, JsonNode? expected)
    {
        var actualLegs = actual?["legs"]?.AsArray();
        var expectedLegs = expected?["legs"]?.AsArray();
        if (actualLegs is not null && expectedLegs is not null && actualLegs.Count == expectedLegs.Count + 1)
        {
            var extra = actualLegs[^1]!;
            if (extra["ended_by"] is null && extra["visits"]!.AsArray().Count == 0)
            {
                actualLegs.RemoveAt(actualLegs.Count - 1);
            }
        }

        return actual;
    }

    [ExampleTheory]
    [MemberData(nameof(Examples))]
    public void A_replayed_example_is_mapped_to_the_example(string file)
    {
        var replayed = Replay(file);

        var message = OdmpMapper.MapMatch(
            replayed.Snapshot,
            MatchDetail.Visits,
            replayed.Metadata,
            replayed.Revision,
            replayed.SentAt,
            replayed.Source,
            OdmpMapper.TypeFor(replayed.Snapshot, alreadyCompleted: replayed.Type == OdmpTypes.MatchCorrected));

        Assert.Equal(replayed.Type, message.Type);
        var example = JsonNode.Parse(ExampleFiles.Read(file))!;
        var expected = Expected(example["payload"]!);
        var actual = WithoutExtraEmptyLeg(Canonical(JsonNode.Parse(OdmpJson.Serialize(message))!["payload"]), expected);
        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            $"{file}\nexpected: {expected?.ToJsonString()}\nwritten:  {actual?.ToJsonString()}");

        var validation = OdmpValidator.Validate(message);
        Assert.True(validation.IsValid, string.Join("; ", validation.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")));
    }
}
