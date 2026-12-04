using System.Text.Json.Nodes;

namespace OdmpScore.Odmp.Tests;

public class OdmpValidatorConsistencyTests
{
    private const string MatchId = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";
    private const string Inconsistent = OdmpErrorCodes.InconsistentResult;

    private static readonly DateTimeOffset Time = new(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1));

    private static readonly PlayerRefDto Erika = new("Jane Doe");
    private static readonly PlayerRefDto Max = new("John Smith");

    private static VisitDto V(int side, int score, int remaining, int darts = 3, bool bust = false, bool withPlayer = true) =>
        new(side, score, remaining, bust, darts, withPlayer ? (side == 1 ? Erika : Max) : null);

    // A consistent finished match: 101, side 1 starts and checks out (41 left, 41 with two darts).
    private static Envelope<MatchDto> Valid(Func<MatchDto, MatchDto>? edit = null, string type = OdmpTypes.MatchCompleted)
    {
        var match = new MatchDto(
            MatchId: MatchId,
            Revision: 3,
            PlayedAt: Time,
            DetailLevel: OdmpDetailLevels.Visits,
            Game: new GameDto(101, "straight", "double", "25_50", "best_of", 1, null, null, null),
            Sides:
            [
                new SideDto(1, [new PlayerDto("Jane Doe")]),
                new SideDto(2, [new PlayerDto("John Smith")]),
            ],
            Result: new ResultDto("won", 1, [1, 0], null, null, null),
            EndedAt: Time.AddMinutes(41),
            Legs:
            [
                new LegDto(1, null, 1, 1, "checkout", [V(1, 60, 41), V(2, 45, 56), V(1, 41, 0, darts: 2)]),
            ]);
        return new Envelope<MatchDto>(
            OdmpProtocol.V1,
            type,
            Time.AddMinutes(41),
            new SourceDto("odmp-score", "1.0.0", "board-4"),
            edit is null ? match : edit(match));
    }

    // A running match (type match.updated): side 1 has thrown 60, side 2 45.
    private static Envelope<MatchDto> Running(Func<MatchDto, MatchDto>? edit = null) =>
        Valid(
            m =>
            {
                var running = m with
                {
                    Result = new ResultDto("in_progress", null, [0, 0], null, null, null),
                    EndedAt = null,
                    Legs = [new LegDto(1, null, 1, null, null, [V(1, 60, 41), V(2, 45, 56)])],
                };
                return edit is null ? running : edit(running);
            },
            OdmpTypes.MatchUpdated);

    private static Envelope<MatchDto> WithLeg(Func<LegDto, LegDto> edit) => Valid(m => m with { Legs = [edit(m.Legs![0])] });

    private static Envelope<MatchDto> WithVisits(params VisitDto[] visits) => WithLeg(l => l with { Visits = visits });

    private static void AssertConsistent(Envelope<MatchDto> message)
    {
        var result = OdmpValidator.ValidateConsistency(message);
        Assert.True(result.IsValid, string.Join("; ", result.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")));
    }

    private static void AssertInconsistent(Envelope<MatchDto> message, string pathPart)
    {
        var result = OdmpValidator.ValidateConsistency(message);
        Assert.False(result.IsValid, $"Expected an inconsistency at {pathPart}, but the message is consistent.");
        Assert.All(result.Issues, i => Assert.Equal(Inconsistent, i.Code));
        Assert.Contains(result.Issues, i => i.Path.Contains(pathPart, StringComparison.Ordinal));
        Assert.All(result.Issues, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Path));
            Assert.False(string.IsNullOrWhiteSpace(i.Message));
        });
    }

    // --- The consistent baseline ---

    [Fact]
    public void The_baseline_messages_are_consistent_and_valid()
    {
        AssertConsistent(Valid());
        AssertConsistent(Running());
        Assert.True(OdmpValidator.Validate(Valid()).IsValid);
        Assert.True(OdmpValidator.Validate(Running()).IsValid);
    }

    // --- Outcome ---

    [Fact]
    public void The_outcome_fits_the_message_type()
    {
        AssertInconsistent(Valid(type: OdmpTypes.MatchUpdated), "payload.result.outcome");
        AssertInconsistent(Running().With(type: OdmpTypes.MatchCompleted), "payload.result.outcome");
        AssertInconsistent(Running().With(type: OdmpTypes.MatchCorrected), "payload.result.outcome");

        AssertConsistent(Valid(type: OdmpTypes.MatchCorrected));
        AssertConsistent(Valid(m => m with { Result = m.Result with { Outcome = "drawn", WinnerSide = null } }));
        AssertConsistent(Valid(m => m with { Result = new ResultDto("abandoned", null, [0, 0], null, null, null), Legs = [m.Legs![0] with { EndedBy = "abandoned", WinnerSide = null, Visits = [V(1, 60, 41)] }] }));
    }

    [Theory]
    [InlineData("drawn")]
    [InlineData("abandoned")]
    public void A_winner_is_only_set_for_won(string outcome)
    {
        AssertInconsistent(Valid(m => m with { Result = m.Result with { Outcome = outcome, WinnerSide = 1 } }), "payload.result.winner_side");
    }

    [Fact]
    public void Won_needs_a_winner_and_a_running_match_has_none()
    {
        AssertInconsistent(Valid(m => m with { Result = m.Result with { WinnerSide = null } }), "payload.result.winner_side");
        AssertInconsistent(Running(m => m with { Result = m.Result with { WinnerSide = 1 } }), "payload.result.winner_side");
    }

    [Fact]
    public void The_end_time_is_set_exactly_for_a_finished_match_and_not_before_the_start()
    {
        AssertInconsistent(Valid(m => m with { EndedAt = null }), "payload.ended_at");
        AssertInconsistent(Running(m => m with { EndedAt = Time.AddMinutes(5) }), "payload.ended_at");
        AssertInconsistent(Valid(m => m with { EndedAt = Time.AddSeconds(-1) }), "payload.ended_at");
        AssertConsistent(Valid(m => m with { EndedAt = Time }));
        AssertConsistent(Valid(m => m with { EndedAt = Time.AddHours(5) }));
    }

    [Fact]
    public void The_end_time_is_compared_as_an_instant_across_offsets()
    {
        // 19:00Z is the same instant as 20:00+01:00.
        var message = Valid(m => m with
        {
            PlayedAt = new DateTimeOffset(2026, 11, 12, 20, 0, 0, TimeSpan.FromHours(1)),
            EndedAt = new DateTimeOffset(2026, 11, 12, 19, 0, 0, TimeSpan.Zero),
        });

        AssertConsistent(message);
        AssertInconsistent(
            Valid(m => m with
            {
                PlayedAt = new DateTimeOffset(2026, 11, 12, 20, 0, 0, TimeSpan.FromHours(1)),
                EndedAt = new DateTimeOffset(2026, 11, 12, 18, 59, 59, TimeSpan.Zero),
            }),
            "payload.ended_at");
    }

    // --- Score (sets) ---

    private static ResultDto SetsResult() => new("won", 1, [4, 3], [2, 1], [[2, 1], [0, 2], [2, 0]], [1, 2, 1]);

    private static Envelope<MatchDto> ResultOnly(ResultDto result) => Valid(m => m with
    {
        DetailLevel = OdmpDetailLevels.Result,
        Legs = null,
        Game = m.Game with { LegsToWin = 2, SetsToWin = 2 },
        Result = result,
    });

    [Fact]
    public void A_consistent_set_result_is_accepted()
    {
        AssertConsistent(ResultOnly(SetsResult()));
        AssertConsistent(ResultOnly(new ResultDto("in_progress", null, [4, 0], [2, 0], [[2, 0], [2, 0], [0, 0]], [1, 1, null])).With(type: OdmpTypes.MatchUpdated).WithEnded(null));
    }

    [Fact]
    public void The_set_scores_add_up_to_the_leg_counts_per_side()
    {
        AssertInconsistent(ResultOnly(SetsResult() with { Legs = [5, 3] }), "payload.result.legs");
        AssertInconsistent(ResultOnly(SetsResult() with { Legs = [4, 4] }), "payload.result.legs");
        AssertInconsistent(ResultOnly(SetsResult() with { SetScores = [[2, 1], [0, 2], [3, 0]] }), "payload.result.legs");
    }

    [Fact]
    public void There_is_one_set_winner_per_set_score()
    {
        AssertInconsistent(ResultOnly(SetsResult() with { SetWinners = [1, 2] }), "payload.result.set_winners");
        AssertInconsistent(ResultOnly(SetsResult() with { SetWinners = [1, 2, 1, 1] }), "payload.result.set_winners");
    }

    [Fact]
    public void The_set_counts_equal_the_wins_in_the_set_winners()
    {
        AssertInconsistent(ResultOnly(SetsResult() with { Sets = [1, 2] }), "payload.result.sets");
        AssertInconsistent(ResultOnly(SetsResult() with { Sets = [3, 1] }), "payload.result.sets");
        AssertInconsistent(ResultOnly(SetsResult() with { Sets = [2, 0] }), "payload.result.sets");
    }

    // --- Legs: numbering ---

    private static LegDto Leg(int number, int? set, int winner = 1) =>
        new(number, set, 1, winner, "checkout", [V(winner, 101, 0, darts: 3)]);

    // A leg won by the given side with a single visit of the whole start score (the arithmetic is the baseline's).
    private static Envelope<MatchDto> WithLegs(ResultDto result, params LegDto[] legs) => Valid(m => m with
    {
        Game = m.Game with { LegsToWin = 3 },
        Result = result,
        Legs = legs,
    });

    [Fact]
    public void Legs_without_sets_are_numbered_1_2_3_with_no_set()
    {
        var two = new ResultDto("won", 1, [2, 0], null, null, null);

        AssertConsistent(WithLegs(two, Leg(1, null), Leg(2, null)));
        AssertInconsistent(WithLegs(two, Leg(1, null), Leg(3, null)), "payload.legs[1].leg");
        AssertInconsistent(WithLegs(two, Leg(2, null), Leg(3, null)), "payload.legs[0].leg");
        AssertInconsistent(WithLegs(two, Leg(1, null), Leg(1, null)), "payload.legs[1].leg");
        AssertInconsistent(WithLegs(two, Leg(1, 1), Leg(2, 1)), "payload.legs[0].set");
    }

    [Fact]
    public void With_sets_the_leg_numbers_restart_in_every_set()
    {
        var result = new ResultDto("won", 1, [3, 0], [2, 0], [[2, 0], [1, 0]], [1, 1]);

        AssertConsistent(WithLegs(result, Leg(1, 1), Leg(2, 1), Leg(1, 2)));
        AssertInconsistent(WithLegs(result, Leg(1, 1), Leg(2, 1), Leg(3, 2)), "payload.legs[2].leg");
        AssertInconsistent(WithLegs(result, Leg(1, 1), Leg(2, 1), Leg(3, 1)), "payload.result.set_scores");
        AssertInconsistent(WithLegs(result, Leg(1, 1), Leg(2, 2), Leg(1, 2)), "payload.legs[1]");
        AssertInconsistent(WithLegs(result, Leg(1, 2), Leg(2, 2), Leg(1, 3)), "payload.legs[0]");
        AssertInconsistent(WithLegs(result, Leg(1, 1), Leg(2, 1), Leg(1, null)), "payload.legs[2].set");
    }

    // --- Legs: the counts equal the leg wins ---

    [Fact]
    public void The_leg_counts_equal_the_legs_each_side_won()
    {
        AssertConsistent(WithLegs(new ResultDto("won", 1, [2, 1], null, null, null), Leg(1, null, 1), Leg(2, null, 2), Leg(3, null, 1)));
        AssertInconsistent(WithLegs(new ResultDto("won", 1, [2, 1], null, null, null), Leg(1, null, 1), Leg(2, null, 1), Leg(3, null, 1)), "payload.result.legs");
        AssertInconsistent(WithLegs(new ResultDto("won", 1, [3, 0], null, null, null), Leg(1, null, 1), Leg(2, null, 2), Leg(3, null, 1)), "payload.result.legs");
    }

    [Fact]
    public void A_leg_without_a_winner_counts_for_no_side()
    {
        var roundLimit = new LegDto(2, null, 2, null, "round_limit", [V(2, 20, 81), V(1, 20, 81)]);
        var message = Valid(m => m with
        {
            Game = m.Game with { LegsToWin = 3 },
            Result = new ResultDto("won", 1, [1, 0], null, null, null),
            Legs = [m.Legs![0], roundLimit],
        });

        AssertConsistent(message);
    }

    [Fact]
    public void The_set_scores_equal_the_leg_wins_per_set()
    {
        var legs = new[] { Leg(1, 1, 1), Leg(2, 1, 2), Leg(3, 1, 1), Leg(1, 2, 2), Leg(2, 2, 2) };
        AssertConsistent(WithLegs(new ResultDto("won", 2, [2, 3], [1, 1], [[2, 1], [0, 2]], [1, 2]), legs).With(m => m with { Game = m.Game with { SetsToWin = 2, LegsToWin = 2 } }));

        var wrongScores = new ResultDto("won", 2, [2, 3], [1, 1], [[1, 2], [0, 2]], [1, 2]);
        AssertInconsistent(WithLegs(wrongScores, legs).With(m => m with { Game = m.Game with { SetsToWin = 2, LegsToWin = 2 } }), "payload.result.set_scores");

        var tooFewSets = new ResultDto("won", 2, [2, 3], [1, 1], [[2, 1]], [1]);
        AssertInconsistent(WithLegs(tooFewSets, legs).With(m => m with { Game = m.Game with { SetsToWin = 2, LegsToWin = 2 } }), "payload.result");
    }

    // --- Legs: how a leg ends ---

    [Fact]
    public void A_checkout_leg_has_a_winner_who_threw_the_last_visit_reaching_zero()
    {
        AssertInconsistent(WithLeg(l => l with { WinnerSide = null }), "payload.legs[0].winner_side");
        AssertInconsistent(WithLeg(l => l with { WinnerSide = 2 }), "payload.legs[0].winner_side");
        AssertInconsistent(WithVisits(V(1, 60, 41), V(2, 45, 56)), "payload.legs[0].ended_by");
        AssertInconsistent(WithVisits(), "payload.legs[0].ended_by");
    }

    [Fact]
    public void A_round_limit_leg_does_not_finish_and_may_have_a_winner_or_none()
    {
        var visits = new[] { V(1, 20, 81), V(2, 20, 81) };

        AssertConsistent(WithLeg(l => l with { EndedBy = "round_limit", WinnerSide = null, Visits = visits }).With(m => m with { Result = m.Result with { Outcome = "drawn", WinnerSide = null, Legs = [0, 0] } }));
        AssertConsistent(WithLeg(l => l with { EndedBy = "round_limit", WinnerSide = 2, Visits = visits }).With(m => m with { Result = m.Result with { Legs = [0, 1] } }));
        AssertInconsistent(WithLeg(l => l with { EndedBy = "round_limit", WinnerSide = 1 }), "payload.legs[0].ended_by");
    }

    [Fact]
    public void A_running_or_abandoned_leg_has_no_winner_and_does_not_finish()
    {
        AssertInconsistent(Running(m => m with { Legs = [m.Legs![0] with { WinnerSide = 1 }] }), "payload.legs[0].winner_side");

        var abandoned = Valid(m => m with
        {
            Result = new ResultDto("abandoned", null, [0, 0], null, null, null),
            Legs = [m.Legs![0] with { EndedBy = "abandoned", WinnerSide = null, Visits = [V(1, 60, 41), V(2, 45, 56)] }],
        });
        AssertConsistent(abandoned);
        AssertInconsistent(abandoned.With(m => m with { Legs = [m.Legs![0] with { WinnerSide = 1 }] }), "payload.legs[0].winner_side");
        AssertInconsistent(abandoned.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 60, 41), V(1, 41, 0, darts: 2)] }] }), "payload.legs[0].ended_by");
    }

    [Fact]
    public void Only_the_last_leg_may_be_running_or_abandoned()
    {
        var finished = new LegDto(1, null, 1, 1, "checkout", [V(1, 101, 0)]);
        var running = new LegDto(2, null, 2, null, null, [V(2, 45, 56)]);
        var abandoned = new LegDto(2, null, 2, null, "abandoned", [V(2, 45, 56)]);
        var result = new ResultDto("in_progress", null, [1, 0], null, null, null);

        AssertConsistent(Valid(m => m with { Result = result, EndedAt = null, Legs = [finished, running] }, OdmpTypes.MatchUpdated));
        AssertInconsistent(Valid(m => m with { Result = result, EndedAt = null, Legs = [running with { Leg = 1 }, finished with { Leg = 2 }] }, OdmpTypes.MatchUpdated), "payload.legs[0].ended_by");
        AssertInconsistent(Valid(m => m with { Result = new ResultDto("abandoned", null, [0, 1], null, null, null), Legs = [abandoned with { Leg = 1 }, finished with { Leg = 2 }] }), "payload.legs[0].ended_by");
    }

    [Fact]
    public void A_finished_match_has_no_running_leg_and_a_running_match_no_abandoned_one()
    {
        var running = new LegDto(2, null, 2, null, null, [V(2, 45, 56)]);
        var abandoned = new LegDto(2, null, 2, null, "abandoned", [V(2, 45, 56)]);
        var finished = new LegDto(1, null, 1, 1, "checkout", [V(1, 101, 0)]);

        AssertInconsistent(Valid(m => m with { Result = new ResultDto("won", 1, [1, 0], null, null, null), Legs = [finished, running] }), "payload.legs[1].ended_by");
        AssertInconsistent(Running(m => m with { Result = new ResultDto("in_progress", null, [1, 0], null, null, null), Legs = [finished, abandoned] }), "payload.legs[1].ended_by");
        AssertConsistent(Valid(m => m with { Result = new ResultDto("won", 1, [1, 0], null, null, null), Legs = [finished, abandoned] }));
    }

    [Fact]
    public void A_finished_leg_may_be_the_last_leg_of_a_match_in_progress()
    {
        var finished = new LegDto(1, null, 1, 1, "checkout", [V(1, 101, 0)]);

        AssertConsistent(Valid(m => m with { Result = new ResultDto("in_progress", null, [1, 0], null, null, null), EndedAt = null, Legs = [finished] }, OdmpTypes.MatchUpdated));
    }

    // --- Visits ---

    [Fact]
    public void The_player_of_a_visit_belongs_to_its_side()
    {
        AssertInconsistent(WithVisits(V(1, 60, 41) with { Player = Max }, V(2, 45, 56), V(1, 41, 0, 2)), "visits[0].player");
        AssertInconsistent(WithVisits(V(1, 60, 41), V(2, 45, 56) with { Player = new PlayerRefDto("Sam Spade") }, V(1, 41, 0, 2)), "visits[1].player");
    }

    [Fact]
    public void The_player_is_recognised_by_identity_not_by_spelling()
    {
        AssertConsistent(WithVisits(V(1, 60, 41) with { Player = new PlayerRefDto(" jane  DOE ") }, V(2, 45, 56), V(1, 41, 0, 2)));
    }

    [Fact]
    public void A_player_with_an_external_id_is_recognised_by_the_id_alone()
    {
        SideDto WithId(int number, string name, string id) => new(number, [new PlayerDto(name, id)]);

        var message = Valid(m => m with
        {
            Sides = [WithId(1, "Jane Doe", "p-1"), WithId(2, "John Smith", "p-2")],
            Legs = [m.Legs![0] with { Visits = [V(1, 60, 41) with { Player = new PlayerRefDto(null, "p-1") }, V(2, 45, 56) with { Player = new PlayerRefDto("Max M.", "p-2") }, V(1, 41, 0, 2) with { Player = new PlayerRefDto(null, "p-1") }] }],
        });

        AssertConsistent(message);
        AssertInconsistent(
            message.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 60, 41) with { Player = new PlayerRefDto(null, "p-2") }, .. m.Legs![0].Visits.Skip(1)] }] }),
            "visits[0].player");
        AssertInconsistent(
            message.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 60, 41) with { Player = new PlayerRefDto("Jane Doe") }, .. m.Legs![0].Visits.Skip(1)] }] }),
            "visits[0].player");
    }

    [Fact]
    public void The_first_visit_of_a_side_starts_from_its_start_score()
    {
        AssertInconsistent(WithVisits(V(1, 60, 40), V(2, 45, 56), V(1, 40, 0, 2)), "visits[0].remaining");
        AssertInconsistent(WithVisits(V(1, 60, 41), V(2, 45, 55), V(1, 41, 0, 2)), "visits[1].remaining");
    }

    [Fact]
    public void A_handicap_side_starts_from_its_own_start_score()
    {
        var message = Valid(m => m with
        {
            Sides = [m.Sides[0], m.Sides[1] with { StartScore = 81 }],
            Legs = [m.Legs![0] with { Visits = [V(1, 60, 41), V(2, 45, 36), V(1, 41, 0, 2)] }],
        });

        AssertConsistent(message);
        AssertInconsistent(
            message.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 60, 41), V(2, 45, 56), V(1, 41, 0, 2)] }] }),
            "visits[1].remaining");
    }

    [Fact]
    public void The_remaining_score_is_the_previous_one_of_the_side_minus_the_score()
    {
        AssertInconsistent(WithVisits(V(1, 20, 81), V(2, 45, 56), V(1, 41, 0, 2)), "visits[2].remaining");

        // A longer leg in which side 2 finishes: every visit continues from the previous one of its side.
        var side2Wins = WithVisits(V(1, 20, 81), V(2, 45, 56), V(1, 21, 60), V(2, 56, 0, 3)).With(m => m with
        {
            Legs = [m.Legs![0] with { WinnerSide = 2 }],
            Result = m.Result with { WinnerSide = 2, Legs = [0, 1] },
        });
        AssertConsistent(side2Wins);
        AssertInconsistent(side2Wins.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 20, 81), V(2, 45, 56), V(1, 21, 61), V(2, 56, 0, 3)] }] }), "visits[2].remaining");
    }

    [Fact]
    public void A_bust_scores_zero_and_leaves_the_remaining_score_unchanged()
    {
        var withBust = WithVisits(V(1, 20, 81), V(2, 45, 56), V(1, 0, 81, bust: true), V(2, 56, 0, 2)).With(m => m with
        {
            Legs = [m.Legs![0] with { WinnerSide = 2 }],
            Result = m.Result with { WinnerSide = 2, Legs = [0, 1] },
        });

        AssertConsistent(withBust);
        AssertInconsistent(withBust.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 20, 81), V(2, 45, 56), V(1, 30, 51, bust: true), V(2, 56, 0, 2)] }] }), "visits[2]");
        AssertInconsistent(withBust.With(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 20, 81), V(2, 45, 56), V(1, 0, 70, bust: true), V(2, 56, 0, 2)] }] }), "visits[2].remaining");
    }

    [Fact]
    public void Only_the_last_visit_of_a_leg_reaches_zero()
    {
        AssertInconsistent(WithVisits(V(1, 60, 41), V(1, 41, 0, 2), V(2, 45, 56)), "visits[1]");
        AssertInconsistent(WithVisits(V(1, 60, 41), V(2, 45, 56), V(1, 41, 0, 2), V(2, 56, 0, 3)), "visits[2]");
    }

    [Fact]
    public void The_dart_count_is_three_unless_the_visit_reaches_zero()
    {
        AssertInconsistent(WithVisits(V(1, 60, 41, darts: 2), V(2, 45, 56), V(1, 41, 0, 2)), "visits[0].darts_thrown");
        AssertInconsistent(WithVisits(V(1, 60, 41), V(2, 45, 56), V(1, 0, 41, darts: 1, bust: true), V(1, 41, 0, 2)), "visits[2].darts_thrown");

        foreach (var darts in new[] { 1, 2, 3 })
        {
            AssertConsistent(WithVisits(V(1, 60, 41), V(2, 45, 56), V(1, 41, 0, darts)));
        }
    }

    // --- Open visits ---

    private static VisitDto Open(int side, int score, int remaining, params int[] dartScores) =>
        new(side, score, remaining, false, dartScores.Length, side == 1 ? Erika : Max, dartScores.Select(s => new DartDto(s)).ToList(), true);

    private static Envelope<MatchDto> RunningWith(params VisitDto[] visits) =>
        Running(m => m with { Legs = [m.Legs![0] with { Visits = visits }] });

    [Fact]
    public void The_last_visit_of_the_running_leg_may_be_open()
    {
        AssertConsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 20, 21, 20)));
        AssertConsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 40, 1, 20, 20)));
        AssertConsistent(RunningWith(Open(1, 60, 41, 20, 20, 20)));
    }

    [Fact]
    public void An_open_visit_is_only_allowed_in_an_update_as_the_last_visit_of_the_running_leg()
    {
        AssertInconsistent(RunningWith(V(1, 60, 41), Open(2, 45, 56, 20, 25), V(1, 20, 21)), "visits[1].open");
        AssertInconsistent(Valid(m => m with { Legs = [m.Legs![0] with { Visits = [V(1, 60, 41), V(2, 45, 56), V(1, 41, 0, 2), Open(2, 20, 36, 20)] }] }), "visits[3].open");
        AssertInconsistent(RunningWith(V(1, 60, 41), Open(2, 45, 56, 20, 25)).With(type: OdmpTypes.MatchCorrected), "visits[1].open");

        var finishedLegAndOpenLeg = Running(m => m with
        {
            Legs = [new LegDto(1, null, 1, 1, "checkout", [V(1, 101, 0, darts: 3), Open(2, 20, 81, 20)]), new LegDto(2, null, 2, null, null, [V(2, 30, 71)])],
            Result = new ResultDto("in_progress", null, [1, 0], null, null, null),
        });
        AssertInconsistent(finishedLegAndOpenLeg, "visits[1].open");
    }

    [Fact]
    public void An_open_visit_has_no_bust_no_finish_and_consistent_darts()
    {
        AssertInconsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 20, 21, 20) with { Bust = true }), "visits[2].open");
        AssertInconsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 41, 0, 20, 21)), "visits[2].open");
        AssertInconsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 20, 21, 20) with { Darts = null }), "visits[2].open");
        AssertInconsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 20, 21, 20) with { DartsThrown = 2 }), "visits[2]");
        AssertInconsistent(RunningWith(V(1, 60, 41), V(2, 45, 56), Open(1, 21, 20, 20)), "visits[2].darts");
    }

    // --- Darts ---

    private static Envelope<MatchDto> Throws(params VisitDto[] visits) => Valid(m => m with
    {
        DetailLevel = OdmpDetailLevels.Throws,
        Legs = [m.Legs![0] with { Visits = visits }],
    });

    private static VisitDto WithDarts(VisitDto visit, params int[] scores) =>
        visit with { Darts = scores.Select(s => new DartDto(s)).ToList() };

    [Fact]
    public void The_darts_count_as_many_as_darts_thrown_and_sum_to_the_score()
    {
        AssertConsistent(Throws(WithDarts(V(1, 60, 41), 20, 20, 20), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(V(1, 41, 0, 2), 1, 40)));

        AssertInconsistent(Throws(WithDarts(V(1, 60, 41), 20, 20), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(V(1, 41, 0, 2), 1, 40)), "visits[0].darts");
        AssertInconsistent(Throws(WithDarts(V(1, 60, 41), 20, 20, 21), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(V(1, 41, 0, 2), 1, 40)), "visits[0].darts");
        AssertInconsistent(Throws(WithDarts(V(1, 60, 41), 20, 20, 20), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(V(1, 41, 0, 2), 1, 20, 20)), "visits[2].darts");
        AssertInconsistent(Throws(WithDarts(V(1, 60, 41), 20, 20, 20), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(V(1, 41, 0, 2), 41)), "visits[2].darts");
    }

    [Fact]
    public void A_bust_lists_one_to_three_darts_whatever_they_score()
    {
        var bust = V(1, 0, 41, bust: true);

        AssertConsistent(Throws(WithDarts(V(1, 60, 41), 20, 20, 20), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(bust, 60), WithDarts(V(1, 41, 0, 2), 1, 40)));
        AssertConsistent(Throws(WithDarts(V(1, 60, 41), 20, 20, 20), WithDarts(V(2, 45, 56), 25, 20, 0), WithDarts(bust, 20, 60), WithDarts(V(1, 41, 0, 2), 1, 40)));
    }

    // --- Checkout statistics ---

    private static Envelope<MatchDto> Stats(params CheckoutStatDto[] stats) => Valid(m => m with { CheckoutStats = stats });

    [Fact]
    public void Checkout_statistics_with_a_matching_count_are_consistent()
    {
        AssertConsistent(Stats(new CheckoutStatDto(3, 1, Erika), new CheckoutStatDto(2, 0, Max)));
        AssertConsistent(Stats(new CheckoutStatDto(3, 1, Side: 1), new CheckoutStatDto(2, 0, Side: 2)));
        AssertConsistent(Stats(new CheckoutStatDto(1, 1, Side: 1)));
    }

    [Fact]
    public void An_entry_names_exactly_one_of_player_and_side()
    {
        AssertInconsistent(Stats(new CheckoutStatDto(3, 1, Erika, 1)), "checkout_stats[0]");
        AssertInconsistent(Stats(new CheckoutStatDto(3, 1)), "checkout_stats[0]");
    }

    [Fact]
    public void There_is_at_most_one_entry_per_player_and_per_side()
    {
        AssertInconsistent(Stats(new CheckoutStatDto(3, 1, Erika), new CheckoutStatDto(2, 1, new PlayerRefDto(" JANE doe"))), "checkout_stats[1]");
        AssertInconsistent(Stats(new CheckoutStatDto(3, 1, Side: 1), new CheckoutStatDto(3, 1, Side: 1)), "checkout_stats[1]");
    }

    [Fact]
    public void A_side_with_a_side_entry_has_no_player_entries()
    {
        AssertInconsistent(Stats(new CheckoutStatDto(3, 1, Side: 1), new CheckoutStatDto(3, 1, Erika)), "checkout_stats");
        AssertInconsistent(Stats(new CheckoutStatDto(3, 1, Erika), new CheckoutStatDto(3, 1, Side: 1)), "checkout_stats");
        AssertConsistent(Stats(new CheckoutStatDto(3, 1, Side: 1), new CheckoutStatDto(2, 0, Max)));
    }

    [Fact]
    public void The_hits_are_at_most_the_attempts()
    {
        AssertInconsistent(Stats(new CheckoutStatDto(1, 2, Erika)), "checkout_stats[0].checkout_hits");
        AssertInconsistent(Stats(new CheckoutStatDto(0, 1, Side: 1)), "checkout_stats[0].checkout_hits");
        AssertConsistent(Stats(new CheckoutStatDto(1, 1, Side: 1)));
    }

    [Fact]
    public void The_hits_equal_the_checkouts_in_the_visits()
    {
        AssertInconsistent(Stats(new CheckoutStatDto(5, 2, Side: 1)), "checkout_stats[0].checkout_hits");
        AssertInconsistent(Stats(new CheckoutStatDto(5, 1, Side: 2)), "checkout_stats[0].checkout_hits");
        AssertInconsistent(Stats(new CheckoutStatDto(5, 0, Erika)), "checkout_stats[0].checkout_hits");
        AssertInconsistent(Stats(new CheckoutStatDto(5, 1, Max)), "checkout_stats[0].checkout_hits");
    }

    [Fact]
    public void The_player_check_needs_every_visit_of_the_side_to_name_its_player()
    {
        var message = Valid(m => m with
        {
            Legs = [m.Legs![0] with { Visits = [V(1, 60, 41, withPlayer: false), V(2, 45, 56), V(1, 41, 0, 2)] }],
            CheckoutStats = [new CheckoutStatDto(5, 0, Erika)],
        });

        AssertConsistent(message); // side 1 does not name its player on every visit: the hits cannot be compared

        var sideEntry = message.With(m => m with { CheckoutStats = [new CheckoutStatDto(5, 0, Side: 1)] });
        AssertInconsistent(sideEntry, "checkout_stats[0].checkout_hits");
    }

    [Fact]
    public void Without_visits_the_hits_cannot_be_compared()
    {
        var message = Valid(m => m with { DetailLevel = OdmpDetailLevels.Result, Legs = null, CheckoutStats = [new CheckoutStatDto(12, 4, Erika), new CheckoutStatDto(9, 2, Max)] });

        AssertConsistent(message);
        AssertInconsistent(message.With(m => m with { CheckoutStats = [new CheckoutStatDto(1, 2, Erika)] }), "checkout_stats[0].checkout_hits");
    }

    // --- Validate: format first, then consistency ---

    [Fact]
    public void Validate_reports_a_format_fault_before_a_consistency_fault()
    {
        var both = Valid(m => m with { MatchId = "match-12", Result = m.Result with { WinnerSide = null } });

        var result = OdmpValidator.Validate(both);

        Assert.Equal(OdmpErrorCodes.InvalidMessage, result.First!.Code);
        Assert.DoesNotContain(result.Issues, i => i.Code == Inconsistent);
    }

    [Fact]
    public void Validate_reports_the_consistency_faults_of_a_well_formed_message()
    {
        var result = OdmpValidator.Validate(Valid(m => m with { Result = m.Result with { WinnerSide = null } }));

        Assert.False(result.IsValid);
        Assert.Equal(Inconsistent, result.First!.Code);
    }

    [Fact]
    public void A_deletion_has_nothing_to_keep_consistent()
    {
        var deletion = new Envelope<DeletionDto>(OdmpProtocol.V1, OdmpTypes.MatchDeleted, Time, new SourceDto("c", "1"), new DeletionDto(MatchId, 4));

        Assert.True(OdmpValidator.Validate(deletion).IsValid);
    }

    // --- The test vectors ---

    public static IEnumerable<object[]> ValidVectors() => ExampleFiles.ValidAndAccepted();

    public static IEnumerable<object[]> InvalidVectors() =>
        Directory.GetFiles(Path.Combine(ExampleFiles.Root, "invalid"), "*.json").Order(StringComparer.Ordinal)
            .Select(path => new object[] { "invalid/" + Path.GetFileName(path) });

    public static IEnumerable<object[]> InconsistentVectors() =>
        InvalidVectors().Where(args => JsonNode.Parse(ExampleFiles.Read((string)args[0]))!["_expect"]!["code"]!.GetValue<string>() == Inconsistent);

    private static Envelope<MatchDto> ReadMatch(string file)
    {
        var read = OdmpJson.Read<Envelope<MatchDto>>(ExampleFiles.Read(file));
        Assert.True(read.IsSuccess, $"{file}: {read.Error}");
        return read.Value;
    }

    [ExampleTheory]
    [MemberData(nameof(ValidVectors))]
    public void A_valid_or_accepted_vector_is_consistent(string file)
    {
        var json = ExampleFiles.Read(file);
        if (JsonNode.Parse(json)!["type"]!.GetValue<string>() == OdmpTypes.MatchDeleted)
        {
            return;
        }

        var result = OdmpValidator.ValidateConsistency(ReadMatch(file));

        Assert.True(result.IsValid, $"{file}: " + string.Join("; ", result.Issues.Select(i => $"{i.Path}: {i.Message}")));
    }

    [ExampleTheory]
    [MemberData(nameof(InconsistentVectors))]
    public void An_inconsistent_vector_gets_inconsistent_result(string file)
    {
        var message = ReadMatch(file);

        Assert.True(OdmpValidator.ValidateFormat(message).IsValid, $"{file} should be formally valid.");

        var result = OdmpValidator.ValidateConsistency(message);

        Assert.False(result.IsValid, $"{file} should be inconsistent.");
        Assert.All(result.Issues, i => Assert.Equal(Inconsistent, i.Code));
    }

    // The whole check (format, then consistency) answers every vector with the code of its _expect member.
    [ExampleTheory]
    [MemberData(nameof(InvalidVectors))]
    public void Validate_answers_every_invalid_vector_with_its_expected_code(string file)
    {
        var json = ExampleFiles.Read(file);
        var expected = JsonNode.Parse(json)!["_expect"]!["code"]!.GetValue<string>();

        var read = OdmpJson.Read<Envelope<MatchDto>>(json);
        var code = read.IsSuccess ? OdmpValidator.Validate(read.Value).First?.Code : OdmpErrorCodes.InvalidMessage;

        Assert.Equal(expected, code);
    }

    [ExampleTheory]
    [MemberData(nameof(ValidVectors))]
    public void Validate_accepts_every_valid_and_accepted_vector(string file)
    {
        var json = ExampleFiles.Read(file);
        if (JsonNode.Parse(json)!["type"]!.GetValue<string>() == OdmpTypes.MatchDeleted)
        {
            var deletion = OdmpJson.Read<Envelope<DeletionDto>>(json);
            Assert.True(OdmpValidator.Validate(deletion.Value!).IsValid);
            return;
        }

        var result = OdmpValidator.Validate(ReadMatch(file));

        Assert.True(result.IsValid, $"{file}: " + string.Join("; ", result.Issues.Select(i => $"{i.Code} {i.Path}: {i.Message}")));
    }
}

internal static class MessageEditing
{
    public static Envelope<MatchDto> With(this Envelope<MatchDto> message, string? type = null) =>
        type is null ? message : message with { Type = type };

    public static Envelope<MatchDto> With(this Envelope<MatchDto> message, Func<MatchDto, MatchDto> edit) =>
        message with { Payload = edit(message.Payload) };

    public static Envelope<MatchDto> WithEnded(this Envelope<MatchDto> message, DateTimeOffset? endedAt) =>
        message with { Payload = message.Payload with { EndedAt = endedAt } };
}
