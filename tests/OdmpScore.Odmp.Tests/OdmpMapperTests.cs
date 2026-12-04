using System.Text.Json.Nodes;
using OdmpScore.Core;
using OdmpScore.Core.Domain;

namespace OdmpScore.Odmp.Tests;

public class OdmpMapperTests
{
    private static readonly DateTimeOffset SentAt = new(2026, 11, 12, 22, 12, 40, TimeSpan.FromHours(1));
    private static readonly SourceInfo Source = new("1.2.3", "board-4");
    private static readonly MatchMetadata NoMetadata = new();

    private static readonly Guid FirstId = new("00000000-0000-4000-8000-000000000001");

    private sealed record Played(MatchSession Session, FakeClock Clock)
    {
        public MatchSnapshot Snapshot => Session.Snapshot;
    }

    private static Played New(GameRules rules, bool changeStarter = true, params Side[] sides)
    {
        if (sides.Length == 0)
        {
            sides = [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!];
        }

        var clock = new FakeClock();
        var session = MatchSession.Create(rules, sides, changeStarter, clock, new SequenceIds()).Value!;
        return new Played(session, clock);
    }

    private static GameRules Rules(int firstTo = 1, int startScore = 101, int? setsToWin = null, int? maxLegs = null, int? maxRounds = null) =>
        GameRules.FromFirstTo(firstTo, startScore: startScore, setsToWin: setsToWin, maxLegs: maxLegs, maxRounds: maxRounds).Value!;

    private static Envelope<MatchDto> Map(
        MatchSnapshot snapshot,
        string? type = null,
        MatchDetail detail = MatchDetail.Visits,
        MatchMetadata? metadata = null,
        long revision = 5) =>
        OdmpMapper.MapMatch(snapshot, detail, metadata ?? NoMetadata, revision, SentAt, Source, type ?? OdmpMapper.TypeFor(snapshot, alreadyCompleted: false));

    private static JsonNode Json(Envelope<MatchDto> message) => JsonNode.Parse(OdmpJson.Serialize(message))!;

