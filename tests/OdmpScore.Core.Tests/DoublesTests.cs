using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;

namespace OdmpScore.Core.Tests;

/// <summary>Doubles: teams of two, the first thrower of every team per leg, the thrower on every visit, statistics per player.</summary>
public class DoublesTests
{
    private readonly FakeClock _clock = new();

    private static Side[] Teams(int? secondStart = null) =>
    [
        Side.Team("Jane Doe", "Jack Sample").Value!,
        Side.Team("John Smith", "Lena Test", secondStart).Value!,
    ];

    private MatchSession New(bool recordThrowers, Side[]? sides = null, GameRules? rules = null) =>
        MatchSession.Create(rules ?? GameRules.FromFirstTo(2, startScore: 101).Value!, sides ?? Teams(), true, _clock, new SequenceIds(), recordThrowers).Value!;

    private static string[] Throwers(Leg leg) => [.. leg.Visits.Select(v => v.Player?.Name ?? "-")];

    // --- Side ---

    [Fact]
    public void A_team_has_two_players_and_is_shown_by_both_names()
    {
        var side = Side.Team("Jane Doe", "Jack Sample").Value!;

        Assert.True(side.IsTeam);
        Assert.Equal(["Jane Doe", "Jack Sample"], side.Players.Select(p => p.Name));
        Assert.Equal("Jane Doe / Jack Sample", side.Name);
        Assert.False(Side.Human("Jane Doe").Value!.IsTeam);
    }

    [Theory]
    [InlineData("Erika", "  erika ")]
    [InlineData("Erika", "")]
    [InlineData("", "Jonas")]
    public void A_team_needs_two_different_named_players(string first, string second)
    {
        Assert.False(Side.Team(first, second).IsSuccess);
    }

    [Fact]
    public void Two_sides_are_equal_when_their_players_are()
    {
        Assert.Equal(Teams(), Teams());
        Assert.NotEqual(Teams()[0], Side.Human("Jane Doe").Value!);
    }

    [Fact]
    public void A_player_may_not_play_for_two_sides()
    {
        var sides = new[] { Side.Team("A", "B").Value!, Side.Team("C", "b").Value! };

        var made = MatchSetup.Create(GameRules.FromFirstTo(1).Value!, sides, true, Guid.NewGuid(), _clock.Now);

        Assert.Equal("setup.duplicate_player", made.Error!.Code);
    }

    // --- The leg: the players of a team alternate from the chosen first thrower ---

    [Fact]
    public void The_players_of_a_team_alternate_from_the_first_thrower()
    {
        var rules = GameRules.FromFirstTo(1, startScore: 501).Value!;
        var state = LegState.Start(rules, Teams(), 0, [1, 0]).Value!;

        foreach (var score in new[] { 10, 20, 30, 40, 50, 60 })
        {
            state = state.EnterScore(score).State;
        }

        Assert.Equal(["Jack Sample", "John Smith", "Jane Doe", "Lena Test", "Jack Sample", "John Smith"], state.Visits.Select(v => v.Player!.Name));
        Assert.Equal("Jane Doe", state.ThrowerToThrow!.Name);
    }

