using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchSessionStarterTests
{
    private static MatchSession Started(int starter = 0, int startScore = 501)
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(2, startScore: startScore).Value!, sides, true, new FakeClock(), new SequenceIds()).Value!;
        session.Start(starter);
        return session;
    }

    [Fact]
    public void The_starter_can_be_changed_before_the_first_visit()
    {
        var session = Started(starter: 0);
        Assert.True(session.CanChangeStarter);
        var reasons = new List<MatchChangeReason>();
        session.MatchChanged += (_, e) => reasons.Add(e.Reason);

        var result = session.ChangeStarter(1);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Equal(1, session.Snapshot.SideToThrow);
        Assert.Equal(1, session.Snapshot.CurrentLeg!.StarterSide);
        Assert.Equal<MatchChangeReason>([MatchChangeReason.LegStarted], reasons);
        Assert.Equal(1, Assert.Single(session.Journal).Side);
    }

    [Fact]
    public void The_same_starter_changes_nothing()
    {
        var session = Started(starter: 1);
        var raised = false;
        session.MatchChanged += (_, _) => raised = true;

        Assert.Equal(EntryStatus.Accepted, session.ChangeStarter(1).Status);

        Assert.False(raised);
    }

    [Fact]
    public void The_starter_is_locked_after_the_first_visit_and_for_unknown_sides()
    {
        var session = Started();
        Assert.Equal("match.starter_side", session.ChangeStarter(2).Rejection?.Code);

        session.EnterScore(60);

        Assert.False(session.CanChangeStarter);
        Assert.Equal("match.starter_locked", session.ChangeStarter(1).Rejection?.Code);
        Assert.Equal(0, session.Snapshot.CurrentLeg!.StarterSide);
    }

    [Fact]
    public void The_starter_can_be_changed_again_after_the_first_visit_was_taken_back_and_it_drops_the_redo()
    {
        var session = Started();
        session.EnterScore(60);
        session.Undo();
        Assert.True(session.CanRedo);
        Assert.True(session.CanChangeStarter);

        session.ChangeStarter(1);

        Assert.False(session.CanRedo);
        Assert.Equal(1, session.Snapshot.SideToThrow);
    }

    [Fact]
    public void A_match_with_a_changed_starter_is_restored_from_its_journal_with_the_new_starter()
    {
        var session = Started(starter: 0);
        session.ChangeStarter(1);
        session.EnterScore(60);
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };

        var restored = MatchSession.Restore(
            session.Snapshot.Rules, sides, true, session.Snapshot.MatchId, session.Snapshot.PlayedAt, session.Journal, new FakeClock());

        Assert.True(restored.IsSuccess);
        Assert.Equal(1, restored.Value!.Snapshot.CurrentLeg!.StarterSide);
        Assert.Equal(60, restored.Value.Snapshot.CurrentLeg!.Visits[0].Score);
    }

    [Fact]
    public void The_starter_cannot_be_changed_in_setup()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var fresh = MatchSession.Create(GameRules.FromFirstTo(2, startScore: 40).Value!, sides, true, new FakeClock(), new SequenceIds()).Value!;

        Assert.False(fresh.CanChangeStarter);
        Assert.Equal("match.starter_locked", fresh.ChangeStarter(1).Rejection?.Code);
    }

    [Fact]
    public void The_starter_of_a_later_leg_can_be_changed_at_the_start_of_the_leg()
    {
        var session = Started(starter: 0, startScore: 40);
        session.CheckoutRemaining(1);
        Assert.Equal(2, session.Snapshot.Legs.Count);
        Assert.Equal(1, session.Snapshot.SideToThrow);
        Assert.True(session.CanChangeStarter);
        var journal = session.Journal.Count;

        Assert.Equal(EntryStatus.Accepted, session.ChangeStarter(0).Status);

        Assert.Equal(0, session.Snapshot.SideToThrow);
        Assert.Equal(0, session.Snapshot.CurrentLeg!.StarterSide);
        Assert.Equal(journal + 1, session.Journal.Count);
        Assert.Equal(CommandKind.ChangeStarter, session.Journal[^1].Kind);

        session.EnterScore(10);
        Assert.False(session.CanChangeStarter);
        Assert.Equal("match.starter_locked", session.ChangeStarter(1).Rejection?.Code);
    }

    [Fact]
    public void A_changed_starter_of_a_later_leg_can_be_taken_back_and_restored_from_the_journal()
    {
        var session = Started(starter: 0, startScore: 40);
        session.CheckoutRemaining(1);
        session.ChangeStarter(0);
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };

        var restored = MatchSession.Restore(
            session.Snapshot.Rules, sides, true, session.Snapshot.MatchId, session.Snapshot.PlayedAt, session.Journal, new FakeClock());
        Assert.True(restored.IsSuccess);
        Assert.Equal(0, restored.Value!.Snapshot.CurrentLeg!.StarterSide);

        Assert.Equal(EntryStatus.Accepted, session.Undo().Status);
        Assert.Equal(1, session.Snapshot.CurrentLeg!.StarterSide);
        Assert.Equal(EntryStatus.Accepted, session.Redo().Status);
        Assert.Equal(0, session.Snapshot.CurrentLeg!.StarterSide);
    }

    [Fact]
    public void Changing_the_starter_at_the_start_of_a_set_moves_the_opener_of_the_sets_after_it()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var rules = GameRules.FromFirstTo(1, startScore: 40, setsToWin: 3).Value!;
        var session = MatchSession.Create(rules, sides, true, new FakeClock(), new SequenceIds()).Value!;
        session.Start(0);
        session.CheckoutRemaining(1); // set 1 to side 0; set 2 opens with side 1
        Assert.Equal(1, session.Snapshot.CurrentLeg!.StarterSide);

        session.ChangeStarter(0);
        session.CheckoutRemaining(1); // set 2 to side 0 again; the opener of set 3 follows the opener of set 2 (now 0)

        Assert.Equal(1, session.Snapshot.CurrentLeg!.StarterSide);
    }
}