    private static void AssertValid(Envelope<MatchDto> message)
    {
        var result = OdmpValidator.Validate(message);
        Assert.True(result.IsValid, string.Join("; ", result.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")));
    }

    // Side 0 checks out 41 with two darts after 60: the whole leg of the match "101, first to 1".
    private static Played FinishedMatch()
    {
        var played = New(Rules());
        played.Session.Start(0);
        played.Session.EnterScore(60);
        played.Session.EnterScore(45);
        played.Clock.Now = played.Clock.Now.AddMinutes(41);
        played.Session.CheckoutRemaining(2);
        return played;
    }

    // --- A complete message (golden) ---

    [Fact]
    public void A_finished_match_becomes_a_completed_message_with_all_members()
    {
        var played = FinishedMatch();

        var message = Map(played.Snapshot);

        var expected = JsonNode.Parse("""
            {
              "protocol": "odmp/1",
              "type": "match.completed",
              "sent_at": "2026-11-12T22:12:40+01:00",
              "source": { "client": "odmp-score", "version": "1.2.3", "device": "board-4", "system": "OdmpScore 1.2.3" },
              "payload": {
                "match_id": "00000000-0000-4000-8000-000000000001",
                "revision": 5,
                "played_at": "2026-11-12T20:31:07+01:00",
                "ended_at": "2026-11-12T21:12:07+01:00",
                "detail_level": "visits",
                "game": {
                  "start_score": 101, "in": "straight", "out": "double", "bull": "25_50",
                  "format": "first_to", "legs_to_win": 1, "max_legs": null, "sets_to_win": null, "max_rounds": null
                },
                "sides": [
                  { "side": 1, "players": [ { "name": "Jane Doe" } ] },
                  { "side": 2, "players": [ { "name": "John Smith" } ] }
                ],
                "result": { "outcome": "won", "winner_side": 1, "legs": [1, 0], "sets": null, "set_scores": null, "set_winners": null },
                "legs": [
                  {
                    "leg": 1, "set": null, "starter_side": 1, "winner_side": 1, "ended_by": "checkout",
                    "visits": [
                      { "side": 1, "player": { "name": "Jane Doe" }, "score": 60, "remaining": 41, "bust": false, "darts_thrown": 3 },
                      { "side": 2, "player": { "name": "John Smith" }, "score": 45, "remaining": 56, "bust": false, "darts_thrown": 3 },
                      { "side": 1, "player": { "name": "Jane Doe" }, "score": 41, "remaining": 0, "bust": false, "darts_thrown": 2 }
                    ]
                  }
                ]
              }
            }
            """);
        Assert.True(JsonNode.DeepEquals(expected, Json(message)), Json(message).ToJsonString());
        AssertValid(message);
    }

    [Fact]
    public void The_message_is_the_same_each_time_it_is_built()
    {
        var snapshot = FinishedMatch().Snapshot;

        Assert.Equal(OdmpJson.Serialize(Map(snapshot)), OdmpJson.Serialize(Map(snapshot)));
    }

    // --- Types of message ---

    [Fact]
    public void A_match_that_is_not_over_is_sent_as_an_update()
    {
        var played = New(Rules());
        Assert.Equal(OdmpTypes.MatchUpdated, OdmpMapper.TypeFor(played.Snapshot, alreadyCompleted: false));

        played.Session.Start(0);
        played.Session.EnterScore(30);
        Assert.Equal(OdmpTypes.MatchUpdated, OdmpMapper.TypeFor(played.Snapshot, alreadyCompleted: false));
        Assert.Equal(OdmpTypes.MatchUpdated, OdmpMapper.TypeFor(played.Snapshot, alreadyCompleted: true));
    }

    [Fact]
    public void A_finished_match_is_completed_the_first_time_and_corrected_afterwards()
    {
        var snapshot = FinishedMatch().Snapshot;

        Assert.Equal(OdmpTypes.MatchCompleted, OdmpMapper.TypeFor(snapshot, alreadyCompleted: false));
        Assert.Equal(OdmpTypes.MatchCorrected, OdmpMapper.TypeFor(snapshot, alreadyCompleted: true));
    }

    [Fact]
    public void Taking_back_the_end_of_a_match_is_an_update_not_a_correction()
    {
        var played = FinishedMatch();
        played.Session.Undo();

        Assert.Equal(OdmpTypes.MatchUpdated, OdmpMapper.TypeFor(played.Snapshot, alreadyCompleted: true));
        var message = Map(played.Snapshot, OdmpTypes.MatchUpdated);
        Assert.Equal("in_progress", message.Payload.Result.Outcome);
        Assert.Null(message.Payload.EndedAt);
        AssertValid(message);
    }

    [Fact]
    public void Editing_a_finished_match_gives_a_valid_correction()
    {
        var played = FinishedMatch();
        played.Session.EditVisit(0, 1, 40);

        var message = Map(played.Snapshot, OdmpMapper.TypeFor(played.Snapshot, alreadyCompleted: true));

        Assert.Equal(OdmpTypes.MatchCorrected, message.Type);
        Assert.Equal(40, message.Payload.Legs![0].Visits[1].Score);
        Assert.Equal(61, message.Payload.Legs[0].Visits[1].Remaining);
        AssertValid(message);
    }

    [Fact]
    public void The_envelope_carries_protocol_time_revision_and_source()
    {
        var message = Map(FinishedMatch().Snapshot, revision: 37);

        Assert.Equal("odmp/1", message.Protocol);
        Assert.Equal(SentAt, message.SentAt);
        Assert.Equal(TimeSpan.FromHours(1), message.SentAt.Offset);
        Assert.Equal(37, message.Payload.Revision);
        Assert.Equal("odmp-score", message.Source.Client);
        Assert.Equal("1.2.3", message.Source.Version);
        Assert.Equal("board-4", message.Source.Device);
        Assert.Equal("OdmpScore 1.2.3", message.Source.System);
    }

    [Fact]
    public void Without_a_device_the_member_is_left_out()
    {
        var message = OdmpMapper.MapMatch(FinishedMatch().Snapshot, MatchDetail.Visits, NoMetadata, 1, SentAt, new SourceInfo("1.0"), OdmpTypes.MatchCompleted);

        Assert.Null(message.Source.Device);
        Assert.False(Json(message)["source"]!.AsObject().ContainsKey("device"));
    }

    // --- Before and during play ---

    [Fact]
    public void A_match_before_the_first_leg_has_no_legs_and_counts_of_zero()
    {
        var played = New(Rules(3, startScore: 501));

        var message = Map(played.Snapshot);

        Assert.Equal(OdmpTypes.MatchUpdated, message.Type);
        Assert.Empty(message.Payload.Legs!);
        Assert.Equal<int>([0, 0], message.Payload.Result.Legs);
        Assert.Equal("in_progress", message.Payload.Result.Outcome);
        Assert.Null(message.Payload.EndedAt);
        AssertValid(message);
    }

    [Fact]
    public void A_leg_whose_starter_is_known_is_sent_with_no_visits()
    {
        var played = New(Rules(3, startScore: 501));
        played.Session.Start(1);

        var message = Map(played.Snapshot);

        var leg = Assert.Single(message.Payload.Legs!);
        Assert.Equal(2, leg.StarterSide);
        Assert.Empty(leg.Visits);
        Assert.Null(leg.WinnerSide);
        Assert.Null(leg.EndedBy);
        AssertValid(message);
    }

    [Fact]
    public void A_bust_is_sent_with_the_bust_flag_and_three_darts()
    {
        var played = New(Rules(startScore: 40));
        played.Session.Start(0);
        played.Session.EnterBust();

        var visit = Map(played.Snapshot).Payload.Legs![0].Visits[0];

        Assert.True(visit.Bust);
        Assert.Equal(0, visit.Score);
        Assert.Equal(3, visit.DartsThrown);
        Assert.Equal(40, visit.Remaining);
    }

    [Fact]
    public void Every_visit_names_its_player_and_carries_no_darts()
    {
        var message = Map(FinishedMatch().Snapshot);

        var visits = message.Payload.Legs!.SelectMany(l => l.Visits).ToList();
        Assert.All(visits, v =>
        {
            Assert.NotNull(v.Player?.Name);
            Assert.Null(v.Player.ExternalId);
            Assert.Null(v.Darts);
            Assert.Null(v.Open);
        });
        Assert.Equal<string>(["Jane Doe", "John Smith", "Jane Doe"], visits.Select(v => v.Player!.Name!).ToArray());
    }

    [Fact]
    public void No_checkout_statistics_are_sent()
    {
        var message = Map(FinishedMatch().Snapshot);

        Assert.Null(message.Payload.CheckoutStats);
        Assert.False(Json(message)["payload"]!.AsObject().ContainsKey("checkout_stats"));
    }

    // --- Detail level ---

    [Fact]
    public void At_the_result_level_there_are_no_legs()
    {
        var message = Map(FinishedMatch().Snapshot, detail: MatchDetail.Result);

        Assert.Equal("result", message.Payload.DetailLevel);
        Assert.Null(message.Payload.Legs);
        Assert.False(Json(message)["payload"]!.AsObject().ContainsKey("legs"));
        Assert.Equal<int>([1, 0], message.Payload.Result.Legs);
        AssertValid(message);
    }

    // --- Rules and sides ---

    [Fact]
    public void The_rules_are_sent_in_full_with_explicit_nulls()
    {
        var rules = GameRules.Create(301, InRule.Double, OutRule.Master, BullRule.FiftyFifty, MatchFormat.BestOf, 3, 5, 2, 12).Value!;
        var played = New(rules);

        var game = Map(played.Snapshot).Payload.Game;

        Assert.Equal(301, game.StartScore);
        Assert.Equal("double", game.In);
        Assert.Equal("master", game.Out);
        Assert.Equal("50_50", game.Bull);
        Assert.Equal("best_of", game.Format);
        Assert.Equal(3, game.LegsToWin);
        Assert.Equal(5, game.MaxLegs);
        Assert.Equal(2, game.SetsToWin);
        Assert.Equal(12, game.MaxRounds);

        var plain = Json(Map(New(Rules()).Snapshot))["payload"]!["game"]!.AsObject();
        foreach (var name in new[] { "max_legs", "sets_to_win", "max_rounds" })
        {
            Assert.True(plain.ContainsKey(name), name);
            Assert.Null(plain[name]);
        }
    }

    [Fact]
    public void All_rule_words_are_mapped()
    {
        foreach (var (rule, word) in new[] { (InRule.Straight, "straight"), (InRule.Double, "double"), (InRule.Master, "master") })
        {
            var rules = GameRules.FromFirstTo(1, startScore: 101, inRule: rule, outRule: (OutRule)(int)rule).Value!;
            var game = Map(New(rules).Snapshot).Payload.Game;
            Assert.Equal(word, game.In);
            Assert.Equal(word, game.Out);
        }

        Assert.Equal("25_50", Map(New(GameRules.FromFirstTo(1, bull: BullRule.TwentyFiveFifty).Value!).Snapshot).Payload.Game.Bull);
        Assert.Equal("first_to", Map(New(GameRules.FromFirstTo(2).Value!).Snapshot).Payload.Game.Format);
        Assert.Equal("best_of", Map(New(GameRules.FromBestOf(3).Value!).Snapshot).Payload.Game.Format);
    }

    [Fact]
    public void Sides_are_numbered_from_one_and_carry_a_handicap_only_when_it_differs()
    {
        var sides = new[]
        {
            Side.Human("Jane Doe", startScore: 101).Value!,   // same as the game: no handicap
            Side.Human("John Smith", startScore: 81).Value!,         // a real handicap
            Side.Human("Sam Spade").Value!,
        };
        var played = New(Rules(), true, sides);

        var mapped = Map(played.Snapshot).Payload.Sides;

        Assert.Equal<int>([1, 2, 3], mapped.Select(s => s.Side).ToArray());
        Assert.Equal<int?>([null, 81, null], mapped.Select(s => s.StartScore).ToArray());
        Assert.Equal<string>(["Jane Doe", "John Smith", "Sam Spade"], mapped.Select(s => s.Players.Single().Name).ToArray());
        AssertValid(Map(played.Snapshot));
    }

    // --- The computer opponent and ranking ---

    [Fact]
    public void A_match_with_a_computer_is_not_ranked_and_the_computer_has_its_level_in_the_name()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Computer(7).Value! };
        var played = New(Rules(), true, sides);

        var message = Map(played.Snapshot, metadata: new MatchMetadata(Ranked: true));

        Assert.False(message.Payload.Ranked);
        Assert.Equal("COM Level 7", message.Payload.Sides[1].Players[0].Name);
        AssertValid(message);
        Assert.False((bool)Json(message)["payload"]!["ranked"]!);
    }

