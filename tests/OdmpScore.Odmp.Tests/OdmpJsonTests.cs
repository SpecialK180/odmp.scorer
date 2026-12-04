using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OdmpScore.Odmp.Tests;

public class OdmpJsonTests
{
    private static SourceDto Source() => new("odmp-score", "1.0.0", "board-4");

    private static MatchDto SampleMatch(string playerName = "Jane Doe") => new(
        MatchId: "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55",
        Revision: 37,
        PlayedAt: new DateTimeOffset(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1)),
        DetailLevel: "visits",
        Game: new GameDto(501, "straight", "double", "25_50", "best_of", 3, null, null, null),
        Sides:
        [
            new SideDto(1, [new PlayerDto(playerName)]),
            new SideDto(2, [new PlayerDto("John Smith")]),
        ],
        Result: new ResultDto("in_progress", null, [0, 0], null, null, null),
        Legs:
        [
            new LegDto(
                1,
                null,
                2,
                null,
                null,
                [new VisitDto(2, 60, 441, false, 3, new PlayerRefDto("John Smith"))]),
        ]);

    private static Envelope<MatchDto> SampleMessage(string playerName = "Jane Doe") =>
        new("odmp/1", "match.updated", new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.FromHours(1)), Source(), SampleMatch(playerName));

    private static JsonObject Node(string json) => JsonNode.Parse(json)!.AsObject();

    // --- Writing: names, nulls, optionals ---

    [Fact]
    public void Members_are_written_in_snake_case()
    {
        var json = Node(OdmpJson.Serialize(SampleMessage()));

        Assert.Equal("odmp/1", (string?)json["protocol"]);
        Assert.Equal("match.updated", (string?)json["type"]);
        Assert.Equal("2026-11-12T22:12:40+01:00", (string?)json["sent_at"]);
        var payload = json["payload"]!.AsObject();
        Assert.Equal("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55", (string?)payload["match_id"]);
        Assert.Equal(37, (int?)payload["revision"]);
        Assert.Equal("2026-11-12T20:31:07+01:00", (string?)payload["played_at"]);
        Assert.Equal("visits", (string?)payload["detail_level"]);
        Assert.Equal(3, (int?)payload["game"]!["legs_to_win"]);
        Assert.Equal(501, (int?)payload["game"]!["start_score"]);
        var leg = payload["legs"]![0]!;
        Assert.Equal(2, (int?)leg["starter_side"]);
        var visit = leg["visits"]![0]!;
        Assert.Equal(3, (int?)visit["darts_thrown"]);
        Assert.Equal("John Smith", (string?)visit["player"]!["name"]);
    }

    [Fact]
    public void Members_that_may_be_null_are_written_as_explicit_nulls()
    {
        var payload = Node(OdmpJson.Serialize(SampleMessage()))["payload"]!.AsObject();

        foreach (var name in new[] { "max_legs", "sets_to_win", "max_rounds" })
        {
            Assert.True(payload["game"]!.AsObject().ContainsKey(name), name);
            Assert.Null(payload["game"]![name]);
        }

        foreach (var name in new[] { "winner_side", "sets", "set_scores", "set_winners" })
        {
            Assert.True(payload["result"]!.AsObject().ContainsKey(name), name);
            Assert.Null(payload["result"]![name]);
        }

        var leg = payload["legs"]![0]!.AsObject();
        foreach (var name in new[] { "set", "winner_side", "ended_by" })
        {
            Assert.True(leg.ContainsKey(name), name);
            Assert.Null(leg[name]);
        }
    }

    [Fact]
    public void Optional_members_that_are_not_set_are_left_out()
    {
        var json = Node(OdmpJson.Serialize(SampleMessage()));
        var payload = json["payload"]!.AsObject();

        foreach (var name in new[] { "ended_at", "event", "match_number", "fixture_id", "ranked", "checkout_stats" })
        {
            Assert.False(payload.ContainsKey(name), name);
        }

        Assert.False(payload["sides"]![0]!.AsObject().ContainsKey("start_score"));
        Assert.False(payload["sides"]![0]!["players"]![0]!.AsObject().ContainsKey("id"));
        var visit = payload["legs"]![0]!["visits"]![0]!.AsObject();
        Assert.False(visit.ContainsKey("darts"));
        Assert.False(visit.ContainsKey("open"));
        Assert.True(visit.ContainsKey("player"));
        Assert.False(json["source"]!.AsObject().ContainsKey("system"));
        Assert.True(json["source"]!.AsObject().ContainsKey("device"));
    }

    [Fact]
    public void Optional_members_that_are_set_are_written()
    {
        var match = SampleMatch() with
        {
            EndedAt = new DateTimeOffset(2026, 11, 12, 21, 12, 40, TimeSpan.FromHours(1)),
            Event = "Darts League South – Matchday 4",
            MatchNumber = "12",
            FixtureId = "fx-2026-04-12",
            Ranked = true,
            CheckoutStats = [new CheckoutStatDto(12, 4, new PlayerRefDto("Jane Doe")), new CheckoutStatDto(9, 2, Side: 2)],
        };
        var message = SampleMessage() with { Payload = match, Source = Source() with { System = "OdmpScore 1.0" } };

        var json = Node(OdmpJson.Serialize(message));
        var payload = json["payload"]!;

        Assert.Equal("2026-11-12T21:12:40+01:00", (string?)payload["ended_at"]);
        Assert.Equal("Darts League South – Matchday 4", (string?)payload["event"]);
        Assert.Equal("12", (string?)payload["match_number"]);
        Assert.Equal("fx-2026-04-12", (string?)payload["fixture_id"]);
        Assert.True((bool?)payload["ranked"]);
        Assert.Equal(12, (int?)payload["checkout_stats"]![0]!["checkout_attempts"]);
        Assert.Equal(4, (int?)payload["checkout_stats"]![0]!["checkout_hits"]);
        Assert.False(payload["checkout_stats"]![0]!.AsObject().ContainsKey("side"));
        Assert.Equal(2, (int?)payload["checkout_stats"]![1]!["side"]);
        Assert.False(payload["checkout_stats"]![1]!.AsObject().ContainsKey("player"));
        Assert.Equal("OdmpScore 1.0", (string?)json["source"]!["system"]);
    }

    [Fact]
    public void Darts_with_sectors_and_coordinates_are_written()
    {
        var visit = new VisitDto(
            1,
            100,
            401,
            false,
            3,
            Darts: [new DartDto(60, "T20"), new DartDto(20, "S20", [3, 130.5]), new DartDto(20)],
            Open: true);

        var json = Node(OdmpJson.Serialize(visit));

        Assert.True((bool?)json["open"]);
        Assert.Equal("T20", (string?)json["darts"]![0]!["sector"]);
        Assert.False(json["darts"]![0]!.AsObject().ContainsKey("coordinates"));
        Assert.Equal(3, (int?)json["darts"]![1]!["coordinates"]![0]);
        Assert.Equal(130.5, (double?)json["darts"]![1]!["coordinates"]![1]);
        Assert.False(json["darts"]![2]!.AsObject().ContainsKey("sector"));
    }

    [Fact]
    public void The_sets_members_are_written_when_there_are_sets()
    {
        var result = new ResultDto("won", 1, [4, 3], [2, 1], [[2, 1], [0, 2], [2, 0]], [1, 2, 1]);

        var json = Node(OdmpJson.Serialize(result));

        Assert.Equal("[2,1]", json["sets"]!.ToJsonString());
        Assert.Equal("[[2,1],[0,2],[2,0]]", json["set_scores"]!.ToJsonString());
        Assert.Equal("[1,2,1]", json["set_winners"]!.ToJsonString());
        Assert.Equal(1, (int?)json["winner_side"]);
    }

    [Fact]
    public void Undecided_sets_are_null_entries_in_the_winner_list()
    {
        var result = new ResultDto("in_progress", null, [4, 0], [2, 0], [[2, 0], [2, 0], [0, 0]], [1, 1, null]);

        Assert.Equal("[1,1,null]", Node(OdmpJson.Serialize(result))["set_winners"]!.ToJsonString());
    }

    // --- Writing: the answers of the receiver and the deletion ---

    [Fact]
    public void An_ack_and_a_reject_have_their_documented_members()
    {
        var ack = Node(OdmpJson.Serialize(new AckDto(false, 4)));
        Assert.Equal("{\"stale\":false,\"revision\":4}", ack.ToJsonString());

        var reject = Node(OdmpJson.Serialize(new RejectDto("invalid_message", "payload.game.out is not known")));
        Assert.Equal("invalid_message", (string?)reject["code"]);
        Assert.Equal("payload.game.out is not known", (string?)reject["message"]);
        Assert.False(reject.ContainsKey("retry_after"));

        var limited = Node(OdmpJson.Serialize(new RejectDto("rate_limited", "Too many messages", 30)));
        Assert.Equal(30, (int?)limited["retry_after"]);
    }

    [Fact]
    public void A_deletion_carries_the_match_id_and_the_revision()
    {
        var json = Node(OdmpJson.Serialize(new DeletionDto("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55", 38)));

        Assert.Equal("{\"match_id\":\"6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55\",\"revision\":38}", json.ToJsonString());
    }

    // --- Writing: text, encoding ---

    [Fact]
    public void Text_is_not_needlessly_escaped()
    {
        var text = OdmpJson.Serialize(SampleMessage("Jürgen Müller"));

        Assert.Contains("Jürgen Müller", text, StringComparison.Ordinal);
        Assert.Contains("+01:00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Characters_that_json_needs_escaped_are_escaped_and_read_back()
    {
        var json = OdmpJson.Serialize(SampleMessage("Quote \" and \\ backslash"));

        var back = OdmpJson.Read<Envelope<MatchDto>>(json);

        Assert.True(back.IsSuccess, $"Error: {back.Error}");
        Assert.Equal("Quote \" and \\ backslash", back.Value.Payload.Sides[0].Players[0].Name);
    }

    [Fact]
    public void Utf8_bytes_have_no_byte_order_mark()
    {
        var bytes = OdmpJson.SerializeToUtf8Bytes(SampleMessage());

        Assert.Equal((byte)'{', bytes[0]);
        Assert.Equal(OdmpJson.Serialize(SampleMessage()), Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void An_unpaired_surrogate_never_reaches_the_wire()
    {
        // The domain refuses such names already; as a last line of defence the writer replaces the surrogate by
        // U+FFFD, so the text stays I-JSON (no unpaired surrogates) and can be read back.
        var broken = SampleMessage("Max" + '\uD800' + "Smith");

        var text = OdmpJson.Serialize(broken);

        Assert.DoesNotContain("\\ud800", text, StringComparison.OrdinalIgnoreCase);
        var back = OdmpJson.Read<Envelope<MatchDto>>(text);
        Assert.True(back.IsSuccess, $"Error: {back.Error}");
        Assert.Equal("Max�Smith", back.Value.Payload.Sides[0].Players[0].Name);
    }

    [Fact]
    public void A_null_in_a_member_that_must_not_be_null_cannot_be_written()
    {
        var broken = SampleMessage() with { Protocol = null! };

        Assert.ThrowsAny<Exception>(() => OdmpJson.Serialize(broken));
    }

    // --- Reading ---

    [Fact]
    public void A_written_message_reads_back_to_the_same_values()
    {
        var text = OdmpJson.Serialize(SampleMessage());

        var result = OdmpJson.Read<Envelope<MatchDto>>(text);

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        var message = result.Value;
        Assert.Equal("odmp/1", message.Protocol);
        Assert.Equal("match.updated", message.Type);
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.FromHours(1)), message.SentAt);
        Assert.Equal(TimeSpan.FromHours(1), message.SentAt.Offset);
        Assert.Equal("board-4", message.Source.Device);
        Assert.Null(message.Source.System);
        var match = message.Payload;
        Assert.Equal(37, match.Revision);
        Assert.Null(match.EndedAt);
        Assert.Null(match.Game.MaxLegs);
        Assert.Equal(3, match.Game.LegsToWin);
        Assert.Equal(2, match.Sides.Count);
        Assert.Null(match.Result.WinnerSide);
        var visit = Assert.Single(Assert.Single(match.Legs!).Visits);
        Assert.Equal("John Smith", visit.Player!.Name);
        Assert.Equal(OdmpJson.Serialize(message), text);
    }

    [Fact]
    public void The_payload_can_be_read_raw_and_typed_afterwards()
    {
        var text = OdmpJson.Serialize(SampleMessage());

        var raw = OdmpJson.Read<Envelope<JsonElement>>(text);

        Assert.True(raw.IsSuccess, $"Error: {raw.Error}");
        Assert.Equal(JsonValueKind.Object, raw.Value.Payload.ValueKind);
        var typed = OdmpJson.ReadPayload<MatchDto>(raw.Value.Payload);
        Assert.True(typed.IsSuccess, $"Error: {typed.Error}");
        Assert.Equal(37, typed.Value.Revision);
    }

    [Fact]
    public void Unknown_members_are_ignored()
    {
        var node = Node(OdmpJson.Serialize(SampleMessage()));
        node["extra"] = 1;
        node["payload"]!["game"]!["next_starter"] = "fixed";
        node["payload"]!["legs"]![0]!["note"] = "x";

        var result = OdmpJson.Read<Envelope<MatchDto>>(node.ToJsonString());

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
    }

    [Fact]
    public void Unknown_values_of_protocol_words_are_kept_for_the_validator()
    {
        var node = Node(OdmpJson.Serialize(SampleMessage()));
        node["type"] = "match.frobnicated";
        node["payload"]!["game"]!["in"] = "triple";
        node["payload"]!["detail_level"] = "dartwise";
        node["payload"]!["result"]!["outcome"] = "paused";

        var result = OdmpJson.Read<Envelope<MatchDto>>(node.ToJsonString());

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        Assert.Equal("match.frobnicated", result.Value.Type);
        Assert.Equal("triple", result.Value.Payload.Game.In);
        Assert.Equal("dartwise", result.Value.Payload.DetailLevel);
        Assert.Equal("paused", result.Value.Payload.Result.Outcome);
    }

    [Fact]
    public void A_revision_above_two_to_the_53_is_read_as_it_is_the_validator_rejects_it()
    {
        var node = Node(OdmpJson.Serialize(SampleMessage()));
        node["payload"]!["revision"] = JsonNode.Parse("9007199254740993");

        var result = OdmpJson.Read<Envelope<MatchDto>>(node.ToJsonString());

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        Assert.Equal(9007199254740993L, result.Value.Payload.Revision);
    }

    [Fact]
    public void A_zone_of_minus_zero_is_read_as_utc()
    {
        var node = Node(OdmpJson.Serialize(SampleMessage()));
        node["sent_at"] = "2026-11-12T19:45:00-00:00";

        var result = OdmpJson.Read<Envelope<MatchDto>>(node.ToJsonString());

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        Assert.Equal(TimeSpan.Zero, result.Value.SentAt.Offset);
    }

    // --- Reading: what is refused ---

    private static void AssertRejected(string json)
    {
        var result = OdmpJson.Read<Envelope<MatchDto>>(json);

        Assert.False(result.IsSuccess, "The text should be rejected.");
        Assert.Equal("json.invalid", result.Error.Code);
    }

    private static string Without(Action<JsonObject> edit)
    {
        var node = Node(OdmpJson.Serialize(SampleMessage()));
        edit(node);
        return node.ToJsonString();
    }

    [Fact]
    public void A_missing_required_member_is_refused()
    {
        AssertRejected(Without(n => n.Remove("source")));
        AssertRejected(Without(n => n["source"]!.AsObject().Remove("client")));
        AssertRejected(Without(n => n["source"]!.AsObject().Remove("version")));
        AssertRejected(Without(n => n["payload"]!.AsObject().Remove("match_id")));
        AssertRejected(Without(n => n["payload"]!.AsObject().Remove("revision")));
        AssertRejected(Without(n => n["payload"]!.AsObject().Remove("played_at")));
        AssertRejected(Without(n => n["payload"]!.AsObject().Remove("detail_level")));
        AssertRejected(Without(n => n["payload"]!["game"]!.AsObject().Remove("legs_to_win")));
        AssertRejected(Without(n => n["payload"]!["sides"]![0]!.AsObject().Remove("players")));
        AssertRejected(Without(n => n["payload"]!["sides"]![0]!["players"]![0]!.AsObject().Remove("name")));
        AssertRejected(Without(n => n["payload"]!["legs"]![0]!["visits"]![0]!.AsObject().Remove("remaining")));
    }

    [Fact]
    public void A_member_that_may_be_null_must_still_be_present()
    {
        AssertRejected(Without(n => n["payload"]!["game"]!.AsObject().Remove("max_legs")));
        AssertRejected(Without(n => n["payload"]!["result"]!.AsObject().Remove("set_winners")));
        AssertRejected(Without(n => n["payload"]!["legs"]![0]!.AsObject().Remove("ended_by")));
    }

    [Fact]
    public void A_null_in_a_member_that_must_not_be_null_is_refused()
    {
        AssertRejected(Without(n => n["source"]!["client"] = null));
        AssertRejected(Without(n => n["payload"]!["game"] = null));
        AssertRejected(Without(n => n["payload"]!["game"]!["start_score"] = null));
        AssertRejected(Without(n => n["payload"]!["sides"]![0]!["players"]![0]!["name"] = null));
    }

    [Fact]
    public void A_value_of_the_wrong_type_is_refused()
    {
        AssertRejected(Without(n => n["payload"]!["ranked"] = "true"));
        AssertRejected(Without(n => n["payload"]!["revision"] = "37"));
        AssertRejected(Without(n => n["payload"]!["game"]!["start_score"] = "501"));
        AssertRejected(Without(n => n["payload"]!["legs"]![0]!["visits"]![0]!["bust"] = 0));
        AssertRejected(Without(n => n["payload"]!["sides"] = 5));
        AssertRejected(Without(n => n["payload"]!["event"] = 12));
    }

    [Theory]
    [InlineData("3.0")]
    [InlineData("3.5")]
    [InlineData("3e0")]
    [InlineData("1E2")]
    public void An_integer_with_a_fraction_or_exponent_is_refused(string number)
    {
        var text = Without(n => n["payload"]!["revision"] = 1).Replace("\"revision\":1", $"\"revision\":{number}", StringComparison.Ordinal);

        AssertRejected(text);
        AssertRejected(Without(n => n["payload"]!["game"]!["start_score"] = 501).Replace("\"start_score\":501", $"\"start_score\":{number}", StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_member_names_are_refused()
    {
        var text = OdmpJson.Serialize(SampleMessage()).Replace("\"type\":\"match.updated\"", "\"type\":\"match.updated\",\"type\":\"match.completed\"", StringComparison.Ordinal);

        AssertRejected(text);

        var inner = OdmpJson.Serialize(SampleMessage()).Replace("\"client\":\"odmp-score\"", "\"client\":\"odmp-score\",\"client\":\"other\"", StringComparison.Ordinal);
        AssertRejected(inner);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"protocol\":\"odmp/1\"}")]
    public void Text_that_is_no_message_is_refused(string text)
    {
        AssertRejected(text);
    }

    [Fact]
    public void A_byte_order_mark_is_refused()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(OdmpJson.SerializeToUtf8Bytes(SampleMessage())).ToArray();

        var result = OdmpJson.Read<Envelope<MatchDto>>(bytes);

        Assert.False(result.IsSuccess);
        Assert.Equal("json.invalid", result.Error.Code);
    }

    [Fact]
    public void Utf8_bytes_without_a_mark_are_read()
    {
        var result = OdmpJson.Read<Envelope<MatchDto>>(OdmpJson.SerializeToUtf8Bytes(SampleMessage()));

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
    }

    [Fact]
    public void A_time_without_a_zone_is_refused()
    {
        AssertRejected(Without(n => n["sent_at"] = "2026-11-12T22:12:40"));
        AssertRejected(Without(n => n["payload"]!["played_at"] = "2026-11-12T20:31:07"));
    }

    [Fact]
    public void The_error_names_where_the_problem_is_and_never_the_token()
    {
        var result = OdmpJson.Read<Envelope<MatchDto>>(Without(n => n["payload"]!["game"]!.AsObject().Remove("legs_to_win")));

        Assert.False(result.IsSuccess);
        Assert.Contains("legs_to_win", result.Error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Answers_and_the_deletion_can_be_read()
    {
        var ack = OdmpJson.Read<AckDto>("{\"stale\":true,\"revision\":4}");
        Assert.True(ack.IsSuccess);
        Assert.True(ack.Value.Stale);
        Assert.Equal(4, ack.Value.Revision);

        var reject = OdmpJson.Read<RejectDto>("{\"code\":\"rate_limited\",\"message\":\"slow down\",\"retry_after\":30}");
        Assert.True(reject.IsSuccess);
        Assert.Equal(30, reject.Value.RetryAfter);

        var plain = OdmpJson.Read<RejectDto>("{\"code\":\"unauthorized\",\"message\":\"no\"}");
        Assert.Null(plain.Value?.RetryAfter);

        var deletion = OdmpJson.Read<DeletionDto>("{\"match_id\":\"6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55\",\"revision\":2}");
        Assert.True(deletion.IsSuccess);
        Assert.Equal(2, deletion.Value.Revision);

        Assert.False(OdmpJson.Read<AckDto>("{\"stale\":true}").IsSuccess);
    }

    [Fact]
    public void An_answer_in_the_envelope_can_be_read()
    {
        const string text = "{\"protocol\":\"odmp/1\",\"type\":\"ack\",\"sent_at\":\"2026-11-12T22:12:41+01:00\","
            + "\"source\":{\"client\":\"example-receiver\",\"version\":\"1.0\"},\"payload\":{\"stale\":false,\"revision\":4}}";

        var result = OdmpJson.Read<Envelope<AckDto>>(text);

        Assert.True(result.IsSuccess, $"Error: {result.Error}");
        Assert.Equal("ack", result.Value.Type);
        Assert.Equal(4, result.Value.Payload.Revision);
    }
}
