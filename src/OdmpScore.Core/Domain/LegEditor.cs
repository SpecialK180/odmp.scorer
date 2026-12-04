namespace OdmpScore.Core.Domain;

/// <summary>A change to one visit: a new total (with the dart count at a checkout) or a bust.</summary>
public sealed record VisitEdit
{
    private VisitEdit(int score, bool bust, int? dartsThrown)
    {
        Score = score;
        Bust = bust;
        DartsThrown = dartsThrown;
    }

    public int Score { get; }

    /// <summary>The visit becomes a bust (score 0, bust flag, 3 darts); <see cref="Score"/> is ignored.</summary>
    public bool Bust { get; }

    /// <summary>The number of the finishing dart; only for the checkout visit, <c>null</c> keeps it.</summary>
    public int? DartsThrown { get; }

    /// <summary>The visit becomes a normal visit with this total (0 is a visit without the bust flag).</summary>
    public static VisitEdit ToScore(int score, int? dartsThrown = null) => new(score, false, dartsThrown);

    public static VisitEdit ToBust() => new(0, true, null);
}

/// <summary>The outcome of an edit: the changed leg, its replayed state and a possible warning for the edited visit.</summary>
public sealed record EditedLeg(Leg Leg, LegState State, DomainError? Warning);

/// <summary>
/// Changes one visit of a leg and recomputes everything after it.
/// The leg is replayed visit by visit through <see cref="LegState"/>, so the rules are those of the normal entry. A
/// change that makes any visit invalid, that would finish a leg that did not end by checkout, or that would move
/// the end of a finished leg (winner, <c>ended_by</c>) is refused with the reason.
/// </summary>
public static class LegEditor
{
    public static Result<EditedLeg> Edit(
        GameRules rules,
        IReadOnlyList<Side> sides,
        Leg leg,
        int visitIndex,
        VisitEdit edit,
        ImpossibleScorePolicy policy = ImpossibleScorePolicy.Warn)
    {
        var visits = leg.Visits;
        if (visitIndex < 0 || visitIndex >= visits.Count)
        {
            return Result<EditedLeg>.Fail("edit.visit_index", "There is no such visit in the leg.");
        }

        var isCheckoutVisit = leg.EndedBy == LegEnd.Checkout && visitIndex == visits.Count - 1;
        if (edit.Bust && isCheckoutVisit)
        {
            return Result<EditedLeg>.Fail("edit.checkout_changed", "The checkout visit cannot become a bust.");
        }

        if (!edit.Bust && !isCheckoutVisit && edit.DartsThrown is { } darts && darts != 3)
        {
            return Result<EditedLeg>.Fail("edit.darts_thrown", "Only the checkout visit can have fewer than 3 darts.");
        }

        var started = LegState.Start(rules, sides, leg.StarterSide, leg.ThrowerStarts);
        if (!started.IsSuccess)
        {
            return Result<EditedLeg>.Fail(started.Error.Code, started.Error.Message);
        }

        var state = started.Value;
        DomainError? warning = null;
        for (var i = 0; i < visits.Count; i++)
        {
            var original = visits[i];
            var isEdited = i == visitIndex;
            var bust = isEdited ? edit.Bust : original.Bust;
            var score = isEdited ? edit.Score : original.Score;
            var dartsThrown = isEdited && edit.DartsThrown is { } chosen ? chosen : original.DartsThrown;

            // Unedited visits are replayed leniently: an impossible sum accepted earlier must not block the edit.
            var result = bust
                ? state.EnterBust()
                : state.EnterScore(score, isEdited ? policy : ImpossibleScorePolicy.Warn);

            if (result.Status == EntryStatus.CheckoutCandidate)
            {
                if (leg.EndedBy != LegEnd.Checkout || i != visits.Count - 1)
                {
                    return Result<EditedLeg>.Fail("edit.reaches_zero", $"Visit {i + 1} would finish the leg.");
                }

                result = state.ConfirmCheckout(result, dartsThrown);
            }

            if (result.Status == EntryStatus.Rejected)
            {
                return Result<EditedLeg>.Fail(result.Rejection!.Code, $"Visit {i + 1}: {result.Rejection.Message}");
            }

            if (isEdited)
            {
                warning = result.Warning;
            }

            state = result.State;
        }

        var finished = Finish(state, leg);
        if (!finished.IsSuccess)
        {
            return Result<EditedLeg>.Fail(finished.Error.Code, finished.Error.Message);
        }

        return Result<EditedLeg>.Success(new EditedLeg(finished.Value.Leg, finished.Value.State, warning));
    }

    // Restores the end of the original leg on the replayed state and builds the leg.
    private static Result<Restored> Finish(LegState replayed, Leg original)
    {
        var state = replayed;
        switch (original.EndedBy)
        {
            case LegEnd.Checkout when !state.IsFinished:
                return Fail("edit.checkout_changed", "The last visit no longer finishes the leg.");
            case LegEnd.RoundLimit:
                var resolved = state.ResolveRoundLimit(original.WinnerSide);
                if (resolved.Status != EntryStatus.Accepted)
                {
                    return Fail("edit.round_limit", "The leg no longer ends at the round limit.");
                }

                state = resolved.State;
                break;
        }

        var leg = original.EndedBy == LegEnd.Abandoned
            ? Leg.Create(original.Number, original.Set, original.StarterSide, state.Visits, null, LegEnd.Abandoned, original.ThrowerStarts)
            : state.ToLeg(original.Number, original.Set);
        return leg.IsSuccess
            ? Result<Restored>.Success(new Restored(state, leg.Value))
            : Fail(leg.Error.Code, leg.Error.Message);
    }

    private static Result<Restored> Fail(string code, string message) => Result<Restored>.Fail(code, message);

    private sealed record Restored(LegState State, Leg Leg);
}