    [Fact]
    public void Without_recorded_throwers_a_team_visit_has_no_player_but_a_single_side_still_has_one()
    {
        var rules = GameRules.FromFirstTo(1, startScore: 501).Value!;
        var sides = new[] { Side.Team("A", "B").Value!, Side.Human("John Smith").Value! };
        var state = LegState.Start(rules, sides, 0).Value!;

        state = state.EnterScore(10).State;
        state = state.EnterScore(20).State;

        Assert.Null(state.Visits[0].Player);
        Assert.Equal("John Smith", state.Visits[1].Player!.Name);
        Assert.Null(state.ThrowerToThrow);
        Assert.Null(state.ThrowerStarts);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    public void A_first_thrower_must_be_a_player_of_the_side(int index)
    {
        var rules = GameRules.FromFirstTo(1).Value!;

        Assert.Equal("leg.thrower_starts", LegState.Start(rules, Teams(), 0, [index, 0]).Error!.Code);
        Assert.Equal("leg.thrower_starts", LegState.Start(rules, Teams(), 0, [0]).Error!.Code);
    }

    [Fact]
    public void Editing_a_visit_keeps_the_throwers()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([0, 1]);
        session.EnterScore(40);
        session.EnterScore(30);
        session.EnterScore(20);

        var edited = session.EditVisit(0, 0, 45);

        Assert.Equal(EntryStatus.Accepted, edited.Status);
        Assert.Equal(["Jane Doe", "Lena Test", "Jack Sample"], session.Snapshot.Legs[0].Visits.Select(v => v.Player!.Name));
    }

    // --- The session: the first throwers are asked at the start of every leg ---

    [Fact]
    public void With_recorded_throwers_nothing_can_be_entered_before_they_are_chosen()
    {
        var session = New(recordThrowers: true);
        session.Start(0);

        var result = session.EnterScore(60);

        Assert.True(session.ThrowersPending);
        Assert.True(session.Snapshot.ThrowersPending);
        Assert.Equal("match.throwers_pending", result.Rejection!.Code);
        Assert.Equal("match.throwers_pending", session.EnterBust().Rejection!.Code);
        Assert.Equal("match.throwers_pending", session.CheckoutRemaining(2).Rejection!.Code);
    }

    [Fact]
    public void Choosing_the_throwers_opens_the_leg_and_the_visits_carry_their_players()
    {
        var session = New(recordThrowers: true);
        session.Start(1);

        var chosen = session.ChooseThrowers([1, 0]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(30);
        session.EnterScore(26);

        Assert.Equal(EntryStatus.Accepted, chosen.Status);
        Assert.False(session.ThrowersPending);
        Assert.Equal([1, 0], session.Snapshot.Legs[0].ThrowerStarts);
        Assert.Equal(["John Smith", "Jack Sample", "Lena Test", "Jane Doe"], Throwers(session.Snapshot.Legs[0]));
    }

    [Fact]
    public void After_a_leg_ends_the_next_one_waits_for_its_throwers()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([0, 0]);
        session.EnterScore(60);
        session.EnterScore(10);
        session.EnterScore(41);
        session.ConfirmCheckout(2);

        Assert.Equal(2, session.Snapshot.Legs.Count);
        Assert.True(session.ThrowersPending);
        // Until the operator chooses, the other player of each team is proposed.
        Assert.Equal([1, 1], session.Snapshot.CurrentLeg!.ThrowerStarts);
        Assert.Equal("match.throwers_pending", session.EnterScore(20).Rejection!.Code);

        session.ChooseThrowers([1, 1]);

        Assert.False(session.ThrowersPending);
        Assert.Equal([1, 1], session.Snapshot.Legs[1].ThrowerStarts);
        Assert.Equal(EntryStatus.Accepted, session.EnterScore(20).Status);
        Assert.Equal("Lena Test", session.Snapshot.Legs[1].Visits[0].Player!.Name);
    }

    [Fact]
    public void The_throwers_of_a_leg_can_be_changed_until_the_first_visit()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([0, 0]);
        session.ChooseThrowers([1, 1]);

        session.EnterScore(60);
        var late = session.ChooseThrowers([0, 0]);

