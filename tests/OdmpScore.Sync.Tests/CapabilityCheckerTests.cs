using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public class CapabilityCheckerTests
{
    private static CapabilitiesDto Caps(Func<CapabilitiesDto, CapabilitiesDto>? edit = null)
    {
        var caps = FakeReceiver.DefaultCapabilities();
        return edit is null ? caps : edit(caps);
    }

    private static CapabilitiesDto WithRules(Func<RuleCapabilitiesDto, RuleCapabilitiesDto> edit) =>
        Caps(c => c with { Rules = edit(c.Rules) });

    private static Side[] Two() => [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!];

    private static GameRules Rules(
        int startScore = 501,
        InRule inRule = InRule.Straight,
        OutRule outRule = OutRule.Double,
        BullRule bull = BullRule.TwentyFiveFifty,
        int? setsToWin = null,
        int? maxLegs = null,
        int? maxRounds = null) =>
        GameRules.FromBestOf(3, startScore: startScore, inRule: inRule, outRule: outRule, bull: bull, maxLegs: maxLegs, setsToWin: setsToWin, maxRounds: maxRounds).Value!;

    private static string[] Members(CapabilitiesDto caps, GameRules rules, params Side[] sides) =>
        [.. CapabilityChecker.CheckSetup(caps, rules, sides.Length == 0 ? Two() : sides).Select(v => v.Member)];

    // --- A setup that fits ---

    [Fact]
    public void A_normal_setup_fits_the_default_capabilities()
    {
        Assert.Empty(CapabilityChecker.CheckSetup(Caps(), Rules(), Two()));
        Assert.Empty(CapabilityChecker.CheckSetup(Caps(), Rules(setsToWin: 2, maxLegs: 5, maxRounds: 12), Two()));
    }

    // --- Rules ---

    [Fact]
    public void A_value_of_in_out_or_bull_the_receiver_does_not_list_is_a_violation()
    {
        Assert.Equal<string>(["game.in"], Members(WithRules(r => r with { In = ["double"] }), Rules()));
        Assert.Equal<string>(["game.out"], Members(WithRules(r => r with { Out = ["straight"] }), Rules()));
        Assert.Equal<string>(["game.bull"], Members(WithRules(r => r with { Bull = ["50_50"] }), Rules()));
        Assert.Empty(Members(WithRules(r => r with { In = ["master"] }), Rules(inRule: InRule.Master)));
    }

    [Fact]
    public void Every_violation_has_a_code_a_member_and_a_message()
    {
        var violations = CapabilityChecker.CheckSetup(WithRules(r => r with { Out = ["straight"] }), Rules(), Two());

        var violation = Assert.Single(violations);
        Assert.Equal(OdmpErrorCodes.UnsupportedRules, violation.Code);
        Assert.Equal("game.out", violation.Member);
        Assert.False(string.IsNullOrWhiteSpace(violation.Message));
    }

    [Fact]
    public void Start_scores_must_be_listed_or_any_if_the_list_is_null()
    {
        var listed = WithRules(r => r with { StartScores = [301, 501] });

        Assert.Empty(Members(listed, Rules(501)));
        Assert.Equal<string>(["game.start_score"], Members(listed, Rules(701)));
        Assert.Empty(Members(Caps(), Rules(9999)));
        Assert.Empty(Members(Caps(), Rules(2)));
    }

    [Fact]
    public void Sets_leg_limits_and_round_limits_need_their_capability()
    {
        Assert.Equal<string>(["game.sets_to_win"], Members(WithRules(r => r with { Sets = false }), Rules(setsToWin: 2)));
        Assert.Equal<string>(["game.max_legs"], Members(WithRules(r => r with { MaxLegs = false }), Rules(maxLegs: 5)));
        Assert.Equal<string>(["game.max_rounds"], Members(WithRules(r => r with { MaxRounds = false }), Rules(maxRounds: 10)));
        Assert.Empty(Members(WithRules(r => r with { Sets = false, MaxLegs = false, MaxRounds = false }), Rules()));
    }

    [Fact]
    public void Several_violations_are_all_reported()
    {
        var caps = WithRules(r => r with { In = ["double"], Sets = false });

        var members = Members(caps, Rules(setsToWin: 2));

        Assert.Equal<string>(["game.in", "game.sets_to_win"], members);
    }

    // --- Sides ---

    [Fact]
    public void The_number_of_sides_must_be_within_the_limits()
    {
        var three = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!, Side.Human("Sam Spade").Value! };

        Assert.Equal<string>(["sides"], Members(Caps(c => c with { Sides = new CountRangeDto(2) }), Rules(), three));
        Assert.Equal<string>(["sides"], Members(Caps(c => c with { Sides = new CountRangeDto(3, 3) }), Rules()));
        Assert.Empty(Members(Caps(c => c with { Sides = new CountRangeDto(3, 3) }), Rules(), three));
        Assert.Empty(Members(Caps(c => c with { Sides = new CountRangeDto(2) }), Rules()));
    }

    [Fact]
    public void A_side_has_one_player_and_the_receiver_must_take_one()
    {
        Assert.Empty(Members(Caps(c => c with { PlayersPerSide = new CountRangeDto(1) }), Rules()));
        Assert.Equal<string>(["sides[0].players", "sides[1].players"], Members(Caps(c => c with { PlayersPerSide = new CountRangeDto(3, 2) }), Rules()));
    }

    [Fact]
    public void A_handicap_needs_the_capability_and_a_listed_start_score()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith", startScore: 401).Value! };

        Assert.Empty(Members(Caps(), Rules(), sides));
        Assert.Equal<string>(["sides[1].start_score"], Members(WithRules(r => r with { Handicap = false }), Rules(), sides));
        Assert.Equal<string>(["sides[1].start_score"], Members(WithRules(r => r with { StartScores = [501] }), Rules(), sides));
        Assert.Empty(Members(WithRules(r => r with { Handicap = false }), Rules(), Two()));

        // A "handicap" equal to the start score of the game is no handicap and is not sent.
        var same = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith", startScore: 501).Value! };
        Assert.Empty(Members(WithRules(r => r with { Handicap = false }), Rules(501), same));
    }

    // --- Detail level, types, protocol ---

    [Fact]
    public void The_detail_level_is_visits_if_listed_otherwise_result()
    {
        Assert.Equal("visits", CapabilityChecker.ChooseDetailLevel(Caps()));
        Assert.Equal("visits", CapabilityChecker.ChooseDetailLevel(Caps(c => c with { DetailLevels = ["result", "visits"] })));
        Assert.Equal("result", CapabilityChecker.ChooseDetailLevel(Caps(c => c with { DetailLevels = ["result"] })));
        Assert.Equal("result", CapabilityChecker.ChooseDetailLevel(Caps(c => c with { DetailLevels = ["throws", "result"] })));
        Assert.Null(CapabilityChecker.ChooseDetailLevel(Caps(c => c with { DetailLevels = ["throws"] })));
        Assert.Null(CapabilityChecker.ChooseDetailLevel(Caps(c => c with { DetailLevels = [] })));
    }

    [Fact]
    public void The_protocol_and_the_message_types_must_be_listed()
    {
        Assert.True(CapabilityChecker.SupportsProtocol(Caps()));
        Assert.False(CapabilityChecker.SupportsProtocol(Caps(c => c with { Protocol = ["odmp/2"] })));
        Assert.False(CapabilityChecker.SupportsProtocol(Caps(c => c with { Protocol = [] })));

        var noCorrection = Caps(c => c with { MessageTypes = ["match.updated", "match.completed", "match.deleted"] });
        Assert.True(CapabilityChecker.SupportsType(noCorrection, OdmpTypes.MatchCompleted));
        Assert.False(CapabilityChecker.SupportsType(noCorrection, OdmpTypes.MatchCorrected));
        Assert.False(CapabilityChecker.SupportsType(noCorrection, "match.started"));
    }

    // --- A built message ---

    [Fact]
    public void A_message_that_fits_has_no_violation()
    {
        Assert.Empty(CapabilityChecker.CheckMessage(Caps(), TestMessages.Completed()));
    }

    [Fact]
    public void A_message_of_an_unlisted_type_or_detail_level_is_an_unsupported_capability()
    {
        var onlyResult = Caps(c => c with { DetailLevels = ["result"] });
        var noCorrected = Caps(c => c with { MessageTypes = ["match.updated", "match.completed", "match.deleted"] });

        var detail = Assert.Single(CapabilityChecker.CheckMessage(onlyResult, TestMessages.Completed()));
        Assert.Equal(OdmpErrorCodes.UnsupportedCapability, detail.Code);
        Assert.Equal("payload.detail_level", detail.Member);

        var type = Assert.Single(CapabilityChecker.CheckMessage(noCorrected, TestMessages.Completed(type: OdmpTypes.MatchCorrected)));
        Assert.Equal(OdmpErrorCodes.UnsupportedCapability, type.Code);
        Assert.Equal("type", type.Member);
    }

    [Fact]
    public void A_deletion_is_checked_against_the_type_only()
    {
        var noDeletion = Caps(c => c with { MessageTypes = ["match.updated", "match.completed"] });

        Assert.Empty(CapabilityChecker.CheckDeletion(Caps(), TestMessages.Deleted(2)));
        var violation = Assert.Single(CapabilityChecker.CheckDeletion(noDeletion, TestMessages.Deleted(2)));
        Assert.Equal("type", violation.Member);
    }

    // --- The sender and the receiver read the capabilities the same way ---

    private static IEnumerable<(string Name, CapabilitiesDto Caps)> CapabilityVariants()
    {
        yield return ("default", Caps());
        yield return ("only result", Caps(c => c with { DetailLevels = ["result"] }));
        yield return ("only visits", Caps(c => c with { DetailLevels = ["visits"] }));
        yield return ("no correction", Caps(c => c with { MessageTypes = ["match.updated", "match.completed", "match.deleted"] }));
        yield return ("exactly three sides", Caps(c => c with { Sides = new CountRangeDto(3, 3) }));
        yield return ("at most two sides", Caps(c => c with { Sides = new CountRangeDto(2) }));
        yield return ("one player per side", Caps(c => c with { PlayersPerSide = new CountRangeDto(1) }));
        yield return ("in double only", WithRules(r => r with { In = ["double"] }));
        yield return ("out straight only", WithRules(r => r with { Out = ["straight"] }));
        yield return ("bull 50_50 only", WithRules(r => r with { Bull = ["50_50"] }));
        yield return ("start scores 301", WithRules(r => r with { StartScores = [301] }));
        yield return ("start scores 101", WithRules(r => r with { StartScores = [101] }));
        yield return ("no sets", WithRules(r => r with { Sets = false }));
        yield return ("no leg limit", WithRules(r => r with { MaxLegs = false }));
        yield return ("no round limit", WithRules(r => r with { MaxRounds = false }));
        yield return ("no handicap", WithRules(r => r with { Handicap = false }));
    }

    private static IEnumerable<(string Name, Envelope<MatchDto> Message)> MessageVariants()
    {
        yield return ("completed, visits", TestMessages.Completed());
        yield return ("completed, result", TestMessages.Completed(detail: MatchDetail.Result));
        yield return ("updated", TestMessages.Updated());
        yield return ("corrected", TestMessages.Completed(type: OdmpTypes.MatchCorrected));
        yield return ("three sides", TestMessages.Completed(sides: 3));
        yield return ("in master", Edit(m => m with { Game = m.Game with { In = "master" } }));
        yield return ("out straight", Edit(m => m with { Game = m.Game with { Out = "straight" } }));
        yield return ("bull 50_50", Edit(m => m with { Game = m.Game with { Bull = "50_50" } }));
        yield return ("start score 301", EditResult(m => m with { Game = m.Game with { StartScore = 301 } }));
        yield return ("sets", Edit(m => m with { Game = m.Game with { SetsToWin = 2 } }));
        yield return ("leg limit", Edit(m => m with { Game = m.Game with { MaxLegs = 3 } }));
        yield return ("round limit", Edit(m => m with { Game = m.Game with { MaxRounds = 10 } }));
        yield return ("handicap", EditResult(m => m with { Sides = [m.Sides[0], m.Sides[1] with { StartScore = 81 }] }));
        yield return ("two players", Edit(m => m with { Sides = [m.Sides[0] with { Players = [new PlayerDto("Jane Doe"), new PlayerDto("Sam Spade")] }, m.Sides[1]] }));
    }

    // At result level the receiver does not replay visits, so a changed start score stays consistent.
    private static Envelope<MatchDto> EditResult(Func<MatchDto, MatchDto> edit)
    {
        var message = TestMessages.Completed(detail: MatchDetail.Result);
        return message with { Payload = edit(message.Payload) };
    }

    private static Envelope<MatchDto> Edit(Func<MatchDto, MatchDto> edit)
    {
        var message = TestMessages.Completed();
        return message with { Payload = edit(message.Payload) };
    }

    [Fact]
    public void The_checker_agrees_with_what_a_receiver_accepts_for_every_combination()
    {
        var disagreements = new List<string>();
        var combinations = 0;

        foreach (var (capsName, caps) in CapabilityVariants())
        {
            foreach (var (messageName, message) in MessageVariants())
            {
                var receiver = new FakeReceiver(new ManualClock());
                receiver.AddToken("t", "acc");
                receiver.Capabilities = caps;

                var response = receiver.Handle(ReceiverRequest.Post("t", TestMessages.Bytes(message)));
                var accepted = response.Body!.Contains("\"type\":\"ack\"", StringComparison.Ordinal);
                var fits = CapabilityChecker.CheckMessage(caps, message).Count == 0;
                combinations++;

                if (accepted != fits)
                {
                    disagreements.Add($"{capsName} / {messageName}: receiver {(accepted ? "accepts" : "refuses")}, checker {(fits ? "accepts" : "refuses")}");
                }
            }
        }

        Assert.True(combinations >= 200, $"{combinations} combinations");
        Assert.True(disagreements.Count == 0, string.Join("\n", disagreements));
    }

    [Fact]
    public void The_checker_agrees_with_the_receiver_on_the_code_of_the_first_violation()
    {
        var wrong = new List<string>();
        foreach (var (capsName, caps) in CapabilityVariants())
        {
            foreach (var (messageName, message) in MessageVariants())
            {
                var receiver = new FakeReceiver(new ManualClock());
                receiver.AddToken("t", "acc");
                receiver.Capabilities = caps;
                var body = receiver.Handle(ReceiverRequest.Post("t", TestMessages.Bytes(message))).Body!;
                if (body.Contains("\"type\":\"ack\"", StringComparison.Ordinal))
                {
                    continue;
                }

                // The receiver names the first of capability, then rules; so must the sender.
                var violations = CapabilityChecker.CheckMessage(caps, message);
                var first = violations.OrderBy(v => v.Code == OdmpErrorCodes.UnsupportedCapability ? 0 : 1).First();
                if (!body.Contains($"\"code\":\"{first.Code}\"", StringComparison.Ordinal))
                {
                    wrong.Add($"{capsName} / {messageName}: checker says {first.Code}, receiver {body}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
