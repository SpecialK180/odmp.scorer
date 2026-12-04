namespace OdmpScore.Core.Domain;

/// <summary>
/// The state of one leg: remaining score per side, whose turn it is and the visits so far. Immutable; every
/// entry returns a new state. Side indexes are zero-based.
/// </summary>
public sealed class LegState
{
    private const string BustKeyHint = "Use the bust key.";

    private readonly Side[] _sides;
    private readonly int[] _remaining;
    private readonly Visit[] _visits;
    private readonly int[]? _throwerStarts;

    private LegState(
        GameRules rules,
        Side[] sides,
        int starterSide,
        int[] remaining,
        Visit[] visits,
        int? sideToThrow,
        int? winnerSide,
        LegEnd? endedBy,
        bool awaitingRoundLimitDecision,
        int[]? throwerStarts)
    {
        _throwerStarts = throwerStarts;
        Rules = rules;
        _sides = sides;
        StarterSide = starterSide;
        _remaining = remaining;
        _visits = visits;
        SideToThrow = sideToThrow;
        WinnerSide = winnerSide;
        EndedBy = endedBy;
        IsAwaitingRoundLimitDecision = awaitingRoundLimitDecision;
    }

    public GameRules Rules { get; }

    public int StarterSide { get; }

    /// <summary>Remaining score per side, in the order of the sides.</summary>
    public IReadOnlyList<int> Remaining => Array.AsReadOnly(_remaining);

    /// <summary>The visits in order of play.</summary>
    public IReadOnlyList<Visit> Visits => Array.AsReadOnly(_visits);

    /// <summary>The side that throws next, or <c>null</c> once the leg is finished or waits for the round-limit decision.</summary>
    public int? SideToThrow { get; }

    /// <summary>The winner: the side that checked out or was named for the round limit; <c>null</c> while running or without winner.</summary>
    public int? WinnerSide { get; }

    /// <summary>How the leg ended, or <c>null</c> while it is running or waits for the round-limit decision.</summary>
    public LegEnd? EndedBy { get; }

    public bool IsFinished => EndedBy is not null;

    /// <summary>
    /// Every side has thrown <see cref="GameRules.MaxRounds"/> visits without a checkout. The leg takes no more input
    /// until <see cref="ResolveRoundLimit"/> names the winner (e.g. decided by throwing at the bull) or no winner.
    /// </summary>
    public bool IsAwaitingRoundLimitDecision { get; }

    /// <summary>
    /// Per side the index of the player who throws first for the side in this leg (the players of a team then alternate), or <c>null</c>
    /// when the throwers are not recorded.
    /// </summary>
    public IReadOnlyList<int>? ThrowerStarts => _throwerStarts is null ? null : Array.AsReadOnly(_throwerStarts);

    /// <summary>
    /// The player who throws the next visit of <paramref name="side"/>: the only player of a single side, the next of a team by its
    /// alternation, or <c>null</c> for a team whose throwers are not recorded.
    /// </summary>
    public PlayerRef? ThrowerOf(int side)
    {
        var players = _sides[side].Players;
        if (players.Count == 1)
        {
            return players[0];
        }

        if (_throwerStarts is null)
        {
            return null;
        }

        var thrown = _visits.Count(v => v.SideIndex == side);
        return players[(_throwerStarts[side] + thrown) % players.Count];
    }

    /// <summary>The player to throw now, or <c>null</c> (nobody can throw, or the team's throwers are not recorded).</summary>
    public PlayerRef? ThrowerToThrow => SideToThrow is { } side ? ThrowerOf(side) : null;

