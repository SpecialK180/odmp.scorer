using System.Text.RegularExpressions;
using OdmpScore.Core.Domain;

namespace OdmpScore.Odmp;

/// <summary>
/// Checks a message the way a receiver would (protocol sections 5, 7 and 9). The scorer runs it on every message
/// it builds before it is queued: a message that fails is a program error and is never sent. The same code serves
/// the test receiver, so sender and receiver apply one reading of the protocol.
/// </summary>
/// <remarks>
/// <see cref="ValidateFormat(Envelope{MatchDto})"/> covers the format: lengths in code points, control characters,
/// names with a non-whitespace character, value ranges, required and known values, identities of players. The
/// consistency rules (section 9, rule 7) are separate.
/// </remarks>
public static partial class OdmpValidator
{
    private const long MaxRevision = 9007199254740991;
    private const int MaxStartScore = 9999;
    private const int MinStartScore = 2;

    private static readonly HashSet<string> DetailLevels = [OdmpDetailLevels.Result, OdmpDetailLevels.Visits, OdmpDetailLevels.Throws];
    private static readonly HashSet<string> InOutRules = [OdmpRules.Straight, OdmpRules.Double, OdmpRules.Master];
    private static readonly HashSet<string> BullRules = [OdmpRules.Bull25And50, OdmpRules.Bull50And50];
    private static readonly HashSet<string> Formats = [OdmpRules.BestOf, OdmpRules.FirstTo];
    private static readonly HashSet<string> Outcomes = [OdmpOutcomes.InProgress, OdmpOutcomes.Won, OdmpOutcomes.Drawn, OdmpOutcomes.Abandoned];
    private static readonly HashSet<string> LegEnds = [OdmpLegEnds.Checkout, OdmpLegEnds.RoundLimit, OdmpLegEnds.Abandoned];
    private static readonly HashSet<string> MatchTypes = [OdmpTypes.MatchUpdated, OdmpTypes.MatchCompleted, OdmpTypes.MatchCorrected];
    private static readonly HashSet<string> SenderTypes = [.. MatchTypes, OdmpTypes.MatchDeleted, OdmpTypes.PlayerCreate];

    private static readonly HashSet<string> Sectors =
    [
        .. Enumerable.Range(1, 20).SelectMany(n => new[] { $"S{n}", $"D{n}", $"T{n}" }),
        "25",
        "Bull",
        "None",
    ];

    // A UUID of version 1 to 8 (RFC 9562), variant 10xx, in lowercase hexadecimal (protocol section 7.1).
    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex UuidPattern();

    /// <summary>Checks the format of <c>match.updated</c>, <c>match.completed</c> and <c>match.corrected</c>.</summary>
    public static ValidationResult ValidateFormat(Envelope<MatchDto> message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var check = new Checker();
        CheckEnvelope(check, message.Protocol, message.Type, message.Source, MatchTypes);
        CheckMatch(check, message.Payload);
        return check.Result();
    }

    /// <summary>Checks the format of <c>player.create</c> (protocol section 12): a name and an external id, each 1–80.</summary>
    public static ValidationResult ValidateFormat(Envelope<PlayerCreateDto> message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var check = new Checker();
        CheckEnvelope(check, message.Protocol, message.Type, message.Source, [OdmpTypes.PlayerCreate]);
        check.Name("payload.name", message.Payload.Name);
        check.Text("payload.external_id", message.Payload.ExternalId, 1, 80);
        return check.Result();
    }

    /// <summary>Checks the format of <c>match.deleted</c>.</summary>
    public static ValidationResult ValidateFormat(Envelope<DeletionDto> message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var check = new Checker();
        CheckEnvelope(check, message.Protocol, message.Type, message.Source, [OdmpTypes.MatchDeleted]);
        CheckMatchId(check, message.Payload.MatchId);
        CheckRevision(check, message.Payload.Revision);
        return check.Result();
    }

    // --- Envelope ---

    private static void CheckEnvelope(Checker check, string protocol, string type, SourceDto source, HashSet<string> typesForPayload)
    {
        if (protocol != OdmpProtocol.V1)
        {
            check.Add(OdmpErrorCodes.UnsupportedVersion, "protocol", $"The protocol '{protocol}' is not supported; expected '{OdmpProtocol.V1}'.");
        }

        if (!typesForPayload.Contains(type))
        {
            // A known type with the wrong kind of payload is a malformed message; an unknown type is not supported.
            if (SenderTypes.Contains(type))
            {
                check.Add(OdmpErrorCodes.InvalidMessage, "type", $"The payload does not fit the message type '{type}'.");
            }
            else
            {
                check.Add(OdmpErrorCodes.UnsupportedCapability, "type", $"The message type '{type}' is not known.");
            }
        }

        check.Text("source.client", source.Client, 1, 200);
        check.Text("source.version", source.Version, 1, 200);
        if (source.Device is not null)
        {
            check.Text("source.device", source.Device, 1, 40);
        }

        if (source.System is not null)
        {
            check.Text("source.system", source.System, 0, int.MaxValue);
        }
    }

