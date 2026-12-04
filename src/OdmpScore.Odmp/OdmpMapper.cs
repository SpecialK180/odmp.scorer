using OdmpScore.Core.Domain;

namespace OdmpScore.Odmp;

/// <summary>How much of a match a message carries (protocol section 8; the scorer knows visits, not single darts).</summary>
public enum MatchDetail
{
    /// <summary>Rules, sides and result only.</summary>
    Result,

    /// <summary>Plus all legs with their visits.</summary>
    Visits,
}

/// <summary>What the operator states about a match; all optional.</summary>
/// <param name="Event">Event, competition, round or matchday.</param>
/// <param name="MatchNumber">Number or label within the event.</param>
/// <param name="FixtureId">The fixture of the receiver this match plays.</param>
/// <param name="Ranked">Competitive (<c>true</c>) or practice (<c>false</c>); a match with a computer opponent is always not ranked.</param>
public sealed record MatchMetadata(string? Event = null, string? MatchNumber = null, string? FixtureId = null, bool? Ranked = null);

/// <summary>Who sends: the version of the program and the device (board) name from the settings.</summary>
public sealed record SourceInfo(string Version, string? Device = null);

/// <summary>
/// Maps the domain to ODMP messages. The mapper adds nothing the domain has not decided (protocol section 3):
/// it renames, numbers sides from 1 and fills the envelope. Revision and send time come from the caller, the
/// revision is only fixed when a message is sent for the first time.
/// </summary>
public static class OdmpMapper
{
    /// <summary>The fixed name of this sender (<c>source.client</c>).</summary>
    public const string ClientName = "odmp-score";

