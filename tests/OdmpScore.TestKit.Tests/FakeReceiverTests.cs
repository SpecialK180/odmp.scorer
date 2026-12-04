using System.Text;
using System.Text.Json.Nodes;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.TestKit.Tests;

public class FakeReceiverTests
{
    private const string Token = "secret";

    private static FakeReceiver New(Action<FakeReceiver>? configure = null, ManualClock? clock = null)
    {
        var receiver = new FakeReceiver(clock ?? new ManualClock());
        receiver.AddToken(Token, "acc");
        configure?.Invoke(receiver);
        return receiver;
    }

    private static ReceiverResponse Post(FakeReceiver receiver, Envelope<MatchDto> message, string? token = Token) =>
        receiver.Handle(ReceiverRequest.Post(token, TestMessages.Bytes(message)));

    private static ReceiverResponse Post(FakeReceiver receiver, Envelope<DeletionDto> message, string? token = Token) =>
        receiver.Handle(ReceiverRequest.Post(token, TestMessages.Bytes(message)));

    private static ReceiverResponse PostNode(FakeReceiver receiver, JsonNode node, string? token = Token) =>
        receiver.Handle(ReceiverRequest.Post(token, node.ToJsonString()));

    private static JsonNode Node(Envelope<MatchDto> message) => JsonNode.Parse(OdmpJson.Serialize(message))!;

    private static Envelope<MatchDto> Edit(Envelope<MatchDto> message, Func<MatchDto, MatchDto> edit) =>
        message with { Payload = edit(message.Payload) };

    // --- Reading an answer ---

    private static JsonNode Answer(ReceiverResponse response)
    {
        Assert.NotNull(response.Body);
        return JsonNode.Parse(response.Body)!;
    }

    private static void AssertAck(ReceiverResponse response, bool stale, long revision)
    {
        Assert.Equal(200, response.Status);
        var answer = Answer(response);
        Assert.Equal("ack", (string?)answer["type"]);
        Assert.Equal("odmp/1", (string?)answer["protocol"]);
        Assert.Equal(stale, (bool?)answer["payload"]!["stale"]);
        Assert.Equal(revision, (long?)answer["payload"]!["revision"]);
    }

