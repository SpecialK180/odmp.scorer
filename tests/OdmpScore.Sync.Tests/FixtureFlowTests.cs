using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public sealed class FixtureFlowTests : IDisposable
{
    private const string IdA = TestMessages.MatchId;
    private const string IdB = "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly MemoryOutboxStore _outboxStore = new();
    private readonly List<IDisposable> _disposables = [];

    public FixtureFlowTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("tok", "acc");
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }
    }

    private sealed class Ids(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private static readonly GameDto BestOf5 = new(501, "straight", "double", "25_50", "best_of", 3, null, null, null);

    private static FixtureDto Fixture(string id = "fx-1", GameDto? game = null, SideDto[]? sides = null) => new(
        id,
        sides ?? [new SideDto(1, [new PlayerDto("Jane Doe")]), new SideDto(2, [new PlayerDto("John Smith")])],
        new DateTimeOffset(2026, 11, 12, 20, 30, 0, TimeSpan.FromHours(1)),
        "Darts League South – Matchday 4",
        "12",
        true,
        game ?? BestOf5);

    private SyncOrchestrator Orchestrator()
    {
        var transport = new OdmpHttpTransport(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        var outbox = new Outbox(_clock, new SeededRandom(1), transport, _outboxStore);
        var caps = new CapabilitiesProvider(_clock, transport, new MemoryStore());
        var o = new SyncOrchestrator(_clock, outbox, caps, new MemorySyncStore(), () => new SourceInfo("1.0.0", "board-1"));
        Outbox = outbox;
        _disposables.AddRange([o, outbox, caps]);
        return o;
    }

    private Outbox Outbox { get; set; } = null!;

    private MatchSession Start(FixtureMatch setup, string id)
    {
        var session = MatchSession.Create(setup.Rules, setup.Sides, true, _clock, new Ids(Guid.Parse(id))).Value!;
        return session;
    }

    private StoredMatch Stored(string id) => _receiver.Find("acc", id)!;

    // --- Fixture → match setup ---

    [Fact]
    public void A_fixture_gives_rules_sides_and_the_data_to_send_along()
    {
        var made = FixtureSetup.From(Fixture(game: new GameDto(301, "double", "master", "50_50", "first_to", 4, 9, 2, 20)));

        Assert.True(made.IsSuccess);
        var match = made.Value!;
        Assert.Equal(301, match.Rules.StartScore);
        Assert.Equal(InRule.Double, match.Rules.In);
        Assert.Equal(OutRule.Master, match.Rules.Out);
        Assert.Equal(BullRule.FiftyFifty, match.Rules.Bull);
        Assert.Equal(MatchFormat.FirstTo, match.Rules.Format);
        Assert.Equal(4, match.Rules.LegsToWin);
        Assert.Equal(9, match.Rules.MaxLegs);
        Assert.Equal(2, match.Rules.SetsToWin);
        Assert.Equal(20, match.Rules.MaxRounds);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. match.Sides.Select(s => s.Name)]);
        Assert.Equal(new MatchMetadata("Darts League South – Matchday 4", "12", "fx-1", true), match.Metadata);
    }

    [Fact]
    public void External_ids_of_the_fixture_players_are_kept_on_single_and_team_sides()
    {
        var made = FixtureSetup.From(Fixture(sides:
        [
            new SideDto(1, [new PlayerDto("Jane Doe", Id: "p-1")]),
            new SideDto(2, [new PlayerDto("John Smith", Id: "p-2"), new PlayerDto("Lena Test")]),
        ]));

        var sides = made.Value!.Sides;
        Assert.Equal("p-1", sides[0].Players[0].ExternalId);
        Assert.Equal("p-2", sides[1].Players[0].ExternalId);
        Assert.Null(sides[1].Players[1].ExternalId);
    }

    [Fact]
    public void The_sides_follow_their_numbers_not_the_order_in_the_list()
    {
        var made = FixtureSetup.From(Fixture(sides: [new SideDto(2, [new PlayerDto("John Smith")]), new SideDto(1, [new PlayerDto("Jane Doe")]), new SideDto(3, [new PlayerDto("Sam Spade")])]));

        Assert.Equal<string>(["Jane Doe", "John Smith", "Sam Spade"], [.. made.Value!.Sides.Select(s => s.Name)]);
    }

    [Fact]
    public void A_handicap_of_a_side_is_kept()
    {
        var made = FixtureSetup.From(Fixture(sides: [new SideDto(1, [new PlayerDto("Jane Doe")]), new SideDto(2, [new PlayerDto("John Smith")], 401)]));

        Assert.Null(made.Value!.Sides[0].StartScore);
        Assert.Equal(401, made.Value.Sides[1].StartScore);
    }

    [Fact]
    public void A_fixture_without_rules_uses_the_fallback_or_fails()
    {
        var fixture = Fixture() with { Game = null };
        var fallback = GameRules.FromBestOf(5, startScore: 701).Value!;

        Assert.Equal(701, FixtureSetup.From(fixture, fallback).Value!.Rules.StartScore);
        Assert.Equal("fixture.no_rules", FixtureSetup.From(fixture).Error!.Code);
    }

    [Fact]
    public void Rules_that_do_not_work_are_an_error_even_with_a_fallback()
    {
        var fixture = Fixture(game: BestOf5 with { StartScore = 1 });

        var made = FixtureSetup.From(fixture, GameRules.FromBestOf(3).Value!);

        Assert.Equal("fixture.rules", made.Error!.Code);
    }

    [Fact]
    public void Sides_that_cannot_be_played_are_an_error()
    {
        Assert.Equal("fixture.sides", FixtureSetup.From(Fixture(sides: [])).Error!.Code);
        Assert.Equal("fixture.sides", FixtureSetup.From(Fixture(sides: [new SideDto(1, [new PlayerDto("A")]), new SideDto(3, [new PlayerDto("B")])])).Error!.Code);
        Assert.Equal("fixture.sides", FixtureSetup.From(Fixture(sides: [new SideDto(2, [new PlayerDto("A")]), new SideDto(3, [new PlayerDto("B")])])).Error!.Code);
        Assert.Equal("fixture.players_per_side", FixtureSetup.From(Fixture(sides: [new SideDto(1, [new PlayerDto("A"), new PlayerDto("B"), new PlayerDto("D")]), new SideDto(2, [new PlayerDto("C")])])).Error!.Code);
        Assert.Equal("fixture.players_per_side", FixtureSetup.From(Fixture(sides: [new SideDto(1, []), new SideDto(2, [new PlayerDto("C")])])).Error!.Code);
        Assert.False(FixtureSetup.From(Fixture(sides: [new SideDto(1, [new PlayerDto("")]), new SideDto(2, [new PlayerDto("C")])])).IsSuccess);
    }

    [Fact]
    public async Task A_fixture_read_from_the_receiver_is_played_sent_with_its_id_and_leaves_the_list()
    {
        _receiver.AddFixture(Fixture());
        var o = Orchestrator();
        var client = new ResourceClient(new OdmpHttpTransport(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock), CapabilitiesFor());
        await o.TickAsync();
        var fixture = Assert.Single((await client.GetFixturesAsync()).Items);

        var setup = FixtureSetup.From(fixture).Value!;
        var session = Start(setup, IdA);
        o.Attach(session, setup.Metadata);
        session.Start(0);
        await o.TickAsync();

        var payload = Stored(IdA).Latest!.Payload;
        Assert.Equal("fx-1", payload.FixtureId);
        Assert.Equal("Darts League South – Matchday 4", payload.Event);
        Assert.Equal("12", payload.MatchNumber);
        Assert.True(payload.Ranked);
        Assert.Equal(501, payload.Game.StartScore);
        Assert.Equal("best_of", payload.Game.Format);
        Assert.Equal(3, payload.Game.LegsToWin);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. payload.Sides.Select(s => s.Players[0].Name)]);
        Assert.Empty((await client.GetFixturesAsync()).Items);
    }

    private CapabilitiesProvider CapabilitiesFor()
    {
        var transport = new OdmpHttpTransport(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        var caps = new CapabilitiesProvider(_clock, transport, new MemoryStore());
        _disposables.Add(caps);
        Assert.True(caps.RefreshAsync().GetAwaiter().GetResult());
        return caps;
    }

    // --- fixture_taken: the operator decides ---

    private (SyncOrchestrator O, MatchSession First, MatchSession Second) TwoMatchesOnOneFixture()
    {
        _receiver.AddFixture(Fixture());
        var o = Orchestrator();
        var setup = FixtureSetup.From(Fixture()).Value!;
        var first = Start(setup, IdA);
        var second = Start(setup, IdB);
        o.Attach(first, setup.Metadata);
        o.Attach(second, setup.Metadata);
        return (o, first, second);
    }

    [Fact]
    public async Task A_second_match_on_the_same_fixture_waits_for_the_operator()
    {
        var (o, _, second) = TwoMatchesOnOneFixture();

        await o.TickAsync();

        Assert.Equal("fx-1", Stored(IdA).Latest!.Payload.FixtureId);
        Assert.Null(_receiver.Find("acc", IdB));
        var notice = Assert.Single(o.Policy.Notices);
        Assert.Equal(OdmpErrorCodes.FixtureTaken, notice.Code);
        Assert.Equal(NoticeAction.WaitingForOperator, notice.Action);
        Assert.Equal(IdB, notice.MatchId);
        Assert.Equal(OdmpErrorCodes.FixtureTaken, o.Policy.WaitingFor(IdB));
        Assert.Null(o.Policy.WaitingFor(IdA));
        Assert.False(o.Policy.IsStopped);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task While_the_operator_has_not_decided_newer_snapshots_wait_and_nothing_is_refused_again()
    {
        var (o, first, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();
        var revisionBefore = Outbox.Items.Single(i => i.MatchId == IdB).Revision;

        second.Start(0);
        second.EnterScore(60);
        first.Start(0);
        await o.TickAsync();
        _clock.Advance(TimeSpan.FromMinutes(3));
        await o.TickAsync();

        Assert.Single(o.Policy.Notices);
        var held = Outbox.Items.Single(i => i.MatchId == IdB);
        Assert.True(held.Blocked);
        Assert.Null(held.Revision);
        Assert.NotNull(revisionBefore);
        Assert.Null(_receiver.Find("acc", IdB));
        Assert.Equal(2, Stored(IdA).Revision);
    }

    [Fact]
    public async Task Without_the_fixture_the_newest_state_goes_out_and_so_does_everything_after()
    {
        var (o, _, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();
        second.Start(0);
        second.EnterScore(60);
        await o.TickAsync();

        Assert.True(o.ResendWithoutFixture(second.Snapshot.MatchId));
        await o.TickAsync();

        Assert.Null(Stored(IdB).Latest!.Payload.FixtureId);
        Assert.Single(Stored(IdB).Latest!.Payload.Legs![0].Visits!);
        Assert.Empty(Outbox.Items);

        second.EnterScore(45);
        await o.TickAsync();

        Assert.Null(Stored(IdB).Latest!.Payload.FixtureId);
        Assert.Equal(2, Stored(IdB).Latest!.Payload.Legs![0].Visits!.Count);
        Assert.Single(o.Policy.Notices);
        Assert.Null(o.Policy.WaitingFor(IdB));
    }

    [Fact]
    public async Task The_message_that_was_refused_keeps_its_revision_when_resent_without_the_fixture()
    {
        var (o, _, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();
        Assert.Equal(1, Outbox.Items.Single(i => i.MatchId == IdB).Revision);

        o.ResendWithoutFixture(second.Snapshot.MatchId);
        await o.TickAsync();

        Assert.Equal(1, Stored(IdB).Revision);
    }

    [Fact]
    public async Task The_operator_can_pick_another_fixture_which_later_snapshots_keep()
    {
        _receiver.AddFixture(Fixture("fx-2"));
        var (o, _, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();

        Assert.True(o.ResendWithFixture(second.Snapshot.MatchId, "fx-2"));
        await o.TickAsync();
        second.Start(1);
        await o.TickAsync();

        Assert.Equal("fx-2", Stored(IdB).Latest!.Payload.FixtureId);
        Assert.Equal(2, Stored(IdB).Revision);
        Assert.Equal("fx-1", Stored(IdA).Latest!.Payload.FixtureId);
    }

    [Fact]
    public async Task An_unknown_fixture_is_decided_the_same_way()
    {
        _receiver.AddFixture(Fixture("fx-known"));
        var o = Orchestrator();
        var setup = FixtureSetup.From(Fixture("fx-gone")).Value!;
        var session = Start(setup, IdA);
        o.Attach(session, setup.Metadata);

        await o.TickAsync();
        Assert.Equal(OdmpErrorCodes.UnknownFixture, Assert.Single(o.Policy.Notices).Code);

        Assert.True(o.ResendWithFixture(session.Snapshot.MatchId, "fx-known"));
        await o.TickAsync();

        Assert.Equal("fx-known", Stored(IdA).Latest!.Payload.FixtureId);
    }

    [Fact]
    public async Task The_same_fixture_can_be_tried_again_once_the_other_match_is_withdrawn()
    {
        var (o, first, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();
        o.Withdraw(first.Snapshot.MatchId);
        await o.TickAsync();
        Assert.True(Stored(IdA).Withdrawn);

        Assert.True(o.ResendWithFixture(second.Snapshot.MatchId, "fx-1"));
        await o.TickAsync();

        Assert.Equal("fx-1", Stored(IdB).Latest!.Payload.FixtureId);
        Assert.Single(o.Policy.Notices);
    }

    [Fact]
    public async Task Giving_up_removes_the_message_and_stops_following_the_match()
    {
        var (o, _, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();

        Assert.True(o.StopSyncing(second.Snapshot.MatchId));
        second.Start(0);
        await o.TickAsync();

        Assert.Empty(Outbox.Items);
        Assert.Null(_receiver.Find("acc", IdB));
        Assert.Null(o.Policy.WaitingFor(IdB));
    }

    [Fact]
    public async Task A_decision_for_a_match_that_waits_for_nothing_changes_nothing()
    {
        var (o, first, _) = TwoMatchesOnOneFixture();
        await o.TickAsync();

        Assert.False(o.ResendWithoutFixture(first.Snapshot.MatchId));
        Assert.False(o.ResendWithFixture(first.Snapshot.MatchId, "fx-9"));
        Assert.False(o.StopSyncing(first.Snapshot.MatchId));
        Assert.False(o.ResendWithoutFixture(Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => o.ResendWithFixture(first.Snapshot.MatchId, " "));

        first.Start(0);
        await o.TickAsync();
        Assert.Equal("fx-1", Stored(IdA).Latest!.Payload.FixtureId);
    }

    [Fact]
    public async Task After_a_restart_the_wait_is_still_known_and_the_decision_works()
    {
        var (o, _, second) = TwoMatchesOnOneFixture();
        await o.TickAsync();
        o.Dispose();

        var again = Orchestrator();
        again.Attach(second, FixtureSetup.From(Fixture()).Value!.Metadata);
        // The restored entry is still blocked; the first run notices it again.
        await again.TickAsync();
        Assert.Equal(OdmpErrorCodes.FixtureTaken, again.Policy.WaitingFor(IdB));

        Assert.True(again.ResendWithoutFixture(second.Snapshot.MatchId));
        await again.TickAsync();

        Assert.Null(Stored(IdB).Latest!.Payload.FixtureId);
    }

    // --- The outbox hold ---

    [Fact]
    public async Task A_held_entry_is_not_sent_until_released()
    {
        var o = Orchestrator();
        Outbox.Enqueue(IdA, TestMessages.Bytes(TestMessages.Updated()), holdReason: "fixture_taken");

        await o.TickAsync();
        Assert.Null(_receiver.Find("acc", IdA));
        var item = Assert.Single(Outbox.Items);
        Assert.True(item.Blocked);
        Assert.Equal("fixture_taken", item.LastError);

        Assert.True(Outbox.Release(IdA));
        await o.TickAsync();
        Assert.Equal(1, Stored(IdA).Revision);
    }
}
