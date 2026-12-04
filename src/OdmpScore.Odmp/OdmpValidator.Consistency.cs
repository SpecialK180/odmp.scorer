using OdmpScore.Core.Domain;

namespace OdmpScore.Odmp;

public static partial class OdmpValidator
{
    /// <summary>
    /// The complete check of a match message as a receiver does it: first the format, and only if that passes the
    /// consistency rules (protocol section 9, rules 11.7 and 11.8). A message with issues is never sent.
    /// </summary>
    public static ValidationResult Validate(Envelope<MatchDto> message)
    {
        var format = ValidateFormat(message);
        return format.IsValid ? ValidateConsistency(message) : format;
    }

    /// <summary>The complete check of a deletion: its format is all there is to check.</summary>
    public static ValidationResult Validate(Envelope<DeletionDto> message) => ValidateFormat(message);

    /// <summary>Checks <c>player.create</c>: only its format, there is no revision or consistency to check.</summary>
    public static ValidationResult Validate(Envelope<PlayerCreateDto> message) => ValidateFormat(message);

    /// <summary>
    /// Checks that the parts of a match message agree (protocol section 9, rule 7): outcome, score, legs, visits,
    /// darts and checkout statistics. Every fault is an <c>inconsistent_result</c>. Meant for a message whose
    /// format is already valid; see <see cref="Validate(Envelope{MatchDto})"/>.
    /// </summary>
    public static ValidationResult ValidateConsistency(Envelope<MatchDto> message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var check = new Checker();
        CheckConsistency(check, message.Type, message.Payload);
        return check.Result();
    }

    private static void Inconsistent(Checker check, string path, string message) =>
        check.Add(OdmpErrorCodes.InconsistentResult, path, message);

    private static void CheckConsistency(Checker check, string type, MatchDto match)
    {
        CheckOutcome(check, type, match);
        CheckSetScore(check, match);

        if (match.Legs is { } legs)
        {
            var finished = match.Result.Outcome != OdmpOutcomes.InProgress;
            var setsUsed = match.Result.SetScores is not null;
            CheckNumbering(check, legs, setsUsed);
            CheckLegWins(check, match, legs, setsUsed);
            CheckLegEnds(check, legs, finished);
            CheckVisits(check, type, match, legs);
        }

        if (match.CheckoutStats is { } stats)
        {
            CheckCheckoutStatistics(check, match, stats);
        }
    }

    // --- Outcome ---

    private static void CheckOutcome(Checker check, string type, MatchDto match)
    {
        var result = match.Result;
        var inProgress = result.Outcome == OdmpOutcomes.InProgress;

        if (type == OdmpTypes.MatchUpdated && !inProgress)
        {
            Inconsistent(check, "payload.result.outcome", "A match.updated carries the outcome in_progress.");
        }
        else if (type is OdmpTypes.MatchCompleted or OdmpTypes.MatchCorrected && inProgress)
        {
            Inconsistent(check, "payload.result.outcome", $"A {type} carries a final outcome (won, drawn or abandoned).");
        }

        if ((result.Outcome == OdmpOutcomes.Won) != (result.WinnerSide is not null))
        {
            Inconsistent(check, "payload.result.winner_side", "The winner side is set exactly for the outcome won.");
        }

        if (inProgress != (match.EndedAt is null))
        {
            Inconsistent(check, "payload.ended_at", "ended_at is present exactly in a finished match.");
        }
        else if (match.EndedAt is { } ended && ended < match.PlayedAt)
        {
            Inconsistent(check, "payload.ended_at", "ended_at is not before played_at.");
        }
    }

    // --- Score ---

    private static void CheckSetScore(Checker check, MatchDto match)
    {
        var result = match.Result;
        if (result.Sets is null || result.SetScores is null || result.SetWinners is null)
        {
            return;
        }

        for (var side = 0; side < match.Sides.Count && side < result.Legs.Count; side++)
        {
            var sum = result.SetScores.Sum(set => side < set.Count ? set[side] : 0);
            if (sum != result.Legs[side])
            {
                Inconsistent(check, "payload.result.legs", $"The set scores add up to {sum} legs for side {side + 1}, but legs says {result.Legs[side]}.");
                break;
            }
        }

        if (result.SetWinners.Count != result.SetScores.Count)
        {
            Inconsistent(check, "payload.result.set_winners", "set_winners has one entry per entry of set_scores.");
        }

        for (var side = 0; side < match.Sides.Count && side < result.Sets.Count; side++)
        {
            var wins = result.SetWinners.Count(winner => winner == side + 1);
            if (result.Sets[side] != wins)
            {
                Inconsistent(check, "payload.result.sets", $"Side {side + 1} won {wins} sets according to set_winners, but sets says {result.Sets[side]}.");
                break;
            }
        }
    }

