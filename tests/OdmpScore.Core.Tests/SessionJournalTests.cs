using System.Text.Json;
using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class SessionJournalTests
{
    private static readonly Guid Id = Guid.Parse("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

    private static readonly int[] StartScores = [101, 301, 501];

    private readonly FakeClock _clock = new();

    private static Side[] Two() => [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!];

    private MatchSession New(GameRules? rules = null, Side[]? sides = null) =>
        MatchSession.Create(rules ?? GameRules.FromFirstTo(1, startScore: 101).Value!, sides ?? Two(), true, _clock, new FixedId(Id)).Value!;

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    // The snapshot in a form two sessions can be compared by (the lists inside are not value-equal).
    private static string Picture(MatchSession session) => JsonSerializer.Serialize(session.Snapshot);

    private MatchSession Restored(MatchSession live, GameRules? rules = null, Side[]? sides = null, bool changeStarter = true) =>
        MatchSession.Restore(
            rules ?? live.Snapshot.Rules,
            sides ?? [.. live.Snapshot.Sides],
            changeStarter,
            live.Snapshot.MatchId,
            live.Snapshot.PlayedAt,
            live.Journal,
            new FakeClock { Now = _clock.Now.AddDays(30) }).Value!;

    // --- What is recorded ---

    [Fact]
    public void A_new_match_has_an_empty_journal_and_start_is_the_first_entry()
    {
        var session = New();
        Assert.Empty(session.Journal);

        session.Start(1);

        var start = Assert.Single(session.Journal);
        Assert.Equal(CommandKind.Start, start.Kind);
        Assert.Equal(1, start.Side);
        Assert.Equal(_clock.Now, start.At);
    }

    [Fact]
    public void Every_accepted_command_is_recorded_with_its_time_and_arguments()
    {
        var session = New(GameRules.FromFirstTo(2, startScore: 301, setsToWin: null).Value!);
        session.Start(0);
        _clock.Advance(TimeSpan.FromSeconds(20));
        session.EnterScore(60, ImpossibleScorePolicy.Block);
        _clock.Advance(TimeSpan.FromSeconds(20));
        session.EnterBust();
        _clock.Advance(TimeSpan.FromSeconds(20));
        session.EnterScore(100);

        var journal = session.Journal;

        Assert.Equal<CommandKind>([CommandKind.Start, CommandKind.Score, CommandKind.Bust, CommandKind.Score], [.. journal.Select(c => c.Kind)]);
        Assert.Equal(60, journal[1].Value);
        Assert.Equal(ImpossibleScorePolicy.Block, journal[1].Policy);
        Assert.Equal(100, journal[3].Value);
        Assert.Equal(_clock.Now, journal[3].At);
        Assert.True(journal[1].At < journal[2].At && journal[2].At < journal[3].At);
    }

    [Fact]
    public void A_rejected_command_is_not_recorded()
    {
        var session = New();
        session.Start(0);

        var tooHigh = session.EnterScore(181);
        var impossible = session.CheckoutRemaining(1);

        Assert.Equal(EntryStatus.Rejected, tooHigh.Status);
        Assert.Equal(EntryStatus.Rejected, impossible.Status);
        Assert.Single(session.Journal);
    }

    [Fact]
    public void A_confirmed_checkout_is_one_entry_and_a_cancelled_candidate_none()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);

        var candidate = session.EnterScore(41);
        Assert.Equal(EntryStatus.CheckoutCandidate, candidate.Status);
        Assert.Equal(3, session.Journal.Count);
        session.CancelCheckout();
        Assert.Equal(3, session.Journal.Count);

        session.EnterScore(41);
        session.ConfirmCheckout(2);

        var last = session.Journal[^1];
        Assert.Equal(4, session.Journal.Count);
        Assert.Equal(CommandKind.ConfirmCheckout, last.Kind);
        Assert.Equal(41, last.Value);
        Assert.Equal(2, last.Darts);
        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);
    }

    [Fact]
    public void Rest_in_n_darts_manual_end_round_limit_and_edits_are_recorded()
    {
        var rules = GameRules.FromFirstTo(2, startScore: 301, maxRounds: 1).Value!;
        var session = New(rules);
        session.Start(0);
        session.EnterScore(20);
        session.EnterScore(30);
        Assert.True(session.Snapshot.IsAwaitingRoundLimitDecision);
        session.ResolveRoundLimit(1);
        session.EditVisit(0, 0, 25, null);
        session.EditVisitAsBust(0, 1);
        session.EndMatch(MatchOutcome.Won(0));

        Assert.Equal<CommandKind>(
            [CommandKind.Start, CommandKind.Score, CommandKind.Score, CommandKind.ResolveRoundLimit, CommandKind.EditVisit, CommandKind.EditVisitAsBust, CommandKind.EndMatch],
            [.. session.Journal.Select(c => c.Kind)]);
        Assert.Equal(1, session.Journal[3].Side);
        Assert.Equal(25, session.Journal[4].Value);
        Assert.Equal(0, session.Journal[4].LegIndex);
        Assert.Equal(0, session.Journal[4].VisitIndex);
        Assert.Equal(1, session.Journal[5].VisitIndex);
        Assert.Equal(OutcomeKind.Won, session.Journal[6].Outcome);
        Assert.Equal(0, session.Journal[6].Side);
    }

    [Fact]
    public void An_edit_that_changes_nothing_is_not_recorded()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60);

        session.EditVisit(0, 0, 60);

        Assert.Equal(2, session.Journal.Count);
    }

    [Fact]
    public void Undo_removes_the_last_entry_and_start_can_not_be_undone()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);

        session.Undo();
        Assert.Equal(2, session.Journal.Count);
        session.Undo();
        Assert.Single(session.Journal);
        Assert.Equal(EntryStatus.Rejected, session.Undo().Status);
        Assert.Single(session.Journal);
    }

    [Fact]
    public void The_journal_is_complete_when_the_change_is_announced()
    {
        var session = New();
        var seen = new List<int>();
        session.MatchChanged += (_, _) => seen.Add(session.Journal.Count);

        session.Start(0);
        session.EnterScore(60);
        session.Undo();

        Assert.Equal<int>([1, 2, 1], seen);
    }

    [Fact]
    public void The_computer_turn_is_recorded_as_what_it_came_to()
    {
        var sides = new[] { Side.Computer(9).Value!, Side.Human("John Smith").Value! };
        var session = New(GameRules.FromFirstTo(3, startScore: 501).Value!, sides);
        session.Start(0);
        var planner = new AimPlanner();

        var result = session.PlayComTurn(new SeededRandom(5), planner);

        var entry = session.Journal[^1];
        Assert.Equal(result.ComTurn!.IsBust ? CommandKind.Bust : result.ComTurn.IsCheckout ? CommandKind.CheckoutRemaining : CommandKind.Score, entry.Kind);
        if (entry.Kind == CommandKind.Score)
        {
            Assert.Equal(result.ComTurn.Score, entry.Value);
        }
    }

    // --- Restoring ---

    [Fact]
    public void A_restored_match_equals_the_one_it_came_from()
    {
        var session = New(GameRules.FromBestOf(3, startScore: 101).Value!);
        session.Start(0);
        foreach (var score in new[] { 60, 45, 41, 36 })
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            session.EnterScore(score);
        }

        _clock.Advance(TimeSpan.FromSeconds(30));
        session.EnterScore(20);
        session.CheckoutRemaining(2);

        var restored = Restored(session);

        Assert.Equal(Picture(session), Picture(restored));
        Assert.Equal(session.Journal, restored.Journal);
    }

    [Fact]
    public void The_end_time_survives_a_restore_whatever_the_clock_says_later()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60);
        _clock.Advance(TimeSpan.FromMinutes(41));
        session.EnterScore(45);
        _clock.Advance(TimeSpan.FromMinutes(2));
        session.CheckoutRemaining(2);
        var endedAt = session.Snapshot.EndedAt;

        var restored = Restored(session);

        Assert.NotNull(endedAt);
        Assert.Equal(endedAt, restored.Snapshot.EndedAt);
    }

    [Fact]
    public void After_a_restore_the_session_works_with_the_real_clock_and_can_be_undone_step_by_step()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        var clock = new FakeClock { Now = _clock.Now.AddHours(5) };
        var restored = MatchSession.Restore(session.Snapshot.Rules, [.. session.Snapshot.Sides], true, Id, session.Snapshot.PlayedAt, session.Journal, clock).Value!;

        restored.CheckoutRemaining(2);

        Assert.Equal(clock.Now, restored.Snapshot.EndedAt);
        Assert.Equal(MatchPhase.Finished, restored.Snapshot.Phase);
        restored.Undo();
        restored.Undo();
        session.Undo();
        Assert.Equal(Picture(session), Picture(restored));
        Assert.Equal(session.Journal, restored.Journal);
    }

    [Fact]
    public void A_checkout_with_a_policy_is_restored_with_the_same_policy()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60, ImpossibleScorePolicy.Block);
        session.EnterScore(45, ImpossibleScorePolicy.Warn);
        session.EnterScore(41, ImpossibleScorePolicy.Block);
        session.ConfirmCheckout(3);

        var restored = Restored(session);

        Assert.Equal(Picture(session), Picture(restored));
        Assert.Equal(ImpossibleScorePolicy.Block, restored.Journal[3].Policy);
    }

    [Fact]
    public void A_restore_of_an_empty_journal_is_a_match_in_setup()
    {
        var session = New();

        var restored = Restored(session);

        Assert.Equal(MatchPhase.Setup, restored.Snapshot.Phase);
        Assert.Empty(restored.Journal);
    }

    [Fact]
    public void A_journal_that_cannot_be_played_again_is_an_error_naming_the_step()
    {
        var session = New();
        session.Start(0);
        session.EnterScore(60);
        var broken = new[] { session.Journal[0], session.Journal[1] with { Value = 999 } };

        var result = MatchSession.Restore(session.Snapshot.Rules, [.. session.Snapshot.Sides], true, Id, session.Snapshot.PlayedAt, broken, _clock);

        Assert.False(result.IsSuccess);
        Assert.Equal("session.replay", result.Error!.Code);
        Assert.Contains("Step 2", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_journal_with_a_confirmation_that_has_no_checkout_is_an_error()
    {
        var session = New();
        session.Start(0);
        var broken = new[] { session.Journal[0], new SessionCommand(CommandKind.ConfirmCheckout, _clock.Now, Value: 20, Darts: 2) };

        var result = MatchSession.Restore(session.Snapshot.Rules, [.. session.Snapshot.Sides], true, Id, session.Snapshot.PlayedAt, broken, _clock);

        Assert.Equal("session.replay", result.Error!.Code);
    }

    [Fact]
    public void A_journal_must_begin_with_start()
    {
        var session = New();
        var result = MatchSession.Restore(session.Snapshot.Rules, [.. session.Snapshot.Sides], true, Id, session.Snapshot.PlayedAt, [new SessionCommand(CommandKind.Score, _clock.Now, Value: 20)], _clock);

        Assert.Equal("session.replay", result.Error!.Code);
    }

    [Fact]
    public void Rules_that_do_not_fit_the_sides_fail_before_anything_is_played()
    {
        var result = MatchSession.Restore(GameRules.FromFirstTo(1).Value!, [Side.Human("Only One").Value!], true, Id, _clock.Now, [], _clock);

        Assert.False(result.IsSuccess);
        Assert.NotEqual("session.replay", result.Error.Code);
    }

    // --- Random matches: every state restores to itself, with its undo steps ---

    [Fact]
    public void Many_random_matches_restore_to_the_state_they_were_in_at_every_step()
    {
        var planner = new AimPlanner();
        var steps = 0;
        var kinds = new HashSet<CommandKind>();
        var failures = new List<string>();

        for (var seed = 1; seed <= 150 && failures.Count == 0; seed++)
        {
            var rng = new Random(seed);
            var clock = new FakeClock();
            var rules = GameRules.Create(
                StartScores[rng.Next(StartScores.Length)],
                (InRule)rng.Next(3),
                (OutRule)rng.Next(3),
                BullRule.TwentyFiveFifty,
                rng.Next(2) == 0 ? MatchFormat.BestOf : MatchFormat.FirstTo,
                rng.Next(1, 3),
                null,
                rng.Next(4) == 0 ? 2 : null,
                rng.Next(3) == 0 ? rng.Next(3, 8) : null).Value!;
            var teams = rng.Next(4) == 0;
            var sides = teams
                ? new[] { Side.Team("Jane Doe", "Jack Sample").Value!, Side.Team("John Smith", "Lena Test", rng.Next(3) == 0 ? 301 : null).Value! }
                : rng.Next(4) == 0
                    ? new[] { Side.Computer(rng.Next(1, 13)).Value!, Side.Human("John Smith").Value!, Side.Human("Sam Spade").Value! }
                    : [Side.Human("Jane Doe").Value!, rng.Next(3) == 0 ? Side.Computer(7, rng.Next(2) == 0 ? 301 : null).Value! : Side.Human("John Smith").Value!];
            var changeStarter = rng.Next(2) == 0;
            var recordThrowers = teams && rng.Next(3) != 0;
            var live = MatchSession.Create(rules, sides, changeStarter, clock, new FixedId(Id), recordThrowers).Value!;
            live.Start(rng.Next(sides.Length));

            for (var step = 0; step < 90; step++)
            {
                clock.Advance(TimeSpan.FromSeconds(rng.Next(5, 120)));
                RandomStep(rng, live, planner);
                steps++;
                foreach (var c in live.Journal)
                {
                    kinds.Add(c.Kind);
                }

                var restored = MatchSession.Restore(rules, sides, changeStarter, Id, live.Snapshot.PlayedAt, live.Journal, new FakeClock { Now = clock.Now.AddYears(1) }, recordThrowers);
                if (!restored.IsSuccess)
                {
                    failures.Add($"seed {seed} step {step}: {restored.Error.Code} {restored.Error.Message}");
                    break;
                }

                if (Picture(live) != Picture(restored.Value!) || !live.Journal.SequenceEqual(restored.Value!.Journal))
                {
                    failures.Add($"seed {seed} step {step}: the restored match differs.");
                    break;
                }

                // Undo works the same on both, all the way back.
                if (step % 15 == 14)
                {
                    var a = restored.Value!;
                    var b = MatchSession.Restore(rules, sides, changeStarter, Id, live.Snapshot.PlayedAt, live.Journal, clock, recordThrowers).Value!;
                    while (a.Undo().Status == EntryStatus.Accepted)
                    {
                        if (b.Undo().Status != EntryStatus.Accepted || Picture(a) != Picture(b))
                        {
                            failures.Add($"seed {seed} step {step}: undo differs.");
                            break;
                        }
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.True(steps > 10_000, $"{steps} steps");
        foreach (var kind in Enum.GetValues<CommandKind>())
        {
            Assert.Contains(kind, kinds);
        }
    }

    internal static void RandomStep(Random rng, MatchSession session, IAimPlanner planner)
    {
        var snapshot = session.Snapshot;
        if (snapshot.Phase != MatchPhase.Running)
        {
            if (rng.Next(3) == 0)
            {
                session.Undo();
            }
            else if (snapshot.Legs.Count > 0 && snapshot.Legs.Any(l => l.Visits.Count > 0))
            {
                var legIndex = rng.Next(snapshot.Legs.Count);
                if (snapshot.Legs[legIndex].Visits.Count > 0)
                {
                    session.EditVisit(legIndex, rng.Next(snapshot.Legs[legIndex].Visits.Count), rng.Next(0, 181));
                }
            }

            return;
        }

        if (session.ThrowersPending)
        {
            // Nothing can be entered before the first throwers are chosen (a doubles match with recorded throwers).
            session.ChooseThrowers([.. snapshot.Sides.Select(s => rng.Next(s.Players.Count))]);
            return;
        }

        if (snapshot.SideToThrow is not { } side)
        {
            session.ResolveRoundLimit(rng.Next(4) == 0 ? null : rng.Next(snapshot.Sides.Count));
            return;
        }

        var roll = rng.Next(100);
        if (roll < 6)
        {
            session.Undo();
        }
        else if (roll < 10 && snapshot.Legs.Count > 0)
        {
            var legIndex = rng.Next(snapshot.Legs.Count);
            var visits = snapshot.Legs[legIndex].Visits.Count;
            if (visits > 0)
            {
                _ = rng.Next(5) == 0
                    ? session.EditVisitAsBust(legIndex, rng.Next(visits))
                    : session.EditVisit(legIndex, rng.Next(visits), rng.Next(0, 181), rng.Next(3) == 0 ? rng.Next(1, 4) : null, rng.Next(2) == 0 ? ImpossibleScorePolicy.Block : ImpossibleScorePolicy.Warn);
            }
        }
        else if (roll < 12)
        {
            session.EndMatch(rng.Next(3) switch { 0 => MatchOutcome.Won(rng.Next(snapshot.Sides.Count)), 1 => MatchOutcome.Drawn, _ => MatchOutcome.Abandoned });
        }
        else if (roll < 18 && session.CanChangeStarter)
        {
            session.ChangeStarter(rng.Next(snapshot.Sides.Count));
        }
        else if (roll < 22 && session.RecordThrowers && session.CanChangeStarter)
        {
            session.ChooseThrowers([.. snapshot.Sides.Select(s => rng.Next(s.Players.Count))]);
        }
        else if (snapshot.Sides[side].IsComputer)
        {
            session.PlayComTurn(new SeededRandom(rng.Next()), planner);
        }
        else if (roll < 20)
        {
            session.EnterBust();
        }
        else if (roll < 28)
        {
            session.CheckoutRemaining(rng.Next(1, 4));
        }
        else
        {
            var remaining = snapshot.CurrentLeg!.Remaining[side];
            var score = rng.Next(3) == 0 && remaining <= 180 ? remaining : rng.Next(0, 101);
            var policy = rng.Next(2) == 0 ? ImpossibleScorePolicy.Block : ImpossibleScorePolicy.Warn;
            var result = session.EnterScore(score, policy);
            if (result.Status == EntryStatus.CheckoutCandidate)
            {
                if (rng.Next(4) == 0)
                {
                    session.CancelCheckout();
                }
                else
                {
                    session.ConfirmCheckout(result.CheckoutDartCounts[rng.Next(result.CheckoutDartCounts.Count)]);
                }
            }
        }
    }
}