        Assert.Equal("match.starter_locked", late.Rejection!.Code);
        Assert.Equal([1, 1], session.Snapshot.Legs[0].ThrowerStarts);
    }

    [Fact]
    public void A_starter_change_keeps_the_chosen_throwers()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([1, 0]);

        session.ChangeStarter(1);
        session.EnterScore(60);

        Assert.Equal(1, session.Snapshot.Legs[0].StarterSide);
        Assert.Equal([1, 0], session.Snapshot.Legs[0].ThrowerStarts);
        Assert.Equal("John Smith", session.Snapshot.Legs[0].Visits[0].Player!.Name);
    }

    [Fact]
    public void Throwers_cannot_be_chosen_when_the_match_does_not_record_them()
    {
        var session = New(recordThrowers: false);
        session.Start(0);

        var result = session.ChooseThrowers([0, 0]);

        Assert.Equal("match.no_throwers", result.Rejection!.Code);
        Assert.False(session.ThrowersPending);
        Assert.Equal(EntryStatus.Accepted, session.EnterScore(60).Status);
        Assert.Null(session.Snapshot.Legs[0].Visits[0].Player);
        Assert.Null(session.Snapshot.Legs[0].ThrowerStarts);
    }

    [Fact]
    public void Recording_throwers_without_a_team_has_no_effect()
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1).Value!,
            [Side.Human("A").Value!, Side.Human("B").Value!],
            true,
            _clock,
            new SequenceIds(),
            recordThrowers: true).Value!;

        session.Start(0);

        Assert.False(session.RecordThrowers);
        Assert.False(session.ThrowersPending);
    }

    [Fact]
    public void Undo_takes_the_choice_of_the_throwers_back_and_asks_again()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([1, 1]);
        session.EnterScore(60);

        session.Undo();
        session.Undo();

        Assert.True(session.ThrowersPending);
        session.Redo();
        Assert.False(session.ThrowersPending);
        Assert.Equal([1, 1], session.Snapshot.CurrentLeg!.ThrowerStarts);
    }

    [Fact]
    public void The_match_can_be_ended_while_the_throwers_are_pending()
    {
        var session = New(recordThrowers: true);
        session.Start(0);

        var ended = session.EndMatch(MatchOutcome.Abandoned);

        Assert.Equal(EntryStatus.Accepted, ended.Status);
        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);
    }

    [Fact]
    public void A_restored_match_has_the_same_throwers()
    {
        var session = New(recordThrowers: true);
        session.Start(1);
        session.ChooseThrowers([1, 0]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(30);

        var restored = MatchSession.Restore(session.Snapshot.Rules, [.. session.Snapshot.Sides], true, session.Snapshot.MatchId, session.Snapshot.PlayedAt, session.Journal, _clock, recordThrowers: true).Value!;

        Assert.Equal(Throwers(session.Snapshot.Legs[0]), Throwers(restored.Snapshot.Legs[0]));
        Assert.Equal(session.Journal, restored.Journal);
        Assert.True(restored.RecordThrowers);
    }

    // --- Statistics per player ---

    // 301, Erika and Jonas against Max and Lena: Erika 60, Max 20, Jonas 100, Lena 40, Erika 100, Max 20, Jonas checks out 41.
    private MatchSession PlayedLeg()
    {
        var session = New(recordThrowers: true, rules: GameRules.FromFirstTo(1, startScore: 301).Value!);
        session.Start(0);
        session.ChooseThrowers([0, 0]);
        foreach (var score in new[] { 60, 20, 100, 40, 100, 20, 41 })
        {
            session.EnterScore(score);
        }

        session.ConfirmCheckout(2);
        return session;
    }

    [Fact]
    public void Statistics_per_player_count_only_the_visits_of_that_player()
    {
        var snapshot = PlayedLeg().Snapshot;

        var stats = StatisticsCalculator.ForPlayers(snapshot.Legs, snapshot.Sides);

        Assert.Equal(4, stats.Count);
        Assert.Equal([2, 2, 2, 1], stats.Select(s => s.Visits));
        Assert.Equal([160, 141, 40, 40], stats.Select(s => s.Points));
        Assert.Equal(100, stats[1].HighVisit);
        Assert.Equal(40, stats[3].HighVisit);
    }

    [Fact]
    public void Finish_statistics_per_player_give_the_checkout_to_the_player_who_threw_it()
    {
        var snapshot = PlayedLeg().Snapshot;

        var stats = FinishStatisticsCalculator.ForPlayers(snapshot.Legs, snapshot.Sides);

        Assert.Equal([0, 1, 0, 0], stats.Select(s => s.Checkouts));
        Assert.Equal(41, stats[1].HighFinish);
        Assert.Null(stats[0].HighFinish);
        // The leg itself belongs to the team: both players of the winning team won it.
        Assert.Equal([1, 1, 0, 0], stats.Select(s => s.LegsWon));
        Assert.Equal(stats[0].WinningAverage, stats[1].WinningAverage);
        Assert.Equal(stats[0].DartsPerWonLeg, stats[1].DartsPerWonLeg);
    }

    [Fact]
    public void The_player_numbers_run_through_the_sides_in_order()
    {
        var sides = new[] { Side.Human("A").Value!, Side.Team("B", "C").Value!, Side.Human("D").Value! };

        Assert.Equal(4, PlayerIndex.Count(sides));
        Assert.Equal(1, PlayerIndex.FirstOf(sides, 1));
        Assert.Equal(3, PlayerIndex.FirstOf(sides, 2));
    }

    // --- CSV ---

    [Fact]
    public void A_doubles_match_with_throwers_round_trips_through_the_csv()
    {
        var session = New(recordThrowers: true, sides: Teams(secondStart: 301));
        session.Start(1);
        session.ChooseThrowers([1, 0]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(30);

        var text = CsvExport.Build(session.Snapshot, new CsvMatchInfo(RecordThrowers: true));
        var back = CsvImport.Parse(text);

        Assert.True(back.IsSuccess, back.Error?.Message);
        var snapshot = back.Value!.Snapshot;
        Assert.True(snapshot.RecordThrowers);
        Assert.True(back.Value.Info.RecordThrowers);
        Assert.Equal(session.Snapshot.Sides, snapshot.Sides);
        Assert.Equal(session.Snapshot.Legs, snapshot.Legs);
        Assert.Equal([1, 0], snapshot.Legs[0].ThrowerStarts);
        Assert.Contains("1,Jane Doe,,,Jack Sample", text, StringComparison.Ordinal);
        Assert.Contains("1,1,,2,,,2/1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_doubles_match_without_throwers_round_trips_with_empty_players()
    {
        var session = New(recordThrowers: false);
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);

        var back = CsvImport.Parse(CsvExport.Build(session.Snapshot));

        Assert.True(back.IsSuccess, back.Error?.Message);
        Assert.False(back.Value!.Snapshot.RecordThrowers);
        Assert.Equal(session.Snapshot.Legs, back.Value.Snapshot.Legs);
        Assert.All(back.Value.Snapshot.Legs[0].Visits, v => Assert.Null(v.Player));
    }

    [Fact]
    public void A_csv_with_a_thrower_that_does_not_fit_the_alternation_is_refused()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([0, 0]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterScore(30);
        var text = CsvExport.Build(session.Snapshot);

        // The third visit is Jonas's turn in the alternation; naming Erika again does not follow from the visits before it.
        var broken = text.Replace("1,3,1,Jack Sample,30", "1,3,1,Jane Doe,30", StringComparison.Ordinal);

        Assert.NotEqual(text, broken);
        Assert.Equal("csv.inconsistent", CsvImport.Parse(broken).Error!.Code);
    }

    [Fact]
    public void A_csv_naming_a_stranger_as_the_thrower_is_refused()
    {
        var session = New(recordThrowers: true);
        session.Start(0);
        session.ChooseThrowers([0, 0]);
        session.EnterScore(60);
        var text = CsvExport.Build(session.Snapshot);

        var broken = text.Replace("1,1,1,Jane Doe,60", "1,1,1,Fremder,60", StringComparison.Ordinal);

        Assert.Equal("csv.inconsistent", CsvImport.Parse(broken).Error!.Code);
    }
}
