using OdmpScore.Core.Com;

namespace OdmpScore.Core.Domain;

/// <summary>Why a <see cref="MatchSession"/> changed.</summary>
public enum MatchChangeReason
{
    /// <summary>The starter of the first leg was chosen; the match is running.</summary>
    LegStarted,

    /// <summary>A visit was recorded and the leg goes on (or waits for the round-limit decision).</summary>
    VisitEntered,

    /// <summary>A leg ended and the next one has begun.</summary>
    LegEnded,

    /// <summary>The match is over, by play or by hand.</summary>
    MatchEnded,

    /// <summary>The last step was taken back (see <see cref="MatchSession.Undo"/>).</summary>
    Undone,

    /// <summary>The step that was taken back came back (see <see cref="MatchSession.Redo"/>).</summary>
    Redone,

    /// <summary>A visit of the running or an earlier leg was changed (see <see cref="MatchSession.EditVisit"/>).</summary>
    Edited,
}

/// <summary>Raised after every change of a <see cref="MatchSession"/>.</summary>
public sealed class MatchChangedEventArgs(MatchChangeReason reason, MatchSnapshot snapshot) : EventArgs
{
    public MatchChangeReason Reason { get; } = reason;

    /// <summary>The state after the change.</summary>
    public MatchSnapshot Snapshot { get; } = snapshot;
}

/// <summary>
/// What became of a command on a <see cref="MatchSession"/>. <see cref="ComTurn"/> is set by
/// <see cref="MatchSession.PlayComTurn"/>: the visit the computer opponent threw, with its darts.
/// </summary>
public sealed record SessionResult(
    EntryStatus Status,
    DomainError? Rejection,
    DomainError? Warning,
    IReadOnlyList<int> CheckoutDartCounts,
    ComTurnResult? ComTurn = null)
{
    internal static SessionResult Accepted(DomainError? warning = null) => new(EntryStatus.Accepted, null, warning, []);

    internal static SessionResult Candidate(IReadOnlyList<int> dartCounts) => new(EntryStatus.CheckoutCandidate, null, null, dartCounts);

    internal static SessionResult Rejected(DomainError error) => new(EntryStatus.Rejected, error, null, []);

    internal static SessionResult Rejected(string code, string message) => Rejected(new DomainError(code, message));
}

/// <summary>
/// The state machine of one match: set up → running → finished. Commands change it and return a
/// <see cref="SessionResult"/>; every change publishes a new immutable <see cref="Snapshot"/> and raises
/// <see cref="MatchChanged"/> with the reason. Not thread safe.
/// </summary>
public sealed class MatchSession
{
    private readonly MatchSetup _setup;
    private readonly IClock _clock;
    private readonly Stack<State> _history = new();
    private readonly List<SessionCommand> _journal = [];
    private readonly Stack<(State State, SessionCommand Command)> _redo = new();
    private (int Score, ImpossibleScorePolicy Policy)? _pendingScore;
    private State _state;
    private EntryResult? _pendingCheckout;

    private MatchSession(MatchSetup setup, IClock clock)
    {
        _setup = setup;
        _clock = clock;
        _state = new State(MatchPhase.Setup, [], null, null, 0, MatchOutcome.InProgress, null);
        Snapshot = BuildSnapshot(_state);
    }

    /// <summary>Raised after every change, with the reason and the new snapshot.</summary>
    public event EventHandler<MatchChangedEventArgs>? MatchChanged;

    public MatchSnapshot Snapshot { get; private set; }

    /// <summary>Whether the starter changes at a new set (a rule of the match, kept for <see cref="Restore"/>).</summary>
    public bool ChangeStarterAtNewSet => _setup.ChangeStarterAtNewSet;

    /// <summary>
    /// Whether the first thrower of every team is chosen at the start of every leg (<see cref="ChooseThrowers"/>), so every visit of a team
    /// has its player. A rule of the match, kept for <see cref="Restore"/>; only set when a side is a team.
    /// </summary>
    public bool RecordThrowers => _setup.RecordThrowers;

    /// <summary>
    /// What was done so far, in order, without the steps that were taken back (<see cref="Undo"/>). Already complete when
    /// <see cref="MatchChanged"/> is raised. <see cref="Restore"/> plays it again to rebuild the match.
    /// </summary>
    public IReadOnlyList<SessionCommand> Journal => [.. _journal];