    private static void AssertReject(ReceiverResponse response, string code, int status = 200)
    {
        Assert.Equal(status, response.Status);
        var answer = Answer(response);
        Assert.Equal("reject", (string?)answer["type"]);
        Assert.Equal(code, (string?)answer["payload"]!["code"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)answer["payload"]!["message"]));
    }

    // --- The answer envelope ---

    [Fact]
    public void An_answer_has_the_envelope_of_a_message_with_the_receivers_own_source()
    {
        var clock = new ManualClock();
        var response = Post(New(clock: clock), TestMessages.Completed());

        var answer = Answer(response);
        Assert.Equal("odmp/1", (string?)answer["protocol"]);
        Assert.Equal("ack", (string?)answer["type"]);
        Assert.Equal(OdmpJson.Serialize(clock.Now).Trim('"'), (string?)answer["sent_at"]);
        Assert.Equal("fake-receiver", (string?)answer["source"]!["client"]);
        Assert.False(string.IsNullOrEmpty((string?)answer["source"]!["version"]));
        Assert.Equal("application/json; charset=utf-8", response.ContentType);
    }

    [Fact]
    public void An_answer_can_be_read_by_the_dtos_of_the_sender()
    {
        var receiver = New();

        var ack = OdmpJson.Read<Envelope<AckDto>>(Post(receiver, TestMessages.Completed()).Body!);
        Assert.True(ack.IsSuccess, $"{ack.Error}");
        Assert.False(ack.Value.Payload.Stale);

        var reject = OdmpJson.Read<Envelope<RejectDto>>(Post(receiver, TestMessages.Completed(), "wrong").Body!);
        Assert.True(reject.IsSuccess, $"{reject.Error}");
        Assert.Equal("unauthorized", reject.Value.Payload.Code);
    }

    // --- Step 1: token and rate limit ---

    [Fact]
    public void A_message_needs_a_valid_token()
    {
        var receiver = New();
        receiver.AddToken("revoked-soon", "acc");
        receiver.Revoke("revoked-soon");
        var body = TestMessages.Bytes(TestMessages.Completed());

        AssertReject(receiver.Handle(ReceiverRequest.Post(null, body)), "unauthorized", 401);
        AssertReject(receiver.Handle(ReceiverRequest.Post("wrong", body)), "unauthorized", 401);
        AssertReject(receiver.Handle(ReceiverRequest.Post("revoked-soon", body)), "unauthorized", 401);
        AssertReject(receiver.Handle(new ReceiverRequest("POST", "/v1/messages", "Basic c2VjcmV0", body)), "unauthorized", 401);
        AssertReject(receiver.Handle(new ReceiverRequest("POST", "/v1/messages", "Bearer", body)), "unauthorized", 401);
        AssertReject(receiver.Handle(new ReceiverRequest("POST", "/v1/messages", "secret", body)), "unauthorized", 401);
        AssertAck(Post(receiver, TestMessages.Completed()), false, 1);
    }

    [Fact]
    public void The_bearer_scheme_is_case_insensitive()
    {
        var receiver = New();

        var response = receiver.Handle(new ReceiverRequest("POST", "/v1/messages", "bearer secret", TestMessages.Bytes(TestMessages.Completed())));

        AssertAck(response, false, 1);
    }

    [Fact]
    public void The_token_is_checked_before_anything_in_the_message()
    {
        var receiver = New(r => r.Capabilities = r.Capabilities with { Limits = new LimitsDto(10, null) });

        AssertReject(receiver.Handle(ReceiverRequest.Post("wrong", "this is not json and far too long")), "unauthorized", 401);
    }

    [Fact]
    public void Too_many_requests_are_refused_with_the_time_to_wait()
    {
        var clock = new ManualClock();
        var receiver = New(r => r.RateLimit = new RateLimit(3, TimeSpan.FromSeconds(10)), clock);

        AssertAck(Post(receiver, TestMessages.Completed(1)), false, 1);
        clock.Advance(TimeSpan.FromSeconds(1));
        AssertAck(Post(receiver, TestMessages.Completed(2)), false, 2);
        clock.Advance(TimeSpan.FromSeconds(1));
        AssertAck(Post(receiver, TestMessages.Completed(3)), false, 3);
        clock.Advance(TimeSpan.FromSeconds(1));

        var limited = Post(receiver, TestMessages.Completed(4));

        AssertReject(limited, "rate_limited", 429);
        Assert.Equal(7, limited.RetryAfter);
        Assert.Equal(7, (int?)Answer(limited)["payload"]!["retry_after"]);
    }

    [Fact]
    public void After_the_wait_requests_are_accepted_again_and_refused_ones_did_not_count()
    {
        var clock = new ManualClock();
        var receiver = New(r => r.RateLimit = new RateLimit(2, TimeSpan.FromSeconds(10)), clock);
        Post(receiver, TestMessages.Completed(1));
        Post(receiver, TestMessages.Completed(2));

        AssertReject(Post(receiver, TestMessages.Completed(3)), "rate_limited", 429);
        AssertReject(Post(receiver, TestMessages.Completed(3)), "rate_limited", 429);
        clock.Advance(TimeSpan.FromSeconds(10));

        AssertAck(Post(receiver, TestMessages.Completed(3)), false, 3);
    }

    [Fact]
    public void The_rate_limit_is_per_token_and_does_not_count_unknown_tokens()
    {
        var receiver = New(r =>
        {
            r.RateLimit = new RateLimit(1, TimeSpan.FromSeconds(60));
            r.AddToken("other", "acc2");
        });

        AssertAck(Post(receiver, TestMessages.Completed(1)), false, 1);
        AssertReject(Post(receiver, TestMessages.Completed(2)), "rate_limited", 429);
        AssertAck(Post(receiver, TestMessages.Completed(1), "other"), false, 1);
        AssertReject(Post(receiver, TestMessages.Completed(2), "nobody"), "unauthorized", 401);
        AssertReject(Post(receiver, TestMessages.Completed(2)), "rate_limited", 429);
    }

    // --- Step 2: size ---

    [Fact]
    public void A_message_larger_than_the_limit_is_too_large_whatever_it_contains()
    {
        var receiver = New(r => r.Capabilities = r.Capabilities with { Limits = new LimitsDto(300, null) });

        AssertReject(Post(receiver, TestMessages.Completed()), "too_large", 413);
        AssertReject(receiver.Handle(ReceiverRequest.Post(Token, new string('x', 301))), "too_large", 413);
        Assert.NotEqual(413, receiver.Handle(ReceiverRequest.Post(Token, new string('x', 300))).Status);
    }

    // --- Step 3: JSON ---

    public static IEnumerable<object[]> BrokenJson()
    {
        var valid = OdmpJson.Serialize(TestMessages.Completed());
        yield return [string.Empty];
        yield return ["not json"];
        yield return ["{"];
        yield return [valid[..(valid.Length / 2)]];
        yield return ["[]"];
        yield return ["null"];
        yield return ["42"];
        yield return ["\"text\""];
        yield return [valid.Replace("\"protocol\":\"odmp/1\"", "\"protocol\":\"odmp/1\",\"protocol\":\"odmp/1\"", StringComparison.Ordinal)];
        yield return [valid.Replace("\"client\":\"odmp-score\"", "\"client\":\"a\",\"client\":\"b\"", StringComparison.Ordinal)];
        yield return [valid.Replace("\"legs_to_win\":1", "\"legs_to_win\":9007199254740993", StringComparison.Ordinal)];
        yield return [valid.Replace("\"legs_to_win\":1", "\"legs_to_win\":-9007199254740993", StringComparison.Ordinal)];
        yield return [valid.Replace("Jane Doe", "Erika\\ud800", StringComparison.Ordinal)];
        yield return [valid.Replace("\"protocol\"", "\"x\":" + string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40)) + ",\"protocol\"", StringComparison.Ordinal)];
    }

    [Theory]
    [MemberData(nameof(BrokenJson))]
    public void Text_that_is_not_i_json_is_an_invalid_message(string text)
    {
        var receiver = New();

        AssertReject(receiver.Handle(ReceiverRequest.Post(Token, text)), "invalid_message");
        Assert.Empty(receiver.Applied);
    }

    [Fact]
    public void A_byte_order_mark_and_bad_utf8_are_an_invalid_message()
    {
        var receiver = New();
        var valid = TestMessages.Bytes(TestMessages.Completed());

        AssertReject(receiver.Handle(ReceiverRequest.Post(Token, [.. Encoding.UTF8.GetPreamble(), .. valid])), "invalid_message");
        AssertReject(receiver.Handle(ReceiverRequest.Post(Token, [0x7B, 0xFF, 0xFE, 0x7D])), "invalid_message");
    }

    [Fact]
    public void A_json_fault_comes_before_a_wrong_protocol_version()
    {
        var text = OdmpJson.Serialize(TestMessages.Completed())
            .Replace("\"protocol\":\"odmp/1\"", "\"protocol\":\"odmp/2\",\"protocol\":\"odmp/2\"", StringComparison.Ordinal);

        AssertReject(New().Handle(ReceiverRequest.Post(Token, text)), "invalid_message");
    }

    // --- Step 4: protocol version ---

    [Fact]
    public void Another_protocol_version_is_unsupported_even_if_the_rest_is_broken()
    {
        var receiver = New();
        var node = Node(TestMessages.Completed());
        node["protocol"] = "odmp/2";
        AssertReject(PostNode(receiver, node), "unsupported_version");

        node["payload"] = "garbage";
        node.AsObject().Remove("source");
        AssertReject(PostNode(receiver, node), "unsupported_version");

        var minimal = new JsonObject { ["protocol"] = "odmp/9" };
        AssertReject(PostNode(receiver, minimal), "unsupported_version");
    }

    [Fact]
    public void A_missing_or_wrongly_typed_protocol_is_an_invalid_message()
    {
        var receiver = New();
        var missing = Node(TestMessages.Completed());
        missing.AsObject().Remove("protocol");
        AssertReject(PostNode(receiver, missing), "invalid_message");

        var number = Node(TestMessages.Completed());
        number["protocol"] = 1;
        AssertReject(PostNode(receiver, number), "invalid_message");
    }

    // --- Step 5: type, identifiers, token restriction ---

    [Fact]
    public void An_unknown_message_type_is_an_unsupported_capability()
    {
        var receiver = New();

        foreach (var type in new[] { "match.started", "ack", "reject", string.Empty, "MATCH.UPDATED" })
        {
            var node = Node(TestMessages.Completed());
            node["type"] = type;
            AssertReject(PostNode(receiver, node), "unsupported_capability");
        }
    }

    [Fact]
    public void A_type_the_receiver_does_not_list_is_an_unsupported_capability()
    {
        var receiver = New(r => r.Capabilities = r.Capabilities with { MessageTypes = ["match.updated", "match.completed", "match.deleted"] });

        AssertReject(Post(receiver, TestMessages.Completed(type: OdmpTypes.MatchCorrected)), "unsupported_capability");
        AssertAck(Post(receiver, TestMessages.Completed()), false, 1);
    }

    [Fact]
    public void A_missing_or_wrongly_typed_type_is_an_invalid_message()
    {
        var receiver = New();
        var missing = Node(TestMessages.Completed());
        missing.AsObject().Remove("type");
        AssertReject(PostNode(receiver, missing), "invalid_message");

        var number = Node(TestMessages.Completed());
        number["type"] = 5;
        AssertReject(PostNode(receiver, number), "invalid_message");
    }

    [Fact]
    public void The_payload_must_be_an_object_with_a_match_id_and_a_revision()
    {
        var receiver = New();

        foreach (var payload in new JsonNode?[] { null, 5, "text", new JsonArray(), new JsonObject() })
        {
            var node = Node(TestMessages.Completed());
            node["payload"] = payload;
            AssertReject(PostNode(receiver, node), "invalid_message");
        }
    }

    [Theory]
    [InlineData("match-12")]
    [InlineData("")]
    [InlineData("6F1D2C9A-3B7E-4A4C-9E21-7D0B8F3A6C55")]
    public void A_bad_match_id_is_an_invalid_message(string id)
    {
        var node = Node(TestMessages.Completed());
        node["payload"]!["match_id"] = id;

        AssertReject(PostNode(New(), node), "invalid_message");
    }

    [Fact]
    public void A_match_id_that_is_missing_or_no_string_is_an_invalid_message()
    {
        var missing = Node(TestMessages.Completed());
        missing["payload"]!.AsObject().Remove("match_id");
        AssertReject(PostNode(New(), missing), "invalid_message");

        var number = Node(TestMessages.Completed());
        number["payload"]!["match_id"] = 12;
        AssertReject(PostNode(New(), number), "invalid_message");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("3.0")]
    [InlineData("3.5")]
    [InlineData("1e3")]
    [InlineData("\"3\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("9007199254740992")]
    public void A_bad_revision_is_an_invalid_message(string revision)
    {
        var node = Node(TestMessages.Completed());
        node["payload"]!["revision"] = JsonNode.Parse(revision);

        AssertReject(PostNode(New(), node), "invalid_message");
    }

    [Fact]
    public void A_revision_is_missing_is_an_invalid_message()
    {
        var node = Node(TestMessages.Completed());
        node["payload"]!.AsObject().Remove("revision");

        AssertReject(PostNode(New(), node), "invalid_message");
    }

    [Fact]
    public void The_type_is_checked_before_the_identifiers()
    {
        var node = Node(TestMessages.Completed());
        node["type"] = "match.started";
        node["payload"]!["match_id"] = "match-12";

        AssertReject(PostNode(New(), node), "unsupported_capability");
    }

    // --- Step 5: the token's restriction ---

    [Fact]
    public void A_token_restricted_to_some_types_is_forbidden_to_send_others()
    {
        var receiver = New(r => r.AddToken("updates-only", "acc", new TokenRestriction(AllowedTypes: [OdmpTypes.MatchUpdated])));

        AssertReject(Post(receiver, TestMessages.Completed(), "updates-only"), "forbidden", 403);
        AssertReject(Post(receiver, TestMessages.Deleted(2), "updates-only"), "forbidden", 403);
        AssertAck(Post(receiver, TestMessages.Updated(1), "updates-only"), false, 1);
    }

    [Fact]
    public void A_token_restricted_to_a_device_is_forbidden_to_send_for_another()
    {
        var receiver = New(r => r.AddToken("board-1-only", "acc", new TokenRestriction(Device: "board-1")));

        AssertReject(Post(receiver, TestMessages.Completed(device: "board-9"), "board-1-only"), "forbidden", 403);
        AssertReject(Post(receiver, TestMessages.Completed(device: null), "board-1-only"), "forbidden", 403);
        AssertAck(Post(receiver, TestMessages.Completed(device: "board-1"), "board-1-only"), false, 1);
    }

    [Fact]
    public void A_read_only_token_cannot_send_but_can_read()
    {
        var receiver = New(r => r.AddToken("reader", "acc", new TokenRestriction(ReadOnly: true)));

        AssertReject(Post(receiver, TestMessages.Completed(), "reader"), "forbidden", 403);
        Assert.Equal(200, receiver.Handle(ReceiverRequest.Get("reader", "/v1/capabilities")).Status);
    }

    [Fact]
    public void An_unrestricted_token_may_delete_matches_of_other_devices()
    {
        var receiver = New();
        AssertAck(Post(receiver, TestMessages.Completed(1, device: "board-1")), false, 1);

        AssertAck(Post(receiver, TestMessages.Deleted(2, device: "board-9")), false, 2);
        Assert.True(receiver.Find("acc", TestMessages.MatchId)!.Withdrawn);
    }

    [Fact]
    public void The_restriction_is_checked_before_the_revision_and_before_the_format()
    {
        var receiver = New(r => r.AddToken("updates-only", "acc", new TokenRestriction(AllowedTypes: [OdmpTypes.MatchUpdated])));
        Post(receiver, TestMessages.Completed(5));
        var broken = Edit(TestMessages.Completed(5), m => m with { Game = m.Game with { StartScore = 1 } });

        AssertReject(Post(receiver, broken, "updates-only"), "forbidden", 403);
    }

    [Fact]
    public void An_unknown_type_is_refused_before_the_restriction()
    {
        var receiver = New(r => r.AddToken("updates-only", "acc", new TokenRestriction(AllowedTypes: [OdmpTypes.MatchUpdated])));
        var node = Node(TestMessages.Completed());
        node["type"] = "match.started";

        AssertReject(PostNode(receiver, node, "updates-only"), "unsupported_capability");
    }

    // --- Step 6: revisions (rule 1) ---

    [Fact]
    public void A_higher_revision_is_applied_and_an_equal_or_lower_one_is_stale()
    {
        var receiver = New();

        AssertAck(Post(receiver, TestMessages.Completed(5)), false, 5);
        AssertAck(Post(receiver, TestMessages.Completed(5)), true, 5);
        AssertAck(Post(receiver, TestMessages.Completed(4)), true, 5);
        AssertAck(Post(receiver, TestMessages.Completed(1)), true, 5);
        AssertAck(Post(receiver, TestMessages.Completed(6)), false, 6);
        Assert.Equal(6, receiver.Find("acc", TestMessages.MatchId)!.Revision);
        Assert.Equal(2, receiver.Applied.Count);
    }

    [Fact]
    public void A_duplicate_is_stale_even_if_it_would_no_longer_pass_the_checks()
    {
        var receiver = New();
        Post(receiver, TestMessages.Completed(5));
        var broken = Edit(TestMessages.Completed(5), m => m with { Game = m.Game with { StartScore = 1 } });

        AssertAck(Post(receiver, broken), true, 5);
    }

    [Fact]
    public void A_rejected_revision_is_not_kept()
    {
        var receiver = New();
        var broken = Edit(TestMessages.Completed(3), m => m with { Game = m.Game with { StartScore = 1 } });

        AssertReject(Post(receiver, broken), "unsupported_rules");
        Assert.Null(receiver.Find("acc", TestMessages.MatchId));

        AssertAck(Post(receiver, TestMessages.Completed(3)), false, 3);
    }

    [Fact]
    public void Every_match_has_its_own_revision_and_so_has_every_account()
    {
        var receiver = New(r => r.AddToken("other", "acc2"));
        const string second = "11111111-2222-4333-8444-555555555555";

        AssertAck(Post(receiver, TestMessages.Completed(5)), false, 5);
        AssertAck(Post(receiver, TestMessages.Completed(1, second)), false, 1);
        AssertAck(Post(receiver, TestMessages.Completed(1), "other"), false, 1);
        AssertAck(Post(receiver, TestMessages.Completed(1), "other"), true, 1);
        Assert.Equal(5, receiver.Find("acc", TestMessages.MatchId)!.Revision);
        Assert.Equal(1, receiver.Find("acc2", TestMessages.MatchId)!.Revision);
        Assert.Null(receiver.Find("acc2", second));
    }

    // --- Step 7: format, capabilities, rules, age ---

    [Fact]
    public void A_format_fault_is_an_invalid_message_naming_the_member()
    {
        var receiver = New();
        var broken = Edit(TestMessages.Completed(), m => m with { Sides = [m.Sides[0] with { Players = [new PlayerDto("  ")] }, m.Sides[1]] });

        var response = Post(receiver, broken);

        AssertReject(response, "invalid_message");
        Assert.Contains("sides[0].players[0].name", (string?)Answer(response)["payload"]!["message"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_payload_that_does_not_have_the_shape_of_a_match_is_an_invalid_message()
    {
        var node = Node(TestMessages.Completed());
        node["payload"]!.AsObject().Remove("game");

        AssertReject(PostNode(New(), node), "invalid_message");
    }

    [Fact]
    public void A_detail_level_the_receiver_does_not_list_is_an_unsupported_capability()
    {
        var receiver = New(r => r.Capabilities = r.Capabilities with { DetailLevels = ["result"] });

        AssertReject(Post(receiver, TestMessages.Completed()), "unsupported_capability");
        AssertAck(Post(receiver, TestMessages.Completed(detail: MatchDetail.Result)), false, 1);
    }

    [Fact]
    public void An_unknown_detail_level_is_an_unsupported_capability()
    {
        var node = Node(TestMessages.Completed());
        node["payload"]!["detail_level"] = "stats";

        AssertReject(PostNode(New(), node), "unsupported_capability");
    }

    [Fact]
    public void An_unknown_rule_value_is_an_unsupported_rule()
    {
        var node = Node(TestMessages.Completed());
        node["payload"]!["game"]!["in"] = "triple";

        AssertReject(PostNode(New(), node), "unsupported_rules");
    }

    [Fact]
    public void Rule_values_the_receiver_does_not_list_are_unsupported_rules()
    {
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { In = ["double"] } }), TestMessages.Completed()), "unsupported_rules");
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { Out = ["straight"] } }), TestMessages.Completed()), "unsupported_rules");
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { Bull = ["50_50"] } }), TestMessages.Completed()), "unsupported_rules");
    }

    [Fact]
    public void Start_scores_are_limited_to_the_listed_ones()
    {
        var receiver = New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { StartScores = [301, 501] } });

        AssertReject(Post(receiver, TestMessages.Completed()), "unsupported_rules");

        var allowed = New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { StartScores = [101, 501] } });
        AssertAck(Post(allowed, TestMessages.Completed()), false, 1);
    }

    [Fact]
    public void Sets_max_legs_and_max_rounds_need_the_matching_capability()
    {
        var withSets = Edit(TestMessages.Completed(), m => m with { Game = m.Game with { SetsToWin = 2 } });
        var withMaxLegs = Edit(TestMessages.Completed(), m => m with { Game = m.Game with { MaxLegs = 3 } });
        var withMaxRounds = Edit(TestMessages.Completed(), m => m with { Game = m.Game with { MaxRounds = 10 } });

        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { Sets = false } }), withSets), "unsupported_rules");
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { MaxLegs = false } }), withMaxLegs), "unsupported_rules");
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { MaxRounds = false } }), withMaxRounds), "unsupported_rules");
    }

    [Fact]
    public void A_handicap_needs_the_capability_and_a_listed_start_score()
    {
        var handicap = Edit(TestMessages.Completed(), m => m with { Sides = [m.Sides[0], m.Sides[1] with { StartScore = 81 }] });

        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { Handicap = false } }), handicap), "unsupported_rules");
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Rules = r.Capabilities.Rules with { StartScores = [101, 301] } }), handicap), "unsupported_rules");
    }

    [Fact]
    public void The_number_of_sides_and_of_players_is_limited()
    {
        var three = TestMessages.Completed(sides: 3);

        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Sides = new CountRangeDto(2) }), three), "unsupported_rules");
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { Sides = new CountRangeDto(3, 3) }), TestMessages.Completed()), "unsupported_rules");
        AssertAck(Post(New(r => r.Capabilities = r.Capabilities with { Sides = new CountRangeDto(3, 3) }), three), false, 1);

        var doubles = Edit(TestMessages.Completed(), m => m with { Sides = [m.Sides[0] with { Players = [new PlayerDto("Jane Doe"), new PlayerDto("Sam Spade")] }, m.Sides[1]] });
        AssertReject(Post(New(r => r.Capabilities = r.Capabilities with { PlayersPerSide = new CountRangeDto(1) }), doubles), "unsupported_rules");
        AssertAck(Post(New(r => r.Capabilities = r.Capabilities with { PlayersPerSide = new CountRangeDto(2) }), doubles), false, 1);
    }

    [Fact]
    public void The_minimum_of_a_range_defaults_to_one()
    {
        var receiver = New(r => r.Capabilities = r.Capabilities with { Sides = new CountRangeDto(3) });

        AssertAck(Post(receiver, TestMessages.Completed()), false, 1);
    }

    [Fact]
    public void A_match_older_than_the_age_limit_is_too_old()
    {
        var clock = new ManualClock();
        var receiver = New(r => r.Capabilities = r.Capabilities with { Limits = new LimitsDto(1048576, 1) }, clock);

        // The match was set up at 2026-11-12 20:31 +01:00; it is 2026-11-13 09:00 +01:00.
        AssertAck(Post(receiver, TestMessages.Completed(1)), false, 1);

        clock.Now = new DateTimeOffset(2026, 11, 13, 20, 31, 8, TimeSpan.FromHours(1));
        AssertReject(Post(receiver, TestMessages.Completed(2)), "too_old");

        clock.Now = new DateTimeOffset(2026, 11, 13, 20, 31, 7, TimeSpan.FromHours(1));
        AssertAck(Post(receiver, TestMessages.Completed(2)), false, 2);
    }

    [Fact]
    public void Without_an_age_limit_nothing_is_too_old()
    {
        var clock = new ManualClock { Now = new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero) };

        AssertAck(Post(New(clock: clock), TestMessages.Completed()), false, 1);
    }

    [Fact]
    public void The_faults_of_step_7_are_named_in_the_order_format_capability_rules_age()
    {
        var clock = new ManualClock { Now = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var receiver = New(
            r => r.Capabilities = r.Capabilities with { Limits = new LimitsDto(1048576, 1), DetailLevels = ["result"] },
            clock);

        var all = Edit(TestMessages.Completed(), m => m with
        {
            Game = m.Game with { In = "triple" },
            Sides = [m.Sides[0] with { Players = [new PlayerDto(" ")] }, m.Sides[1]],
        });
        AssertReject(Post(receiver, all), "invalid_message");

        var capabilityAndRules = Edit(TestMessages.Completed(), m => m with { Game = m.Game with { In = "triple" } });
        AssertReject(Post(receiver, capabilityAndRules), "unsupported_capability");

        var rulesAndAge = Edit(TestMessages.Completed(detail: MatchDetail.Result), m => m with { Game = m.Game with { In = "triple" } });
        AssertReject(Post(receiver, rulesAndAge), "unsupported_rules");

        AssertReject(Post(receiver, TestMessages.Completed(detail: MatchDetail.Result)), "too_old");
    }

    // --- Step 8: consistency ---

    [Fact]
    public void A_message_that_contradicts_itself_is_an_inconsistent_result()
    {
        var receiver = New();
        var noWinner = Edit(TestMessages.Completed(), m => m with { Result = m.Result with { WinnerSide = null } });
        var wrongRemaining = Edit(TestMessages.Completed(), m => m with
        {
            Legs = [m.Legs![0] with { Visits = [m.Legs[0].Visits[0] with { Remaining = 40 }, .. m.Legs[0].Visits.Skip(1)] }],
        });

        AssertReject(Post(receiver, noWinner), "inconsistent_result");
        AssertReject(Post(receiver, wrongRemaining), "inconsistent_result");
        Assert.Null(receiver.Find("acc", TestMessages.MatchId));
    }

    [Fact]
    public void A_format_fault_comes_before_an_inconsistency()
    {
        var both = Edit(TestMessages.Completed(), m => m with { MatchNumber = string.Empty, Result = m.Result with { WinnerSide = null } });

        AssertReject(Post(New(), both), "invalid_message");
    }

    [Fact]
    public void A_message_of_the_wrong_type_for_its_outcome_is_an_inconsistent_result()
    {
        AssertReject(Post(New(), TestMessages.Completed(type: OdmpTypes.MatchUpdated)), "inconsistent_result");
        AssertReject(Post(New(), TestMessages.Updated(type: OdmpTypes.MatchCompleted)), "inconsistent_result");
    }

    // --- Step 9: fixtures (rule 8) ---

    [Fact]
    public void A_fixture_the_receiver_does_not_know_is_refused_if_it_knows_any()
    {
        var receiver = New(r => r.AddFixture("fx-1"));

        AssertReject(Post(receiver, TestMessages.Completed(fixtureId: "fx-9")), "unknown_fixture");
        AssertAck(Post(receiver, TestMessages.Completed(fixtureId: "fx-1")), false, 1);
    }

    [Fact]
    public void A_receiver_without_fixtures_accepts_any_fixture_id_but_still_holds_it()
    {
        var receiver = New();
        const string other = "11111111-2222-4333-8444-555555555555";

        AssertAck(Post(receiver, TestMessages.Completed(1, fixtureId: "fx-any")), false, 1);
        AssertReject(Post(receiver, TestMessages.Completed(1, other, fixtureId: "fx-any")), "fixture_taken");
    }

    [Fact]
    public void A_fixture_is_held_by_one_match_and_a_match_may_update_its_own()
    {
        var receiver = New(r => r.AddFixture("fx-1"));
        const string other = "11111111-2222-4333-8444-555555555555";

        AssertAck(Post(receiver, TestMessages.Updated(1, fixtureId: "fx-1")), false, 1);
        AssertReject(Post(receiver, TestMessages.Updated(1, other, fixtureId: "fx-1")), "fixture_taken");
        AssertAck(Post(receiver, TestMessages.Updated(2, fixtureId: "fx-1")), false, 2);
        AssertAck(Post(receiver, TestMessages.Completed(3, fixtureId: "fx-1")), false, 3);
        AssertAck(Post(receiver, TestMessages.Completed(1, other)), false, 1);
    }

    [Fact]
    public void Withdrawing_a_match_releases_its_fixture()
    {
        var receiver = New(r => r.AddFixture("fx-1"));
        const string other = "11111111-2222-4333-8444-555555555555";
        Post(receiver, TestMessages.Updated(1, fixtureId: "fx-1"));

        AssertReject(Post(receiver, TestMessages.Updated(1, other, fixtureId: "fx-1")), "fixture_taken");
        AssertAck(Post(receiver, TestMessages.Deleted(2)), false, 2);

        AssertAck(Post(receiver, TestMessages.Updated(1, other, fixtureId: "fx-1")), false, 1);
    }

    [Fact]
    public void A_match_that_drops_its_fixture_releases_it()
    {
        var receiver = New(r => r.AddFixture("fx-1"));
        const string other = "11111111-2222-4333-8444-555555555555";
        Post(receiver, TestMessages.Updated(1, fixtureId: "fx-1"));

        AssertAck(Post(receiver, TestMessages.Updated(2)), false, 2);

        AssertAck(Post(receiver, TestMessages.Updated(1, other, fixtureId: "fx-1")), false, 1);
    }

    [Fact]
    public void Fixtures_of_different_accounts_do_not_collide()
    {
        var receiver = New(r =>
        {
            r.AddToken("other", "acc2");
            r.AddFixture("fx-1");
        });

        AssertAck(Post(receiver, TestMessages.Updated(1, fixtureId: "fx-1")), false, 1);
        AssertAck(Post(receiver, TestMessages.Updated(1, fixtureId: "fx-1"), "other"), false, 1);
    }

    [Fact]
    public void An_inconsistency_comes_before_a_fixture_fault()
    {
        var receiver = New(r => r.AddFixture("fx-1"));
        var message = Edit(TestMessages.Completed(fixtureId: "fx-9"), m => m with { Result = m.Result with { WinnerSide = null } });

        AssertReject(Post(receiver, message), "inconsistent_result");
    }

    // --- Step 10: applying (rules 4 to 6) ---

    [Fact]
    public void An_accepted_message_is_stored_and_logged()
    {
        var receiver = New();

        AssertAck(Post(receiver, TestMessages.Completed(4)), false, 4);

        var stored = receiver.Find("acc", TestMessages.MatchId)!;
        Assert.Equal(4, stored.Revision);
        Assert.False(stored.Withdrawn);
        Assert.Equal(OdmpTypes.MatchCompleted, stored.LastType);
        Assert.Equal("won", stored.Latest!.Payload.Result.Outcome);
        var applied = Assert.Single(receiver.Applied);
        Assert.Equal(("acc", OdmpTypes.MatchCompleted, TestMessages.MatchId, 4L), (applied.Account, applied.Type, applied.MatchId, applied.Revision));
    }

    [Fact]
    public void An_update_with_a_higher_revision_returns_a_finished_match_to_in_progress()
    {
        var receiver = New();
        Post(receiver, TestMessages.Completed(2));

        AssertAck(Post(receiver, TestMessages.Updated(3)), false, 3);

        var stored = receiver.Find("acc", TestMessages.MatchId)!;
        Assert.Equal(OdmpTypes.MatchUpdated, stored.LastType);
        Assert.Equal("in_progress", stored.Latest!.Payload.Result.Outcome);
    }

    [Fact]
    public void A_correction_replaces_the_match_and_for_an_unknown_match_it_acts_like_a_completion()
    {
        var receiver = New();

        AssertAck(Post(receiver, TestMessages.Completed(1, type: OdmpTypes.MatchCorrected)), false, 1);
        Assert.Equal("won", receiver.Find("acc", TestMessages.MatchId)!.Latest!.Payload.Result.Outcome);

        var renamed = Edit(TestMessages.Completed(2, type: OdmpTypes.MatchCorrected), m => m with { Event = "Corrected" });
        AssertAck(Post(receiver, renamed), false, 2);
        Assert.Equal("Corrected", receiver.Find("acc", TestMessages.MatchId)!.Latest!.Payload.Event);
    }

    // --- Deletion (rule 6) ---

    [Fact]
    public void A_deletion_withdraws_the_match()
    {
        var receiver = New();
        Post(receiver, TestMessages.Completed(1));

        AssertAck(Post(receiver, TestMessages.Deleted(2)), false, 2);

        var stored = receiver.Find("acc", TestMessages.MatchId)!;
        Assert.True(stored.Withdrawn);
        Assert.Equal(2, stored.Revision);
        Assert.Null(stored.Latest);
    }

    [Fact]
    public void The_deletion_of_an_unknown_match_records_its_revision()
    {
        var receiver = New();

        AssertAck(Post(receiver, TestMessages.Deleted(5)), false, 5);
        AssertAck(Post(receiver, TestMessages.Completed(3)), true, 5);
        Assert.True(receiver.Find("acc", TestMessages.MatchId)!.Withdrawn);
    }

    [Fact]
    public void Deleting_a_withdrawn_match_is_answered_with_an_ack()
    {
        var receiver = New();
        Post(receiver, TestMessages.Completed(1));
        Post(receiver, TestMessages.Deleted(2));

        AssertAck(Post(receiver, TestMessages.Deleted(2)), true, 2);
        AssertAck(Post(receiver, TestMessages.Deleted(3)), false, 3);
        Assert.True(receiver.Find("acc", TestMessages.MatchId)!.Withdrawn);
    }

    [Fact]
    public void A_later_message_with_a_higher_revision_restores_a_withdrawn_match()
    {
        var receiver = New();
        Post(receiver, TestMessages.Completed(1));
        Post(receiver, TestMessages.Deleted(2));

        AssertAck(Post(receiver, TestMessages.Completed(3)), false, 3);

        var stored = receiver.Find("acc", TestMessages.MatchId)!;
        Assert.False(stored.Withdrawn);
        Assert.Equal(3, stored.Revision);
    }

    [Fact]
    public void A_restored_match_takes_its_fixture_again_if_it_is_still_free()
    {
        var receiver = New(r => r.AddFixture("fx-1"));
        const string other = "11111111-2222-4333-8444-555555555555";
        Post(receiver, TestMessages.Completed(1, fixtureId: "fx-1"));
        Post(receiver, TestMessages.Deleted(2));
        Post(receiver, TestMessages.Updated(1, other, fixtureId: "fx-1"));

        AssertReject(Post(receiver, TestMessages.Completed(3, fixtureId: "fx-1")), "fixture_taken");
    }

    [Fact]
    public void A_deletion_is_checked_like_any_message()
    {
        var receiver = New();
        var node = JsonNode.Parse(OdmpJson.Serialize(TestMessages.Deleted(2)))!;

        node["payload"]!["match_id"] = "match-12";
        AssertReject(PostNode(receiver, node), "invalid_message");

        node["payload"]!["match_id"] = TestMessages.MatchId;
        node["payload"]!["revision"] = 0;
        AssertReject(PostNode(receiver, node), "invalid_message");

        node["payload"]!["revision"] = 2;
        node["protocol"] = "odmp/2";
        AssertReject(PostNode(receiver, node), "unsupported_version");
    }

    // --- Capabilities and other requests ---

    [Fact]
    public void The_capabilities_are_served_with_a_token_as_the_document_of_the_protocol()
    {
        var receiver = New();

        var response = receiver.Handle(ReceiverRequest.Get(Token, "/v1/capabilities"));

        Assert.Equal(200, response.Status);
        var read = OdmpJson.Read<CapabilitiesDto>(response.Body!);
        Assert.True(read.IsSuccess, $"{read.Error}");
        Assert.Contains("odmp/1", read.Value.Protocol);
        Assert.Equal(OdmpJson.Serialize(receiver.Capabilities), response.Body);
        AssertReject(receiver.Handle(ReceiverRequest.Get(null, "/v1/capabilities")), "unauthorized", 401);
        AssertReject(receiver.Handle(ReceiverRequest.Get("wrong", "/v1/capabilities")), "unauthorized", 401);
    }

    [Fact]
    public void Changed_capabilities_are_served_and_enforced()
    {
        var receiver = New();
        receiver.Capabilities = receiver.Capabilities with { DetailLevels = ["result"], Resources = null };

        var served = OdmpJson.Read<CapabilitiesDto>(receiver.Handle(ReceiverRequest.Get(Token, "/v1/capabilities")).Body!);

        Assert.Equal<string>(["result"], served.Value!.DetailLevels);
        Assert.Null(served.Value!.Resources);
        AssertReject(Post(receiver, TestMessages.Completed()), "unsupported_capability");
    }

    [Fact]
    public void The_default_capabilities_accept_a_normal_match()
    {
        var capabilities = FakeReceiver.DefaultCapabilities();

        Assert.Contains("odmp/1", capabilities.Protocol);
        Assert.Equal(5, capabilities.MessageTypes.Count);
        Assert.Equal<string>(["result", "visits", "throws"], capabilities.DetailLevels);
        Assert.Null(capabilities.Rules.StartScores);
        Assert.True(capabilities.Rules.Handicap);
        Assert.Equal(1048576, capabilities.Limits.MaxMessageBytes);
        Assert.Null(capabilities.Limits.MaxAgeDays);
    }

    [Fact]
    public void A_wrong_method_or_an_unknown_path_is_a_setup_fault_without_a_reject()
    {
        var receiver = New();

        Assert.Equal(405, receiver.Handle(ReceiverRequest.Get(Token, "/v1/messages")).Status);
        Assert.Equal(405, receiver.Handle(new ReceiverRequest("POST", "/v1/capabilities", "Bearer secret", [])).Status);
        Assert.Equal(404, receiver.Handle(ReceiverRequest.Get(Token, "/v2/messages")).Status);
        Assert.Equal(404, receiver.Handle(ReceiverRequest.Get(Token, "/")).Status);
        Assert.Equal(404, receiver.Handle(new ReceiverRequest("POST", "/v1/unknown", "Bearer secret", [])).Status);
    }

    [Fact]
    public void The_rate_limit_applies_to_reading_as_well()
    {
        var receiver = New(r => r.RateLimit = new RateLimit(1, TimeSpan.FromMinutes(1)));

        Assert.Equal(200, receiver.Handle(ReceiverRequest.Get(Token, "/v1/capabilities")).Status);
        AssertReject(receiver.Handle(ReceiverRequest.Get(Token, "/v1/capabilities")), "rate_limited", 429);
    }

    // --- Fault injection ---

    [Fact]
    public void A_lost_response_leaves_the_message_applied_and_the_retry_stale()
    {
        var receiver = New();
        receiver.Inject(Fault.LoseResponse());

        var lost = Post(receiver, TestMessages.Completed(1));

        Assert.True(lost.Lost);
        Assert.Null(lost.Body);
        Assert.Equal(1, receiver.Find("acc", TestMessages.MatchId)!.Revision);
        AssertAck(Post(receiver, TestMessages.Completed(1)), true, 1);
    }

    [Fact]
    public void A_lost_request_never_reaches_the_receiver()
    {
        var receiver = New();
        receiver.Inject(Fault.LoseRequest());

        var lost = Post(receiver, TestMessages.Completed(1));

        Assert.True(lost.Lost);
        Assert.Null(receiver.Find("acc", TestMessages.MatchId));
        AssertAck(Post(receiver, TestMessages.Completed(1)), false, 1);
    }

    [Fact]
    public void A_server_error_is_answered_without_a_body_and_applies_nothing()
    {
        var receiver = New();
        receiver.Inject(Fault.ServerError(503));
        receiver.Inject(Fault.ServerError());

        var first = Post(receiver, TestMessages.Completed(1));
        var second = Post(receiver, TestMessages.Completed(1));

        Assert.Equal(503, first.Status);
        Assert.Equal(500, second.Status);
        Assert.Null(first.Body);
        Assert.False(first.Lost);
        Assert.Empty(receiver.Applied);
        AssertAck(Post(receiver, TestMessages.Completed(1)), false, 1);
    }

    [Fact]
    public void A_delayed_answer_is_complete_but_carries_its_delay()
    {
        var receiver = New();
        receiver.Inject(Fault.Delay(TimeSpan.FromSeconds(20)));

        var delayed = Post(receiver, TestMessages.Completed(1));

        AssertAck(delayed, false, 1);
        Assert.Equal(TimeSpan.FromSeconds(20), delayed.Delay);
        Assert.Equal(TimeSpan.Zero, Post(receiver, TestMessages.Completed(2)).Delay);
    }

    [Fact]
    public void An_arbitrary_answer_can_be_forced()
    {
        var receiver = New();
        receiver.Inject(Fault.Respond(400, "bad request"));
        receiver.Inject(Fault.Respond(200, "this is neither an ack nor a reject"));

        var setupFault = Post(receiver, TestMessages.Completed(1));
        var garbage = Post(receiver, TestMessages.Completed(1));

        Assert.Equal(400, setupFault.Status);
        Assert.Equal("bad request", setupFault.Body);
        Assert.Equal(200, garbage.Status);
        Assert.Equal("this is neither an ack nor a reject", garbage.Body);
        Assert.Empty(receiver.Applied);
    }

    [Fact]
    public void Faults_are_used_in_the_order_they_were_injected_and_for_the_number_of_times_given()
    {
        var receiver = New();
        receiver.Inject(Fault.ServerError(502), times: 2);
        receiver.Inject(Fault.LoseResponse());

        Assert.Equal(502, Post(receiver, TestMessages.Completed(1)).Status);
        Assert.Equal(502, Post(receiver, TestMessages.Completed(1)).Status);
        Assert.True(Post(receiver, TestMessages.Completed(1)).Lost);
        AssertAck(Post(receiver, TestMessages.Completed(1)), true, 1);
    }

    [Fact]
    public void A_fault_can_be_limited_to_requests_of_one_kind()
    {
        var receiver = New();
        receiver.Inject(Fault.ServerError(500), when: request => request.Method == "GET");

        Assert.Equal(200, Post(receiver, TestMessages.Completed(1)).Status);
        Assert.Equal(500, receiver.Handle(ReceiverRequest.Get(Token, "/v1/capabilities")).Status);
        Assert.Equal(200, receiver.Handle(ReceiverRequest.Get(Token, "/v1/capabilities")).Status);
    }

    // --- The test vectors ---

    // The ODMP examples: ODMP_EXAMPLES, else an odmp/examples folder next to this repository (or any folder above it).
    private static string? ExamplesRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("ODMP_EXAMPLES");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && Directory.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "odmp", "examples");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private sealed class ExampleTheoryAttribute : TheoryAttribute
    {
        public ExampleTheoryAttribute()
        {
            if (ExamplesRoot() is null)
            {
                Skip = "ODMP test vectors not found (set ODMP_EXAMPLES or clone the specification next to this repository).";
            }
        }
    }

    public static IEnumerable<object[]> VectorFiles()
    {
        var root = ExamplesRoot() ?? throw new DirectoryNotFoundException("ODMP examples");
        foreach (var folder in new[] { "valid", "accepted", "invalid" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, folder), "*.json").Order(StringComparer.Ordinal))
            {
                yield return [$"{folder}/{Path.GetFileName(file)}"];
            }
        }
    }

    [Fact]
    public void A_removed_player_is_no_longer_listed_and_the_others_stay()
    {
        var receiver = New(r =>
        {
            r.AddPlayer("acc", "Lena Walker", "p-1");
            r.AddPlayer("acc", "Sam Spade", "p-2");
            r.AddPlayer("acc2", "Sam Spade", "p-3");
        });

        receiver.RemovePlayer("acc", "sam  spade");

        var page = JsonNode.Parse(receiver.Handle(ReceiverRequest.Get(Token, "/v1/players")).Body!)!;
        Assert.Equal<string>(["Lena Walker"], [.. page["players"]!.AsArray().Select(n => (string)n!["name"]!)]);
        Assert.Equal(1, receiver.RemovePlayer("acc2", "Sam Spade"));
    }

    [ExampleTheory]
    [MemberData(nameof(VectorFiles))]
    public void A_receiver_answers_every_test_vector_as_the_protocol_demands(string vector)
    {
        var bytes = File.ReadAllBytes(Path.Combine(ExamplesRoot()!, vector));
        var clock = new ManualClock { Now = new DateTimeOffset(2026, 11, 14, 9, 0, 0, TimeSpan.Zero) };
        var receiver = New(clock: clock);

        var response = receiver.Handle(ReceiverRequest.Post(Token, bytes));

        if (vector.StartsWith("invalid/", StringComparison.Ordinal))
        {
            var expected = (string?)JsonNode.Parse(bytes)!["_expect"]!["code"];
            AssertReject(response, expected!);
        }
        else
        {
            Assert.Equal(200, response.Status);
            if ((string?)JsonNode.Parse(bytes)!["type"] == "player.create")
            {
                Assert.Equal("player.ack", (string?)Answer(response)["type"]);
                Assert.True((bool?)Answer(response)["payload"]!["created"]);
                return;
            }

            Assert.Equal("ack", (string?)Answer(response)["type"]);
            Assert.False((bool?)Answer(response)["payload"]!["stale"]);
        }
    }
}