    [Fact]
    public void A_computer_match_says_not_ranked_even_without_any_statement()
    {
        var sides = new[] { Side.Computer(3).Value!, Side.Computer(9).Value! };

        Assert.False(Map(New(Rules(), true, sides).Snapshot).Payload.Ranked);
    }

    [Fact]
    public void Ranked_follows_the_statement_for_a_match_of_humans()
    {
        var snapshot = New(Rules()).Snapshot;

        Assert.Null(Map(snapshot).Payload.Ranked);
        Assert.False(Json(Map(snapshot))["payload"]!.AsObject().ContainsKey("ranked"));
        Assert.True(Map(snapshot, metadata: new MatchMetadata(Ranked: true)).Payload.Ranked);
        Assert.False(Map(snapshot, metadata: new MatchMetadata(Ranked: false)).Payload.Ranked);
    }

    // --- Event, match number, fixture ---

    [Fact]
    public void Event_match_number_and_fixture_are_sent_when_given()
    {
        var metadata = new MatchMetadata("Darts League South – Matchday 4 – Group A", "12", "fx-2026-04-12", true);

        var payload = Map(New(Rules()).Snapshot, metadata: metadata).Payload;

        Assert.Equal("Darts League South – Matchday 4 – Group A", payload.Event);
        Assert.Equal("12", payload.MatchNumber);
        Assert.Equal("fx-2026-04-12", payload.FixtureId);
        Assert.True(payload.Ranked);
    }

