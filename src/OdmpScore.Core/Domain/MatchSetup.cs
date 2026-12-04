namespace OdmpScore.Core.Domain;

/// <summary>
/// What a match is set up with: its identity and time, the agreed rules and the sides in order of play.
/// <see cref="ChangeStarterAtNewSet"/> is the option "Starter changes at a new set" (see <see cref="StarterRotation"/>);
/// <see cref="RecordThrowers"/> is the option of a doubles match to name the first thrower of every team at the start of every leg.
/// </summary>
public sealed record MatchSetup
{
    private MatchSetup(
        Guid matchId,
        DateTimeOffset playedAt,
        GameRules rules,
        IReadOnlyList<Side> sides,
        bool changeStarterAtNewSet,
        bool recordThrowers)
    {
        MatchId = matchId;
        PlayedAt = playedAt;
        Rules = rules;
        Sides = sides;
        ChangeStarterAtNewSet = changeStarterAtNewSet;
        RecordThrowers = recordThrowers;
    }

    public Guid MatchId { get; }

    /// <summary>When the match was set up, before its first dart.</summary>
    public DateTimeOffset PlayedAt { get; }

    public GameRules Rules { get; }

    public IReadOnlyList<Side> Sides { get; }

    public bool ChangeStarterAtNewSet { get; }

    /// <summary>The first thrower of every team is chosen at the start of every leg, so every visit has its player. Only with a team among the sides.</summary>
    public bool RecordThrowers { get; }

    public static Result<MatchSetup> Create(
        GameRules rules,
        IReadOnlyList<Side> sides,
        bool changeStarterAtNewSet,
        Guid matchId,
        DateTimeOffset playedAt,
        bool recordThrowers = false)
    {
        if (sides.Count < 2)
        {
            return Result<MatchSetup>.Fail("setup.sides", "A match has at least two sides.");
        }

        if (matchId == Guid.Empty)
        {
            return Result<MatchSetup>.Fail("setup.match_id", "A match needs an id.");
        }

        // the players of one match have different identities.
        var players = sides.SelectMany(s => s.Players).ToList();
        if (players.Distinct().Count() != players.Count)
        {
            return Result<MatchSetup>.Fail("setup.duplicate_player", "Two players of the match are the same.");
        }

        var record = recordThrowers && sides.Any(s => s.IsTeam);
        return Result<MatchSetup>.Success(new MatchSetup(matchId, playedAt, rules, Array.AsReadOnly(sides.ToArray()), changeStarterAtNewSet, record));
    }
}