    /// <summary>Starts a leg; every side begins at its own start score (handicap) or the start score of the game.</summary>
    /// <param name="rules">The rules of the match.</param>
    /// <param name="sides">The sides in order of play.</param>
    /// <param name="starterSide">The side that throws first.</param>
    /// <param name="throwerStarts">Per side the index of its first thrower, or <c>null</c> if the throwers of teams are not recorded.</param>
    public static Result<LegState> Start(GameRules rules, IReadOnlyList<Side> sides, int starterSide, IReadOnlyList<int>? throwerStarts = null)
    {
        if (sides.Count < 2)
        {
            return Result<LegState>.Fail("leg.sides", "A leg needs at least two sides.");
        }

        if (starterSide < 0 || starterSide >= sides.Count)
        {
            return Result<LegState>.Fail("leg.starter_side", "The starter must be one of the sides.");
        }

        if (throwerStarts is not null)
        {
            if (throwerStarts.Count != sides.Count)
            {
                return Result<LegState>.Fail("leg.thrower_starts", "There is one first thrower per side.");
            }

            for (var i = 0; i < sides.Count; i++)
            {
                if (throwerStarts[i] < 0 || throwerStarts[i] >= sides[i].Players.Count)
                {
                    return Result<LegState>.Fail("leg.thrower_starts", "The first thrower must be a player of the side.");
                }
            }
        }

        var remaining = sides.Select(s => s.StartScore ?? rules.StartScore).ToArray();
        return Result<LegState>.Success(new LegState(rules, [.. sides], starterSide, remaining, [], starterSide, null, null, false, throwerStarts?.ToArray()));
    }

    /// <summary>
    /// Enters the total of the current side's visit. A sum that leaves 0 is only a
    /// <see cref="EntryStatus.CheckoutCandidate"/>; the checkout is not applied here.
    /// </summary>
    public EntryResult EnterScore(int score, ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn)
    {
        if (SideToThrow is null)
        {
            return Closed();
        }

        if (score is < 0 or > Visit.MaxScore)
        {
            return EntryResult.Reject(this, "entry.score_range", $"A visit scores 0-{Visit.MaxScore}.");
        }

        var side = SideToThrow!.Value;
        var remaining = _remaining[side];
        if (score > remaining)
        {
            return EntryResult.Reject(this, "entry.exceeds_remaining", $"The sum is larger than the remaining score. {BustKeyHint}");
        }

        var left = remaining - score;
        if (left == 1 && Rules.Out != OutRule.Straight)
        {
            return EntryResult.Reject(this, "entry.leaves_one", $"The sum leaves 1, which cannot be finished. {BustKeyHint}");
        }

        if (left == 0)
        {
            var counts = CheckoutRules.PossibleCheckoutDartCounts(score, Rules.Out, Rules.Bull);
            return counts.Count == 0
                ? EntryResult.Reject(this, "entry.not_finishable", $"This score cannot be finished. {BustKeyHint}")
                : EntryResult.Candidate(this, counts);
        }

        DomainError? warning = null;
        if (!VisitScores.IsAchievable(score))
        {
            if (policy == ImpossibleScorePolicy.Block)
            {
                return EntryResult.Reject(this, "entry.impossible_score", "Three darts cannot score this sum.");
            }

            warning = new DomainError("entry.impossible_score", "Three darts cannot score this sum.");
        }

        return EntryResult.Accept(Append(side, score, left, bust: false, dartsThrown: 3), warning);
    }

    /// <summary>The bust key: a visit of 0 with the bust flag; the remaining score does not change. Always allowed.</summary>
    public EntryResult EnterBust()
    {
        if (SideToThrow is null)
        {
            return Closed();
        }

        var side = SideToThrow!.Value;
        return EntryResult.Accept(Append(side, 0, _remaining[side], bust: true, dartsThrown: 3));
    }

    /// <summary>"Rest in N darts": takes the current remaining score as the checkout visit with <paramref name="darts"/> darts.</summary>
    public EntryResult CheckoutRemaining(int darts)
    {
        if (SideToThrow is null)
        {
            return Closed();
        }

        var side = SideToThrow!.Value;
        var remaining = _remaining[side];
        var counts = CheckoutRules.PossibleCheckoutDartCounts(remaining, Rules.Out, Rules.Bull);
        if (!counts.Contains(darts))
        {
            return EntryResult.Reject(this, "entry.checkout_darts", $"{remaining} cannot be finished with {darts} darts.");
        }

        return EntryResult.Accept(Append(side, remaining, 0, bust: false, dartsThrown: darts));
    }

