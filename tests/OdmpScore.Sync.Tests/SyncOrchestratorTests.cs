using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public sealed class SyncOrchestratorTests : IDisposable
{
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly MemoryOutboxStore _outboxStore = new();
    private readonly MemorySyncStore _syncStore = new();
    private readonly MemoryStore _capsStore = new();
    private readonly List<IDisposable> _disposables = [];
    private string? _token = "tok";

    public SyncOrchestratorTests()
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

    private sealed class SeqIds(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private OdmpHttpTransport Transport() =>
        new(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => _token, _clock);

    private SyncOrchestrator Create(Func<Envelope<MatchDto>, ValidationResult>? validate = null)
    {
        var transport = Transport();
        var outbox = new Outbox(_clock, new SeededRandom(5), transport, _outboxStore);
        var caps = new CapabilitiesProvider(_clock, transport, _capsStore);
        var orchestrator = new SyncOrchestrator(_clock, outbox, caps, _syncStore, () => new SourceInfo("1.0.0", "board-1"), validate);
        Outbox = outbox;
        Caps = caps;
        _disposables.Add(orchestrator);
        _disposables.Add(outbox);
        _disposables.Add(caps);
        return orchestrator;
    }

    private Outbox Outbox { get; set; } = null!;

    private CapabilitiesProvider Caps { get; set; } = null!;

    private MatchSession NewMatch(string? id = null, int sides = 2, int legs = 1)
    {
        var rules = GameRules.FromFirstTo(legs, startScore: 101).Value!;
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var list = names.Take(sides).Select(n => Side.Human(n).Value!).ToArray();
        return MatchSession.Create(rules, list, true, _clock, new SeqIds(Guid.Parse(id ?? TestMessages.MatchId))).Value!;
    }

    private static void PlayToTheEnd(MatchSession session)
    {
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);
    }

    // Faults hit the messages only, not the reading of the capabilities.
    private static bool Post(ReceiverRequest request) => request.Method == "POST";

    private StoredMatch Stored(string? id = null) => _receiver.Find("acc", id ?? TestMessages.MatchId)!;

    // --- Following a match ---

    [Fact]
    public async Task A_new_match_is_sent_at_once_as_an_update_without_legs()
    {
        var o = Create();

        o.Attach(NewMatch());
        var sent = await o.TickAsync();

        Assert.Equal(1, sent);
        var stored = Stored();
        Assert.Equal(1, stored.Revision);
        Assert.Equal("match.updated", stored.LastType);
        Assert.Equal("in_progress", stored.Latest!.Payload.Result.Outcome);
        Assert.Empty(stored.Latest.Payload.Legs!);
        Assert.Equal("visits", stored.Latest.Payload.DetailLevel);
        Assert.Equal("board-1", stored.Latest.Source.Device);
        Assert.Empty(o.Diagnostics);
    }

    [Fact]
    public async Task Every_change_is_sent_when_the_outbox_is_run_after_each()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        await o.TickAsync();

        session.Start(0);
        await o.TickAsync();
        session.EnterScore(60);
        await o.TickAsync();
        session.EnterScore(45);
        await o.TickAsync();

        Assert.Equal(4, Stored().Revision);
        Assert.Equal(2, Stored().Latest!.Payload.Legs![0].Visits!.Count);
    }

    [Fact]
    public async Task Changes_made_before_the_next_run_collapse_into_the_newest_state()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);

        var sent = await o.TickAsync();

        Assert.Equal(1, sent);
        Assert.Equal(1, Stored().Revision);
        Assert.Equal(2, Stored().Latest!.Payload.Legs![0].Visits!.Count);
        Assert.Single(_receiver.Applied);
    }

    [Fact]
    public async Task The_end_of_a_match_is_a_completed_and_a_change_afterwards_a_correction()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        PlayToTheEnd(session);
        await o.TickAsync();
        Assert.Equal("match.completed", Stored().LastType);
        Assert.NotNull(Stored().Latest!.Payload.EndedAt);
        Assert.True(o.StateOf(session.Snapshot.MatchId)!.CompletedSent);

        session.Undo();
        await o.TickAsync();
        Assert.Equal("match.updated", Stored().LastType);

        session.CheckoutRemaining(3);
        await o.TickAsync();
        Assert.Equal("match.corrected", Stored().LastType);
        Assert.Equal(3, Stored().Revision - 0);
    }

    [Fact]
    public async Task A_completed_that_never_left_the_program_is_not_followed_by_a_correction()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        PlayToTheEnd(session);
        session.Undo();
        session.CheckoutRemaining(2);

        await o.TickAsync();

        Assert.Equal("match.completed", Stored().LastType);
        Assert.Equal(1, Stored().Revision);
    }

    [Fact]
    public async Task Taking_back_the_end_gives_an_update_and_the_next_end_a_correction()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        PlayToTheEnd(session);
        await o.TickAsync();

        session.Undo();
        session.CheckoutRemaining(2);
        await o.TickAsync();

        Assert.Equal("match.corrected", Stored().LastType);
    }

    [Fact]
    public async Task A_detached_match_is_no_longer_followed()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        await o.TickAsync();

        o.Detach(session.Snapshot.MatchId);
        session.Start(0);
        await o.TickAsync();

        Assert.Equal(1, Stored().Revision);
    }

    [Fact]
    public async Task Two_matches_are_independent()
    {
        var o = Create();
        const string other = "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";
        var a = NewMatch();
        var b = NewMatch(other, 3);
        o.Attach(a);
        o.Attach(b);
        a.Start(0);
        await o.TickAsync();

        Assert.Equal(1, Stored().Revision);
        Assert.Equal(1, Stored(other).Revision);
        Assert.Equal(3, Stored(other).Latest!.Payload.Sides.Count);
    }

    [Fact]
    public async Task Metadata_goes_into_the_messages_and_can_be_changed_later()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session, new MatchMetadata(Event: "League", MatchNumber: "7"));
        await o.TickAsync();
        Assert.Equal("League", Stored().Latest!.Payload.Event);

        o.SetMetadata(session.Snapshot.MatchId, new MatchMetadata(Event: "Pokal", FixtureId: null, Ranked: false));
        await o.TickAsync();

        Assert.Equal("Pokal", Stored().Latest!.Payload.Event);
        Assert.False(Stored().Latest!.Payload.Ranked);
        Assert.Equal(2, Stored().Revision);
    }

    // --- Deleting ---

    [Fact]
    public async Task A_match_thrown_away_after_it_was_sent_is_withdrawn_with_the_next_revision()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        session.Start(0);
        await o.TickAsync();

        o.Withdraw(session.Snapshot.MatchId);
        await o.TickAsync();

        Assert.True(Stored().Withdrawn);
        Assert.Equal(2, Stored().Revision);
        session.EnterScore(10);
        await o.TickAsync();
        Assert.Equal(2, Stored().Revision);
    }

    [Fact]
    public async Task A_match_thrown_away_before_anything_was_sent_leaves_no_trace()
    {
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        session.Start(0);

        o.Withdraw(session.Snapshot.MatchId);
        var sent = await o.TickAsync();

        Assert.Equal(0, sent);
        Assert.Null(_receiver.Find("acc", TestMessages.MatchId));
        Assert.Empty(Outbox.Items);
        Assert.Null(o.StateOf(session.Snapshot.MatchId));
    }

    [Fact]
    public async Task A_message_that_was_tried_but_not_answered_counts_as_sent_for_a_deletion()
    {
        var o = Create();
        var session = NewMatch();
        _receiver.Inject(Fault.LoseResponse(), 1, Post);
        o.Attach(session);
        await o.TickAsync();

        o.Withdraw(session.Snapshot.MatchId);
        await o.TickAsync();

        Assert.True(Stored().Withdrawn);
        Assert.Equal(2, Stored().Revision);
    }

    // --- Offline ---

    [Fact]
    public async Task Playing_offline_never_blocks_and_the_latest_state_arrives_when_the_receiver_is_back()
    {
        var o = Create();
        var session = NewMatch();
        _receiver.Inject(Fault.LoseRequest(), 4, Post);
        o.Attach(session);
        session.Start(0);

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(EntryStatus.Accepted, session.EnterScore(30).Status);
            await o.TickAsync();
            _clock.Advance(TimeSpan.FromMinutes(5));
        }

        Assert.Null(_receiver.Find("acc", TestMessages.MatchId));
        Assert.Single(Outbox.Items);

        // Back online: one message with the newest state.
        await DrainAsync(o);

        Assert.Empty(Outbox.Items);
        Assert.Single(_receiver.Applied);
        Assert.Equal(4, Stored().Latest!.Payload.Legs![0].Visits!.Count);
    }

    private async Task DrainAsync(SyncOrchestrator o)
    {
        for (var i = 0; i < 400 && Outbox.Items.Count > 0; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            await o.TickAsync();
        }
    }

    [Fact]
    public async Task After_a_pause_of_the_network_the_newest_state_is_delivered_once()
    {
        var o = Create();
        var session = NewMatch();
        _receiver.Inject(Fault.LoseRequest(), 3, Post);
        o.Attach(session);
        session.Start(0);
        await o.TickAsync();
        session.EnterScore(60);
        session.EnterScore(45);

        await DrainAsync(o);

        Assert.Empty(Outbox.Items);
        Assert.Equal(2, Stored().Latest!.Payload.Legs![0].Visits!.Count);
        Assert.All(_receiver.Applied, a => Assert.Equal(TestMessages.MatchId, a.MatchId));
    }

    [Fact]
    public async Task A_wrong_token_stops_sending_but_never_the_game_and_the_newest_state_follows_after_a_new_token()
    {
        _token = "wrong";
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        await o.TickAsync();
        Assert.True(o.Policy.IsStopped);

        session.Start(0);
        session.EnterScore(60);
        await o.TickAsync();
        Assert.Null(_receiver.Find("acc", TestMessages.MatchId));

        _token = "tok";
        o.Policy.TokenReplaced();
        await o.TickAsync();

        // Revision 1 went out with the refused first message; the newest state takes the next one.
        Assert.Equal(2, Stored().Revision);
        Assert.Single(Stored().Latest!.Payload.Legs![0].Visits!);
    }

    // --- Own validation and capabilities ---

    [Fact]
    public async Task A_message_that_fails_the_own_validation_is_not_queued_and_is_reported()
    {
        var o = Create(_ => new ValidationResult([new ValidationIssue("inconsistent_result", "payload.result", "broken")]));
        var diagnostics = new List<SyncDiagnostic>();
        o.Diagnostic += (_, e) => diagnostics.Add(e.Diagnostic);
        var session = NewMatch();

        o.Attach(session);
        session.Start(0);
        var sent = await o.TickAsync();

        Assert.Equal(0, sent);
        Assert.Empty(Outbox.Items);
        Assert.Equal(2, diagnostics.Count);
        var d = diagnostics[0];
        Assert.Equal(DiagnosticKind.InvalidMessage, d.Kind);
        Assert.Equal(TestMessages.MatchId, d.MatchId);
        Assert.Contains("inconsistent_result payload.result: broken", d.Details);
        Assert.Equal(2, o.Diagnostics.Count);
        Assert.Equal(MatchPhase.Running, SessionPhase(session));
    }

    private static MatchPhase SessionPhase(MatchSession s) => s.Snapshot.Phase;

    [Fact]
    public async Task An_exception_while_making_a_message_becomes_a_diagnosis_and_the_game_goes_on()
    {
        var o = Create(_ => throw new InvalidOperationException("boom"));
        var session = NewMatch();

        o.Attach(session);
        var result = session.Start(0);

        Assert.Equal(EntryStatus.Accepted, result.Status);
        Assert.All(o.Diagnostics, d => Assert.Equal(DiagnosticKind.InternalError, d.Kind));
        Assert.Contains("boom", o.Diagnostics[0].Details[0], StringComparison.Ordinal);
        Assert.Equal(0, await o.TickAsync());
    }

    [Fact]
    public async Task A_match_the_known_receiver_does_not_take_is_reported_and_not_sent()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Sides = new CountRangeDto(2) };
        var o = Create();
        await o.TickAsync();
        Assert.Equal(CapabilitiesSource.Receiver, Caps.State.Source);

        o.Attach(NewMatch(sides: 3));
        var sent = await o.TickAsync();

        Assert.Equal(0, sent);
        var d = Assert.Single(o.Diagnostics);
        Assert.Equal(DiagnosticKind.CapabilityMismatch, d.Kind);
        Assert.Contains(d.Details, line => line.Contains("payload.sides", StringComparison.Ordinal));
    }

    [Fact]
    public async Task While_the_capabilities_are_unknown_the_receiver_decides_and_a_reject_is_shown_to_the_operator()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Sides = new CountRangeDto(2) };
        var o = Create();
        o.Attach(NewMatch(sides: 3));

        await o.TickAsync();

        Assert.Empty(o.Diagnostics);
        var notice = Assert.Single(o.Policy.Notices);
        Assert.Equal(OdmpErrorCodes.UnsupportedRules, notice.Code);
        Assert.Equal(NoticeAction.Discarded, notice.Action);
    }

    [Fact]
    public async Task Without_visits_in_the_capabilities_the_result_level_is_sent()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["result"] };
        var o = Create();
        await o.TickAsync();

        o.Attach(NewMatch());
        await o.TickAsync();

        Assert.Equal("result", Stored().Latest!.Payload.DetailLevel);
        Assert.Null(Stored().Latest!.Payload.Legs);
    }

    [Fact]
    public async Task A_receiver_taking_neither_visits_nor_result_gets_nothing_and_a_diagnosis()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["throws"] };
        var o = Create();
        await o.TickAsync();

        o.Attach(NewMatch());
        await o.TickAsync();

        Assert.Equal(DiagnosticKind.NoDetailLevel, Assert.Single(o.Diagnostics).Kind);
        Assert.Null(_receiver.Find("acc", TestMessages.MatchId));
    }

    // --- Rejects that need a new message ---

    [Fact]
    public async Task A_receiver_that_takes_only_result_gets_the_same_revision_at_the_lower_level()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["result"] };
        var o = Create();
        var session = NewMatch();
        o.Attach(session);
        PlayToTheEnd(session);

        await o.TickAsync();
        Assert.Equal(NoticeAction.Amended, Assert.Single(o.Policy.Notices).Action);
        await o.TickAsync();

        Assert.Equal(1, Stored().Revision);
        Assert.Equal("result", Stored().Latest!.Payload.DetailLevel);
        Assert.Equal("match.completed", Stored().LastType);
        Assert.Empty(Outbox.Items);
        Assert.Equal(CapabilitiesSource.Receiver, Caps.State.Source);

        // The same bytes as if the match had been made at result level.
        var direct = OdmpMapper.MapMatch(session.Snapshot, MatchDetail.Result, new MatchMetadata(), 1, _clock.Now, new SourceInfo("1.0.0", "board-1"), "match.completed");
        Assert.Equal(OdmpJson.Serialize(direct.Payload), OdmpJson.Serialize(Stored().Latest!.Payload));
    }

    [Fact]
    public async Task Too_large_sends_the_result_level_and_keeps_that_level_for_later_snapshots()
    {
        var session = NewMatch(legs: 3);
        var size = (int visits, MatchDetail detail) => TestMessages.Bytes(OdmpMapper.MapMatch(session.Snapshot, detail, new MatchMetadata(), 1, _clock.Now, new SourceInfo("1.0.0", "board-1"), "match.updated")).Length;
        session.Start(0);
        for (var i = 0; i < 12; i++)
        {
            session.EnterScore(5);
        }

        var big = size(0, MatchDetail.Visits);
        var small = size(0, MatchDetail.Result);
        Assert.True(big > small + 200, $"{big} vs {small}");
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Limits = new LimitsDto((big + small) / 2, null) };
        var o = Create();
        o.Attach(session);

        await o.TickAsync();
        Assert.Equal(OdmpErrorCodes.TooLarge, Assert.Single(o.Policy.Notices).Code);
        await o.TickAsync();

        Assert.Equal("result", Stored().Latest!.Payload.DetailLevel);
        Assert.Equal(1, Stored().Revision);

        session.EnterScore(5);
        await o.TickAsync();

        Assert.Equal("result", Stored().Latest!.Payload.DetailLevel);
        Assert.Equal(2, Stored().Revision);
        Assert.Single(o.Policy.Notices);
    }

    [Fact]
    public async Task A_fixture_the_receiver_does_not_know_waits_for_the_operator_who_can_resend_without_it()
    {
        _receiver.AddFixture("fx-known");
        var o = Create();
        var session = NewMatch();
        o.Attach(session, new MatchMetadata(FixtureId: "no-such-fixture"));

        await o.TickAsync();
        var notice = Assert.Single(o.Policy.Notices);
        Assert.Equal(OdmpErrorCodes.UnknownFixture, notice.Code);
        Assert.Equal(NoticeAction.WaitingForOperator, notice.Action);

        Assert.True(o.Policy.ResendWithFixture(TestMessages.MatchId, null));
        await o.TickAsync();

        Assert.Equal(1, Stored().Revision);
        Assert.Null(Stored().Latest!.Payload.FixtureId);
    }

    // --- Restart ---

    [Fact]
    public async Task After_a_restart_the_remembered_state_decides_between_completed_and_corrected()
    {
        var first = Create();
        var session = NewMatch();
        first.Attach(session);
        PlayToTheEnd(session);
        await first.TickAsync();
        first.Dispose();

        var second = Create();
        second.Attach(session);
        session.Undo();
        session.CheckoutRemaining(2);
        await second.TickAsync();

        Assert.Equal("match.corrected", Stored().LastType);
        Assert.Equal(2, Stored().Revision);
    }

    [Fact]
    public async Task After_a_restart_unsent_work_is_still_queued_and_goes_out()
    {
        var first = Create();
        first.Attach(NewMatch());
        first.Dispose();

        var second = Create();
        await second.TickAsync();

        Assert.Equal(1, Stored().Revision);
    }

    // --- Timing ---

    [Fact]
    public async Task The_host_is_told_when_to_come_back()
    {
        var o = Create();
        Assert.Null(o.NextWake);
        Assert.Equal(SyncOrchestrator.IdleInterval, o.SuggestedDelay);

        o.Attach(NewMatch());
        Assert.Equal(TimeSpan.Zero, o.NextWake);
        Assert.Equal(TimeSpan.Zero, o.SuggestedDelay);

        _receiver.Inject(Fault.LoseRequest(), 1, Post);
        await o.TickAsync();
        Assert.InRange(o.NextWake!.Value, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(1.1));
        Assert.Equal(o.NextWake, o.SuggestedDelay);
    }

    [Fact]
    public async Task Tick_reads_the_capabilities_before_sending()
    {
        var o = Create();
        o.Attach(NewMatch());

        await o.TickAsync();

        Assert.True(Caps.State.IsKnown);
        Assert.False(Caps.IsDue);
    }
}

internal sealed class MemorySyncStore : IMatchSyncStore
{
    public Dictionary<string, MatchSyncState> Saved { get; private set; } = [];

    public IReadOnlyDictionary<string, MatchSyncState> Load() => Saved;

    public void Save(IReadOnlyDictionary<string, MatchSyncState> states) => Saved = new Dictionary<string, MatchSyncState>(states);
}
