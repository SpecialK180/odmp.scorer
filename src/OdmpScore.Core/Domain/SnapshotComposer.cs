namespace OdmpScore.Core.Domain;

/// <summary>Puts a <see cref="MatchSnapshot"/> together from the parts of a match; shared by the session and the import of saved matches.</summary>
internal static class SnapshotComposer
{
    /// <param name="finishedLegs">The legs that are over (the last one may be abandoned).</param>
    /// <param name="current">The running leg, or <c>null</c> when there is none (set up, or over).</param>
    /// <param name="position">Number and set of the running leg; required with <paramref name="current"/>.</param>
    public static Result<MatchSnapshot> Compose(
        Guid matchId,
        DateTimeOffset playedAt,
        DateTimeOffset? endedAt,
        GameRules rules,
        IReadOnlyList<Side> sides,
        MatchPhase phase,
        IReadOnlyList<Leg> finishedLegs,
        LegState? current,
        LegPosition? position,
        MatchOutcome outcome,
        bool recordThrowers = false,
        bool throwersPending = false)
    {
        var legs = finishedLegs;
        if (current is not null)
        {
            var running = current.ToLeg(position!.Number, position.Set);
            if (!running.IsSuccess)
            {
                return Result<MatchSnapshot>.Fail(running.Error.Code, running.Error.Message);
            }

            legs = [.. finishedLegs, running.Value];
        }

        var standing = MatchProgress.Evaluate(rules, sides.Count, legs);
        if (!standing.IsSuccess)
        {
            return Result<MatchSnapshot>.Fail(standing.Error.Code, standing.Error.Message);
        }

        var result = new MatchResult(
            outcome,
            standing.Value.LegsWon,
            standing.Value.SetsWon,
            standing.Value.Sets?.Select(s => s.LegsWon).ToArray(),
            standing.Value.Sets?.Select(s => s.WinnerSide).ToArray());

        return Result<MatchSnapshot>.Success(new MatchSnapshot(matchId, playedAt, endedAt, rules, sides, phase, legs, current, result, recordThrowers, throwersPending));
    }
}