    /// <summary>Creates a session in the setup phase; id and time come from the services.</summary>
    public static Result<MatchSession> Create(
        GameRules rules,
        IReadOnlyList<Side> sides,
        bool changeStarterAtNewSet,
        IClock clock,
        IIdGenerator ids,
        bool recordThrowers = false)
    {
        var setup = MatchSetup.Create(rules, sides, changeStarterAtNewSet, ids.NewId(), clock.Now, recordThrowers);
        return setup.IsSuccess
            ? Result<MatchSession>.Success(new MatchSession(setup.Value, clock))
            : Result<MatchSession>.Fail(setup.Error.Code, setup.Error.Message);
    }

    /// <summary>
    /// Rebuilds a match by playing its <paramref name="journal"/> again on a fresh session with the same id and set-up time
    ///. Every step sees the clock at the time it was first made, so end times come out the same. The undo
    /// steps are rebuilt too. Fails if a step is not accepted (a damaged journal).
    /// </summary>
    public static Result<MatchSession> Restore(
        GameRules rules,
        IReadOnlyList<Side> sides,
        bool changeStarterAtNewSet,
        Guid matchId,
        DateTimeOffset playedAt,
        IReadOnlyList<SessionCommand> journal,
        IClock clock,
        bool recordThrowers = false)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(clock);

        var setup = MatchSetup.Create(rules, sides, changeStarterAtNewSet, matchId, playedAt, recordThrowers);
        if (!setup.IsSuccess)
        {
            return Result<MatchSession>.Fail(setup.Error.Code, setup.Error.Message);
        }

        var replayClock = new ReplayClock(clock);
        var session = new MatchSession(setup.Value, replayClock);
        for (var i = 0; i < journal.Count; i++)
        {
            var command = journal[i];
            replayClock.At = command.At;
            var error = session.Replay(command);
            if (error is not null)
            {
                return Result<MatchSession>.Fail("session.replay", $"Step {i + 1} ({command.Kind}) of the journal cannot be played again: {error}");
            }
        }

