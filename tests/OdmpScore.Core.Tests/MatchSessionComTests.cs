using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class MatchSessionComTests
{
    private sealed class Harness
    {
        public required MatchSession Session { get; init; }

        public List<MatchChangedEventArgs> Events { get; } = [];

        public MatchSnapshot Snapshot => Session.Snapshot;
    }

    // Every dart hits its target: an offset of 0.0 means the dart lands on the aim point.
    private static ScriptedRandom Perfect() => new(Enumerable.Repeat(0.0, 200).ToArray());

    private static GameRules Rules(int startScore, InRule inRule = InRule.Straight, int? maxRounds = null) =>
        GameRules.FromFirstTo(2, startScore: startScore, inRule: inRule, maxRounds: maxRounds).Value!;

    // Side 0 is a human, side 1 the computer (level 12).
    private static Harness Started(GameRules rules, int starter, params Side[] sides)
    {
        if (sides.Length == 0)
        {
            sides = [Side.Human("Jane Doe").Value!, Side.Computer(12).Value!];
        }

        var session = MatchSession.Create(rules, sides, true, new FakeClock(), new SequenceIds()).Value!;
        var harness = new Harness { Session = session };
        session.Start(starter);
        session.MatchChanged += (_, e) => harness.Events.Add(e);
        return harness;
    }

    // --- Dart by dart ---

    [Fact]
    public void A_visit_can_be_thrown_dart_by_dart_and_is_recorded_only_when_applied()
    {
        var harness = Started(Rules(501), starter: 1);
        var turn = harness.Session.BeginComTurn(new ScriptedAim()).Value!;
        var random = Perfect();

        turn.ThrowNextDart(random);
        Assert.Empty(harness.Snapshot.Legs[0].Visits);
        turn.ThrowNextDart(random);
        turn.ThrowNextDart(random);
        var result = harness.Session.ApplyComTurn(turn.Result!);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.Equal(180, Assert.Single(harness.Snapshot.Legs[0].Visits).Score);
        Assert.Equal(3, result.ComTurn!.Darts.Count);
    }

    [Fact]
    public void A_visit_cannot_be_begun_when_a_human_is_to_throw()
    {
        var harness = Started(Rules(501), starter: 0);

        var begun = harness.Session.BeginComTurn(new ScriptedAim());

        Assert.False(begun.IsSuccess);
        Assert.Equal("com.not_computer", begun.Error.Code);
    }

    [Fact]
    public void A_thrown_visit_is_refused_when_it_is_not_the_computers_turn()
    {
        var harness = Started(Rules(501), starter: 1);
        var turn = harness.Session.BeginComTurn(new ScriptedAim()).Value!;
        while (!turn.IsComplete)
        {
            turn.ThrowNextDart(Perfect());
        }

        harness.Session.EnterScore(60);

        Assert.Equal("com.not_computer", harness.Session.ApplyComTurn(turn.Result!).Rejection!.Code);
    }

    // --- A normal visit ---

    [Fact]
    public void The_computer_throws_a_visit_that_is_recorded_like_an_entered_one()
    {
        var harness = Started(Rules(501), starter: 1);

        var result = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        Assert.Equal(EntryStatus.Accepted, result.Status);
        var visit = Assert.Single(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(1, visit.SideIndex);
        Assert.Equal("COM Level 12", visit.Player!.Name);
        Assert.Equal(180, visit.Score);
        Assert.Equal(321, visit.Remaining);
        Assert.False(visit.Bust);
        Assert.Equal(3, visit.DartsThrown);
        Assert.Equal(0, harness.Snapshot.SideToThrow);
        Assert.Equal(MatchChangeReason.VisitEntered, Assert.Single(harness.Events).Reason);
    }

    [Fact]
    public void The_result_shows_the_darts_that_were_thrown()
    {
        var harness = Started(Rules(501), starter: 1);

        var result = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        Assert.NotNull(result.ComTurn);
        Assert.Equal<Dart>([Dart.Treble(20), Dart.Treble(20), Dart.Treble(20)], result.ComTurn.Darts);
        Assert.Equal(180, result.ComTurn.Score);
        Assert.False(result.ComTurn.IsBust);
    }

    // --- Checkout ---

    [Fact]
    public void A_checkout_of_the_computer_ends_the_leg_with_the_number_of_the_finishing_dart()
    {
        var harness = Started(Rules(40), starter: 1);

        var result = harness.Session.PlayComTurn(Perfect(), new ScriptedAim((40, Dart.Double(20))));

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.True(result.ComTurn!.IsCheckout);
        var leg = harness.Snapshot.Legs[0];
        Assert.Equal(LegEnd.Checkout, leg.EndedBy);
        Assert.Equal(1, leg.WinnerSide);
        Assert.Equal(1, leg.Visits[^1].DartsThrown);
        Assert.Equal(40, leg.Visits[^1].Score);
        Assert.Equal<int>([0, 1], harness.Snapshot.Result.Legs);
        Assert.Equal(MatchChangeReason.LegEnded, harness.Events[^1].Reason);
    }

    [Fact]
    public void A_checkout_in_two_darts_records_two_darts()
    {
        var harness = Started(Rules(100), starter: 1);

        harness.Session.PlayComTurn(Perfect(), new ScriptedAim((100, Dart.Treble(20)), (40, Dart.Double(20))));

        var visit = harness.Snapshot.Legs[0].Visits[^1];
        Assert.Equal(100, visit.Score);
        Assert.Equal(0, visit.Remaining);
        Assert.Equal(2, visit.DartsThrown);
    }

    // --- Bust ---

    [Fact]
    public void A_bust_of_the_computer_is_recorded_with_the_bust_flag()
    {
        var harness = Started(Rules(50), starter: 1);

        var result = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.True(result.ComTurn!.IsBust);
        var visit = Assert.Single(harness.Snapshot.Legs[0].Visits);
        Assert.True(visit.Bust);
        Assert.Equal(0, visit.Score);
        Assert.Equal(3, visit.DartsThrown);
        Assert.Equal(50, visit.Remaining);
    }

    // --- Getting in ---

    [Fact]
    public void With_a_double_in_the_computer_is_in_once_it_has_scored()
    {
        var harness = Started(Rules(501, InRule.Double), starter: 1);

        var first = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());
        Assert.Equal<Dart>([Dart.Double(20), Dart.Treble(20), Dart.Treble(20)], first.ComTurn!.Darts);
        Assert.Equal(160, first.ComTurn.Score);

        harness.Session.EnterScore(0); // the human is not in yet either
        var second = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        Assert.Equal<Dart>([Dart.Treble(20), Dart.Treble(20), Dart.Treble(20)], second.ComTurn!.Darts);
        Assert.Equal(501 - 160 - 180, harness.Snapshot.CurrentLeg!.Remaining[1]);
    }

    // --- Opponent condition with several sides ---

    // --- Rejections ---

    [Fact]
    public void A_human_side_cannot_be_played_by_the_computer()
    {
        var harness = Started(Rules(501), starter: 0);
        var before = harness.Snapshot;

        var result = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        Assert.Equal(EntryStatus.Rejected, result.Status);
        Assert.Equal("com.not_computer", result.Rejection?.Code);
        Assert.Null(result.ComTurn);
        Assert.Same(before, harness.Snapshot);
        Assert.Empty(harness.Events);
    }

    [Fact]
    public void The_computer_cannot_throw_before_the_match_has_started_or_after_it_ended()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Computer(3).Value! };
        var session = MatchSession.Create(Rules(40), sides, true, new FakeClock(), new SequenceIds()).Value!;

        Assert.Equal("match.not_started", session.PlayComTurn(Perfect(), new ScriptedAim()).Rejection?.Code);

        session.Start(1);
        session.EndMatch(MatchOutcome.Abandoned);

        Assert.Equal("match.finished", session.PlayComTurn(Perfect(), new ScriptedAim()).Rejection?.Code);
    }

    [Fact]
    public void At_the_round_limit_the_computer_waits_for_the_decision_too()
    {
        var harness = Started(Rules(501, maxRounds: 1), starter: 0);
        harness.Session.EnterScore(0);
        harness.Session.PlayComTurn(Perfect(), new ScriptedAim());
        Assert.True(harness.Snapshot.IsAwaitingRoundLimitDecision);

        var result = harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        Assert.Equal("entry.round_limit_reached", result.Rejection?.Code);
    }

    [Fact]
    public void The_arguments_are_checked()
    {
        var harness = Started(Rules(501), starter: 1);

        Assert.Throws<ArgumentNullException>(() => harness.Session.PlayComTurn(null!, new ScriptedAim()));
        Assert.Throws<ArgumentNullException>(() => harness.Session.PlayComTurn(Perfect(), null!));
    }

    // --- Undo and edit work as for any visit ---

    [Fact]
    public void A_visit_of_the_computer_can_be_undone_and_edited()
    {
        var harness = Started(Rules(501), starter: 1);
        harness.Session.PlayComTurn(Perfect(), new ScriptedAim());

        var edit = harness.Session.EditVisit(0, 0, 100);
        Assert.Equal(EntryStatus.Accepted, edit.Status);
        Assert.Equal(100, harness.Snapshot.Legs[0].Visits[0].Score);

        harness.Session.Undo();
        Assert.Equal(180, harness.Snapshot.Legs[0].Visits[0].Score);

        harness.Session.Undo();
        Assert.Empty(harness.Snapshot.Legs[0].Visits);
        Assert.Equal(1, harness.Snapshot.SideToThrow);
    }

    // --- Whole legs against the computer ---

    [Fact]
    public void A_match_against_the_computer_can_be_played_to_the_end()
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Computer(12).Value! };
        var rules = GameRules.FromFirstTo(2, startScore: 101).Value!;
        var session = MatchSession.Create(rules, sides, true, new FakeClock(), new SequenceIds()).Value!;
        var random = new SeededRandom(11);
        var planner = new AimPlanner();
        session.Start(0);

        for (var step = 0; step < 2000 && session.Snapshot.Phase == MatchPhase.Running; step++)
        {
            var result = session.Snapshot.SideToThrow == 1
                ? session.PlayComTurn(random, planner)
                : session.EnterScore(0); // the human only throws zeros

            Assert.Equal(EntryStatus.Accepted, result.Status);
        }

        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);
        Assert.Equal(MatchOutcome.Won(1), session.Snapshot.Result.Outcome);
        Assert.All(session.Snapshot.Legs.SelectMany(l => l.Visits).Where(v => v.SideIndex == 1), v => Assert.Equal("COM Level 12", v.Player!.Name));
    }
}