    /// <summary>
    /// The message type for a snapshot: <c>match.updated</c> while the match is not over, <c>match.completed</c> when it
    /// is over for the first time and <c>match.corrected</c> when a match that was completed before changes again.
    /// A match whose end was taken back (undo) is running again and so an update.
    /// </summary>
    public static string TypeFor(MatchSnapshot snapshot, bool alreadyCompleted)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Phase != MatchPhase.Finished)
        {
            return OdmpTypes.MatchUpdated;
        }

        return alreadyCompleted ? OdmpTypes.MatchCorrected : OdmpTypes.MatchCompleted;
    }

    /// <summary>Builds a <c>match.updated</c>, <c>match.completed</c> or <c>match.corrected</c> message (no checkout statistics).</summary>
    public static Envelope<MatchDto> MapMatch(
        MatchSnapshot snapshot,
        MatchDetail detail,
        MatchMetadata metadata,
        long revision,
        DateTimeOffset sentAt,
        SourceInfo source,
        string type)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(metadata);

        var rules = snapshot.Rules;
        var ranked = snapshot.Sides.Any(side => side.IsComputer) ? false : metadata.Ranked;

        var match = new MatchDto(
            MatchId: snapshot.MatchId.ToString("D"),
            Revision: revision,
            PlayedAt: snapshot.PlayedAt,
            DetailLevel: detail == MatchDetail.Visits ? OdmpDetailLevels.Visits : OdmpDetailLevels.Result,
            Game: MapGame(rules),
            Sides: [.. snapshot.Sides.Select((side, index) => MapSide(side, index, rules))],
            Result: MapResult(snapshot.Result),
            EndedAt: snapshot.EndedAt,
            Event: OdmpText.Clean(metadata.Event, 500),
            MatchNumber: OdmpText.Clean(metadata.MatchNumber, 40),
            FixtureId: OdmpText.Clean(metadata.FixtureId, 100),
            Ranked: ranked,
            Legs: detail == MatchDetail.Visits ? [.. snapshot.Legs.Select(MapLeg)] : null);

        return new Envelope<MatchDto>(OdmpProtocol.V1, type, sentAt, MapSource(source), match);
    }

    /// <summary>Builds a <c>match.deleted</c> message.</summary>
    public static Envelope<DeletionDto> MapDeletion(Guid matchId, long revision, DateTimeOffset sentAt, SourceInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new Envelope<DeletionDto>(
            OdmpProtocol.V1,
            OdmpTypes.MatchDeleted,
            sentAt,
            MapSource(source),
            new DeletionDto(matchId.ToString("D"), revision));
    }

    /// <summary>Builds a <c>player.create</c> message (protocol section 12); the name is cleaned like names in matches.</summary>
    public static Envelope<PlayerCreateDto> MapPlayerCreate(string name, string externalId, DateTimeOffset sentAt, SourceInfo source)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(externalId);
        ArgumentNullException.ThrowIfNull(source);
        return new Envelope<PlayerCreateDto>(
            OdmpProtocol.V1,
            OdmpTypes.PlayerCreate,
            sentAt,
            MapSource(source),
            new PlayerCreateDto(OdmpText.Clean(name, 80) ?? "?", externalId));
    }

    private static SourceDto MapSource(SourceInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new SourceDto(
            ClientName,
            OdmpText.Clean(source.Version, 200) ?? "0",
            OdmpText.Clean(source.Device, 40),
            OdmpText.Clean($"OdmpScore {source.Version}", int.MaxValue));
    }

    /// <summary>The sides of a match as ODMP numbers them (from 1); a handicap is only set when it differs from the game.</summary>
    public static IReadOnlyList<SideDto> MapSides(IReadOnlyList<Side> sides, GameRules rules)
    {
        ArgumentNullException.ThrowIfNull(sides);
        ArgumentNullException.ThrowIfNull(rules);
        return [.. sides.Select((side, index) => MapSide(side, index, rules))];
    }

    /// <summary>The rules of a match as ODMP's <c>game</c> object.</summary>
    public static GameDto MapGame(GameRules rules) => new(
        rules.StartScore,
        InWord(rules.In),
        OutWord(rules.Out),
        rules.Bull == BullRule.FiftyFifty ? OdmpRules.Bull50And50 : OdmpRules.Bull25And50,
        rules.Format == MatchFormat.BestOf ? OdmpRules.BestOf : OdmpRules.FirstTo,
        rules.LegsToWin,
        rules.MaxLegs,
        rules.SetsToWin,
        rules.MaxRounds);

    private static string InWord(InRule rule) => rule switch
    {
        InRule.Double => OdmpRules.Double,
        InRule.Master => OdmpRules.Master,
        _ => OdmpRules.Straight,
    };

    private static string OutWord(OutRule rule) => rule switch
    {
        OutRule.Double => OdmpRules.Double,
        OutRule.Master => OdmpRules.Master,
        _ => OdmpRules.Straight,
    };

    // A handicap is only sent when the side really starts from another score than the game.
    private static SideDto MapSide(Side side, int index, GameRules rules) => new(
        index + 1,
        [.. side.Players.Select(player => new PlayerDto(Name(player), Id: player.ExternalId))],
        side.StartScore is { } start && start != rules.StartScore ? start : null);

    private static string Name(PlayerRef player) => OdmpText.Clean(player.Name, 80) ?? "?";

    private static ResultDto MapResult(MatchResult result) => new(
        result.Outcome.Kind switch
        {
            OutcomeKind.Won => OdmpOutcomes.Won,
            OutcomeKind.Drawn => OdmpOutcomes.Drawn,
            OutcomeKind.Abandoned => OdmpOutcomes.Abandoned,
            _ => OdmpOutcomes.InProgress,
        },
        SideNumber(result.Outcome.WinnerSide),
        [.. result.Legs],
        result.Sets is null ? null : [.. result.Sets],
        result.SetScores is null ? null : [.. result.SetScores.Select(set => (IReadOnlyList<int>)[.. set])],
        result.SetWinners is null ? null : [.. result.SetWinners.Select(SideNumber)]);

    private static LegDto MapLeg(Leg leg) => new(
        leg.Number,
        leg.Set,
        leg.StarterSide + 1,
        SideNumber(leg.WinnerSide),
        leg.EndedBy switch
        {
            LegEnd.Checkout => OdmpLegEnds.Checkout,
            LegEnd.RoundLimit => OdmpLegEnds.RoundLimit,
            LegEnd.Abandoned => OdmpLegEnds.Abandoned,
            _ => null,
        },
        [.. leg.Visits.Select(MapVisit)]);

    private static VisitDto MapVisit(Visit visit) => new(
        visit.SideIndex + 1,
        visit.Score,
        visit.Remaining,
        visit.Bust,
        visit.DartsThrown,
        // A team whose throwers are not recorded sends no player on any of its visits (protocol 7.3).
        // A visit names its player like the side does: by external id if there is one, otherwise by name (protocol 7.4).
        visit.Player is { } player ? PlayerRef(player) : null);

    private static PlayerRefDto PlayerRef(PlayerRef player) =>
        player.ExternalId is { } id ? new PlayerRefDto(Id: id) : new PlayerRefDto(Name(player));

    // The domain counts sides from 0, the protocol from 1.
    private static int? SideNumber(int? index) => index + 1;
}
