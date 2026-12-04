using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchSessionEditTests
{
    private sealed class Harness
    {
        public required FakeClock Clock { get; init; }

        public required MatchSession Session { get; init; }

        public List<MatchChangedEventArgs> Events { get; } = [];

        public MatchSnapshot Snapshot => Session.Snapshot;
    }

    private static GameRules Rules(int firstTo, int startScore) =>
        GameRules.FromFirstTo(firstTo, startScore: startScore).Value!;

    private static Harness Create(GameRules rules)
    {
        var clock = new FakeClock();
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(rules, sides, true, clock, new SequenceIds()).Value!;
        var harness = new Harness { Clock = clock, Session = session };
        session.MatchChanged += (_, e) => harness.Events.Add(e);
        return harness;
    }

    private static Harness Started(GameRules rules, int starter = 0)
    {
        var harness = Create(rules);
        harness.Session.Start(starter);
        harness.Events.Clear();
        return harness;
    }

    private static void Enter(MatchSession session, params int[] scores)
    {
        foreach (var score in scores)
        {
            Assert.Equal(EntryStatus.Accepted, session.EnterScore(score).Status);
        }
    }

    // --- Running leg ---

    [Fact]
    public void Editing_a_visit_of_the_running_leg_recomputes_and_announces_it()
    {
        var harness = Started(Rules(3, 501));
        Enter(harness.Session, 100, 60, 45);
        harness.Events.Clear();

        var result = harness.Session.EditVisit(0, 0, 140);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var leg = harness.Snapshot.Legs[0];
        Assert.Equal<int>([140, 60, 45], leg.Visits.Select(v => v.Score).ToArray());
        Assert.Equal<int>([361, 441, 316], leg.Visits.Select(v => v.Remaining).ToArray());
        Assert.Equal<int>([316, 441], harness.Snapshot.CurrentLeg!.Remaining);
        Assert.Equal(1, harness.Snapshot.SideToThrow);
        var changed = Assert.Single(harness.Events);
        Assert.Equal(MatchChangeReason.Edited, changed.Reason);
        Assert.Same(harness.Snapshot, changed.Snapshot);
    }

    [Fact]
    public void Play_goes_on_from_the_edited_remaining_score()
    {
        var harness = Started(Rules(3, 501));
        Enter(harness.Session, 100, 60, 45);
        harness.Session.EditVisit(0, 0, 140);

        Enter(harness.Session, 41);

        Assert.Equal<int>([316, 400], harness.Snapshot.CurrentLeg!.Remaining);
    }

    [Fact]
    public void Undo_takes_an_edit_back()
    {
        var harness = Started(Rules(3, 501));
        Enter(harness.Session, 100, 60);
        harness.Session.EditVisit(0, 0, 140);
        harness.Events.Clear();

        var undo = harness.Session.Undo();

        Assert.Equal(EntryStatus.Accepted, undo.Status);
        Assert.Equal(100, harness.Snapshot.Legs[0].Visits[0].Score);
        Assert.Equal(MatchChangeReason.Undone, Assert.Single(harness.Events).Reason);
        Assert.Equal(2, harness.Snapshot.Legs[0].Visits.Count);
    }

    [Fact]
    public void A_visit_can_be_edited_into_a_bust()
    {
        var harness = Started(Rules(3, 501));
        Enter(harness.Session, 100, 60);
        harness.Events.Clear();

        var result = harness.Session.EditVisitAsBust(0, 0);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var visit = harness.Snapshot.Legs[0].Visits[0];
        Assert.True(visit.Bust);
        Assert.Equal(501, visit.Remaining);
        Assert.Equal(MatchChangeReason.Edited, Assert.Single(harness.Events).Reason);
    }

    [Fact]
    public void An_impossible_sum_comes_back_as_a_warning_or_is_blocked()
    {
        var harness = Started(Rules(3, 501));
        Enter(harness.Session, 100, 60);

        var warned = harness.Session.EditVisit(0, 0, 179);
        Assert.Equal(EntryStatus.Accepted, warned.Status);
        Assert.Equal("entry.impossible_score", warned.Warning?.Code);

        var blocked = harness.Session.EditVisit(0, 1, 179, policy: ImpossibleScorePolicy.Block);
        Assert.Equal(EntryStatus.Rejected, blocked.Status);
        Assert.Equal(60, harness.Snapshot.Legs[0].Visits[1].Score);
    }

    // --- Earlier legs ---

    [Fact]
    public void A_finished_leg_can_be_edited_while_the_match_goes_on()
    {
        var harness = Started(Rules(3, 100));
        Enter(harness.Session, 60, 0);
        harness.Session.CheckoutRemaining(2);                  // leg 1 won by side 0; leg 2 open
        Assert.Equal(2, harness.Snapshot.Legs.Count);
        harness.Events.Clear();

        var result = harness.Session.EditVisit(0, 1, 20);      // the opponent's visit in leg 1

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var leg = harness.Snapshot.Legs[0];
        Assert.Equal(20, leg.Visits[1].Score);
        Assert.Equal(LegEnd.Checkout, leg.EndedBy);
        Assert.Equal(0, leg.WinnerSide);
        Assert.Equal<int>([1, 0], harness.Snapshot.Result.Legs);
        Assert.Equal(2, harness.Snapshot.Legs.Count);
        Assert.Empty(harness.Snapshot.Legs[1].Visits);
        Assert.Equal(MatchChangeReason.Edited, Assert.Single(harness.Events).Reason);
    }

    [Fact]
    public void The_checkout_darts_of_a_finished_leg_can_be_changed()
    {
        var harness = Started(Rules(3, 100));
        Enter(harness.Session, 60, 0);
        harness.Session.CheckoutRemaining(2);

        var result = harness.Session.EditVisit(0, 2, 40, 3);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Equal(3, harness.Snapshot.Legs[0].Visits[2].DartsThrown);
    }

    // --- Finished match ---

    [Fact]
    public void A_finished_match_can_still_be_corrected()
    {
        var harness = Started(Rules(1, 100));
        Enter(harness.Session, 60, 0);
        harness.Session.CheckoutRemaining(2);
        var before = harness.Snapshot;
        Assert.Equal(MatchPhase.Finished, before.Phase);
        harness.Events.Clear();

        var result = harness.Session.EditVisit(0, 2, 40, 3);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var after = harness.Snapshot;
        Assert.Equal(MatchPhase.Finished, after.Phase);
        Assert.Equal(MatchOutcome.Won(0), after.Result.Outcome);
        Assert.Equal(before.EndedAt, after.EndedAt);
        Assert.Equal(3, after.Legs[0].Visits[2].DartsThrown);
        Assert.Equal(MatchChangeReason.Edited, Assert.Single(harness.Events).Reason);

        // Undo takes the correction back; the match stays finished.
        harness.Session.Undo();
        Assert.Equal(2, harness.Snapshot.Legs[0].Visits[2].DartsThrown);
        Assert.Equal(MatchPhase.Finished, harness.Snapshot.Phase);
    }

    [Fact]
    public void An_abandoned_leg_of_a_manually_ended_match_can_be_edited()
    {
        var harness = Started(Rules(3, 501));
        Enter(harness.Session, 60, 45);
        harness.Session.EndMatch(MatchOutcome.Won(1));

        var result = harness.Session.EditVisit(0, 0, 100);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Equal(LegEnd.Abandoned, harness.Snapshot.Legs[0].EndedBy);
        Assert.Equal(100, harness.Snapshot.Legs[0].Visits[0].Score);
        Assert.Equal(MatchPhase.Finished, harness.Snapshot.Phase);
    }

    // --- Rejections ---

    [Fact]
    public void A_rejected_edit_changes_nothing_and_leaves_no_undo_step()
    {
        var harness = Started(Rules(3, 100));
        Enter(harness.Session, 60, 0, 10);
        var before = harness.Snapshot;
        harness.Events.Clear();

        var result = harness.Session.EditVisit(0, 2, 41);       // the remaining score is 40

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("entry.exceeds_remaining", result.Rejection?.Code);
        Assert.Same(before, harness.Snapshot);
        Assert.Empty(harness.Events);

        // The next undo takes back the last visit, not a phantom edit.
        harness.Session.Undo();
        Assert.Equal(2, harness.Snapshot.Legs[0].Visits.Count);
    }

    [Fact]
    public void An_unchanged_value_is_accepted_without_a_change()
    {
        var harness = Started(Rules(3, 100));
        Enter(harness.Session, 60, 0);
        var before = harness.Snapshot;
        harness.Events.Clear();

        var result = harness.Session.EditVisit(0, 0, 60);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Same(before, harness.Snapshot);
        Assert.Empty(harness.Events);

        harness.Session.Undo();
        Assert.Single(harness.Snapshot.Legs[0].Visits);
    }

    [Fact]
    public void A_leg_or_visit_that_does_not_exist_is_rejected()
    {
        var harness = Started(Rules(3, 100));
        Enter(harness.Session, 60);
        harness.Events.Clear();

        Assert.Equal("edit.leg", harness.Session.EditVisit(1, 0, 10).Rejection?.Code);
        Assert.Equal("edit.leg", harness.Session.EditVisit(-1, 0, 10).Rejection?.Code);
        Assert.Equal("edit.visit_index", harness.Session.EditVisit(0, 1, 10).Rejection?.Code);
        Assert.Equal("edit.visit_index", harness.Session.EditVisit(0, -1, 10).Rejection?.Code);
        Assert.Empty(harness.Events);
    }

    [Fact]
    public void Nothing_can_be_edited_before_the_match_has_started()
    {
        var harness = Create(Rules(3, 100));

        Assert.Equal("match.not_started", harness.Session.EditVisit(0, 0, 10).Rejection?.Code);
        Assert.Equal("match.not_started", harness.Session.EditVisitAsBust(0, 0).Rejection?.Code);
    }

    [Fact]
    public void An_edit_drops_a_pending_checkout()
    {
        var harness = Started(Rules(3, 100));
        Enter(harness.Session, 60, 0);
        Assert.Equal(EntryStatus.CheckoutCandidate, harness.Session.EnterScore(40).Status);

        harness.Session.EditVisit(0, 1, 10);

        Assert.Equal("entry.no_candidate", harness.Session.ConfirmCheckout(2).Rejection?.Code);
    }

    [Fact]
    public void An_edit_that_would_change_the_winner_is_rejected_in_a_finished_match()
    {
        var harness = Started(Rules(1, 100));
        Enter(harness.Session, 60, 0);
        harness.Session.CheckoutRemaining(2);
        var before = harness.Snapshot;

        var result = harness.Session.EditVisit(0, 0, 50);

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("edit.checkout_changed", result.Rejection?.Code);
        Assert.Same(before, harness.Snapshot);
    }
}