    /// <summary>Whether <paramref name="text"/> is a match id: a lowercase UUID of version 1 to 8 (protocol section 7.1).</summary>
    public static bool IsMatchId(string? text) => text is not null && UuidPattern().IsMatch(text);

    /// <summary>Whether <paramref name="revision"/> is a revision: 1 to 2^53 - 1 (protocol section 7).</summary>
    public static bool IsRevision(long revision) => revision is >= 1 and <= MaxRevision;

    private static void CheckMatchId(Checker check, string matchId)
    {
        if (!IsMatchId(matchId))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, "payload.match_id", "The match id must be a lowercase UUID (version 1 to 8).");
        }
    }

    private static void CheckRevision(Checker check, long revision)
    {
        if (!IsRevision(revision))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, "payload.revision", $"The revision must be 1 to {MaxRevision}.");
        }
    }

    // --- Match ---

    private static void CheckMatch(Checker check, MatchDto match)
    {
        CheckMatchId(check, match.MatchId);
        CheckRevision(check, match.Revision);

        if (match.Event is not null)
        {
            check.Text("payload.event", match.Event, 1, 500);
        }

        if (match.MatchNumber is not null)
        {
            check.Text("payload.match_number", match.MatchNumber, 1, 40);
        }

        if (match.FixtureId is not null)
        {
            check.Text("payload.fixture_id", match.FixtureId, 1, 100);
        }

        var detailKnown = DetailLevels.Contains(match.DetailLevel);
        if (!detailKnown)
        {
            check.Add(OdmpErrorCodes.UnsupportedCapability, "payload.detail_level", $"The detail level '{match.DetailLevel}' is not known.");
        }

        CheckGame(check, match.Game);
        var sideCount = match.Sides.Count;
        CheckSides(check, match.Sides);
        CheckResult(check, match.Result, sideCount);

        var needsLegs = match.DetailLevel is OdmpDetailLevels.Visits or OdmpDetailLevels.Throws;
        if (match.Legs is null)
        {
            if (needsLegs)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, "payload.legs", $"The detail level '{match.DetailLevel}' needs the legs.");
            }
        }
        else
        {
            CheckLegs(check, match.Legs, sideCount, needsDarts: match.DetailLevel == OdmpDetailLevels.Throws);
        }

        if (match.CheckoutStats is not null)
        {
            CheckCheckoutStats(check, match.CheckoutStats, sideCount);
        }
    }

    private static void CheckGame(Checker check, GameDto game)
    {
        const string path = "payload.game";

        if (game.StartScore is < MinStartScore or > MaxStartScore)
        {
            check.Add(OdmpErrorCodes.UnsupportedRules, $"{path}.start_score", $"The start score must be {MinStartScore} to {MaxStartScore}.");
        }

        CheckKnown(check, $"{path}.in", game.In, InOutRules);
        CheckKnown(check, $"{path}.out", game.Out, InOutRules);
        CheckKnown(check, $"{path}.bull", game.Bull, BullRules);
        CheckKnown(check, $"{path}.format", game.Format, Formats);

        if (game.LegsToWin < 1)
        {
            check.Add(OdmpErrorCodes.UnsupportedRules, $"{path}.legs_to_win", "Legs to win must be at least 1.");
        }

        CheckAtLeastOne(check, $"{path}.max_legs", game.MaxLegs);
        CheckAtLeastOne(check, $"{path}.sets_to_win", game.SetsToWin);
        CheckAtLeastOne(check, $"{path}.max_rounds", game.MaxRounds);
    }

    private static void CheckKnown(Checker check, string path, string value, HashSet<string> known)
    {
        if (!known.Contains(value))
        {
            check.Add(OdmpErrorCodes.UnsupportedRules, path, $"The value '{value}' is not known.");
        }
    }

    private static void CheckAtLeastOne(Checker check, string path, int? value)
    {
        if (value is < 1)
        {
            check.Add(OdmpErrorCodes.UnsupportedRules, path, "The value must be at least 1 or null.");
        }
    }

    // --- Sides and players ---

    private static void CheckSides(Checker check, IReadOnlyList<SideDto> sides)
    {
        if (sides.Count < 2)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, "payload.sides", "A match has two or more sides.");
        }

        var named = new HashSet<PlayerRef>();
        var identified = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < sides.Count; i++)
        {
            var side = sides[i];
            var path = $"payload.sides[{i}]";
            if (side.Side != i + 1)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.side", $"Sides are numbered 1, 2, 3, ... in array order; expected {i + 1}.");
            }

            if (side.StartScore is { } start && start is < MinStartScore or > MaxStartScore)
            {
                check.Add(OdmpErrorCodes.UnsupportedRules, $"{path}.start_score", $"The start score must be {MinStartScore} to {MaxStartScore}.");
            }

            if (side.Players.Count == 0)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.players", "A side has one or more players.");
            }

            for (var j = 0; j < side.Players.Count; j++)
            {
                var player = side.Players[j];
                var playerPath = $"{path}.players[{j}]";
                var nameOk = check.Name($"{playerPath}.name", player.Name);
                var idOk = player.Id is null || check.Text($"{playerPath}.id", player.Id, 1, 80);
                var externalOk = player.ExternalId is null || check.Text($"{playerPath}.external_id", player.ExternalId, 1, 80);

                // Players of one match have different identities: by id if there is one, then by external id, otherwise by name (7.4).
                if (player.Id is not null)
                {
                    if (idOk && !identified.Add("id:" + player.Id))
                    {
                        check.Add(OdmpErrorCodes.InvalidMessage, playerPath, "Two players have the same id.");
                    }
                }
                else if (player.ExternalId is not null)
                {
                    if (externalOk && !identified.Add("external_id:" + player.ExternalId))
                    {
                        check.Add(OdmpErrorCodes.InvalidMessage, playerPath, "Two players have the same external id.");
                    }
                }
                else if (nameOk && PlayerRef.Create(player.Name) is { IsSuccess: true } identity && !named.Add(identity.Value))
                {
                    check.Add(OdmpErrorCodes.InvalidMessage, playerPath, "Two players have the same name (compared without case, spacing and Unicode form).");
                }
            }
        }
    }

    private static void CheckPlayerRef(Checker check, string path, PlayerRefDto player)
    {
        if (player.Name is null && player.ExternalId is null && player.Id is null)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, path, "A player is named by id, external id or name.");
            return;
        }

        if (player.Id is not null)
        {
            check.Text($"{path}.id", player.Id, 1, 80);
        }

        if (player.Name is not null)
        {
            check.Name($"{path}.name", player.Name);
        }

        if (player.ExternalId is not null)
        {
            check.Text($"{path}.external_id", player.ExternalId, 1, 80);
        }
    }

    // --- Result ---

    private static void CheckResult(Checker check, ResultDto result, int sideCount)
    {
        const string path = "payload.result";

        if (!Outcomes.Contains(result.Outcome))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.outcome", $"The outcome '{result.Outcome}' is not known.");
        }

        CheckSideNumber(check, $"{path}.winner_side", result.WinnerSide, sideCount);
        CheckCounts(check, $"{path}.legs", result.Legs, sideCount);

        var present = new[] { result.Sets is not null, result.SetScores is not null, result.SetWinners is not null };
        if (present.Any(p => p) && !present.All(p => p))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, path, "sets, set_scores and set_winners are all present (with sets) or all null.");
        }

        if (result.Sets is not null)
        {
            CheckCounts(check, $"{path}.sets", result.Sets, sideCount);
        }

        if (result.SetScores is not null)
        {
            for (var i = 0; i < result.SetScores.Count; i++)
            {
                CheckCounts(check, $"{path}.set_scores[{i}]", result.SetScores[i], sideCount);
            }
        }

        if (result.SetWinners is not null)
        {
            for (var i = 0; i < result.SetWinners.Count; i++)
            {
                CheckSideNumber(check, $"{path}.set_winners[{i}]", result.SetWinners[i], sideCount);
            }
        }
    }

    private static void CheckCounts(Checker check, string path, IReadOnlyList<int> counts, int sideCount)
    {
        if (counts.Count != sideCount)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, path, $"One entry per side is expected ({sideCount}), found {counts.Count}.");
        }

        if (counts.Any(count => count < 0))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, path, "Counts must not be negative.");
        }
    }

    private static void CheckSideNumber(Checker check, string path, int? side, int sideCount)
    {
        if (side is { } number && (number < 1 || number > sideCount))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, path, $"A side number is 1 to {sideCount}.");
        }
    }

    // --- Legs, visits, darts ---

    private static void CheckLegs(Checker check, IReadOnlyList<LegDto> legs, int sideCount, bool needsDarts)
    {
        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var path = $"payload.legs[{i}]";

            if (leg.Leg < 1)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.leg", "Leg numbers start at 1.");
            }

            if (leg.Set is < 1)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.set", "Set numbers start at 1.");
            }

            CheckSideNumber(check, $"{path}.starter_side", leg.StarterSide, sideCount);
            CheckSideNumber(check, $"{path}.winner_side", leg.WinnerSide, sideCount);

            if (leg.EndedBy is not null && !LegEnds.Contains(leg.EndedBy))
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.ended_by", $"The leg end '{leg.EndedBy}' is not known.");
            }

            for (var j = 0; j < leg.Visits.Count; j++)
            {
                CheckVisit(check, $"{path}.visits[{j}]", leg.Visits[j], sideCount, needsDarts);
            }
        }
    }

    private static void CheckVisit(Checker check, string path, VisitDto visit, int sideCount, bool needsDarts)
    {
        CheckSideNumber(check, $"{path}.side", visit.Side, sideCount);

        if (visit.Player is not null)
        {
            CheckPlayerRef(check, $"{path}.player", visit.Player);
        }

        if (visit.Score is < 0 or > 180)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.score", "A visit scores 0 to 180.");
        }

        if (visit.Remaining < 0)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.remaining", "The remaining score is 0 or more.");
        }

        if (visit.DartsThrown is < 1 or > 3)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.darts_thrown", "Darts thrown is 1 to 3.");
        }

        if (visit.Darts is null)
        {
            if (needsDarts)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.darts", "The detail level 'throws' needs the darts of every visit.");
            }

            return;
        }

        if (visit.Darts.Count is < 1 or > 3)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.darts", "A visit has 1 to 3 darts.");
        }

        for (var k = 0; k < visit.Darts.Count; k++)
        {
            CheckDart(check, $"{path}.darts[{k}]", visit.Darts[k]);
        }
    }

    private static void CheckDart(Checker check, string path, DartDto dart)
    {
        if (dart.Score is < 0 or > 60)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.score", "A dart scores 0 to 60.");
        }

        if (dart.Sector is not null && !Sectors.Contains(dart.Sector))
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.sector", $"The sector '{dart.Sector}' is not known.");
        }

        if (dart.Coordinates is not null && dart.Coordinates.Count != 2)
        {
            check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.coordinates", "Coordinates are [x, y].");
        }
    }

    // --- Checkout statistics ---

    private static void CheckCheckoutStats(Checker check, IReadOnlyList<CheckoutStatDto> stats, int sideCount)
    {
        for (var i = 0; i < stats.Count; i++)
        {
            var stat = stats[i];
            var path = $"payload.checkout_stats[{i}]";

            if (stat.CheckoutAttempts < 0)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.checkout_attempts", "Attempts must not be negative.");
            }

            if (stat.CheckoutHits < 0)
            {
                check.Add(OdmpErrorCodes.InvalidMessage, $"{path}.checkout_hits", "Hits must not be negative.");
            }

            CheckSideNumber(check, $"{path}.side", stat.Side, sideCount);

            if (stat.Player is not null)
            {
                CheckPlayerRef(check, $"{path}.player", stat.Player);
            }
        }
    }

    // --- Collecting issues ---

    private sealed class Checker
    {
        private readonly List<ValidationIssue> _issues = [];

        public void Add(string code, string path, string message) => _issues.Add(new ValidationIssue(code, path, message));

        /// <summary>A string of <paramref name="min"/> to <paramref name="max"/> code points without control characters.</summary>
        public bool Text(string path, string value, int min, int max)
        {
            if (HasControlCharacter(value))
            {
                Add(OdmpErrorCodes.InvalidMessage, path, "Strings contain no control characters (U+0000-U+001F, U+007F).");
                return false;
            }

            var length = value.EnumerateRunes().Count();
            if (length < min || length > max)
            {
                Add(OdmpErrorCodes.InvalidMessage, path, max == int.MaxValue ? $"At least {min} characters are expected." : $"{min} to {max} characters are expected, found {length}.");
                return false;
            }

            return true;
        }

        /// <summary>A name: 1 to 80 code points, no control characters, at least one character that is not whitespace.</summary>
        public bool Name(string path, string value)
        {
            if (!Text(path, value, 1, 80))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                Add(OdmpErrorCodes.InvalidMessage, path, "A name contains a character that is not whitespace.");
                return false;
            }

            return true;
        }

        public ValidationResult Result() => new(_issues.OrderBy(Rank));

        // The order in which a receiver meets the faults (protocol section 9, rule 11): version, message type,
        // format, then the detail level and the rules, which are checked against the capabilities.
        private static int Rank(ValidationIssue issue) => issue.Code switch
        {
            OdmpErrorCodes.UnsupportedVersion => 0,
            OdmpErrorCodes.UnsupportedCapability when issue.Path == "type" => 1,
            OdmpErrorCodes.InvalidMessage => 2,
            OdmpErrorCodes.UnsupportedCapability => 3,
            OdmpErrorCodes.UnsupportedRules => 4,
            _ => 5,
        };

        private static bool HasControlCharacter(string value)
        {
            foreach (var c in value)
            {
                if (c <= '\u001F' || c == '\u007F')
                {
                    return true;
                }
            }

            return false;
        }
    }
}
