using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchSessionUndoTests
{
    private sealed class Harness
    {
        public required FakeClock Clock { get; init; }

        public required MatchSession Session { get; init; }

        public List<MatchChangedEventArgs> Events { get; } = [];

        public MatchSnapshot Snapshot => Session.Snapshot;
    }

    // Start score 40 by default so that a leg is won with one call (40 = D20).
    private static GameRules Rules(int firstTo, int? setsToWin = null, int? maxRounds = null, int startScore = 40) =>
        GameRules.FromFirstTo(firstTo, startScore: startScore, setsToWin: setsToWin, maxRounds: maxRounds).Value!;

    private static Harness Started(GameRules rules, int starter = 0)
    {
        var clock = new FakeClock();
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(rules, sides, true, clock, new SequenceIds()).Value!;
        var harness = new Harness { Clock = clock, Session = session };
        session.Start(starter);
        session.MatchChanged += (_, e) => harness.Events.Add(e);
        return harness;
    }

    private static void WinLeg(MatchSession session, int winner)
    {
        while (session.Snapshot.SideToThrow != winner)
        {
            Assert.Equal(EntryStatus.Accepted, session.EnterScore(0).Status);
        }

        Assert.Equal(EntryStatus.Accepted, session.CheckoutRemaining(1).Status);
    }

    private static void Undo(Harness harness)
    {
        var result = harness.Session.Undo();
        Assert.Equal(EntryStatus.Accepted, result.Status);
    }

    // --- Nothing to undo ---

    [Fact]
    public void There_is_nothing_to_undo_before_the_first_visit()
    {
        var clock = new FakeClock();
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(Rules(2), sides, true, clock, new SequenceIds()).Value!;

        Assert.Equal("undo.nothing", session.Undo().Rejection?.Code); // still in setup

        session.Start(0);
        var events = new List<MatchChangedEventArgs>();
        session.MatchChanged += (_, e) => events.Add(e);

        var result = session.Undo();

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("undo.nothing", result.Rejection?.Code);
        Assert.Empty(events);
        Assert.Equal(MatchPhase.Running, session.Snapshot.Phase);
    }

    // --- Within a leg ---

    [Fact]
    public void Undo_removes_the_last_visit_and_it_can_be_repeated()
    {
        var harness = Started(Rules(2, startScore: 501));
        harness.Session.EnterScore(60);
        harness.Session.EnterScore(45);
        harness.Session.EnterScore(100);
        harness.Events.Clear();

        Undo(harness);

        var leg = harness.Snapshot.Legs[0];
        Assert.Equal(2, leg.Visits.Count);
        Assert.Equal(0, harness.Snapshot.SideToThrow); // the side of the undone visit throws again
        Assert.Equal<int>([441, 456], harness.Snapshot.CurrentLeg!.Remaining);
        var changed = Assert.Single(harness.Events);
        Assert.Equal(MatchChangeReason.Undone, changed.Reason);
        Assert.Same(harness.Snapshot, changed.Snapshot);

        Undo(harness);
        Undo(harness);

        Assert.Empty(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(0, harness.Snapshot.SideToThrow);
        Assert.Equal<int>([501, 501], harness.Snapshot.CurrentLeg!.Remaining);
        Assert.Equal("undo.nothing", harness.Session.Undo().Rejection?.Code);
    }

    [Fact]
    public void A_bust_can_be_undone()
    {
        var harness = Started(Rules(2, startScore: 501));
        harness.Session.EnterBust();

        Undo(harness);

        Assert.Empty(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(0, harness.Snapshot.SideToThrow);
    }

    [Fact]
    public void A_rejected_input_leaves_no_step_to_undo()
    {
        var harness = Started(Rules(2, startScore: 501));
        harness.Session.EnterScore(60);
        harness.Session.EnterScore(999);       // rejected
        harness.Session.EnterScore(0);

        Undo(harness);

        var visit = Assert.Single(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(60, visit.Score);
    }

    [Fact]
    public void Undo_drops_a_pending_checkout()
    {
        var harness = Started(Rules(2, startScore: 100));
        harness.Session.EnterScore(60);
        harness.Session.EnterScore(0);
        Assert.Equal(EntryStatus.CheckoutCandidate, harness.Session.EnterScore(40).Status);

        Undo(harness);

        Assert.Equal("entry.no_candidate", harness.Session.ConfirmCheckout(2).Rejection?.Code);
    }

    // --- Across the end of a leg ---

    [Fact]
    public void Undoing_a_checkout_reopens_the_leg_and_takes_back_the_count()
    {
        var harness = Started(Rules(3));
        WinLeg(harness.Session, 0);
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Legs);
        Assert.Equal(2, harness.Snapshot.Legs.Count);
        harness.Events.Clear();

        Undo(harness);

        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Running, snapshot.Phase);
        Assert.Single(snapshot.Legs);
        Assert.Null(snapshot.Legs[0].EndedBy);
        Assert.Null(snapshot.Legs[0].WinnerSide);
        Assert.Empty(snapshot.Legs[0].Visits);
        Assert.Equal<int>([0, 0], snapshot.Result.Legs);
        Assert.Equal<int>([40, 40], snapshot.CurrentLeg!.Remaining);
        Assert.Equal(0, snapshot.SideToThrow);
        Assert.Equal(MatchChangeReason.Undone, Assert.Single(harness.Events).Reason);
    }

    [Fact]
    public void Undo_goes_back_over_the_boundary_between_legs_step_by_step()
    {
        var harness = Started(Rules(3));
        WinLeg(harness.Session, 0);           // leg 1; leg 2 starts with side 1
        harness.Session.EnterScore(0);        // side 1 in leg 2

        Undo(harness);                         // the visit in leg 2
        Assert.Equal(2, harness.Snapshot.Legs.Count);
        Assert.Empty(harness.Snapshot.Legs[1].Visits);
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Legs);

        Undo(harness);                         // the checkout of leg 1
        Assert.Single(harness.Snapshot.Legs);
        Assert.Null(harness.Snapshot.Legs[0].EndedBy);

        Assert.Equal("undo.nothing", harness.Session.Undo().Rejection?.Code);
    }

    [Fact]
    public void After_undoing_a_checkout_the_leg_can_be_finished_again_with_the_same_outcome()
    {
        var harness = Started(Rules(3));
        WinLeg(harness.Session, 0);
        var first = harness.Snapshot;

        Undo(harness);
        harness.Session.CheckoutRemaining(1);

        Assert.Equal(first.Legs.Count, harness.Snapshot.Legs.Count);
        Assert.Equal<int>([.. first.Result.Legs], [.. harness.Snapshot.Result.Legs]);
        Assert.Equal(first.Legs[1].StarterSide, harness.Snapshot.Legs[1].StarterSide);
    }

    // --- Across the end of the match ---

    [Fact]
    public void Undoing_the_last_checkout_reopens_a_finished_match()
    {
        var harness = Started(Rules(2));
        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 0);
        var finished = harness.Snapshot;
        Assert.Equal(MatchPhase.Finished, finished.Phase);
        Assert.NotNull(finished.EndedAt);
        harness.Events.Clear();

        Undo(harness);

        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Running, snapshot.Phase);
        Assert.Equal(MatchOutcome.InProgress, snapshot.Result.Outcome);
        Assert.Null(snapshot.EndedAt);
        Assert.Equal<int>([1, 0], snapshot.Result.Legs);
        Assert.Equal(2, snapshot.Legs.Count);
        Assert.Null(snapshot.Legs[1].EndedBy);
        Assert.Single(snapshot.Legs[1].Visits); // side 1's visit before the checkout is still there
        Assert.Equal(0, snapshot.SideToThrow);
        Assert.Equal(MatchChangeReason.Undone, Assert.Single(harness.Events).Reason);

        // Play can go on and ends the match again.
        harness.Session.CheckoutRemaining(1);
        Assert.Equal(MatchPhase.Finished, harness.Snapshot.Phase);
        Assert.Equal(MatchOutcome.Won(0), harness.Snapshot.Result.Outcome);
    }

    [Fact]
    public void Undoing_a_drawn_end_by_max_legs_reopens_the_match()
    {
        var rules = GameRules.FromFirstTo(4, startScore: 40, maxLegs: 2).Value!;
        var harness = Started(rules);
        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 1);
        Assert.Equal(MatchOutcome.Drawn, harness.Snapshot.Result.Outcome);

        Undo(harness);

        Assert.Equal(MatchPhase.Running, harness.Snapshot.Phase);
        Assert.Equal(MatchOutcome.InProgress, harness.Snapshot.Result.Outcome);
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Legs);
    }

    [Fact]
    public void Undo_after_a_manual_end_takes_the_end_back_and_keeps_the_leg_running()
    {
        var harness = Started(Rules(3, startScore: 501));
        harness.Session.EnterScore(60);
        harness.Session.EnterScore(45);
        harness.Session.EndMatch(MatchOutcome.Won(1));
        Assert.Equal(LegEnd.Abandoned, harness.Snapshot.Legs[0].EndedBy);
        harness.Events.Clear();

        Undo(harness);

        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Running, snapshot.Phase);
        Assert.Equal(MatchOutcome.InProgress, snapshot.Result.Outcome);
        Assert.Null(snapshot.EndedAt);
        Assert.Null(snapshot.Legs[0].EndedBy);
        Assert.Equal(2, snapshot.Legs[0].Visits.Count);
        Assert.Equal(0, snapshot.SideToThrow);
        Assert.Equal(MatchChangeReason.Undone, Assert.Single(harness.Events).Reason);

        // The visits are still undoable one by one afterwards.
        Undo(harness);
        Assert.Single(harness.Snapshot.Legs[0].Visits);
    }

    [Fact]
    public void Undoing_a_manual_end_brings_back_the_leg_that_was_dropped()
    {
        var harness = Started(Rules(3));
        WinLeg(harness.Session, 0);                       // leg 2 is open and empty
        harness.Session.EndMatch(MatchOutcome.Abandoned); // the empty leg is dropped
        Assert.Single(harness.Snapshot.Legs);

        Undo(harness);

        Assert.Equal(2, harness.Snapshot.Legs.Count);
        Assert.Empty(harness.Snapshot.Legs[1].Visits);
        Assert.Equal(MatchPhase.Running, harness.Snapshot.Phase);
    }

    // --- Sets ---

    [Fact]
    public void Undoing_a_set_win_takes_the_set_counts_back()
    {
        var harness = Started(Rules(1, setsToWin: 2));
        WinLeg(harness.Session, 0);
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Sets!);
        Assert.Equal(2, harness.Snapshot.Legs[1].Set);

        Undo(harness);

        var result = harness.Snapshot.Result;
        Assert.Equal<int>([0, 0], result.Sets!);
        Assert.Equal<int>([0, 0], result.Legs);
        Assert.Single(result.SetScores!);
        Assert.Equal<int>([0, 0], result.SetScores![0]);
        Assert.Equal<int?>([null], result.SetWinners!);
        Assert.Single(harness.Snapshot.Legs);
        Assert.Equal(1, harness.Snapshot.Legs[0].Set);

        // Winning it again leads to the same next set, opened by the same side.
        WinLeg(harness.Session, 0);
        Assert.Equal(2, harness.Snapshot.Legs[1].Set);
        Assert.Equal(1, harness.Snapshot.Legs[1].StarterSide);
    }

    [Fact]
    public void Undoing_the_match_winning_set_reopens_the_match()
    {
        var harness = Started(Rules(1, setsToWin: 2));
        WinLeg(harness.Session, 1);
        WinLeg(harness.Session, 1);
        Assert.Equal(MatchOutcome.Won(1), harness.Snapshot.Result.Outcome);

        Undo(harness);

        Assert.Equal(MatchPhase.Running, harness.Snapshot.Phase);
        Assert.Equal<int>([0, 1], harness.Snapshot.Result.Sets!);
        Assert.Equal(MatchOutcome.InProgress, harness.Snapshot.Result.Outcome);
    }

    // --- Round limit ---

    [Fact]
    public void The_round_limit_decision_can_be_undone_before_the_last_visit()
    {
        var harness = Started(Rules(2, maxRounds: 1));
        harness.Session.EnterScore(0);
        harness.Session.EnterScore(0);
        harness.Session.ResolveRoundLimit(1);
        Assert.Equal<int>([0, 1], harness.Snapshot.Result.Legs);

        Undo(harness);                         // the decision
        Assert.True(harness.Snapshot.IsAwaitingRoundLimitDecision);
        Assert.Equal<int>([0, 0], harness.Snapshot.Result.Legs);
        Assert.Single(harness.Snapshot.Legs);

        Undo(harness);                         // the last visit
        Assert.False(harness.Snapshot.IsAwaitingRoundLimitDecision);
        Assert.Equal(1, harness.Snapshot.SideToThrow);
        Assert.Single(harness.Snapshot.Legs[0].Visits);
    }

    // --- Whole game ---

    [Fact]
    public void Undoing_everything_returns_to_the_start_of_the_match()
    {
        var harness = Started(Rules(2));
        WinLeg(harness.Session, 0);
        WinLeg(harness.Session, 1);
        WinLeg(harness.Session, 0);
        Assert.Equal(MatchPhase.Finished, harness.Snapshot.Phase);

        var steps = 0;
        while (harness.Session.Undo().Status == EntryStatus.Accepted)
        {
            steps++;
        }

        Assert.True(steps >= 3);
        var snapshot = harness.Snapshot;
        Assert.Equal(MatchPhase.Running, snapshot.Phase);
        var leg = Assert.Single(snapshot.Legs);
        Assert.Equal(1, leg.Number);
        Assert.Equal(0, leg.StarterSide);
        Assert.Empty(leg.Visits);
        Assert.Equal<int>([0, 0], snapshot.Result.Legs);
        Assert.Equal(MatchOutcome.InProgress, snapshot.Result.Outcome);
    }
}