    /// <summary>
    /// Confirms a checkout candidate returned by <see cref="EnterScore"/> with the number of the finishing dart.
    /// The candidate must belong to this very state; dropping the candidate instead cancels the checkout, as
    /// nothing was recorded.
    /// </summary>
    public EntryResult ConfirmCheckout(EntryResult candidate, int dartsThrown)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (candidate.Status != EntryStatus.CheckoutCandidate)
        {
            return EntryResult.Reject(this, "entry.no_candidate", "There is no checkout to confirm.");
        }

        if (!ReferenceEquals(candidate.State, this))
        {
            return EntryResult.Reject(this, "entry.candidate_stale", "The checkout belongs to an earlier state of the leg.");
        }

        if (!candidate.CheckoutDartCounts.Contains(dartsThrown))
        {
            return EntryResult.Reject(this, "entry.checkout_darts", $"The checkout cannot use {dartsThrown} darts.");
        }

        return CheckoutRemaining(dartsThrown);
    }

    /// <summary>
    /// Settles a leg that reached the round limit: <paramref name="winnerSide"/> is the side that won (typically by
    /// throwing closest to the bull), or <c>null</c> for no winner. The bull dart itself is not recorded.
    /// </summary>
    public EntryResult ResolveRoundLimit(int? winnerSide)
    {
        if (IsFinished)
        {
            return Closed();
        }

        if (!IsAwaitingRoundLimitDecision)
        {
            return EntryResult.Reject(this, "entry.round_limit_not_reached", "The round limit has not been reached.");
        }

        if (winnerSide is { } side && (side < 0 || side >= _sides.Length))
        {
            return EntryResult.Reject(this, "entry.winner_side", "The winner must be one of the sides.");
        }

        return EntryResult.Accept(new LegState(Rules, _sides, StarterSide, _remaining, _visits, null, winnerSide, LegEnd.RoundLimit, false, _throwerStarts));
    }

    /// <summary>The leg as a <see cref="Leg"/>; a leg that waits for the round-limit decision counts as still running.</summary>
    public Result<Leg> ToLeg(int number, int? set) =>
        Leg.Create(number, set, StarterSide, _visits, WinnerSide, EndedBy, _throwerStarts);

    private EntryResult Closed() => IsFinished
        ? EntryResult.Reject(this, "entry.leg_finished", "The leg is finished.")
        : EntryResult.Reject(this, "entry.round_limit_reached", "The round limit is reached; decide the winner first.");

    private LegState Append(int side, int score, int remainingAfter, bool bust, int dartsThrown)
    {
        var visit = Visit.Create(side, ThrowerOf(side), score, remainingAfter, bust, dartsThrown);
        if (!visit.IsSuccess)
        {
            // The checks above guarantee a valid visit; anything else is a programming error.
            throw new InvalidOperationException($"Invalid visit: {visit.Error.Code}");
        }

        var remaining = (int[])_remaining.Clone();
        remaining[side] = remainingAfter;
        Visit[] visits = [.. _visits, visit.Value];

        if (remainingAfter == 0)
        {
            return new LegState(Rules, _sides, StarterSide, remaining, visits, null, side, LegEnd.Checkout, false, _throwerStarts);
        }

        if (Rules.MaxRounds is { } limit && ReachedRoundLimit(visits, limit))
        {
            return new LegState(Rules, _sides, StarterSide, remaining, visits, null, null, null, true, _throwerStarts);
        }

        return new LegState(Rules, _sides, StarterSide, remaining, visits, (side + 1) % _sides.Length, null, null, false, _throwerStarts);
    }

    private bool ReachedRoundLimit(Visit[] visits, int limit)
    {
        var counts = new int[_sides.Length];
        foreach (var visit in visits)
        {
            counts[visit.SideIndex]++;
        }

        return counts.All(count => count >= limit);
    }
}
