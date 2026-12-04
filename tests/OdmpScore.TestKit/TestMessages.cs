using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.TestKit;

/// <summary>Builds valid ODMP messages for tests, by playing a small match through the real domain and mapper.</summary>
public static class TestMessages
{
    /// <summary>The match id of the messages built here unless another is given.</summary>
    public const string MatchId = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    /// <summary>When the match of the messages was set up.</summary>
    public static readonly DateTimeOffset PlayedAt = new(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1));

    private static readonly string[] Names = ["Jane Doe", "John Smith", "Sam Spade"];

    /// <summary>A finished match: 101, first to 1 leg, side 1 checks out 41 with two darts after 60 (a <c>match.completed</c>).</summary>
    public static Envelope<MatchDto> Completed(
        long revision = 1,
        string? matchId = null,
        int sides = 2,
        MatchDetail detail = MatchDetail.Visits,
        string? device = "board-1",
        string? fixtureId = null,
        string? type = null) =>
        Build(revision, matchId, sides, detail, device, fixtureId, type, finish: true);

    /// <summary>The same match before its last visit (a <c>match.updated</c>).</summary>
    public static Envelope<MatchDto> Updated(
        long revision = 1,
        string? matchId = null,
        int sides = 2,
        MatchDetail detail = MatchDetail.Visits,
        string? device = "board-1",
        string? fixtureId = null,
        string? type = null) =>
        Build(revision, matchId, sides, detail, device, fixtureId, type, finish: false);

    /// <summary>A <c>match.deleted</c> message.</summary>
    public static Envelope<DeletionDto> Deleted(long revision, string? matchId = null, string? device = "board-1") =>
        OdmpMapper.MapDeletion(Guid.Parse(matchId ?? MatchId), revision, PlayedAt.AddHours(1), new SourceInfo("1.0.0", device));

    /// <summary>The UTF-8 bytes of a message, as they go on the wire.</summary>
    public static byte[] Bytes<T>(T message) => OdmpJson.SerializeToUtf8Bytes(message);

    private static Envelope<MatchDto> Build(long revision, string? matchId, int sideCount, MatchDetail detail, string? device, string? fixtureId, string? type, bool finish)
    {
        var clock = new FixedClock(PlayedAt);
        var rules = GameRules.FromFirstTo(1, startScore: 101).Value!;
        var sides = Names.Take(sideCount).Select(name => Side.Human(name).Value!).ToArray();
        var session = MatchSession.Create(rules, sides, true, clock, new FixedId(Guid.Parse(matchId ?? MatchId))).Value!;

        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        if (sideCount == 3)
        {
            session.EnterScore(30);
        }

        clock.Now = PlayedAt.AddMinutes(41);
        if (finish)
        {
            session.CheckoutRemaining(2);
        }

        var snapshot = session.Snapshot;
        return OdmpMapper.MapMatch(
            snapshot,
            detail,
            new MatchMetadata(FixtureId: fixtureId),
            revision,
            clock.Now,
            new SourceInfo("1.0.0", device),
            type ?? OdmpMapper.TypeFor(snapshot, alreadyCompleted: false));
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }
}