    [Fact]
    public void Control_characters_in_free_text_are_replaced_by_spaces()
    {
        var metadata = new MatchMetadata("League\tSouth\r\nMatchday", "1\u007F2", "fx\u0000-1");

        var payload = Map(New(Rules()).Snapshot, metadata: metadata).Payload;

        Assert.Equal("League South  Matchday", payload.Event);
        Assert.Equal("1 2", payload.MatchNumber);
        Assert.Equal("fx -1", payload.FixtureId);
        AssertValid(Map(New(Rules()).Snapshot, metadata: metadata));
    }

    [Fact]
    public void Texts_are_cut_at_the_limit_in_code_points_not_in_the_middle_of_a_character()
    {
        var emoji = string.Concat(Enumerable.Repeat("\U0001F3AF", 600));
        var metadata = new MatchMetadata(emoji, new string('n', 100), new string('f', 300));

        var payload = Map(New(Rules()).Snapshot, metadata: metadata).Payload;

        Assert.Equal(500, payload.Event!.EnumerateRunes().Count());
        Assert.Equal(1000, payload.Event.Length);
        Assert.Equal(40, payload.MatchNumber!.Length);
        Assert.Equal(100, payload.FixtureId!.Length);
        AssertValid(Map(New(Rules()).Snapshot, metadata: metadata));
    }