        replayClock.At = null;
        return Result<MatchSession>.Success(session);
    }

    // The code of the rejection, or null if the command was accepted.
    private string? Replay(SessionCommand command)
    {
        var policy = command.Policy;
        SessionResult result;
        switch (command.Kind)
        {
            case CommandKind.Start:
                result = Start(command.Side ?? -1);
                break;
            case CommandKind.Score:
                result = EnterScore(command.Value ?? -1, policy);
                break;
            case CommandKind.Bust:
                result = EnterBust();
                break;
            case CommandKind.CheckoutRemaining:
                result = CheckoutRemaining(command.Darts ?? 0);
                break;
            case CommandKind.ConfirmCheckout:
                var candidate = EnterScore(command.Value ?? -1, policy);
                if (candidate.Status != EntryStatus.CheckoutCandidate)
                {
                    return candidate.Rejection?.Code ?? "entry.no_candidate";
                }

                result = ConfirmCheckout(command.Darts ?? 0);
                break;
            case CommandKind.ResolveRoundLimit:
                result = ResolveRoundLimit(command.Side);
                break;
            case CommandKind.EndMatch:
                result = EndMatch(command.Outcome switch
                {
                    OutcomeKind.Won when command.Side is { } winner => MatchOutcome.Won(winner),
                    OutcomeKind.Drawn => MatchOutcome.Drawn,
                    OutcomeKind.Abandoned => MatchOutcome.Abandoned,
                    _ => MatchOutcome.InProgress,
                });
                break;
            case CommandKind.EditVisit:
                result = EditVisit(command.LegIndex ?? -1, command.VisitIndex ?? -1, command.Value ?? -1, command.Darts, policy);
                break;
            case CommandKind.EditVisitAsBust:
                result = EditVisitAsBust(command.LegIndex ?? -1, command.VisitIndex ?? -1);
                break;
            case CommandKind.ChangeStarter:
                result = ChangeStarter(command.Side ?? -1);
                break;
            case CommandKind.ChooseThrowers:
                result = ChooseThrowers(command.Throwers ?? []);
                break;
            default:
                return "journal.unknown_command";
        }

        return result.Status == EntryStatus.Accepted ? null : result.Rejection?.Code ?? "entry.not_accepted";
    }

    /// <summary>Shows the recorded time while a journal is played again, then the real clock.</summary>
    private sealed class ReplayClock(IClock inner) : IClock
    {
        public DateTimeOffset? At { get; set; }

        public DateTimeOffset Now => At ?? inner.Now;
    }

    /// <summary>Chooses the starter of the first leg and begins play.</summary>
    public SessionResult Start(int starterSide)
    {
        if (_state.Phase != MatchPhase.Setup)
        {
            return SessionResult.Rejected("match.already_started", "The match has already started.");
        }

        if (starterSide < 0 || starterSide >= _setup.Sides.Count)
        {
            return SessionResult.Rejected("match.starter_side", "The starter must be one of the sides.");
        }

        var position = new LegPosition(1, _setup.Rules.SetsToWin is null ? null : 1, false);
        _state = _state with
        {
            Phase = MatchPhase.Running,
            Current = StartLeg(starterSide, DefaultThrowers(null)),
            Position = position,
            SetOpener = starterSide,
            ThrowersPending = _setup.RecordThrowers,
        };
        _journal.Add(new SessionCommand(CommandKind.Start, _clock.Now, Side: starterSide));
        Publish(MatchChangeReason.LegStarted);
        return SessionResult.Accepted();
    }

    /// <summary>Whether the starter of the running leg can still be changed: the match runs and nobody has thrown in this leg yet.</summary>
    public bool CanChangeStarter => _state.Phase == MatchPhase.Running && _state.Current is { Visits.Count: 0 };

    /// <summary>
    /// Chooses another starter for the running leg as long as no dart has been thrown in it (<see cref="CanChangeStarter"/>), at the start of
    /// any leg. In the first leg the choice of <see cref="Start"/> is replaced, so the journal reads as if the new side had been chosen at once;
    /// later it is a step of its own that <see cref="Undo"/> takes back. The leg that opens a set also moves the opener of the set.
    /// </summary>
    public SessionResult ChangeStarter(int starterSide)
    {
        if (!CanChangeStarter)
        {
            return SessionResult.Rejected("match.starter_locked", "The starter cannot be changed after the first visit of the leg.");
        }

        if (starterSide < 0 || starterSide >= _setup.Sides.Count)
        {
            return SessionResult.Rejected("match.starter_side", "The starter must be one of the sides.");
        }

        if (_state.Current!.StarterSide == starterSide)
        {
            return SessionResult.Accepted();
        }

        _pendingCheckout = null;
        var firstLeg = _state.FinishedLegs.Count == 0;
        var opener = firstLeg || _state.Position!.StartsNewSet ? starterSide : _state.SetOpener;
        var changed = _state with { Current = StartLeg(starterSide, _state.Current.ThrowerStarts), SetOpener = opener };
        if (firstLeg && _journal.Count == 1)
        {
            _redo.Clear();
            _journal[0] = _journal[0] with { Side = starterSide };
        }
        else
        {
            PushHistory();
            _journal.Add(Command(CommandKind.ChangeStarter, side: starterSide));
        }

        _state = changed;
        Publish(MatchChangeReason.LegStarted);
        return SessionResult.Accepted();
    }

    /// <summary>Whether the first thrower of every team still has to be chosen for the running leg (nothing can be entered before).</summary>
    public bool ThrowersPending => _state.ThrowersPending;

    /// <summary>
    /// Chooses, for the running leg, the player of every side who throws first for it (<paramref name="throwerStarts"/>: one index into
    /// <see cref="Side.Players"/> per side, 0 for a single side); the players of a team then alternate. Only with
    /// <see cref="RecordThrowers"/> and as long as nobody has thrown in the leg (<see cref="CanChangeStarter"/>). Until it is chosen at the
    /// start of a leg, no visit can be entered.
    /// </summary>
    public SessionResult ChooseThrowers(IReadOnlyList<int> throwerStarts)
    {
        ArgumentNullException.ThrowIfNull(throwerStarts);

        if (!_setup.RecordThrowers)
        {
            return SessionResult.Rejected("match.no_throwers", "This match does not record who throws.");
        }

        if (!CanChangeStarter)
        {
            return SessionResult.Rejected("match.starter_locked", "The throwers cannot be changed after the first visit of the leg.");
        }

        var restarted = LegState.Start(_setup.Rules, _setup.Sides, _state.Current!.StarterSide, throwerStarts);
        if (!restarted.IsSuccess)
        {
            return SessionResult.Rejected(restarted.Error);
        }

        _pendingCheckout = null;
        PushHistory();
        _journal.Add(Command(CommandKind.ChooseThrowers, throwers: [.. throwerStarts]));
        _state = _state with { Current = restarted.Value, ThrowersPending = false };
        Publish(MatchChangeReason.LegStarted);
        return SessionResult.Accepted();
    }

    /// <summary>Enters the total of the visit of the side to throw; a sum that finishes the leg becomes a checkout candidate.</summary>
    public SessionResult EnterScore(int score, ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn)
    {
        var result = Apply(leg => leg.EnterScore(score, policy), () => Command(CommandKind.Score, value: score, policy: policy));
        if (result.Status == EntryStatus.CheckoutCandidate)
        {
            _pendingScore = (score, policy);
        }

        return result;
    }

    /// <summary>The bust key.</summary>
    public SessionResult EnterBust() => Apply(leg => leg.EnterBust(), () => Command(CommandKind.Bust));

    /// <summary>"Rest in N darts": the remaining score of the side to throw as checkout with N darts.</summary>
    public SessionResult CheckoutRemaining(int darts) =>
        Apply(leg => leg.CheckoutRemaining(darts), () => Command(CommandKind.CheckoutRemaining, darts: darts));

    /// <summary>Confirms the pending checkout candidate with the number of the finishing dart.</summary>
    public SessionResult ConfirmCheckout(int dartsThrown)
    {
        if (GuardEntry() is { } closed)
        {
            return closed;
        }

        if (_pendingCheckout is null)
        {
            return SessionResult.Rejected("entry.no_candidate", "There is no checkout to confirm.");
        }

        var result = _state.Current!.ConfirmCheckout(_pendingCheckout, dartsThrown);
        var (score, policy) = _pendingScore ?? (0, ImpossibleScorePolicy.Warn);
        return Settle(result, () => Command(CommandKind.ConfirmCheckout, value: score, darts: dartsThrown, policy: policy));
    }

    /// <summary>
    /// Lets the computer opponent whose turn it is throw a whole visit and records it like an entered one: a normal
    /// visit, a bust (bust flag) or a checkout (number of the finishing dart). The darts are in
    /// <see cref="SessionResult.ComTurn"/>. A UI that shows the darts one by one drives a <see cref="Com.ComTurn"/> itself.
    /// </summary>
    public SessionResult PlayComTurn(IRandom random, IAimPlanner planner)
    {
        ArgumentNullException.ThrowIfNull(random);

        var begun = BeginComTurn(planner);
        if (!begun.IsSuccess)
        {
            return SessionResult.Rejected(begun.Error);
        }

        var turn = begun.Value;
        while (!turn.IsComplete)
        {
            turn.ThrowNextDart(random);
        }

        return ApplyComTurn(turn.Result!);
    }

    /// <summary>
    /// Starts the visit of the computer opponent whose turn it is, for a UI that shows the darts one by one: the caller throws the
    /// darts (<see cref="Com.ComTurn.ThrowNextDart"/>) and hands the finished result to <see cref="ApplyComTurn"/>. Nothing is recorded yet.
    /// </summary>
    public Result<ComTurn> BeginComTurn(IAimPlanner planner)
    {
        ArgumentNullException.ThrowIfNull(planner);

        if (GuardEntry() is { } closed)
        {
            return Result<ComTurn>.Fail(closed.Rejection!.Code, closed.Rejection.Message);
        }

        var leg = _state.Current!;
        if (leg.SideToThrow is not { } side)
        {
            return Result<ComTurn>.Fail("entry.round_limit_reached", "The round limit is reached; decide the winner first.");
        }

        if (_setup.Sides[side].ComputerLevel is not { } level)
        {
            return Result<ComTurn>.Fail("com.not_computer", "The side to throw is not a computer opponent.");
        }

        var rules = _setup.Rules;
        var isIn = rules.In == InRule.Straight || leg.Visits.Any(v => v.SideIndex == side && v.Score > 0);
        return Result<ComTurn>.Success(new ComTurn(rules, planner, level, leg.Remaining[side], isIn));
    }

    /// <summary>Records a finished visit of the computer opponent (from <see cref="BeginComTurn"/>) like an entered one: a visit, a bust or a checkout.</summary>
    public SessionResult ApplyComTurn(ComTurnResult thrown)
    {
        ArgumentNullException.ThrowIfNull(thrown);

        if (GuardEntry() is { } closed)
        {
            return closed;
        }

        var leg = _state.Current!;
        if (leg.SideToThrow is not { } side || _setup.Sides[side].ComputerLevel is null)
        {
            return SessionResult.Rejected("com.not_computer", "The side to throw is not a computer opponent.");
        }

        var command = thrown.IsBust ? leg.EnterBust()
            : thrown.IsCheckout ? leg.CheckoutRemaining(thrown.DartsThrown)
            : leg.EnterScore(thrown.Score);

        var record = thrown.IsBust ? Command(CommandKind.Bust)
            : thrown.IsCheckout ? Command(CommandKind.CheckoutRemaining, darts: thrown.DartsThrown)
            : Command(CommandKind.Score, value: thrown.Score);
        return Settle(command, () => record) with { ComTurn = thrown };
    }

    /// <summary>Drops a pending checkout candidate; nothing was recorded.</summary>
    public void CancelCheckout() => _pendingCheckout = null;

    /// <summary>Names the winner of a leg that reached the round limit, or no winner (<c>null</c>).</summary>
    public SessionResult ResolveRoundLimit(int? winnerSide) =>
        Apply(leg => leg.ResolveRoundLimit(winnerSide), () => Command(CommandKind.ResolveRoundLimit, side: winnerSide));

    /// <summary>
    /// Ends the match by hand as won (retirement, decision), drawn or abandoned. A running leg that has been thrown
    /// in ends as abandoned without winner; a leg nobody has thrown in is dropped.
    /// </summary>
    public SessionResult EndMatch(MatchOutcome outcome)
    {
        if (Guard() is { } closed)
        {
            return closed;
        }

        if (!outcome.IsFinished)
        {
            return SessionResult.Rejected("match.outcome", "A match can only be ended as won, drawn or abandoned.");
        }

        if (outcome.WinnerSide is { } winner && winner >= _setup.Sides.Count)
        {
            return SessionResult.Rejected("match.winner_side", "The winner must be one of the sides.");
        }

        var legs = _state.FinishedLegs;
        if (_state.Current is { Visits.Count: > 0 } current)
        {
            var abandoned = Leg.Create(_state.Position!.Number, _state.Position.Set, current.StarterSide, current.Visits, null, LegEnd.Abandoned, current.ThrowerStarts);
            legs = [.. legs, Unwrap(abandoned)];
        }

        _pendingCheckout = null;
        PushHistory();
        _journal.Add(Command(CommandKind.EndMatch, side: outcome.WinnerSide, outcome: outcome.Kind));
        _state = _state with { Phase = MatchPhase.Finished, FinishedLegs = legs, Current = null, Outcome = outcome, EndedAt = EndTime() };
        Publish(MatchChangeReason.MatchEnded);
        return SessionResult.Accepted();
    }

    /// <summary>
    /// Changes a visit of any leg, running or finished, also after the match is over (a correction). The leg is
    /// recomputed; a change that makes the leg inconsistent or would move the winner or the end of a finished leg is
    /// rejected and nothing changes. <paramref name="legIndex"/> counts the legs of the snapshot, <paramref name="visitIndex"/>
    /// the visits of that leg, both from 0. <paramref name="newDartsThrown"/> applies to the checkout visit only.
    /// </summary>
    public SessionResult EditVisit(
        int legIndex,
        int visitIndex,
        int newScore,
        int? newDartsThrown = null,
        ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn) =>
        Edit(
            legIndex,
            visitIndex,
            VisitEdit.ToScore(newScore, newDartsThrown),
            policy,
            () => Command(CommandKind.EditVisit, value: newScore, darts: newDartsThrown, legIndex: legIndex, visitIndex: visitIndex, policy: policy));

    /// <summary>Changes a visit into a bust (score 0, bust flag); not possible for a checkout.</summary>
    public SessionResult EditVisitAsBust(int legIndex, int visitIndex) =>
        Edit(legIndex, visitIndex, VisitEdit.ToBust(), ImpossibleScorePolicy.Warn, () => Command(CommandKind.EditVisitAsBust, legIndex: legIndex, visitIndex: visitIndex));

    /// <summary>
    /// Takes back the last step: a visit (also a bust or checkout), the decision at the round limit, or the end
    /// of the match by hand. It reaches back over the end of a leg, a set and the match, and can be repeated until
    /// nothing is left (the start of the first leg stays).
    /// </summary>
    public SessionResult Undo()
    {
        if (!_history.TryPop(out var previous))
        {
            return SessionResult.Rejected("undo.nothing", "There is nothing to undo.");
        }

        _pendingCheckout = null;
        var undone = _state;
        _state = previous;
        if (_journal.Count > 1)
        {
            _redo.Push((undone, _journal[^1]));
            _journal.RemoveAt(_journal.Count - 1);
        }

        Publish(MatchChangeReason.Undone);
        return SessionResult.Accepted();
    }

    /// <summary>
    /// Brings back the step that <see cref="Undo"/> took back, as often as it was undone. Any new step (a visit, an edit, the end of the
    /// match) drops what could be brought back.
    /// </summary>
    public SessionResult Redo()
    {
        if (!_redo.TryPop(out var next))
        {
            return SessionResult.Rejected("redo.nothing", "There is nothing to redo.");
        }

        _pendingCheckout = null;
        _history.Push(_state);
        _state = next.State;
        _journal.Add(next.Command);
        Publish(MatchChangeReason.Redone);
        return SessionResult.Accepted();
    }

    /// <summary>Whether <see cref="Redo"/> has a step to bring back.</summary>
    public bool CanRedo => _redo.Count > 0;

    // Every new step goes through here: it ends the chain of steps that could be redone.
    private void PushHistory()
    {
        _history.Push(_state);
        _redo.Clear();
    }

    private SessionResult Edit(int legIndex, int visitIndex, VisitEdit edit, ImpossibleScorePolicy policy, Func<SessionCommand> record)
    {
        if (_state.Phase == MatchPhase.Setup)
        {
            return SessionResult.Rejected("match.not_started", "The match has not started.");
        }

        var finishedCount = _state.FinishedLegs.Count;
        if (legIndex < 0 || legIndex >= finishedCount + (_state.Current is null ? 0 : 1))
        {
            return SessionResult.Rejected("edit.leg", "There is no such leg.");
        }

        var original = legIndex < finishedCount
            ? _state.FinishedLegs[legIndex]
            : Unwrap(_state.Current!.ToLeg(_state.Position!.Number, _state.Position.Set));

        var edited = LegEditor.Edit(_setup.Rules, _setup.Sides, original, visitIndex, edit, policy);
        if (!edited.IsSuccess)
        {
            return SessionResult.Rejected(edited.Error);
        }

        if (edited.Value.Leg.Equals(original))
        {
            return SessionResult.Accepted(edited.Value.Warning);
        }

        _pendingCheckout = null;
        PushHistory();
        _journal.Add(record());
        if (legIndex < finishedCount)
        {
            var legs = _state.FinishedLegs.ToArray();
            legs[legIndex] = edited.Value.Leg;
            _state = _state with { FinishedLegs = legs };
        }
        else
        {
            _state = _state with { Current = edited.Value.State };
        }

        Publish(MatchChangeReason.Edited);
        return SessionResult.Accepted(edited.Value.Warning);
    }

    private static T Unwrap<T>(Result<T> result)
        where T : class =>
        result.IsSuccess ? result.Value : throw new InvalidOperationException($"Inconsistent match state: {result.Error.Code}");

    private SessionResult? Guard() => _state.Phase switch
    {
        MatchPhase.Setup => SessionResult.Rejected("match.not_started", "The match has not started."),
        MatchPhase.Finished => SessionResult.Rejected("match.finished", "The match is over."),
        _ => null,
    };

    // Entering a visit also waits for the first throwers of a leg to be chosen (ending the match does not).
    private SessionResult? GuardEntry() =>
        Guard() ?? (_state.ThrowersPending ? SessionResult.Rejected("match.throwers_pending", "Choose who throws first for every team before the first visit.") : null);

    private SessionResult Apply(Func<LegState, EntryResult> command, Func<SessionCommand> record)
    {
        if (GuardEntry() is { } closed)
        {
            return closed;
        }

        return Settle(command(_state.Current!), record);
    }

    private SessionResult Settle(EntryResult result, Func<SessionCommand> record)
    {
        switch (result.Status)
        {
            case EntryStatus.Rejected:
                return SessionResult.Rejected(result.Rejection!);
            case EntryStatus.CheckoutCandidate:
                _pendingCheckout = result;
                return SessionResult.Candidate(result.CheckoutDartCounts);
            default:
                _pendingCheckout = null;
                PushHistory();
                _journal.Add(record());
                if (result.State.IsFinished)
                {
                    FinishLeg(result.State);
                }
                else
                {
                    _state = _state with { Current = result.State };
                    Publish(MatchChangeReason.VisitEntered);
                }

                return SessionResult.Accepted(result.Warning);
        }
    }

    private void FinishLeg(LegState finished)
    {
        var position = _state.Position!;
        var legs = (IReadOnlyList<Leg>)[.. _state.FinishedLegs, Unwrap(finished.ToLeg(position.Number, position.Set))];
        var standing = Unwrap(MatchProgress.Evaluate(_setup.Rules, _setup.Sides.Count, legs));

        if (standing.Outcome.IsFinished)
        {
            _state = _state with
            {
                Phase = MatchPhase.Finished,
                FinishedLegs = legs,
                Current = null,
                Outcome = standing.Outcome,
                EndedAt = EndTime(),
            };
            Publish(MatchChangeReason.MatchEnded);
            return;
        }

        var next = standing.NextLeg!;
        var opener = _state.SetOpener;
        int starter;
        if (next.StartsNewSet)
        {
            opener = StarterRotation.NextSetOpener(_setup.Sides.Count, opener, _setup.ChangeStarterAtNewSet);
            starter = opener;
        }
        else
        {
            starter = StarterRotation.NextLegStarter(_setup.Sides.Count, finished.StarterSide);
        }

        _state = _state with
        {
            FinishedLegs = legs,
            Current = StartLeg(starter, DefaultThrowers(finished.ThrowerStarts)),
            Position = next,
            SetOpener = opener,
            ThrowersPending = _setup.RecordThrowers,
        };
        Publish(MatchChangeReason.LegEnded);
    }

    private SessionCommand Command(
        CommandKind kind,
        int? side = null,
        int? value = null,
        int? darts = null,
        int? legIndex = null,
        int? visitIndex = null,
        ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn,
        OutcomeKind? outcome = null,
        IReadOnlyList<int>? throwers = null) =>
        new(kind, _clock.Now, side, value, darts, legIndex, visitIndex, policy, outcome, throwers);

    private LegState StartLeg(int starter, IReadOnlyList<int>? throwerStarts) =>
        Unwrap(LegState.Start(_setup.Rules, _setup.Sides, starter, throwerStarts));

    // The first thrower proposed for a new leg: the other player of a team than in the leg before (the first one in the first leg).
    // It only fills in until the operator has chosen; no visit can be entered before that. Null when the throwers are not recorded.
    private int[]? DefaultThrowers(IReadOnlyList<int>? previous) =>
        _setup.RecordThrowers
            ? [.. _setup.Sides.Select((side, i) => previous is null ? 0 : (previous[i] + 1) % side.Players.Count)]
            : null;

    private DateTimeOffset EndTime()
    {
        var now = _clock.Now;
        return now < _setup.PlayedAt ? _setup.PlayedAt : now;
    }

    private void Publish(MatchChangeReason reason)
    {
        Snapshot = BuildSnapshot(_state);
        MatchChanged?.Invoke(this, new MatchChangedEventArgs(reason, Snapshot));
    }

    private MatchSnapshot BuildSnapshot(State state) =>
        Unwrap(SnapshotComposer.Compose(
            _setup.MatchId,
            _setup.PlayedAt,
            state.EndedAt,
            _setup.Rules,
            _setup.Sides,
            state.Phase,
            state.FinishedLegs,
            state.Current,
            state.Position,
            state.Outcome,
            _setup.RecordThrowers,
            state.ThrowersPending));

    private sealed record State(
        MatchPhase Phase,
        IReadOnlyList<Leg> FinishedLegs,
        LegState? Current,
        LegPosition? Position,
        int SetOpener,
        MatchOutcome Outcome,
        DateTimeOffset? EndedAt,
        bool ThrowersPending = false);
}