    // --- Legs ---

    private static void CheckNumbering(Checker check, IReadOnlyList<LegDto> legs, bool setsUsed)
    {
        int? previousSet = null;
        var previousLeg = 0;
        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var path = $"payload.legs[{i}]";

            if (!setsUsed)
            {
                if (leg.Set is not null)
                {
                    Inconsistent(check, $"{path}.set", "A match without sets has no set numbers.");
                }

                if (leg.Leg != i + 1)
                {
                    Inconsistent(check, $"{path}.leg", $"Legs are numbered 1, 2, 3, ... in the match; expected {i + 1}.");
                }

                continue;
            }

            if (leg.Set is not { } set)
            {
                Inconsistent(check, $"{path}.set", "A match with sets numbers the set of every leg.");
                continue;
            }

            if (previousSet is null)
            {
                if (set != 1)
                {
                    Inconsistent(check, $"{path}.set", "The first leg belongs to set 1.");
                }
                else if (leg.Leg != 1)
                {
                    Inconsistent(check, $"{path}.leg", "The first leg of a set is leg 1.");
                }
            }
            else if (set == previousSet)
            {
                if (leg.Leg != previousLeg + 1)
                {
                    Inconsistent(check, $"{path}.leg", $"Legs are numbered 1, 2, 3, ... within a set; expected {previousLeg + 1}.");
                }
            }
            else if (set == previousSet + 1)
            {
                if (leg.Leg != 1)
                {
                    Inconsistent(check, $"{path}.leg", "The first leg of a set is leg 1.");
                }
            }
            else
            {
                Inconsistent(check, $"{path}.set", "Sets follow each other: the next leg belongs to the same set or the next one.");
            }

            previousSet = set;
            previousLeg = leg.Leg;
        }
    }

    private static void CheckLegWins(Checker check, MatchDto match, IReadOnlyList<LegDto> legs, bool setsUsed)
    {
        var result = match.Result;
        for (var side = 0; side < match.Sides.Count && side < result.Legs.Count; side++)
        {
            var wins = legs.Count(leg => leg.WinnerSide == side + 1);
            if (wins != result.Legs[side])
            {
                Inconsistent(check, "payload.result.legs", $"Side {side + 1} won {wins} legs according to the legs, but result.legs says {result.Legs[side]}.");
                break;
            }
        }

        if (!setsUsed || result.SetScores is not { } setScores)
        {
            return;
        }

        var setNumbers = legs.Where(leg => leg.Set is not null).Select(leg => leg.Set!.Value).ToList();
        var setCount = setNumbers.Count == 0 ? 0 : setNumbers.Max();
        var matches = setScores.Count == setCount;
        for (var set = 1; matches && set <= setCount; set++)
        {
            for (var side = 0; side < match.Sides.Count; side++)
            {
                var wins = legs.Count(leg => leg.Set == set && leg.WinnerSide == side + 1);
                if (side >= setScores[set - 1].Count || setScores[set - 1][side] != wins)
                {
                    matches = false;
                }
            }
        }

        if (!matches)
        {
            Inconsistent(check, "payload.result.set_scores", "set_scores equal the legs won per side in each set, in order of play.");
        }
    }

    private static void CheckLegEnds(Checker check, IReadOnlyList<LegDto> legs, bool matchFinished)
    {
        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var path = $"payload.legs[{i}]";
            var isLast = i == legs.Count - 1;
            var lastVisit = leg.Visits.Count > 0 ? leg.Visits[^1] : null;
            var reachesZero = lastVisit is { Remaining: 0 };

            if (!isLast && leg.EndedBy is null or OdmpLegEnds.Abandoned)
            {
                Inconsistent(check, $"{path}.ended_by", "Only the last leg can be running or abandoned.");
            }

            if (isLast && matchFinished && leg.EndedBy is null)
            {
                Inconsistent(check, $"{path}.ended_by", "A finished match has no running leg.");
            }

            if (isLast && !matchFinished && leg.EndedBy == OdmpLegEnds.Abandoned)
            {
                Inconsistent(check, $"{path}.ended_by", "A leg is only abandoned in a finished match.");
            }

            switch (leg.EndedBy)
            {
                case OdmpLegEnds.Checkout:
                    if (leg.WinnerSide is null)
                    {
                        Inconsistent(check, $"{path}.winner_side", "A leg ended by checkout has a winner.");
                    }

                    if (!reachesZero)
                    {
                        Inconsistent(check, $"{path}.ended_by", "A leg ended by checkout ends with a visit that reaches 0.");
                    }
                    else if (leg.WinnerSide is { } winner && lastVisit!.Side != winner)
                    {
                        Inconsistent(check, $"{path}.winner_side", "The winner of a checkout leg threw the last visit.");
                    }

                    break;
                case OdmpLegEnds.RoundLimit:
                    if (reachesZero)
                    {
                        Inconsistent(check, $"{path}.ended_by", "A leg ended at the round limit has no finishing visit.");
                    }

                    break;
                default:
                    if (leg.WinnerSide is not null)
                    {
                        Inconsistent(check, $"{path}.winner_side", "A running or abandoned leg has no winner.");
                    }

                    if (reachesZero)
                    {
                        Inconsistent(check, $"{path}.ended_by", "A leg that ends with a finishing visit ended by checkout.");
                    }

                    break;
            }
        }
    }

    // --- Visits and darts ---

    private static void CheckVisits(Checker check, string type, MatchDto match, IReadOnlyList<LegDto> legs)
    {
        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var isLastLeg = i == legs.Count - 1;
            var previousRemaining = new Dictionary<int, int>();

            for (var j = 0; j < leg.Visits.Count; j++)
            {
                var visit = leg.Visits[j];
                var path = $"payload.legs[{i}].visits[{j}]";
                if (visit.Side < 1 || visit.Side > match.Sides.Count)
                {
                    continue;
                }

                var side = match.Sides[visit.Side - 1];
                if (visit.Player is not null && !side.Players.Any(player => IsSamePlayer(visit.Player, player)))
                {
                    Inconsistent(check, $"{path}.player", $"The player does not belong to side {visit.Side}.");
                }

                var before = previousRemaining.TryGetValue(visit.Side, out var previous) ? previous : side.StartScore ?? match.Game.StartScore;
                if (visit.Remaining != before - visit.Score)
                {
                    Inconsistent(check, $"{path}.remaining", $"The remaining score is {before} - {visit.Score} = {before - visit.Score}, found {visit.Remaining}.");
                }

                previousRemaining[visit.Side] = visit.Remaining;

                if (visit.Bust && visit.Score != 0)
                {
                    Inconsistent(check, $"{path}.bust", "A bust scores 0.");
                }

                var isLastVisit = j == leg.Visits.Count - 1;
                if (visit.Remaining == 0 && !isLastVisit)
                {
                    Inconsistent(check, $"{path}.remaining", "Only the last visit of a leg reaches 0.");
                }

                if (visit.Open == true)
                {
                    CheckOpenVisit(check, path, visit, type == OdmpTypes.MatchUpdated && isLastVisit && isLastLeg && leg.EndedBy is null);
                }
                else if (visit.Remaining != 0 && visit.DartsThrown != 3)
                {
                    Inconsistent(check, $"{path}.darts_thrown", "Darts thrown is 3 unless the visit reaches 0.");
                }

                CheckDarts(check, path, visit);
            }
        }
    }

    private static void CheckOpenVisit(Checker check, string path, VisitDto visit, bool allowed)
    {
        if (!allowed)
        {
            Inconsistent(check, $"{path}.open", "An open visit is only the last visit of the running leg in a match.updated.");
        }

        if (visit.Bust)
        {
            Inconsistent(check, $"{path}.open", "An open visit is no bust.");
        }

        if (visit.Remaining <= 0)
        {
            Inconsistent(check, $"{path}.open", "An open visit leaves a remaining score above 0.");
        }

        if (visit.Darts is null)
        {
            Inconsistent(check, $"{path}.open", "An open visit lists the darts thrown so far.");
        }
    }

    private static void CheckDarts(Checker check, string path, VisitDto visit)
    {
        // A bust lists the darts thrown (1-3), each with the score it would have scored: no sum to compare.
        if (visit.Darts is null || visit.Bust)
        {
            return;
        }

        if (visit.Darts.Count != visit.DartsThrown)
        {
            Inconsistent(check, $"{path}.darts", $"darts_thrown is {visit.DartsThrown}, but {visit.Darts.Count} darts are listed.");
        }

        var sum = visit.Darts.Sum(dart => dart.Score);
        if (sum != visit.Score)
        {
            Inconsistent(check, $"{path}.darts", $"The darts add up to {sum}, but the score is {visit.Score}.");
        }
    }

    // A reference names a player by external id if either side has one, otherwise by name (protocol section 7.4).
    private static bool IsSamePlayer(PlayerRefDto reference, PlayerDto player)
    {
        if (reference.Id is not null || player.Id is not null)
        {
            return reference.Id is not null && string.Equals(reference.Id, player.Id, StringComparison.Ordinal);
        }

        if (reference.ExternalId is not null || player.ExternalId is not null)
        {
            return reference.ExternalId is not null && string.Equals(reference.ExternalId, player.ExternalId, StringComparison.Ordinal);
        }

        return reference.Name is not null && SameName(reference.Name, player.Name);
    }

    private static bool SameName(string first, string second)
    {
        var a = PlayerRef.Create(first);
        var b = PlayerRef.Create(second);
        return a.IsSuccess && b.IsSuccess ? a.Value.Equals(b.Value) : string.Equals(first, second, StringComparison.Ordinal);
    }

    // --- Checkout statistics ---

    private static void CheckCheckoutStatistics(Checker check, MatchDto match, IReadOnlyList<CheckoutStatDto> stats)
    {
        var sideEntries = stats.Where(stat => stat.Side is not null).Select(stat => stat.Side!.Value).ToHashSet();
        var seenSides = new HashSet<int>();
        var seenPlayers = new HashSet<(int Side, int Player)>();

        for (var i = 0; i < stats.Count; i++)
        {
            var stat = stats[i];
            var path = $"payload.checkout_stats[{i}]";

            if ((stat.Player is null) == (stat.Side is null))
            {
                Inconsistent(check, path, "An entry names exactly one of player and side.");
            }

            if (stat.CheckoutHits > stat.CheckoutAttempts)
            {
                Inconsistent(check, $"{path}.checkout_hits", "Hits are at most the attempts.");
            }

            if (stat.Side is { } statSide)
            {
                if (!seenSides.Add(statSide))
                {
                    Inconsistent(check, path, $"There is more than one entry for side {statSide}.");
                }

                CheckHitsAgainstVisits(check, match, path, stat, side: statSide, player: null);
            }

            if (stat.Player is { } statPlayer && ResolvePlayer(match, statPlayer) is { } resolved)
            {
                if (!seenPlayers.Add(resolved))
                {
                    Inconsistent(check, path, "There is more than one entry for this player.");
                }

                if (sideEntries.Contains(resolved.Side + 1))
                {
                    Inconsistent(check, path, $"Side {resolved.Side + 1} has an entry of its own, so it has no player entries.");
                }

                CheckHitsAgainstVisits(check, match, path, stat, side: resolved.Side + 1, player: statPlayer);
            }
        }
    }

    private static (int Side, int Player)? ResolvePlayer(MatchDto match, PlayerRefDto reference)
    {
        for (var side = 0; side < match.Sides.Count; side++)
        {
            for (var player = 0; player < match.Sides[side].Players.Count; player++)
            {
                if (IsSamePlayer(reference, match.Sides[side].Players[player]))
                {
                    return (side, player);
                }
            }
        }

        return null;
    }

    // Where visits are present the hits equal the checkouts in them; for a player entry this holds when every visit
    // of the side names its thrower.
    private static void CheckHitsAgainstVisits(Checker check, MatchDto match, string path, CheckoutStatDto stat, int side, PlayerRefDto? player)
    {
        if (match.Legs is null)
        {
            return;
        }

        var visits = match.Legs.SelectMany(leg => leg.Visits).Where(visit => visit.Side == side).ToList();
        if (player is not null)
        {
            if (visits.Any(visit => visit.Player is null))
            {
                return;
            }

            visits = [.. visits.Where(visit => IsSamePlayerRef(visit.Player!, player))];
        }

        var checkouts = visits.Count(visit => visit.Remaining == 0);
        if (stat.CheckoutHits != checkouts)
        {
            Inconsistent(check, $"{path}.checkout_hits", $"The visits contain {checkouts} checkouts, but checkout_hits is {stat.CheckoutHits}.");
        }
    }

    private static bool IsSamePlayerRef(PlayerRefDto first, PlayerRefDto second)
    {
        if (first.Id is not null || second.Id is not null)
        {
            return first.Id is not null && string.Equals(first.Id, second.Id, StringComparison.Ordinal);
        }

        if (first.ExternalId is not null || second.ExternalId is not null)
        {
            return first.ExternalId is not null && string.Equals(first.ExternalId, second.ExternalId, StringComparison.Ordinal);
        }

        return first.Name is not null && second.Name is not null && SameName(first.Name, second.Name);
    }
}