    [Fact]
    public void Text_that_is_empty_after_cleaning_is_left_out()
    {
        var metadata = new MatchMetadata("   ", "\t\n", string.Empty);

        var payload = Map(New(Rules()).Snapshot, metadata: metadata).Payload;

        Assert.Null(payload.Event);
        Assert.Null(payload.MatchNumber);
        Assert.Null(payload.FixtureId);
    }

    [Fact]
    public void The_device_is_cleaned_and_cut_to_40_characters()
    {
        var message = OdmpMapper.MapMatch(
            New(Rules()).Snapshot,
            MatchDetail.Visits,
            NoMetadata,
            1,
            SentAt,
            new SourceInfo("1.0", "board\t" + new string('x', 60)),
            OdmpTypes.MatchUpdated);

        Assert.Equal(40, message.Source.Device!.Length);
        Assert.StartsWith("board x", message.Source.Device, StringComparison.Ordinal);
        AssertValid(message);
    }

    // --- Sets ---

    [Fact]
    public void A_match_with_sets_maps_the_set_members_of_the_result()
    {
        var played = New(Rules(1, startScore: 40, setsToWin: 2));
        played.Session.Start(0);
        played.Session.CheckoutRemaining(1);                      // set 1 to side 1; set 2 opens with side 2 to throw
        played.Session.EnterScore(0);

        var message = Map(played.Snapshot);

        var result = message.Payload.Result;
        Assert.Equal<int>([1, 0], result.Legs);
        Assert.Equal<int>([1, 0], result.Sets!);
        Assert.Equal(2, result.SetScores!.Count);
        Assert.Equal<int>([1, 0], result.SetScores[0]);
        Assert.Equal<int>([0, 0], result.SetScores[1]);
        Assert.Equal<int?>([1, null], result.SetWinners!);
        Assert.Equal<int?>([1, 2], message.Payload.Legs!.Select(l => l.Set).ToArray());
        Assert.Equal<int>([1, 1], message.Payload.Legs!.Select(l => l.Leg).ToArray());
        Assert.Equal(2, message.Payload.Game.SetsToWin);
        AssertValid(message);
    }

    [Fact]
    public void A_match_with_sets_before_the_first_leg_has_empty_set_lists()
    {
        var played = New(Rules(2, setsToWin: 2));

        var result = Map(played.Snapshot).Payload.Result;

        Assert.Empty(result.SetScores!);
        Assert.Empty(result.SetWinners!);
        Assert.Equal<int>([0, 0], result.Sets!);
        AssertValid(Map(played.Snapshot));
    }

    // --- How legs end ---

    [Fact]
    public void A_leg_decided_at_the_round_limit_names_the_winner_that_was_asked_for()
    {
        var played = New(Rules(2, startScore: 501, maxRounds: 1));
        played.Session.Start(0);
        played.Session.EnterScore(20);
        played.Session.EnterScore(30);
        played.Session.ResolveRoundLimit(1);

        var message = Map(played.Snapshot);

        var leg = message.Payload.Legs![0];
        Assert.Equal("round_limit", leg.EndedBy);
        Assert.Equal(2, leg.WinnerSide);
        Assert.Equal<int>([0, 1], message.Payload.Result.Legs);
        AssertValid(message);
    }

