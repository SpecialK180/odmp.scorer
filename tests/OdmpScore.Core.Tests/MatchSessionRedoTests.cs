using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchSessionRedoTests
{
    private static MatchSession Started(int startScore = 501)
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: startScore).Value!, sides, true, new FakeClock(), new SequenceIds()).Value!;
        session.Start(0);
        return session;
    }

    [Fact]
    public void There_is_nothing_to_redo_before_something_was_undone()
    {
        var session = Started();
        session.EnterScore(60);

        var result = session.Redo();

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("redo.nothing", result.Rejection?.Code);
        Assert.False(session.CanRedo);
    }

    [Fact]
    public void Redo_brings_back_the_visits_that_were_undone_in_order()
    {
        var session = Started();
        session.EnterScore(60);
        session.EnterScore(45);
        var expected = session.Snapshot.CurrentLeg!.Remaining.ToArray();
        var journal = session.Journal.Count;

        session.Undo();
        session.Undo();
        Assert.Empty(session.Snapshot.CurrentLeg!.Visits);
        Assert.True(session.CanRedo);

        Assert.Equal(EntryStatus.Accepted, session.Redo().Status);
        Assert.Single(session.Snapshot.CurrentLeg!.Visits);
        Assert.Equal(EntryStatus.Accepted, session.Redo().Status);

        Assert.Equal<IEnumerable<int>>(expected, session.Snapshot.CurrentLeg!.Remaining);
        Assert.Equal(journal, session.Journal.Count);
        Assert.False(session.CanRedo);
    }

    [Fact]
    public void A_new_step_ends_what_could_be_redone()
    {
        var session = Started();
        session.EnterScore(60);
        session.Undo();

        session.EnterScore(100);

        Assert.False(session.CanRedo);
        Assert.Equal("redo.nothing", session.Redo().Rejection?.Code);
        Assert.Equal(100, session.Snapshot.CurrentLeg!.Visits[0].Score);
    }

    [Fact]
    public void Redo_brings_back_a_won_leg_and_the_end_of_the_match()
    {
        var session = Started(startScore: 40);
        session.CheckoutRemaining(1);
        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);

        session.Undo();
        Assert.Equal(MatchPhase.Running, session.Snapshot.Phase);

        Assert.Equal(EntryStatus.Accepted, session.Redo().Status);
        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);
        Assert.Equal(0, session.Snapshot.Result.Outcome.WinnerSide);
    }

    [Fact]
    public void Redo_publishes_a_change_and_the_journal_plays_back_to_the_same_match()
    {
        var session = Started();
        session.EnterScore(60);
        session.Undo();
        var reasons = new List<MatchChangeReason>();
        session.MatchChanged += (_, e) => reasons.Add(e.Reason);

        session.Redo();

        Assert.Equal<MatchChangeReason>([MatchChangeReason.Redone], reasons);
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var restored = MatchSession.Restore(
            session.Snapshot.Rules, sides, true, session.Snapshot.MatchId, session.Snapshot.PlayedAt, session.Journal, new FakeClock());
        Assert.True(restored.IsSuccess);
        Assert.Equal(60, restored.Value!.Snapshot.CurrentLeg!.Visits[0].Score);
    }
}
