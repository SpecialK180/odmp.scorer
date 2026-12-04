using System.Text.Json.Nodes;

namespace OdmpScore.Odmp.Tests;

public class OdmpValidatorFormatTests
{
    private const string MatchId = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    private static readonly DateTimeOffset Time = new(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1));

    private static Envelope<MatchDto> Valid(Func<MatchDto, MatchDto>? edit = null, string type = OdmpTypes.MatchCompleted)
    {
        var match = new MatchDto(
            MatchId: MatchId,
            Revision: 3,
            PlayedAt: Time,
            DetailLevel: OdmpDetailLevels.Visits,
            Game: new GameDto(501, "straight", "double", "25_50", "best_of", 1, null, null, null),
            Sides:
            [
                new SideDto(1, [new PlayerDto("Jane Doe")]),
                new SideDto(2, [new PlayerDto("John Smith")]),
            ],
            Result: new ResultDto("won", 1, [1, 0], null, null, null),
            EndedAt: Time.AddMinutes(41),
            Legs:
            [
                new LegDto(
                    1,
                    null,
                    1,
                    1,
                    "checkout",
                    [
                        new VisitDto(1, 100, 401, false, 3, new PlayerRefDto("Jane Doe")),
                        new VisitDto(2, 60, 441, false, 3, new PlayerRefDto("John Smith")),
                    ]),
            ]);
        return new Envelope<MatchDto>(
            OdmpProtocol.V1,
            type,
            Time.AddMinutes(41),
            new SourceDto("odmp-score", "1.0.0", "board-4"),
            edit is null ? match : edit(match));
    }

    private static Envelope<DeletionDto> ValidDeletion() => new(
        OdmpProtocol.V1,
        OdmpTypes.MatchDeleted,
        Time,
        new SourceDto("odmp-score", "1.0.0", "board-4"),
        new DeletionDto(MatchId, 4));

    private static void AssertValid(Envelope<MatchDto> message)
    {
        var result = OdmpValidator.ValidateFormat(message);
        Assert.True(result.IsValid, string.Join("; ", result.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")));
        Assert.Empty(result.Issues);
    }

    private static ValidationIssue AssertFirst(Envelope<MatchDto> message, string code, string path)
    {
        var result = OdmpValidator.ValidateFormat(message);
        Assert.False(result.IsValid, $"Expected {code} at {path}, but the message is valid.");
        var first = result.Issues[0];
        Assert.Equal(code, first.Code);
        Assert.Contains(path, first.Path, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(first.Message));
        Assert.Same(first, result.First);
        return first;
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    // --- A valid message ---

    [Fact]
    public void A_valid_message_has_no_issues()
    {
        AssertValid(Valid());
        var result = OdmpValidator.ValidateFormat(Valid());
        Assert.True(result.IsValid);
        Assert.Null(result.First);
    }

    [Fact]
    public void The_three_match_types_are_valid()
    {
        foreach (var type in new[] { OdmpTypes.MatchUpdated, OdmpTypes.MatchCompleted, OdmpTypes.MatchCorrected })
        {
            AssertValid(Valid(type: type));
        }
    }

    // --- Envelope ---

    [Fact]
    public void Another_protocol_version_is_unsupported()
    {
        AssertFirst(Valid() with { Protocol = "odmp/2" }, OdmpErrorCodes.UnsupportedVersion, "protocol");
        AssertFirst(Valid() with { Protocol = "ODMP/1" }, OdmpErrorCodes.UnsupportedVersion, "protocol");
        AssertFirst(Valid() with { Protocol = string.Empty }, OdmpErrorCodes.UnsupportedVersion, "protocol");
    }

    [Fact]
    public void An_unknown_message_type_is_an_unsupported_capability()
    {
        AssertFirst(Valid(type: "match.started"), OdmpErrorCodes.UnsupportedCapability, "type");
        AssertFirst(Valid(type: "ack"), OdmpErrorCodes.UnsupportedCapability, "type");
        AssertFirst(Valid(type: string.Empty), OdmpErrorCodes.UnsupportedCapability, "type");
    }

    [Fact]
    public void A_deletion_type_with_a_match_payload_does_not_fit()
    {
        AssertFirst(Valid(type: OdmpTypes.MatchDeleted), OdmpErrorCodes.InvalidMessage, "type");
    }

    [Fact]
    public void The_source_needs_a_client_and_a_version_of_1_to_200_characters()
    {
        AssertFirst(Valid() with { Source = new SourceDto(string.Empty, "1.0") }, OdmpErrorCodes.InvalidMessage, "source.client");
        AssertFirst(Valid() with { Source = new SourceDto(new string('c', 201), "1.0") }, OdmpErrorCodes.InvalidMessage, "source.client");
        AssertFirst(Valid() with { Source = new SourceDto("client", string.Empty) }, OdmpErrorCodes.InvalidMessage, "source.version");
        AssertFirst(Valid() with { Source = new SourceDto("client", new string('v', 201)) }, OdmpErrorCodes.InvalidMessage, "source.version");

        AssertValid(Valid() with { Source = new SourceDto(new string('c', 200), new string('v', 200)) });
        AssertValid(Valid() with { Source = new SourceDto("c", "v") });
    }

    [Fact]
    public void The_source_length_counts_code_points()
    {
        AssertValid(Valid() with { Source = new SourceDto(Repeat("\U0001F3AF", 200), "1.0") });
        AssertFirst(Valid() with { Source = new SourceDto(Repeat("\U0001F3AF", 201), "1.0") }, OdmpErrorCodes.InvalidMessage, "source.client");
    }

    [Fact]
    public void The_device_is_1_to_40_characters_and_the_system_is_free_text()
    {
        AssertFirst(Valid() with { Source = new SourceDto("c", "1", string.Empty) }, OdmpErrorCodes.InvalidMessage, "source.device");
        AssertFirst(Valid() with { Source = new SourceDto("c", "1", new string('d', 41)) }, OdmpErrorCodes.InvalidMessage, "source.device");
        AssertValid(Valid() with { Source = new SourceDto("c", "1", new string('d', 40)) });
        AssertValid(Valid() with { Source = new SourceDto("c", "1", null, new string('s', 1000)) });
        AssertValid(Valid() with { Source = new SourceDto("c", "1", null, string.Empty) });
    }

    [Theory]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\u0000b")]
    [InlineData("a\u001Fb")]
    [InlineData("a\u007Fb")]
    public void Control_characters_are_refused_in_the_source(string text)
    {
        AssertFirst(Valid() with { Source = new SourceDto(text, "1") }, OdmpErrorCodes.InvalidMessage, "source.client");
        AssertFirst(Valid() with { Source = new SourceDto("c", text) }, OdmpErrorCodes.InvalidMessage, "source.version");
        AssertFirst(Valid() with { Source = new SourceDto("c", "1", text) }, OdmpErrorCodes.InvalidMessage, "source.device");
        AssertFirst(Valid() with { Source = new SourceDto("c", "1", null, text) }, OdmpErrorCodes.InvalidMessage, "source.system");
    }

    // --- Identity of the match ---

    [Theory]
    [InlineData("match-12")]
    [InlineData("")]
    [InlineData("6f1d2c9a3b7e4a4c9e217d0b8f3a6c55")]                  // no hyphens
    [InlineData("{6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55}")]
    [InlineData(" 6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c5")]               // too short
    [InlineData("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c555")]             // too long
    [InlineData("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c5g")]              // not hex
    [InlineData("6f1d2c9a-3b7e-0a4c-9e21-7d0b8f3a6c55")]              // version 0
    [InlineData("6f1d2c9a-3b7e-9a4c-9e21-7d0b8f3a6c55")]              // version 9
    [InlineData("6F1D2C9A-3B7E-4A4C-9E21-7D0B8F3A6C55")]              // uppercase
    [InlineData("6f1d2c9a-3b7e-4a4c-7e21-7d0b8f3a6c55")]              // variant 7
    [InlineData("6f1d2c9a-3b7e-4a4c-ce21-7d0b8f3a6c55")]              // variant c
    public void A_match_id_must_be_a_lowercase_uuid_of_version_1_to_8(string id)
    {
        AssertFirst(Valid(m => m with { MatchId = id }), OdmpErrorCodes.InvalidMessage, "payload.match_id");
    }

    [Theory]
    [InlineData("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-1a4c-9e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-7a4c-9e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-5a4c-9e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-4a4c-8e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-4a4c-ae21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-4a4c-be21-7d0b8f3a6c55")]
    public void Lowercase_uuids_of_version_1_to_8_with_the_rfc_variant_are_accepted(string id)
    {
        AssertValid(Valid(m => m with { MatchId = id }));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(9007199254740992L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void A_revision_is_1_to_two_to_the_53_minus_one(long revision)
    {
        AssertFirst(Valid(m => m with { Revision = revision }), OdmpErrorCodes.InvalidMessage, "payload.revision");
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(2L)]
    [InlineData(9007199254740991L)]
    public void Revisions_within_the_range_are_accepted(long revision)
    {
        AssertValid(Valid(m => m with { Revision = revision }));
    }

    // --- Optional text members ---

    [Fact]
    public void Event_match_number_and_fixture_id_have_their_length_limits()
    {
        AssertFirst(Valid(m => m with { Event = string.Empty }), OdmpErrorCodes.InvalidMessage, "payload.event");
        AssertFirst(Valid(m => m with { Event = new string('e', 501) }), OdmpErrorCodes.InvalidMessage, "payload.event");
        AssertFirst(Valid(m => m with { MatchNumber = string.Empty }), OdmpErrorCodes.InvalidMessage, "payload.match_number");
        AssertFirst(Valid(m => m with { MatchNumber = new string('n', 41) }), OdmpErrorCodes.InvalidMessage, "payload.match_number");
        AssertFirst(Valid(m => m with { FixtureId = string.Empty }), OdmpErrorCodes.InvalidMessage, "payload.fixture_id");
        AssertFirst(Valid(m => m with { FixtureId = new string('f', 101) }), OdmpErrorCodes.InvalidMessage, "payload.fixture_id");

        AssertValid(Valid(m => m with { Event = new string('e', 500), MatchNumber = new string('n', 40), FixtureId = new string('f', 100) }));
        AssertValid(Valid(m => m with { Event = Repeat("\U0001F3AF", 500) }));
        AssertFirst(Valid(m => m with { Event = Repeat("\U0001F3AF", 501) }), OdmpErrorCodes.InvalidMessage, "payload.event");
    }

    [Fact]
    public void Control_characters_are_refused_in_the_optional_text_members()
    {
        AssertFirst(Valid(m => m with { Event = "a\tb" }), OdmpErrorCodes.InvalidMessage, "payload.event");
        AssertFirst(Valid(m => m with { MatchNumber = "1\n" }), OdmpErrorCodes.InvalidMessage, "payload.match_number");
        AssertFirst(Valid(m => m with { FixtureId = "fx\u007F" }), OdmpErrorCodes.InvalidMessage, "payload.fixture_id");
    }

    // --- Detail level and the legs it needs ---

    [Fact]
    public void An_unknown_detail_level_is_an_unsupported_capability()
    {
        AssertFirst(Valid(m => m with { DetailLevel = "stats" }), OdmpErrorCodes.UnsupportedCapability, "payload.detail_level");
        AssertFirst(Valid(m => m with { DetailLevel = "Visits" }), OdmpErrorCodes.UnsupportedCapability, "payload.detail_level");
        AssertFirst(Valid(m => m with { DetailLevel = string.Empty }), OdmpErrorCodes.UnsupportedCapability, "payload.detail_level");
    }

    [Fact]
    public void The_result_level_needs_no_legs()
    {
        AssertValid(Valid(m => m with { DetailLevel = OdmpDetailLevels.Result, Legs = null }));
        AssertValid(Valid(m => m with { DetailLevel = OdmpDetailLevels.Result }));
    }

    [Fact]
    public void The_visits_and_throws_levels_need_legs_which_may_be_empty()
    {
        AssertFirst(Valid(m => m with { DetailLevel = OdmpDetailLevels.Visits, Legs = null }), OdmpErrorCodes.InvalidMessage, "payload.legs");
        AssertFirst(Valid(m => m with { DetailLevel = OdmpDetailLevels.Throws, Legs = null }), OdmpErrorCodes.InvalidMessage, "payload.legs");
        AssertValid(Valid(m => m with { DetailLevel = OdmpDetailLevels.Visits, Legs = [] }));
    }

    [Fact]
    public void At_the_throws_level_every_visit_carries_its_darts()
    {
        var withDarts = Valid(m => m with
        {
            DetailLevel = OdmpDetailLevels.Throws,
            Legs =
            [
                new LegDto(1, null, 1, null, null,
                [
                    new VisitDto(1, 60, 441, false, 3, Darts: [new DartDto(20), new DartDto(20), new DartDto(20)]),
                ]),
            ],
        });
        AssertValid(withDarts);

        var without = Valid(m => m with
        {
            DetailLevel = OdmpDetailLevels.Throws,
            Legs = [new LegDto(1, null, 1, null, null, [new VisitDto(1, 60, 441, false, 3)])],
        });
        AssertFirst(without, OdmpErrorCodes.InvalidMessage, "darts");
    }

    // --- Game rules ---

    private static Envelope<MatchDto> WithGame(Func<GameDto, GameDto> edit) => Valid(m => m with { Game = edit(m.Game) });

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-501)]
    [InlineData(10000)]
    public void A_start_score_outside_2_to_9999_is_an_unsupported_rule(int startScore)
    {
        AssertFirst(WithGame(g => g with { StartScore = startScore }), OdmpErrorCodes.UnsupportedRules, "payload.game.start_score");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(301)]
    [InlineData(9999)]
    public void Start_scores_from_2_to_9999_are_accepted(int startScore)
    {
        AssertValid(WithGame(g => g with { StartScore = startScore }));
    }

    [Fact]
    public void Unknown_in_out_bull_and_format_values_are_unsupported_rules()
    {
        AssertFirst(WithGame(g => g with { In = "triple" }), OdmpErrorCodes.UnsupportedRules, "payload.game.in");
        AssertFirst(WithGame(g => g with { In = "Straight" }), OdmpErrorCodes.UnsupportedRules, "payload.game.in");
        AssertFirst(WithGame(g => g with { Out = "treble" }), OdmpErrorCodes.UnsupportedRules, "payload.game.out");
        AssertFirst(WithGame(g => g with { Bull = "30_50" }), OdmpErrorCodes.UnsupportedRules, "payload.game.bull");
        AssertFirst(WithGame(g => g with { Format = "best-of" }), OdmpErrorCodes.UnsupportedRules, "payload.game.format");
    }

    [Fact]
    public void All_documented_rule_values_are_accepted()
    {
        foreach (var inRule in new[] { "straight", "double", "master" })
        {
            AssertValid(WithGame(g => g with { In = inRule, Out = inRule }));
        }

        foreach (var bull in new[] { "25_50", "50_50" })
        {
            AssertValid(WithGame(g => g with { Bull = bull }));
        }

        foreach (var format in new[] { "best_of", "first_to" })
        {
            AssertValid(WithGame(g => g with { Format = format }));
        }
    }

    [Fact]
    public void The_numbers_of_the_format_are_at_least_one_when_set()
    {
        AssertFirst(WithGame(g => g with { LegsToWin = 0 }), OdmpErrorCodes.UnsupportedRules, "payload.game.legs_to_win");
        AssertFirst(WithGame(g => g with { MaxLegs = 0 }), OdmpErrorCodes.UnsupportedRules, "payload.game.max_legs");
        AssertFirst(WithGame(g => g with { SetsToWin = 0 }), OdmpErrorCodes.UnsupportedRules, "payload.game.sets_to_win");
        AssertFirst(WithGame(g => g with { MaxRounds = 0 }), OdmpErrorCodes.UnsupportedRules, "payload.game.max_rounds");
        AssertFirst(WithGame(g => g with { MaxRounds = -3 }), OdmpErrorCodes.UnsupportedRules, "payload.game.max_rounds");

        AssertValid(WithGame(g => g with { LegsToWin = 1, MaxLegs = 1, SetsToWin = 1, MaxRounds = 1 }));
        AssertValid(WithGame(g => g with { MaxLegs = null, SetsToWin = null, MaxRounds = null }));
    }

    // --- Sides and players ---

    private static Envelope<MatchDto> WithSides(params SideDto[] sides) => Valid(m => m with { Sides = sides });

    private static SideDto Side(int number, params string[] names) => new(number, names.Select(n => new PlayerDto(n)).ToList());

    [Fact]
    public void A_match_has_two_or_more_sides()
    {
        AssertFirst(WithSides(Side(1, "Jane Doe")), OdmpErrorCodes.InvalidMessage, "payload.sides");
        AssertFirst(WithSides(), OdmpErrorCodes.InvalidMessage, "payload.sides");
        // With three sides the result carries three leg counts.
        AssertValid(Valid(m => m with
        {
            Sides = [Side(1, "Jane Doe"), Side(2, "John Smith"), Side(3, "Sam Spade")],
            Result = m.Result with { Legs = [1, 0, 0] },
        }));
    }

    [Fact]
    public void Sides_are_numbered_from_one_in_array_order()
    {
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(3, "John Smith")), OdmpErrorCodes.InvalidMessage, "payload.sides[1].side");
        AssertFirst(WithSides(Side(0, "Jane Doe"), Side(1, "John Smith")), OdmpErrorCodes.InvalidMessage, "payload.sides[0].side");
        AssertFirst(WithSides(Side(2, "Jane Doe"), Side(1, "John Smith")), OdmpErrorCodes.InvalidMessage, "payload.sides[0].side");
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(1, "John Smith")), OdmpErrorCodes.InvalidMessage, "payload.sides[1].side");
    }

    [Fact]
    public void A_side_needs_at_least_one_player()
    {
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(2)), OdmpErrorCodes.InvalidMessage, "payload.sides[1].players");
        AssertValid(WithSides(Side(1, "Jane Doe", "Sam Spade"), Side(2, "John Smith", "Lena Walker")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("  ")]
    [InlineData(" ")]
    public void A_name_needs_a_character_that_is_not_whitespace(string name)
    {
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(2, name)), OdmpErrorCodes.InvalidMessage, "payload.sides[1].players[0].name");
    }

    [Theory]
    [InlineData("John\tSmith")]
    [InlineData("John\nSmith")]
    [InlineData("Max\u0000Smith")]
    [InlineData("Max\u001FSmith")]
    [InlineData("Max\u007FSmith")]
    public void A_name_has_no_control_characters(string name)
    {
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(2, name)), OdmpErrorCodes.InvalidMessage, "payload.sides[1].players[0].name");
    }

    [Fact]
    public void A_name_has_at_most_80_code_points()
    {
        AssertValid(WithSides(Side(1, "Jane Doe"), Side(2, new string('a', 80))));
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(2, new string('a', 81))), OdmpErrorCodes.InvalidMessage, "players[0].name");
        AssertValid(WithSides(Side(1, "Jane Doe"), Side(2, Repeat("\U0001F3AF", 80))));
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(2, Repeat("\U0001F3AF", 81))), OdmpErrorCodes.InvalidMessage, "players[0].name");
    }

    [Fact]
    public void An_external_id_is_1_to_80_characters_without_control_characters()
    {
        SideDto WithId(string id) => new(2, [new PlayerDto("John Smith", id)]);

        AssertFirst(WithSides(Side(1, "Jane Doe"), WithId(string.Empty)), OdmpErrorCodes.InvalidMessage, "external_id");
        AssertFirst(WithSides(Side(1, "Jane Doe"), WithId(new string('x', 81))), OdmpErrorCodes.InvalidMessage, "external_id");
        AssertFirst(WithSides(Side(1, "Jane Doe"), WithId("p\t1")), OdmpErrorCodes.InvalidMessage, "external_id");
        AssertValid(WithSides(Side(1, "Jane Doe"), WithId(new string('x', 80))));
        AssertValid(WithSides(Side(1, "Jane Doe"), WithId("p-1002")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(10000)]
    public void A_handicap_start_score_outside_2_to_9999_is_an_unsupported_rule(int startScore)
    {
        var sides = WithSides(Side(1, "Jane Doe"), new SideDto(2, [new PlayerDto("John Smith")], startScore));

        AssertFirst(sides, OdmpErrorCodes.UnsupportedRules, "payload.sides[1].start_score");
    }

    [Fact]
    public void A_handicap_start_score_from_2_to_9999_is_accepted()
    {
        AssertValid(WithSides(Side(1, "Jane Doe"), new SideDto(2, [new PlayerDto("John Smith")], 401)));
        AssertValid(WithSides(Side(1, "Jane Doe"), new SideDto(2, [new PlayerDto("John Smith")], 2)));
    }

    [Fact]
    public void Two_players_with_the_same_identity_are_refused()
    {
        // The same name after trimming, collapsing whitespace and case folding.
        AssertFirst(WithSides(Side(1, "Jane Doe"), Side(2, " jane  DOE ")), OdmpErrorCodes.InvalidMessage, "payload.sides[1].players[0]");
        // Also inside one side, and with Unicode normalisation (precomposed vs combining).
        AssertFirst(WithSides(Side(1, "José", "José"), Side(2, "John Smith")), OdmpErrorCodes.InvalidMessage, "payload.sides[0].players[1]");
        AssertFirst(WithSides(Side(1, "Straße"), Side(2, "STRASSE")), OdmpErrorCodes.InvalidMessage, "payload.sides[1].players[0]");
    }

    [Fact]
    public void Players_with_an_external_id_are_identified_by_it_not_by_their_name()
    {
        SideDto Player(int side, string name, string id) => new(side, [new PlayerDto(name, id)]);

        // Two players of the same name are fine if both carry different external ids.
        AssertValid(WithSides(Player(1, "John Smith", "p-1"), Player(2, "John Smith", "p-2")));
        // The same external id twice is the same player.
        AssertFirst(WithSides(Player(1, "Jane Doe", "p-1"), Player(2, "John Smith", "p-1")), OdmpErrorCodes.InvalidMessage, "payload.sides[1].players[0]");
        // External ids are case sensitive.
        AssertValid(WithSides(Player(1, "Jane Doe", "P-1"), Player(2, "John Smith", "p-1")));
    }

    // --- Result ---

    private static Envelope<MatchDto> WithResult(Func<ResultDto, ResultDto> edit) => Valid(m => m with { Result = edit(m.Result) });

    [Fact]
    public void An_unknown_outcome_is_refused()
    {
        AssertFirst(WithResult(r => r with { Outcome = "paused" }), OdmpErrorCodes.InvalidMessage, "payload.result.outcome");
        AssertFirst(WithResult(r => r with { Outcome = "Won" }), OdmpErrorCodes.InvalidMessage, "payload.result.outcome");

        foreach (var outcome in new[] { "in_progress", "won", "drawn", "abandoned" })
        {
            AssertValid(WithResult(r => r with { Outcome = outcome }));
        }
    }

    [Fact]
    public void The_winner_side_is_one_of_the_sides_or_null()
    {
        AssertFirst(WithResult(r => r with { WinnerSide = 0 }), OdmpErrorCodes.InvalidMessage, "payload.result.winner_side");
        AssertFirst(WithResult(r => r with { WinnerSide = 3 }), OdmpErrorCodes.InvalidMessage, "payload.result.winner_side");
        AssertValid(WithResult(r => r with { WinnerSide = 2 }));
        AssertValid(WithResult(r => r with { WinnerSide = null }));
    }

    [Fact]
    public void The_leg_counts_have_one_non_negative_entry_per_side()
    {
        AssertFirst(WithResult(r => r with { Legs = [1] }), OdmpErrorCodes.InvalidMessage, "payload.result.legs");
        AssertFirst(WithResult(r => r with { Legs = [1, 0, 0] }), OdmpErrorCodes.InvalidMessage, "payload.result.legs");
        AssertFirst(WithResult(r => r with { Legs = [1, -1] }), OdmpErrorCodes.InvalidMessage, "payload.result.legs");
    }

    [Fact]
    public void The_set_members_are_all_present_or_all_null()
    {
        var sets = new ResultDto("won", 1, [4, 3], [2, 1], [[2, 1], [0, 2], [2, 0]], [1, 2, 1]);
        AssertValid(WithResult(_ => sets));

        AssertFirst(WithResult(_ => sets with { Sets = null }), OdmpErrorCodes.InvalidMessage, "payload.result");
        AssertFirst(WithResult(_ => sets with { SetScores = null }), OdmpErrorCodes.InvalidMessage, "payload.result");
        AssertFirst(WithResult(_ => sets with { SetWinners = null }), OdmpErrorCodes.InvalidMessage, "payload.result");
        AssertFirst(WithResult(_ => new ResultDto("won", 2, [1, 3], null, null, [1])), OdmpErrorCodes.InvalidMessage, "payload.result");
    }

    [Fact]
    public void The_set_members_have_the_shape_of_the_sides()
    {
        var sets = new ResultDto("won", 1, [4, 3], [2, 1], [[2, 1], [0, 2], [2, 0]], [1, 2, 1]);

        AssertFirst(WithResult(_ => sets with { Sets = [2] }), OdmpErrorCodes.InvalidMessage, "payload.result.sets");
        AssertFirst(WithResult(_ => sets with { Sets = [2, -1] }), OdmpErrorCodes.InvalidMessage, "payload.result.sets");
        AssertFirst(WithResult(_ => sets with { SetScores = [[2, 1, 0]] }), OdmpErrorCodes.InvalidMessage, "payload.result.set_scores[0]");
        AssertFirst(WithResult(_ => sets with { SetScores = [[2, 1], [-1, 2]] }), OdmpErrorCodes.InvalidMessage, "payload.result.set_scores[1]");
        AssertFirst(WithResult(_ => sets with { SetWinners = [3, 2, 1] }), OdmpErrorCodes.InvalidMessage, "payload.result.set_winners[0]");
        AssertFirst(WithResult(_ => sets with { SetWinners = [1, 0, 1] }), OdmpErrorCodes.InvalidMessage, "payload.result.set_winners[1]");
    }

    [Fact]
    public void An_undecided_set_is_a_null_winner()
    {
        AssertValid(WithResult(_ => new ResultDto("in_progress", null, [4, 0], [2, 0], [[2, 0], [2, 0], [0, 0]], [1, 1, null])));
    }

    // --- Legs, visits, darts ---

    private static Envelope<MatchDto> WithLeg(Func<LegDto, LegDto> edit) => Valid(m => m with { Legs = [edit(m.Legs![0])] });

    private static Envelope<MatchDto> WithVisit(Func<VisitDto, VisitDto> edit) =>
        WithLeg(l => l with { Visits = [edit(l.Visits[0]), .. l.Visits.Skip(1)] });

    [Fact]
    public void Leg_and_set_numbers_start_at_one()
    {
        AssertFirst(WithLeg(l => l with { Leg = 0 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].leg");
        AssertFirst(WithLeg(l => l with { Set = 0 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].set");
        AssertValid(WithLeg(l => l with { Set = 1 }));
    }

    [Fact]
    public void The_starter_and_the_winner_of_a_leg_are_sides()
    {
        AssertFirst(WithLeg(l => l with { StarterSide = 0 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].starter_side");
        AssertFirst(WithLeg(l => l with { StarterSide = 3 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].starter_side");
        AssertFirst(WithLeg(l => l with { WinnerSide = 0 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].winner_side");
        AssertFirst(WithLeg(l => l with { WinnerSide = 3 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].winner_side");
        AssertValid(WithLeg(l => l with { WinnerSide = null, EndedBy = null }));
    }

    [Fact]
    public void A_leg_ends_by_checkout_round_limit_abandoned_or_not_at_all()
    {
        AssertFirst(WithLeg(l => l with { EndedBy = "timeout" }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].ended_by");
        AssertFirst(WithLeg(l => l with { EndedBy = "Checkout" }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].ended_by");

        foreach (var endedBy in new[] { "checkout", "round_limit", "abandoned", null })
        {
            AssertValid(WithLeg(l => l with { EndedBy = endedBy }));
        }
    }

    [Fact]
    public void A_visit_belongs_to_one_of_the_sides()
    {
        AssertFirst(WithVisit(v => v with { Side = 0 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].visits[0].side");
        AssertFirst(WithVisit(v => v with { Side = 3 }), OdmpErrorCodes.InvalidMessage, "payload.legs[0].visits[0].side");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(181)]
    [InlineData(1000)]
    public void A_visit_score_is_0_to_180(int score)
    {
        AssertFirst(WithVisit(v => v with { Score = score }), OdmpErrorCodes.InvalidMessage, "visits[0].score");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void The_limits_of_the_visit_score_are_accepted(int score)
    {
        AssertValid(WithVisit(v => v with { Score = score }));
    }

    [Fact]
    public void The_remaining_score_and_the_dart_count_have_their_ranges()
    {
        AssertFirst(WithVisit(v => v with { Remaining = -1 }), OdmpErrorCodes.InvalidMessage, "visits[0].remaining");
        AssertFirst(WithVisit(v => v with { DartsThrown = 0 }), OdmpErrorCodes.InvalidMessage, "visits[0].darts_thrown");
        AssertFirst(WithVisit(v => v with { DartsThrown = 4 }), OdmpErrorCodes.InvalidMessage, "visits[0].darts_thrown");
        AssertValid(WithVisit(v => v with { Remaining = 0, DartsThrown = 1 }));
        AssertValid(WithVisit(v => v with { DartsThrown = 3 }));
    }

    [Fact]
    public void A_visit_player_is_named_by_name_or_external_id()
    {
        AssertFirst(WithVisit(v => v with { Player = new PlayerRefDto() }), OdmpErrorCodes.InvalidMessage, "visits[0].player");
        AssertFirst(WithVisit(v => v with { Player = new PlayerRefDto("  ") }), OdmpErrorCodes.InvalidMessage, "visits[0].player.name");
        AssertFirst(WithVisit(v => v with { Player = new PlayerRefDto("John\tSmith") }), OdmpErrorCodes.InvalidMessage, "visits[0].player.name");
        AssertFirst(WithVisit(v => v with { Player = new PlayerRefDto(new string('a', 81)) }), OdmpErrorCodes.InvalidMessage, "visits[0].player.name");
        AssertFirst(WithVisit(v => v with { Player = new PlayerRefDto(null, string.Empty) }), OdmpErrorCodes.InvalidMessage, "visits[0].player.external_id");
        AssertValid(WithVisit(v => v with { Player = new PlayerRefDto(null, "p-1") }));
        AssertValid(WithVisit(v => v with { Player = new PlayerRefDto("Jane Doe", "p-1") }));
        AssertValid(WithVisit(v => v with { Player = null }));
    }

    [Fact]
    public void A_visit_has_one_to_three_darts()
    {
        AssertFirst(WithVisit(v => v with { Darts = [] }), OdmpErrorCodes.InvalidMessage, "visits[0].darts");
        AssertFirst(WithVisit(v => v with { Darts = [new DartDto(1), new DartDto(1), new DartDto(1), new DartDto(1)] }), OdmpErrorCodes.InvalidMessage, "visits[0].darts");
        AssertValid(WithVisit(v => v with { Darts = [new DartDto(20)] }));
        AssertValid(WithVisit(v => v with { Darts = [new DartDto(20), new DartDto(20), new DartDto(20)] }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(61)]
    [InlineData(180)]
    public void A_dart_scores_0_to_60(int score)
    {
        AssertFirst(WithVisit(v => v with { Darts = [new DartDto(score)] }), OdmpErrorCodes.InvalidMessage, "darts[0].score");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public void The_limits_of_a_dart_score_are_accepted(int score)
    {
        AssertValid(WithVisit(v => v with { Darts = [new DartDto(score)] }));
    }

    [Theory]
    [InlineData("T25")]
    [InlineData("D25")]
    [InlineData("S21")]
    [InlineData("T21")]
    [InlineData("D0")]
    [InlineData("s20")]
    [InlineData("t20")]
    [InlineData("Bullseye")]
    [InlineData("bull")]
    [InlineData("none")]
    [InlineData("")]
    [InlineData("20")]
    [InlineData("S 20")]
    public void An_unknown_sector_is_refused(string sector)
    {
        AssertFirst(WithVisit(v => v with { Darts = [new DartDto(20, sector)] }), OdmpErrorCodes.InvalidMessage, "darts[0].sector");
    }

    [Fact]
    public void All_documented_sectors_are_accepted()
    {
        var sectors = Enumerable.Range(1, 20).SelectMany(n => new[] { $"S{n}", $"D{n}", $"T{n}" }).Concat(["25", "Bull", "None"]);
        foreach (var sector in sectors)
        {
            AssertValid(WithVisit(v => v with { Darts = [new DartDto(20, sector)] }));
        }
    }

    [Fact]
    public void Coordinates_are_two_numbers()
    {
        AssertFirst(WithVisit(v => v with { Darts = [new DartDto(20, null, [1])] }), OdmpErrorCodes.InvalidMessage, "darts[0].coordinates");
        AssertFirst(WithVisit(v => v with { Darts = [new DartDto(20, null, [1, 2, 3])] }), OdmpErrorCodes.InvalidMessage, "darts[0].coordinates");
        AssertFirst(WithVisit(v => v with { Darts = [new DartDto(20, null, [])] }), OdmpErrorCodes.InvalidMessage, "darts[0].coordinates");
        AssertValid(WithVisit(v => v with { Darts = [new DartDto(20, "S20", [3, 130.5])] }));
        AssertValid(WithVisit(v => v with { Darts = [new DartDto(20, "S20", [-12, 0])] }));
    }

    [Fact]
    public void Open_may_be_set_on_a_visit()
    {
        AssertValid(WithVisit(v => v with { Open = true }));
        AssertValid(WithVisit(v => v with { Open = false }));
    }

    // --- Checkout statistics ---

    [Fact]
    public void Checkout_statistics_have_non_negative_counts_and_real_sides()
    {
        AssertValid(Valid(m => m with { CheckoutStats = [new CheckoutStatDto(12, 4, new PlayerRefDto("Jane Doe")), new CheckoutStatDto(9, 2, Side: 2)] }));

        AssertFirst(Valid(m => m with { CheckoutStats = [new CheckoutStatDto(-1, 0, Side: 1)] }), OdmpErrorCodes.InvalidMessage, "checkout_stats[0].checkout_attempts");
        AssertFirst(Valid(m => m with { CheckoutStats = [new CheckoutStatDto(1, -1, Side: 1)] }), OdmpErrorCodes.InvalidMessage, "checkout_stats[0].checkout_hits");
        AssertFirst(Valid(m => m with { CheckoutStats = [new CheckoutStatDto(1, 1, Side: 0)] }), OdmpErrorCodes.InvalidMessage, "checkout_stats[0].side");
        AssertFirst(Valid(m => m with { CheckoutStats = [new CheckoutStatDto(1, 1, Side: 3)] }), OdmpErrorCodes.InvalidMessage, "checkout_stats[0].side");
        AssertFirst(Valid(m => m with { CheckoutStats = [new CheckoutStatDto(1, 1, new PlayerRefDto("John\tSmith"))] }), OdmpErrorCodes.InvalidMessage, "checkout_stats[0].player.name");
    }

    // --- The deletion ---

    [Fact]
    public void A_valid_deletion_has_no_issues()
    {
        var result = OdmpValidator.ValidateFormat(ValidDeletion());

        Assert.True(result.IsValid);
    }

    [Fact]
    public void A_deletion_needs_a_uuid_and_a_revision_and_the_matching_type()
    {
        var badId = OdmpValidator.ValidateFormat(ValidDeletion() with { Payload = new DeletionDto("match-12", 4) });
        Assert.Equal(OdmpErrorCodes.InvalidMessage, badId.First!.Code);
        Assert.Contains("payload.match_id", badId.First.Path, StringComparison.Ordinal);

        var badRevision = OdmpValidator.ValidateFormat(ValidDeletion() with { Payload = new DeletionDto(MatchId, 0) });
        Assert.Equal(OdmpErrorCodes.InvalidMessage, badRevision.First!.Code);
        Assert.Contains("payload.revision", badRevision.First.Path, StringComparison.Ordinal);

        var wrongType = OdmpValidator.ValidateFormat(ValidDeletion() with { Type = OdmpTypes.MatchUpdated });
        Assert.Equal(OdmpErrorCodes.InvalidMessage, wrongType.First!.Code);

        var unknownType = OdmpValidator.ValidateFormat(ValidDeletion() with { Type = "match.removed" });
        Assert.Equal(OdmpErrorCodes.UnsupportedCapability, unknownType.First!.Code);

        var version = OdmpValidator.ValidateFormat(ValidDeletion() with { Protocol = "odmp/9" });
        Assert.Equal(OdmpErrorCodes.UnsupportedVersion, version.First!.Code);
    }

    // --- Several faults: the receiver names the first step that fails ---

    [Fact]
    public void The_issues_follow_the_order_in_which_a_receiver_checks()
    {
        var message = Valid(m => m with
        {
            MatchId = "match-12",
            DetailLevel = "stats",
            Game = m.Game with { StartScore = 1 },
        }) with
        {
            Protocol = "odmp/2",
            Type = "match.started",
            Source = new SourceDto(string.Empty, "1"),
        };

        var codes = OdmpValidator.ValidateFormat(message).Issues.Select(i => i.Code).ToArray();

        Assert.Equal<string>(
            [
                OdmpErrorCodes.UnsupportedVersion,
                OdmpErrorCodes.UnsupportedCapability,
                OdmpErrorCodes.InvalidMessage,
                OdmpErrorCodes.InvalidMessage,
                OdmpErrorCodes.UnsupportedCapability,
                OdmpErrorCodes.UnsupportedRules,
            ],
            codes);
    }

    [Fact]
    public void A_format_fault_comes_before_an_unsupported_rule()
    {
        var message = Valid(m => m with { MatchId = "match-12", Game = m.Game with { In = "triple" } });

        Assert.Equal(OdmpErrorCodes.InvalidMessage, OdmpValidator.ValidateFormat(message).First!.Code);
    }

    [Fact]
    public void Every_issue_has_a_path_and_a_message()
    {
        var message = Valid(m => m with { MatchId = "x", Revision = 0, Game = m.Game with { StartScore = 1 } });

        var result = OdmpValidator.ValidateFormat(message);

        Assert.True(result.Issues.Count >= 3);
        Assert.All(result.Issues, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Path));
            Assert.False(string.IsNullOrWhiteSpace(i.Message));
        });
    }

    // --- The test vectors ---

    public static IEnumerable<object[]> ValidVectors() => ExampleFiles.ValidAndAccepted();

    private static ValidationResult ValidateVector(string json)
    {
        var type = JsonNode.Parse(json)!["type"]!.GetValue<string>();
        if (type == OdmpTypes.MatchDeleted)
        {
            var deletion = OdmpJson.Read<Envelope<DeletionDto>>(json);
            Assert.True(deletion.IsSuccess, $"Error: {deletion.Error}");
            return OdmpValidator.ValidateFormat(deletion.Value);
        }

        var match = OdmpJson.Read<Envelope<MatchDto>>(json);
        Assert.True(match.IsSuccess, $"Error: {match.Error}");
        return OdmpValidator.ValidateFormat(match.Value);
    }

    [ExampleTheory]
    [MemberData(nameof(ValidVectors))]
    public void A_valid_or_accepted_vector_has_no_format_issues(string file)
    {
        var result = ValidateVector(ExampleFiles.Read(file));

        Assert.True(result.IsValid, $"{file}: " + string.Join("; ", result.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")));
    }

    public static IEnumerable<object[]> InvalidVectors() =>
        Directory.GetFiles(Path.Combine(ExampleFiles.Root, "invalid"), "*.json").Order(StringComparer.Ordinal)
            .Select(path => new object[] { "invalid/" + Path.GetFileName(path) });

    // What a receiver answers for a vector as far as the format is concerned: a message that cannot be read is
    // invalid_message, a readable one gets the code of the first issue of the validator, and one without issues
    // passes the format (the consistency rules of the validator judge the rest).
    private static string? FormatCode(string json)
    {
        var type = JsonNode.Parse(json)!["type"]!.GetValue<string>();
        if (type == OdmpTypes.MatchDeleted)
        {
            var deletion = OdmpJson.Read<Envelope<DeletionDto>>(json);
            return deletion.IsSuccess ? OdmpValidator.ValidateFormat(deletion.Value).First?.Code : OdmpErrorCodes.InvalidMessage;
        }

        var match = OdmpJson.Read<Envelope<MatchDto>>(json);
        return match.IsSuccess ? OdmpValidator.ValidateFormat(match.Value).First?.Code : OdmpErrorCodes.InvalidMessage;
    }

    [ExampleTheory]
    [MemberData(nameof(InvalidVectors))]
    public void An_invalid_vector_gets_its_code_or_passes_the_format_when_the_consistency_rules_judge_it(string file)
    {
        var json = ExampleFiles.Read(file);
        var expected = JsonNode.Parse(json)!["_expect"]!["code"]!.GetValue<string>();

        var code = FormatCode(json);

        if (expected == OdmpErrorCodes.InconsistentResult)
        {
            Assert.True(code is null, $"{file} is formally valid, the check reported {code}.");
        }
        else
        {
            Assert.Equal(expected, code);
        }
    }
}