    [Fact]
    public void A_round_limit_leg_without_a_winner_has_none_and_counts_for_nobody()
    {
        var played = New(Rules(2, startScore: 501, maxRounds: 1));
        played.Session.Start(0);
        played.Session.EnterScore(20);
        played.Session.EnterScore(30);
        played.Session.ResolveRoundLimit(null);

        var message = Map(played.Snapshot);

        var leg = message.Payload.Legs![0];
        Assert.Equal("round_limit", leg.EndedBy);
        Assert.Null(leg.WinnerSide);
        Assert.Equal<int>([0, 0], message.Payload.Result.Legs);
        Assert.Equal(2, message.Payload.Legs!.Count);
        AssertValid(message);
    }

    [Fact]
    public void A_leg_waiting_for_the_round_limit_decision_is_still_running()
    {
        var played = New(Rules(2, startScore: 501, maxRounds: 1));
        played.Session.Start(0);
        played.Session.EnterScore(20);
        played.Session.EnterScore(30);

        var message = Map(played.Snapshot);

        Assert.Null(message.Payload.Legs![0].EndedBy);
        Assert.Equal(2, message.Payload.Legs[0].Visits.Count);
        AssertValid(message);
    }

    [Theory]
    [InlineData("won", 1)]
    [InlineData("drawn", null)]
    [InlineData("abandoned", null)]
    public void Ending_a_match_by_hand_abandons_the_running_leg(string outcome, int? winner)
    {
        var played = New(Rules(3, startScore: 501));
        played.Session.Start(0);
        played.Session.EnterScore(60);
        played.Session.EnterScore(45);
        played.Clock.Now = played.Clock.Now.AddMinutes(10);
        played.Session.EndMatch(outcome switch
        {
            "won" => MatchOutcome.Won(0),
            "drawn" => MatchOutcome.Drawn,
            _ => MatchOutcome.Abandoned,
        });

        var message = Map(played.Snapshot);

        Assert.Equal(OdmpTypes.MatchCompleted, message.Type);
        Assert.Equal(outcome, message.Payload.Result.Outcome);
        Assert.Equal(winner, message.Payload.Result.WinnerSide);
        Assert.NotNull(message.Payload.EndedAt);
        var leg = Assert.Single(message.Payload.Legs!);
        Assert.Equal("abandoned", leg.EndedBy);
        Assert.Null(leg.WinnerSide);
        Assert.Equal(2, leg.Visits.Count);
        AssertValid(message);
    }

    [Fact]
    public void A_drawn_end_by_max_legs_is_valid()
    {
        var played = New(Rules(4, startScore: 40, maxLegs: 2));
        played.Session.Start(0);
        played.Session.CheckoutRemaining(1);
        played.Session.CheckoutRemaining(1);

        var message = Map(played.Snapshot);

        Assert.Equal("drawn", message.Payload.Result.Outcome);
        Assert.Null(message.Payload.Result.WinnerSide);
        Assert.Equal<int>([1, 1], message.Payload.Result.Legs);
        AssertValid(message);
    }

    // --- Three sides, computer visits ---

