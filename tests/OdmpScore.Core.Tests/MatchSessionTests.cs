using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchSessionTests
{
    private static readonly string[] Names = ["Jane Doe", "John Smith", "Sam Spade"];

    private sealed class Harness
    {
        public required FakeClock Clock { get; init; }

        public required MatchSession Session { get; init; }

        public List<MatchChangedEventArgs> Events { get; } = [];

        public MatchSnapshot Snapshot => Session.Snapshot;

        public IEnumerable<MatchChangeReason> Reasons => Events.Select(e => e.Reason);
    }

    // Start score 40 so that a leg is won with one call (40 = D20).
    private static GameRules Rules(int firstTo, int? setsToWin = null, int? maxLegs = null, int? maxRounds = null, int startScore = 40) =>
        GameRules.FromFirstTo(firstTo, startScore: startScore, setsToWin: setsToWin, maxLegs: maxLegs, maxRounds: maxRounds).Value!;

    private static Harness New(GameRules rules, int sideCount = 2, bool changeStarter = true, int? secondSideStartScore = null)
    {
        var clock = new FakeClock();
        var sides = Enumerable.Range(0, sideCount)
            .Select(i => Side.Human(Names[i], i == 1 ? secondSideStartScore : null).Value!)
            .ToList();
        var created = MatchSession.Create(rules, sides, changeStarter, clock, new SequenceIds());
        Assert.True(created.IsSuccess, $"Error: {created.Error}");

        var harness = new Harness { Clock = clock, Session = created.Value };
        harness.Session.MatchChanged += (_, e) => harness.Events.Add(e);
        return harness;
    }

    private static Harness Started(GameRules rules, int starter = 0, int sideCount = 2, bool changeStarter = true)
    {
        var harness = New(rules, sideCount, changeStarter);
        Assert.Equal(EntryStatus.Accepted, harness.Session.Start(starter).Status);
        harness.Events.Clear();
        return harness;
    }

    // Lets the given side win the running leg: sides before it in the order of play enter a visit of 0.
    private static void WinLeg(MatchSession session, int winner)
    {
        while (session.Snapshot.SideToThrow != winner)
        {
            Assert.Equal(EntryStatus.Accepted, session.EnterScore(0).Status);
        }

        Assert.Equal(EntryStatus.Accepted, session.CheckoutRemaining(1).Status);
    }

    // --- Setup ---

    [Fact]
    public void A_new_session_waits_in_setup_with_id_and_time_from_the_services()
    {
        var harness = New(Rules(2));
        var snapshot = harness.Snapshot;

        Assert.Equal(MatchPhase.Setup, snapshot.Phase);
        Assert.Equal(new Guid("00000000-0000-4000-8000-000000000001"), snapshot.MatchId);
        Assert.Equal(harness.Clock.Now, snapshot.PlayedAt);
        Assert.Null(snapshot.EndedAt);
        Assert.Empty(snapshot.Legs);
        Assert.Null(snapshot.CurrentLeg);
        Assert.Null(snapshot.SideToThrow);
        Assert.Equal<int>([0, 0], snapshot.Result.Legs);
        Assert.Equal(MatchOutcome.InProgress, snapshot.Result.Outcome);
        Assert.Empty(harness.Events);
    }

    [Fact]
    public void Two_sides_with_the_same_identity_are_rejected()
    {
        var sides = new[] { Side.Human("John Smith").Value!, Side.Human("  john   SMITH ").Value! };

        var result = MatchSession.Create(Rules(2), sides, true, new FakeClock(), new SequenceIds());

        Assert.False(result.IsSuccess);
        Assert.Equal("setup.duplicate_player", result.Error.Code);
    }

    [Fact]
    public void A_match_needs_at_least_two_sides()
    {
        var result = MatchSession.Create(Rules(2), [Side.Human("John Smith").Value!], true, new FakeClock(), new SequenceIds());

        Assert.Equal("setup.sides", result.Error?.Code);
    }

    [Fact]
    public void Nothing_can_be_entered_before_the_match_has_started()
    {
        var harness = New(Rules(2));

        foreach (var result in new[]
        {
            harness.Session.EnterScore(20),
            harness.Session.EnterBust(),
            harness.Session.CheckoutRemaining(1),
            harness.Session.ConfirmCheckout(1),
            harness.Session.ResolveRoundLimit(0),
            harness.Session.EndMatch(MatchOutcome.Abandoned),
        })
        {
            Assert.Equal(EntryStatus.Rejected, result.Status);
            Assert.Equal("match.not_started", result.Rejection?.Code);
        }

        Assert.Empty(harness.Events);
    }

    [Fact]
    public void Starting_opens_leg_one_with_the_chosen_starter()
    {
        var harness = New(Rules(2));

        var result = harness.Session.Start(1);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Running, snapshot.Phase);
        var leg = Assert.Single(snapshot.Legs);
        Assert.Equal(1, leg.Number);
        Assert.Null(leg.Set);
        Assert.Equal(1, leg.StarterSide);
        Assert.Empty(leg.Visits);
        Assert.Null(leg.EndedBy);
        Assert.Equal(1, snapshot.SideToThrow);
        Assert.Equal<int>([40, 40], snapshot.CurrentLeg!.Remaining);
        Assert.Equal(MatchChangeReason.LegStarted, Assert.Single(harness.Events).Reason);
    }

    [Fact]
    public void With_sets_the_first_leg_belongs_to_set_one()
    {
        var harness = Started(Rules(2, setsToWin: 2));

        var leg = Assert.Single(harness.Snapshot.Legs);
        Assert.Equal(1, leg.Set);
        Assert.Equal(1, leg.Number);
    }

    [Fact]
    public void The_match_can_only_be_started_once_with_a_valid_starter()
    {
        var harness = New(Rules(2));

        Assert.Equal("match.starter_side", harness.Session.Start(2).Rejection?.Code);
        Assert.Equal("match.starter_side", harness.Session.Start(-1).Rejection?.Code);
        Assert.Equal(MatchPhase.Setup, harness.Snapshot.Phase);

        harness.Session.Start(0);
        harness.Events.Clear();

        var again = harness.Session.Start(1);

        Assert.Equal("match.already_started", again.Rejection?.Code);
        Assert.Empty(harness.Events);
        Assert.Equal(0, harness.Snapshot.Legs[0].StarterSide);
    }

    // --- Entering visits ---

    [Fact]
    public void A_visit_is_recorded_and_announced()
    {
        var harness = Started(Rules(2, startScore: 501), starter: 0);

        var result = harness.Session.EnterScore(60);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var visit = Assert.Single(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(60, visit.Score);
        Assert.Equal(441, visit.Remaining);
        Assert.Equal(1, harness.Snapshot.SideToThrow);
        var changed = Assert.Single(harness.Events);
        Assert.Equal(MatchChangeReason.VisitEntered, changed.Reason);
        Assert.Same(harness.Snapshot, changed.Snapshot);
    }

    [Fact]
    public void A_rejected_input_changes_nothing_and_raises_no_event()
    {
        var harness = Started(Rules(2));
        var before = harness.Snapshot;

        var result = harness.Session.EnterScore(41);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.exceeds_remaining", result.Rejection?.Code);
        Assert.Same(before, harness.Snapshot);
        Assert.Empty(harness.Events);
    }

    [Fact]
    public void The_bust_key_records_a_bust()
    {
        var harness = Started(Rules(2, startScore: 501));

        harness.Session.EnterBust();

        var visit = Assert.Single(harness.Snapshot.Legs[0].Visits);
        Assert.True(visit.Bust);
        Assert.Equal(501, visit.Remaining);
        Assert.Equal(MatchChangeReason.VisitEntered, Assert.Single(harness.Events).Reason);
    }

    [Fact]
    public void An_impossible_sum_is_accepted_with_a_warning_or_rejected_when_blocking()
    {
        var harness = Started(Rules(2, startScore: 501));

        var warned = harness.Session.EnterScore(179);
        Assert.Equal(EntryStatus.Accepted, warned.Status);
        Assert.Equal("entry.impossible_score", warned.Warning?.Code);

        var blocked = harness.Session.EnterScore(179, ImpossibleScorePolicy.Block);
        Assert.Equal(EntryStatus.Rejected, blocked.Status);
        Assert.Single(harness.Snapshot.Legs[0].Visits);
    }

    [Fact]
    public void A_snapshot_stays_as_it_was_when_play_goes_on()
    {
        var harness = Started(Rules(2, startScore: 501));
        harness.Session.EnterScore(60);
        var old = harness.Snapshot;

        harness.Session.EnterScore(45);

        Assert.Single(old.Legs[0].Visits);
        Assert.Equal(2, harness.Snapshot.Legs[0].Visits.Count);
    }

    // --- Checkout flow ---

    [Fact]
    public void A_sum_that_finishes_the_leg_must_be_confirmed_with_the_dart_count()
    {
        var harness = Started(Rules(2));

        var candidate = harness.Session.EnterScore(40);

        Assert.Equal(EntryStatus.CheckoutCandidate, candidate.Status);
        Assert.Equal<int>([1, 2, 3], candidate.CheckoutDartCounts);
        Assert.Empty(harness.Snapshot.Legs[0].Visits);
        Assert.Empty(harness.Events);

        var confirmed = harness.Session.ConfirmCheckout(2);

        Assert.Equal(EntryStatus.Accepted, confirmed.Status);
        var finished = harness.Snapshot.Legs[0];
        Assert.Equal(LegEnd.Checkout, finished.EndedBy);
        Assert.Equal(0, finished.WinnerSide);
        Assert.Equal(2, finished.Visits[^1].DartsThrown);
    }

    [Fact]
    public void A_checkout_can_be_cancelled()
    {
        var harness = Started(Rules(2));
        harness.Session.EnterScore(40);

        harness.Session.CancelCheckout();

        Assert.Equal("entry.no_candidate", harness.Session.ConfirmCheckout(2).Rejection?.Code);
        Assert.Empty(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(0, harness.Snapshot.SideToThrow);
    }

    [Fact]
    public void A_wrong_dart_count_keeps_the_checkout_open_for_another_choice()
    {
        var harness = Started(Rules(2, startScore: 60));
        harness.Session.EnterScore(60);

        var wrong = harness.Session.ConfirmCheckout(1); // 60 needs at least two darts

        Assert.Equal("entry.checkout_darts", wrong.Rejection?.Code);
        Assert.Equal(EntryStatus.Accepted, harness.Session.ConfirmCheckout(2).Status);
    }

    [Fact]
    public void Another_input_drops_a_pending_checkout()
    {
        var harness = Started(Rules(2, startScore: 100));
        harness.Session.EnterScore(100);

        harness.Session.EnterBust();

        Assert.Equal("entry.no_candidate", harness.Session.ConfirmCheckout(2).Rejection?.Code);
    }

    [Fact]
    public void Rest_in_n_darts_finishes_the_leg_directly()
    {
        var harness = Started(Rules(2));

        var result = harness.Session.CheckoutRemaining(3);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Equal(3, harness.Snapshot.Legs[0].Visits[^1].DartsThrown);
        Assert.Equal(MatchChangeReason.LegEnded, Assert.Single(harness.Events).Reason);
    }

    // --- Leg end, next leg, match end ---

    [Fact]
    public void After_a_leg_the_next_leg_starts_with_the_next_starter()
    {
        var harness = Started(Rules(3), starter: 0);

        WinLeg(harness.Session, 0);

        var snapshot = harness.Snapshot;
        Assert.Equal(2, snapshot.Legs.Count);
        Assert.Equal(LegEnd.Checkout, snapshot.Legs[0].EndedBy);
        Assert.Equal(2, snapshot.Legs[1].Number);
        Assert.Equal(1, snapshot.Legs[1].StarterSide);
        Assert.Null(snapshot.Legs[1].EndedBy);
        Assert.Equal(1, snapshot.SideToThrow);
        Assert.Equal<int>([1, 0], snapshot.Result.Legs);
        Assert.Equal(MatchPhase.Running, snapshot.Phase);
        Assert.Equal(MatchChangeReason.LegEnded, harness.Events[^1].Reason);
    }

    [Fact]
    public void The_starter_alternates_with_two_sides_and_rotates_with_three()
    {
        var two = Started(Rules(5), starter: 0);
        for (var i = 0; i < 3; i++)
        {
            WinLeg(two.Session, 0);
        }

        Assert.Equal<int>([0, 1, 0, 1], two.Snapshot.Legs.Select(l => l.StarterSide).ToArray());

        var three = Started(Rules(5), starter: 1, sideCount: 3);
        for (var i = 0; i < 3; i++)
        {
            WinLeg(three.Session, 0);
        }

        Assert.Equal<int>([1, 2, 0, 1], three.Snapshot.Legs.Select(l => l.StarterSide).ToArray());
    }

    [Fact]
    public void The_match_ends_when_a_side_has_won_enough_legs()
    {
        var harness = Started(Rules(2), starter: 0);
        harness.Clock.Advance(TimeSpan.FromMinutes(41));

        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 0);

        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Finished, snapshot.Phase);
        Assert.Equal(MatchOutcome.Won(0), snapshot.Result.Outcome);
        Assert.Equal<int>([2, 0], snapshot.Result.Legs);
        Assert.Equal(harness.Clock.Now, snapshot.EndedAt);
        Assert.Null(snapshot.CurrentLeg);
        Assert.Null(snapshot.SideToThrow);
        Assert.Equal(2, snapshot.Legs.Count);
        Assert.All(snapshot.Legs, l => Assert.Equal(LegEnd.Checkout, l.EndedBy));
        Assert.Equal(MatchChangeReason.MatchEnded, harness.Events[^1].Reason);
    }

    [Fact]
    public void A_finished_match_takes_no_more_commands()
    {
        var harness = Started(Rules(1));
        WinLeg(harness.Session, 0);
        harness.Events.Clear();
        var before = harness.Snapshot;

        foreach (var result in new[]
        {
            harness.Session.EnterScore(20),
            harness.Session.EnterBust(),
            harness.Session.CheckoutRemaining(1),
            harness.Session.ConfirmCheckout(1),
            harness.Session.ResolveRoundLimit(0),
            harness.Session.EndMatch(MatchOutcome.Abandoned),
            harness.Session.Start(0),
        })
        {
            Assert.Equal(EntryStatus.Rejected, result.Status);
            Assert.True(result.Rejection!.Code is "match.finished" or "match.already_started", result.Rejection.Code);
        }

        Assert.Same(before, harness.Snapshot);
        Assert.Empty(harness.Events);
    }

    [Fact]
    public void The_end_time_is_never_before_the_start_time()
    {
        var harness = Started(Rules(1));
        harness.Clock.Advance(TimeSpan.FromMinutes(-5));

        WinLeg(harness.Session, 0);

        Assert.Equal(harness.Snapshot.PlayedAt, harness.Snapshot.EndedAt);
    }

    [Fact]
    public void Events_follow_the_game()
    {
        var harness = New(Rules(1));

        harness.Session.Start(0);
        harness.Session.EnterScore(0);
        harness.Session.CheckoutRemaining(1);

        Assert.Equal<MatchChangeReason>(
            [MatchChangeReason.LegStarted, MatchChangeReason.VisitEntered, MatchChangeReason.MatchEnded],
            harness.Reasons.ToArray());
        Assert.Equal(MatchOutcome.Won(1), harness.Snapshot.Result.Outcome);
    }

    [Fact]
    public void A_handicap_start_score_applies_in_every_leg()
    {
        var harness = New(Rules(3, startScore: 100), secondSideStartScore: 40);
        harness.Session.Start(1);

        Assert.Equal<int>([100, 40], harness.Snapshot.CurrentLeg!.Remaining);
        harness.Session.CheckoutRemaining(2); // side 1 finishes from its 40

        Assert.Equal<int>([0, 1], harness.Snapshot.Result.Legs);
        Assert.Equal<int>([100, 40], harness.Snapshot.CurrentLeg!.Remaining);
    }

    // --- max_legs ---

    [Fact]
    public void Max_legs_with_an_equal_score_ends_the_match_drawn()
    {
        var harness = Started(Rules(4, maxLegs: 2));

        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 1);

        Assert.Equal(MatchPhase.Finished, harness.Snapshot.Phase);
        Assert.Equal(MatchOutcome.Drawn, harness.Snapshot.Result.Outcome);
        Assert.Equal<int>([1, 1], harness.Snapshot.Result.Legs);
        Assert.Null(harness.Snapshot.Result.Outcome.WinnerSide);
    }

    // --- Sets ---

    [Fact]
    public void A_won_set_opens_the_next_set_and_the_result_shows_the_sets()
    {
        var harness = Started(Rules(1, setsToWin: 2), starter: 0);

        WinLeg(harness.Session, 0);

        var snapshot = harness.Snapshot;
        Assert.Equal(2, snapshot.Legs.Count);
        Assert.Equal(2, snapshot.Legs[1].Set);
        Assert.Equal(1, snapshot.Legs[1].Number);
        Assert.Equal<int>([1, 0], snapshot.Result.Legs);
        Assert.Equal<int>([1, 0], snapshot.Result.Sets!);
        Assert.Equal(2, snapshot.Result.SetScores!.Count);
        Assert.Equal<int>([1, 0], snapshot.Result.SetScores[0]);
        Assert.Equal<int>([0, 0], snapshot.Result.SetScores[1]);
        Assert.Equal<int?>([0, null], snapshot.Result.SetWinners!);
    }

    [Fact]
    public void With_the_option_on_the_opener_changes_with_each_set()
    {
        var harness = Started(Rules(1, setsToWin: 3), starter: 0, changeStarter: true);

        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 0);

        Assert.Equal<int>([0, 1, 0], harness.Snapshot.Legs.Select(l => l.StarterSide).ToArray());
    }

    [Fact]
    public void With_the_option_off_the_same_side_opens_every_set()
    {
        var harness = Started(Rules(1, setsToWin: 3), starter: 0, changeStarter: false);

        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 0);

        Assert.Equal<int>([0, 0, 0], harness.Snapshot.Legs.Select(l => l.StarterSide).ToArray());
    }

    [Fact]
    public void Within_a_set_the_legs_rotate_and_a_set_is_won_by_legs()
    {
        var harness = Started(Rules(2, setsToWin: 2), starter: 0);

        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 1);
        WinLeg(harness.Session, 0);

        var legs = harness.Snapshot.Legs;
        Assert.Equal<int>([0, 1, 0, 1], legs.Select(l => l.StarterSide).ToArray());
        Assert.Equal<int?>([1, 1, 1, 2], legs.Select(l => l.Set).ToArray());
        Assert.Equal<int>([1, 2, 3, 1], legs.Select(l => l.Number).ToArray());
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Sets!);
        Assert.Equal<int>([2, 1], harness.Snapshot.Result.SetScores![0]);
    }

    [Fact]
    public void The_match_is_won_with_the_last_needed_set()
    {
        var harness = Started(Rules(1, setsToWin: 2));

        WinLeg(harness.Session, 1);
        WinLeg(harness.Session, 1);

        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Finished, snapshot.Phase);
        Assert.Equal(MatchOutcome.Won(1), snapshot.Result.Outcome);
        Assert.Equal<int>([0, 2], snapshot.Result.Sets!);
        Assert.Equal<int>([0, 2], snapshot.Result.Legs);
        Assert.Equal<int?>([1, 1], snapshot.Result.SetWinners!);
    }

    [Fact]
    public void Without_sets_the_set_members_of_the_result_are_empty()
    {
        var harness = Started(Rules(2));

        Assert.Null(harness.Snapshot.Result.Sets);
        Assert.Null(harness.Snapshot.Result.SetScores);
        Assert.Null(harness.Snapshot.Result.SetWinners);
    }

    // --- Round limit ---

    [Fact]
    public void At_the_round_limit_the_session_waits_for_the_winner_to_be_named()
    {
        var harness = Started(Rules(2, maxRounds: 1));

        harness.Session.EnterScore(0);
        harness.Session.EnterScore(0);

        var waiting = harness.Snapshot;
        Assert.True(waiting.IsAwaitingRoundLimitDecision);
        Assert.Null(waiting.SideToThrow);
        Assert.Equal(MatchChangeReason.VisitEntered, harness.Events[^1].Reason);
        Assert.Equal("entry.round_limit_reached", harness.Session.EnterScore(10).Rejection?.Code);

        var resolved = harness.Session.ResolveRoundLimit(1);

        Assert.Equal(EntryStatus.Accepted, resolved.Status);
        var snapshot = harness.Snapshot;
        Assert.False(snapshot.IsAwaitingRoundLimitDecision);
        Assert.Equal(LegEnd.RoundLimit, snapshot.Legs[0].EndedBy);
        Assert.Equal(1, snapshot.Legs[0].WinnerSide);
        Assert.Equal<int>([0, 1], snapshot.Result.Legs);
        Assert.Equal(2, snapshot.Legs.Count);
        Assert.Equal(MatchChangeReason.LegEnded, harness.Events[^1].Reason);
    }

    [Fact]
    public void A_round_limit_leg_without_a_winner_counts_for_nobody()
    {
        var harness = Started(Rules(2, maxRounds: 1));
        harness.Session.EnterScore(0);
        harness.Session.EnterScore(0);

        harness.Session.ResolveRoundLimit(null);

        Assert.Null(harness.Snapshot.Legs[0].WinnerSide);
        Assert.Equal(LegEnd.RoundLimit, harness.Snapshot.Legs[0].EndedBy);
        Assert.Equal<int>([0, 0], harness.Snapshot.Result.Legs);
        Assert.Equal(1, harness.Snapshot.Legs[1].StarterSide);
    }

    [Fact]
    public void The_round_limit_decision_can_end_the_match_through_max_legs()
    {
        var harness = Started(Rules(2, maxLegs: 1, maxRounds: 1));
        harness.Session.EnterScore(0);
        harness.Session.EnterScore(0);

        harness.Session.ResolveRoundLimit(null);

        Assert.Equal(MatchPhase.Finished, harness.Snapshot.Phase);
        Assert.Equal(MatchOutcome.Drawn, harness.Snapshot.Result.Outcome);
        Assert.Equal(MatchChangeReason.MatchEnded, harness.Events[^1].Reason);
    }

    // --- Manual end ---

    [Fact]
    public void Ending_by_hand_abandons_the_running_leg_and_keeps_its_visits()
    {
        var harness = Started(Rules(3, startScore: 501));
        WinFirstLeg501(harness);
        harness.Session.EnterScore(60);
        harness.Session.EnterScore(45);
        harness.Clock.Advance(TimeSpan.FromMinutes(30));
        harness.Events.Clear();

        var result = harness.Session.EndMatch(MatchOutcome.Won(1));

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Finished, snapshot.Phase);
        Assert.Equal(MatchOutcome.Won(1), snapshot.Result.Outcome);
        Assert.Equal(harness.Clock.Now, snapshot.EndedAt);
        Assert.Equal(2, snapshot.Legs.Count);
        var abandoned = snapshot.Legs[^1];
        Assert.Equal(LegEnd.Abandoned, abandoned.EndedBy);
        Assert.Null(abandoned.WinnerSide);
        Assert.Equal(2, abandoned.Visits.Count);
        Assert.Equal<int>([1, 0], snapshot.Result.Legs); // the abandoned leg does not count
        Assert.Null(snapshot.CurrentLeg);
        Assert.Equal(MatchChangeReason.MatchEnded, Assert.Single(harness.Events).Reason);
    }

    // Side 0 wins leg 1 of a 501 match by "rest in 3 darts" after reducing its score to a finish.
    private static void WinFirstLeg501(Harness harness)
    {
        var session = harness.Session;
        session.EnterScore(180);
        session.EnterScore(0);
        session.EnterScore(180);
        session.EnterScore(0);
        session.EnterScore(101);
        Assert.Equal(40, session.Snapshot.CurrentLeg!.Remaining[0]);
        session.EnterScore(0);
        Assert.Equal(EntryStatus.Accepted, session.CheckoutRemaining(2).Status);
    }

    [Fact]
    public void Ending_by_hand_can_declare_a_draw_or_no_result()
    {
        var drawn = Started(Rules(3));
        drawn.Session.EnterScore(0);
        drawn.Session.EndMatch(MatchOutcome.Drawn);
        Assert.Equal(MatchOutcome.Drawn, drawn.Snapshot.Result.Outcome);
        Assert.Equal(LegEnd.Abandoned, drawn.Snapshot.Legs[0].EndedBy);

        var abandoned = Started(Rules(3));
        abandoned.Session.EnterScore(0);
        abandoned.Session.EndMatch(MatchOutcome.Abandoned);
        Assert.Equal(MatchOutcome.Abandoned, abandoned.Snapshot.Result.Outcome);
        Assert.Equal(MatchPhase.Finished, abandoned.Snapshot.Phase);
    }

    [Fact]
    public void A_leg_that_has_not_been_thrown_in_is_dropped_when_the_match_is_ended()
    {
        var harness = Started(Rules(3));
        WinLeg(harness.Session, 0); // leg 2 is already open, nobody has thrown

        harness.Session.EndMatch(MatchOutcome.Abandoned);

        var leg = Assert.Single(harness.Snapshot.Legs);
        Assert.Equal(LegEnd.Checkout, leg.EndedBy);
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Legs);
    }

    [Fact]
    public void A_leg_waiting_for_the_round_limit_decision_is_abandoned_when_the_match_is_ended()
    {
        var harness = Started(Rules(3, maxRounds: 1));
        harness.Session.EnterScore(0);
        harness.Session.EnterScore(0);

        harness.Session.EndMatch(MatchOutcome.Won(0));

        var leg = Assert.Single(harness.Snapshot.Legs);
        Assert.Equal(LegEnd.Abandoned, leg.EndedBy);
        Assert.Equal(2, leg.Visits.Count);
    }

    [Fact]
    public void A_manual_result_must_name_a_real_side_and_a_finished_outcome()
    {
        var harness = Started(Rules(3));

        Assert.Equal("match.winner_side", harness.Session.EndMatch(MatchOutcome.Won(2)).Rejection?.Code);
        Assert.Equal("match.outcome", harness.Session.EndMatch(MatchOutcome.InProgress).Rejection?.Code);
        Assert.Equal(MatchPhase.Running, harness.Snapshot.Phase);
        Assert.Empty(harness.Events);
    }

    [Fact]
    public void Ending_the_match_drops_a_pending_checkout()
    {
        var harness = Started(Rules(3));
        harness.Session.EnterScore(40);

        harness.Session.EndMatch(MatchOutcome.Abandoned);

        Assert.Equal("match.finished", harness.Session.ConfirmCheckout(1).Rejection?.Code);
    }
}