    [Fact]
    public void A_match_of_three_sides_is_valid()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!, Side.Human("Sam Spade").Value! };
        var played = New(Rules(1, startScore: 40), true, sides);
        played.Session.Start(1);
        played.Session.EnterScore(0);
        played.Session.EnterScore(0);
        played.Clock.Now = played.Clock.Now.AddMinutes(5);
        played.Session.CheckoutRemaining(1);

        var message = Map(played.Snapshot);

        Assert.Equal<int>([1, 0, 0], message.Payload.Result.Legs);
        Assert.Equal(3, message.Payload.Sides.Count);
        AssertValid(message);
    }

    [Fact]
    public void The_visits_of_the_computer_are_sent_like_any_other()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Computer(12).Value! };
        var played = New(Rules(1, startScore: 501), true, sides);
        played.Session.Start(1);
        played.Session.PlayComTurn(new SeededRandom(5), Table());

        var message = Map(played.Snapshot);

        var visit = message.Payload.Legs![0].Visits[0];
        Assert.Equal(2, visit.Side);
        Assert.Equal("COM Level 12", visit.Player!.Name);
        AssertValid(message);
    }

    private static Core.Com.AimPlanner Table() => new();

    // --- Deletion ---

    [Fact]
    public void A_deletion_carries_the_match_id_and_the_revision()
    {
        var message = OdmpMapper.MapDeletion(FirstId, 38, SentAt, Source);

        Assert.Equal(OdmpTypes.MatchDeleted, message.Type);
        Assert.Equal("00000000-0000-4000-8000-000000000001", message.Payload.MatchId);
        Assert.Equal(38, message.Payload.Revision);
        Assert.Equal("odmp-score", message.Source.Client);
        Assert.True(OdmpValidator.Validate(message).IsValid);
    }

    // --- Names ---

    [Fact]
    public void Names_survive_unchanged_including_non_ascii_text()
    {
        var sides = new[] { Side.Human("Jürgen Müller").Value!, Side.Human("Zoë 🎯").Value! };

        var message = Map(New(Rules(), true, sides).Snapshot);

        Assert.Equal("Jürgen Müller", message.Payload.Sides[0].Players[0].Name);
        Assert.Equal("Zoë 🎯", message.Payload.Sides[1].Players[0].Name);
        AssertValid(message);
    }

    // --- The mapping is checked by the validator in every phase of a match ---

    [Fact]
    public void Every_step_of_a_match_gives_a_valid_message()
    {
        var played = New(Rules(2, startScore: 101, setsToWin: null));
        var messages = new List<Envelope<MatchDto>> { Map(played.Snapshot) };

        void Step(Action action)
        {
            action();
            messages.Add(Map(played.Snapshot, OdmpMapper.TypeFor(played.Snapshot, alreadyCompleted: false)));
        }

        Step(() => played.Session.Start(0));
        Step(() => played.Session.EnterScore(60));
        Step(() => played.Session.EnterBust());
        Step(() => played.Session.EnterScore(25));
        Step(() => played.Session.EnterScore(0));
        Step(() => played.Session.Undo());
        Step(() => played.Session.EditVisit(0, 0, 61));      // side 0: 40, then 15 after its 25
        Step(() => played.Session.EnterScore(0));
        Step(() => played.Session.CheckoutRemaining(2));     // 15 with two darts: S1 D7; leg 2 begins
        Step(() => played.Session.EnterScore(30));

        Assert.True(messages.Count >= 10);
        foreach (var message in messages)
        {
            AssertValid(message);
        }
    }

    // --- Doubles ---

    private static Side[] Teams() =>
    [
        Side.Team("Jane Doe", "Jack Sample").Value!,
        Side.Team("John Smith", "Lena Test").Value!,
    ];

    private static Played Doubles(bool recordThrowers)
    {
        var clock = new FakeClock();
        var session = MatchSession.Create(Rules(1, startScore: 301), Teams(), true, clock, new SequenceIds(), recordThrowers).Value!;
        var played = new Played(session, clock);
        session.Start(0);
        if (recordThrowers)
        {
            session.ChooseThrowers([1, 0]);
        }

        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(100);
        session.EnterScore(26);
        return played;
    }

    [Fact]
    public void A_team_is_a_side_with_two_players_in_the_order_of_the_names()
    {
        var message = Json(Map(Doubles(recordThrowers: false).Snapshot));

        var sides = message["payload"]!["sides"]!.AsArray();
        Assert.Equal(2, sides.Count);
        Assert.Equal("Jane Doe", (string?)sides[0]!["players"]![0]!["name"]);
        Assert.Equal("Jack Sample", (string?)sides[0]!["players"]![1]!["name"]);
        Assert.Equal("Lena Test", (string?)sides[1]!["players"]![1]!["name"]);
    }

    [Fact]
    public void With_recorded_throwers_every_visit_names_its_player_and_the_players_alternate()
    {
        var snapshot = Doubles(recordThrowers: true).Snapshot;
        var message = Map(snapshot);

        var visits = Json(message)["payload"]!["legs"]![0]!["visits"]!.AsArray();

        Assert.Equal<string>(["Jack Sample", "John Smith", "Jane Doe", "Lena Test"], [.. visits.Select(v => (string)v!["player"]!["name"]!)]);
        AssertValid(message);
    }

    [Fact]
    public void Without_recorded_throwers_no_visit_of_a_team_has_a_player()
    {
        var message = Map(Doubles(recordThrowers: false).Snapshot);

        var visits = Json(message)["payload"]!["legs"]![0]!["visits"]!.AsArray();

        Assert.Equal(4, visits.Count);
        Assert.All(visits, v => Assert.Null(v!["player"]));
        AssertValid(message);
    }

    [Fact]
    public void A_single_side_still_names_its_player_next_to_a_team_without_recorded_throwers()
    {
        var clock = new FakeClock();
        var session = MatchSession.Create(Rules(1, startScore: 301), [Side.Team("A", "B").Value!, Side.Human("John Smith").Value!], true, clock, new SequenceIds()).Value!;
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);

        var visits = Json(Map(session.Snapshot))["payload"]!["legs"]![0]!["visits"]!.AsArray();

        Assert.Null(visits[0]!["player"]);
        Assert.Equal("John Smith", (string?)visits[1]!["player"]!["name"]);
    }

    [Fact]
    public void A_finished_doubles_match_with_recorded_throwers_is_a_valid_completed_message()
    {
        var played = Doubles(recordThrowers: true);
        played.Session.EnterScore(60);   // Jonas: 141 - 60 = 81
        played.Session.EnterScore(0);
        played.Session.CheckoutRemaining(3);

        var message = Map(played.Snapshot);

        AssertValid(message);
    }

    // --- External ids ---

    private static Side[] IdTeamsAgainstPlainTeam() =>
    [
        Side.Team("Jane Doe", "Jack Sample", firstExternalId: "p-1", secondExternalId: "p-2").Value!,
        Side.Team("John Smith", "Lena Test").Value!,
    ];

    private static Played DoublesWithIds(params Side[] sides)
    {
        var clock = new FakeClock();
        var session = MatchSession.Create(Rules(1, startScore: 301), sides, true, clock, new SequenceIds(), true).Value!;
        session.Start(0);
        session.ChooseThrowers([1, 0]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(100);
        session.EnterScore(26);
        return new Played(session, clock);
    }

    [Fact]
    public void Players_with_external_id_are_sent_with_it()
    {
        var played = New(Rules(), true, Side.Human("John Smith", externalId: "p-1001").Value!, Side.Human("Jane Doe").Value!);

        var sides = Json(Map(played.Snapshot))["payload"]!["sides"]!.AsArray();

        Assert.Equal("p-1001", (string?)sides[0]!["players"]![0]!["id"]);
        Assert.Null(sides[1]!["players"]![0]!["id"]);
        Assert.False(sides[1]!["players"]![0]!.AsObject().ContainsKey("id"));
    }

    [Fact]
    public void Visit_of_a_player_with_id_names_the_player_by_id_only()
    {
        var played = DoublesWithIds(Side.Team("Jane Doe", "Jack Sample", firstExternalId: "p-1", secondExternalId: "p-2").Value!, Side.Team("John Smith", "Lena Test", firstExternalId: "p-3", secondExternalId: "p-4").Value!);

        var visits = Json(Map(played.Snapshot))["payload"]!["legs"]![0]!["visits"]!.AsArray();

        Assert.Equal<string>(["p-2", "p-3", "p-1", "p-4"], [.. visits.Select(v => (string)v!["player"]!["id"]!)]);
        Assert.All(visits, v => Assert.Null(v!["player"]!["name"]));
    }

    [Fact]
    public void Visit_of_a_player_without_id_keeps_the_name_next_to_a_side_without_ids()
    {
        var played = DoublesWithIds(Teams());

        var visits = Json(Map(played.Snapshot))["payload"]!["legs"]![0]!["visits"]!.AsArray();

        Assert.Equal<string>(["Jack Sample", "John Smith", "Jane Doe", "Lena Test"], [.. visits.Select(v => (string)v!["player"]!["name"]!)]);
        Assert.All(visits, v => Assert.Null(v!["player"]!["id"]));
    }

    [Fact]
    public void Message_with_ids_passes_the_validator()
    {
        var withIds = Map(DoublesWithIds(Side.Team("Jane Doe", "Jack Sample", firstExternalId: "p-1", secondExternalId: "p-2").Value!, Side.Team("John Smith", "Lena Test", firstExternalId: "p-3", secondExternalId: "p-4").Value!).Snapshot);
        var oneSideWithIds = Map(DoublesWithIds(IdTeamsAgainstPlainTeam()).Snapshot);

        AssertValid(withIds);
        AssertValid(oneSideWithIds);
    }
}
