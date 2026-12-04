using System.Text;
using System.Text.Json.Nodes;
using OdmpScore.Core;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public class RejectPolicyTests : IDisposable
{
    private const string MatchA = TestMessages.MatchId;
    private const string MatchB = "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly MemoryOutboxStore _store = new();
    private readonly MemoryStore _capsStore = new();
    private readonly FakeSource _source = new();
    private readonly List<Outbox> _outboxes = [];
    private readonly List<IDisposable> _disposables = [];
    private string? _token = "tok";

    public RejectPolicyTests()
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

        foreach (var o in _outboxes)
        {
            o.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private sealed class FakeSource : ISnapshotSource
    {
        public Func<string, CapabilitiesDto, RejectDto, byte[]?> Build { get; set; } = (_, _, _) => null;

        public List<(string MatchId, CapabilitiesDto Caps, RejectDto Reject)> Calls { get; } = [];

        public byte[]? Rebuild(string matchId, CapabilitiesDto capabilities, RejectDto reject)
        {
            Calls.Add((matchId, capabilities, reject));
            return Build(matchId, capabilities, reject);
        }
    }

    private sealed class ScriptedSender(Func<byte[], int, SendResult> answer) : IMessageSender
    {
        public List<byte[]> Sent { get; } = [];

        public Task<SendResult> SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
        {
            Sent.Add(message.ToArray());
            return Task.FromResult(answer(message.ToArray(), Sent.Count));
        }
    }

    private OdmpHttpTransport Transport() =>
        new(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => _token, _clock);

    private RejectPolicy Policy(IMessageSender? sender = null, IOutboxStore? store = null)
    {
        var transport = Transport();
        var outbox = new Outbox(_clock, new SeededRandom(3), sender ?? transport, store ?? _store);
        _outboxes.Add(outbox);
        var caps = new CapabilitiesProvider(_clock, transport, _capsStore);
        _disposables.Add(caps);
        var policy = new RejectPolicy(outbox, caps, _source, _clock);
        _disposables.Add(policy);
        Outbox = outbox;
        Caps = caps;
        return policy;
    }

    private Outbox Outbox { get; set; } = null!;

    private CapabilitiesProvider Caps { get; set; } = null!;

    private static byte[] Updated(string id = MatchA) => TestMessages.Bytes(TestMessages.Updated(matchId: id));

    private static byte[] Completed(string id = MatchA) => TestMessages.Bytes(TestMessages.Completed(matchId: id));

    private static long RevisionOf(byte[] message) => OdmpJson.Read<Envelope<MatchDto>>(message).Value!.Payload.Revision;

    private static SendResult Reject(string code, string message = "no", int status = 200) =>
        SendResult.Rejected(new RejectDto(code, message), status);

    private static SendResult Ack(byte[] bytes) => SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes)));

    // --- The fixture rewrite ---

    [Fact]
    public void A_fixture_id_can_be_set_or_removed_in_a_message()
    {
        var with = MessageRevision.WithFixture(TestMessages.Bytes(TestMessages.Completed(fixtureId: "fx-1")), "fx-2");
        var without = MessageRevision.WithFixture(with, null);

        Assert.Equal(TestMessages.Bytes(TestMessages.Completed(fixtureId: "fx-2")), with);
        Assert.Equal(TestMessages.Bytes(TestMessages.Completed()), without);
    }

    // --- unauthorized / forbidden / setup fault: stop, keep, resume ---

    [Fact]
    public async Task Unauthorized_stops_all_sending_shows_a_notice_and_keeps_the_messages()
    {
        _token = "wrong";
        var policy = Policy();
        var notices = new List<OperatorNotice>();
        policy.NoticeRaised += (_, e) => notices.Add(e.Notice);
        Outbox.Enqueue(MatchA, Updated());
        Outbox.Enqueue(MatchB, Updated(MatchB));

        await policy.RunAsync();

        Assert.True(policy.IsStopped);
        var notice = Assert.Single(notices);
        Assert.Equal(OdmpErrorCodes.Unauthorized, notice.Code);
        Assert.Equal(NoticeAction.Stopped, notice.Action);
        Assert.Equal(MatchA, notice.MatchId);
        Assert.False(string.IsNullOrWhiteSpace(notice.Message));
        Assert.Equal(_clock.Now, notice.At);
        Assert.Equal(2, Outbox.Items.Count);
        Assert.Empty(_receiver.Applied);

        // Nothing more is sent, not even to the second match.
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, await policy.RunAsync());
        Assert.Null(Outbox.NextDue);
        Assert.Single(notices);
    }

    [Fact]
    public async Task A_later_message_replaces_a_kept_one_and_after_a_new_token_the_newest_goes_out()
    {
        _token = "wrong";
        var policy = Policy();
        Outbox.Enqueue(MatchA, Updated());
        await policy.RunAsync();

        Outbox.Enqueue(MatchA, Completed());
        Assert.Single(Outbox.Items);
        _token = "tok";
        policy.TokenReplaced();
        await policy.RunAsync();

        Assert.False(policy.IsStopped);
        Assert.Empty(Outbox.Items);
        var applied = Assert.Single(_receiver.Applied);
        Assert.Equal("match.completed", applied.Type);
    }

    [Fact]
    public async Task A_message_already_sent_is_resent_unchanged_after_the_token_is_replaced()
    {
        var policy = Policy();
        _receiver.Inject(Fault.LoseResponse());
        Outbox.Enqueue(MatchA, Completed());
        await policy.RunAsync();
        var revision = Outbox.Items[0].Revision;

        _token = "revoked";
        _clock.Advance(TimeSpan.FromSeconds(2));
        await policy.RunAsync();
        Assert.True(policy.IsStopped);
        Assert.Equal(revision, Outbox.Items[0].Revision);
        Assert.False(Outbox.Items[0].Blocked);

        _token = "tok";
        policy.TokenReplaced();
        await policy.RunAsync();

        Assert.Empty(Outbox.Items);
        Assert.Single(_receiver.Applied);
        Assert.Equal(1, _receiver.Find("acc", MatchA)!.Revision);
    }

    [Fact]
    public async Task Forbidden_stops_as_well()
    {
        _receiver.AddToken("ro", "acc", new TokenRestriction(ReadOnly: true));
        _token = "ro";
        var policy = Policy();
        Outbox.Enqueue(MatchA, Updated());

        await policy.RunAsync();

        Assert.True(policy.IsStopped);
        Assert.Equal(OdmpErrorCodes.Forbidden, Assert.Single(policy.Notices).Code);
    }

    [Fact]
    public async Task A_setup_fault_stops_like_unauthorized_and_reports_the_status()
    {
        var policy = Policy(new ScriptedSender((_, _) => SendResult.SetupFault(404, "The receiver answered with HTTP 404.")));
        Outbox.Enqueue(MatchA, Updated());

        await policy.RunAsync();

        Assert.True(policy.IsStopped);
        var notice = Assert.Single(policy.Notices);
        Assert.Equal("setup_fault", notice.Code);
        Assert.Contains("404", notice.Message, StringComparison.Ordinal);
        Assert.Equal(NoticeAction.Stopped, notice.Action);
    }

    [Fact]
    public async Task Replacing_the_token_asks_for_fresh_capabilities()
    {
        var policy = Policy();
        await Caps.RefreshAsync();
        Assert.False(Caps.IsDue);

        policy.TokenReplaced();

        Assert.True(Caps.IsDue);
    }

    // --- unsupported_* and too_large: reread, then fit or discard ---

    [Fact]
    public async Task Unsupported_capability_rereads_the_capabilities_and_resends_a_fitting_snapshot_under_the_same_revision()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["result"] };
        _source.Build = (id, caps, _) => TestMessages.Bytes(TestMessages.Completed(matchId: id, detail: CapabilityChecker.ChooseDetailLevel(caps) == "visits" ? MatchDetail.Visits : MatchDetail.Result));
        var policy = Policy();
        Outbox.Enqueue(MatchA, Completed());

        await policy.RunAsync();

        Assert.Equal(CapabilitiesSource.Receiver, Caps.State.Source);
        var call = Assert.Single(_source.Calls);
        Assert.Equal<string>(["result"], call.Caps.DetailLevels);
        Assert.Equal(OdmpErrorCodes.UnsupportedCapability, call.Reject.Code);
        var notice = Assert.Single(policy.Notices);
        Assert.Equal(NoticeAction.Amended, notice.Action);
        Assert.False(Outbox.Items[0].Blocked);
        Assert.Equal(1, Outbox.Items[0].Revision);

        await policy.RunAsync();

        Assert.Empty(Outbox.Items);
        var stored = _receiver.Find("acc", MatchA)!;
        Assert.Equal(1, stored.Revision);
        Assert.Equal("result", stored.Latest!.Payload.DetailLevel);
        Assert.Null(stored.Latest.Payload.Legs);
    }

    [Theory]
    [InlineData(OdmpErrorCodes.UnsupportedVersion)]
    [InlineData(OdmpErrorCodes.UnsupportedCapability)]
    [InlineData(OdmpErrorCodes.UnsupportedRules)]
    [InlineData(OdmpErrorCodes.TooLarge)]
    public async Task Every_unsupported_code_and_too_large_asks_the_source_for_a_snapshot_that_fits(string code)
    {
        var replacement = Updated();
        _source.Build = (_, _, _) => replacement;
        var sender = new ScriptedSender((bytes, n) => n == 1 ? Reject(code, "nope") : Ack(bytes));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, Completed());

        await policy.RunAsync();
        await policy.RunAsync();

        Assert.Equal(code, Assert.Single(_source.Calls).Reject.Code);
        Assert.Equal(2, sender.Sent.Count);
        Assert.Equal(1, RevisionOf(sender.Sent[1]));
        Assert.Equal("match.updated", OdmpJson.Read<Envelope<MatchDto>>(sender.Sent[1]).Value!.Type);
        Assert.Empty(Outbox.Items);
    }

    [Fact]
    public async Task Without_a_fitting_snapshot_the_message_is_discarded_with_a_notice()
    {
        var policy = Policy(new ScriptedSender((_, _) => Reject(OdmpErrorCodes.UnsupportedRules, "no 3 sides")));
        Outbox.Enqueue(MatchA, Completed());

        await policy.RunAsync();

        Assert.Empty(Outbox.Items);
        var notice = Assert.Single(policy.Notices);
        Assert.Equal(NoticeAction.Discarded, notice.Action);
        Assert.Equal("no 3 sides", notice.Message);
    }

    [Fact]
    public async Task A_message_that_keeps_being_rejected_is_given_up_after_a_few_amendments()
    {
        _source.Build = (_, _, _) => Completed();
        var sender = new ScriptedSender((_, _) => Reject(OdmpErrorCodes.UnsupportedRules));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, Completed());

        for (var i = 0; i < 6; i++)
        {
            await policy.RunAsync();
        }

        Assert.Empty(Outbox.Items);
        Assert.Equal(RejectPolicy.MaxAmendments + 1, sender.Sent.Count);
        Assert.Equal(RejectPolicy.MaxAmendments, policy.Notices.Count(n => n.Action == NoticeAction.Amended));
        Assert.Equal(NoticeAction.Discarded, policy.Notices[^1].Action);
    }

    // --- invalid_message, inconsistent_result, too_old: discard ---

    [Theory]
    [InlineData(OdmpErrorCodes.InvalidMessage)]
    [InlineData(OdmpErrorCodes.InconsistentResult)]
    [InlineData(OdmpErrorCodes.TooOld)]
    public async Task These_rejects_discard_the_message_and_later_snapshots_go_out_as_usual(string code)
    {
        var sender = new ScriptedSender((bytes, n) => n == 1 ? Reject(code, "broken") : Ack(bytes));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, Updated());

        await policy.RunAsync();

        Assert.Empty(Outbox.Items);
        var notice = Assert.Single(policy.Notices);
        Assert.Equal(code, notice.Code);
        Assert.Equal("broken", notice.Message);
        Assert.Equal(NoticeAction.Discarded, notice.Action);
        Assert.False(policy.IsStopped);

        Outbox.Enqueue(MatchA, Completed());
        await policy.RunAsync();

        Assert.Empty(Outbox.Items);
        Assert.Equal(2, sender.Sent.Count);
        Assert.Equal(2, RevisionOf(sender.Sent[1]));
        Assert.Empty(_source.Calls);
    }

    // --- fixtures: the operator decides ---

    [Fact]
    public async Task A_fixture_reject_keeps_the_message_and_asks_the_operator_once()
    {
        var sender = new ScriptedSender((_, _) => Reject(OdmpErrorCodes.FixtureTaken, "taken by another match"));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, TestMessages.Bytes(TestMessages.Completed(fixtureId: "fx-1")));

        await policy.RunAsync();
        await policy.RunAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        await policy.RunAsync();

        var notice = Assert.Single(policy.Notices);
        Assert.Equal(OdmpErrorCodes.FixtureTaken, notice.Code);
        Assert.Equal(NoticeAction.WaitingForOperator, notice.Action);
        Assert.Single(sender.Sent);
        Assert.True(Outbox.Items[0].Blocked);
        Assert.False(policy.IsStopped);
    }

    [Fact]
    public async Task The_operator_can_resend_without_the_fixture_under_the_same_revision()
    {
        var sender = new ScriptedSender((bytes, n) => n == 1 ? Reject(OdmpErrorCodes.UnknownFixture, "unknown") : Ack(bytes));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, TestMessages.Bytes(TestMessages.Completed(fixtureId: "fx-1")));
        await policy.RunAsync();

        Assert.True(policy.ResendWithFixture(MatchA, null));
        await policy.RunAsync();

        Assert.Empty(Outbox.Items);
        Assert.Equal(2, sender.Sent.Count);
        Assert.Equal(1, RevisionOf(sender.Sent[1]));
        var payload = JsonNode.Parse(Encoding.UTF8.GetString(sender.Sent[1]))!["payload"]!.AsObject();
        Assert.False(payload.ContainsKey("fixture_id"));
        Assert.Equal(TestMessages.Bytes(TestMessages.Completed(revision: 1)), sender.Sent[1]);
    }

    [Fact]
    public async Task The_operator_can_resend_with_another_fixture_or_discard()
    {
        var sender = new ScriptedSender((bytes, n) => n == 1 ? Reject(OdmpErrorCodes.FixtureTaken, "taken") : Ack(bytes));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, TestMessages.Bytes(TestMessages.Completed(fixtureId: "fx-1")));
        Outbox.Enqueue(MatchB, TestMessages.Bytes(TestMessages.Completed(matchId: MatchB, fixtureId: "fx-1")));
        await policy.RunAsync();
        await policy.RunAsync();

        Assert.True(policy.ResendWithFixture(MatchA, "fx-9"));
        Assert.False(policy.ResendWithFixture("unknown-match", null));
        await policy.RunAsync();

        Assert.Equal(TestMessages.Bytes(TestMessages.Completed(revision: 1, fixtureId: "fx-9")), sender.Sent[^1]);
        Assert.DoesNotContain(Outbox.Items, i => i.MatchId == MatchA);
    }

    [Fact]
    public async Task Discarding_a_waiting_message_removes_it()
    {
        var policy = Policy(new ScriptedSender((_, _) => Reject(OdmpErrorCodes.FixtureTaken, "taken")));
        Outbox.Enqueue(MatchA, Updated());
        await policy.RunAsync();

        Assert.True(policy.Discard(MatchA));

        Assert.Empty(Outbox.Items);
        Assert.False(policy.Discard(MatchA));
    }

    [Fact]
    public async Task A_reject_code_this_sender_does_not_know_is_shown_and_kept_for_the_operator()
    {
        var policy = Policy(new ScriptedSender((_, _) => Reject("brand_new_code", "something new")));
        Outbox.Enqueue(MatchA, Updated());

        await policy.RunAsync();

        var notice = Assert.Single(policy.Notices);
        Assert.Equal("brand_new_code", notice.Code);
        Assert.Equal(NoticeAction.WaitingForOperator, notice.Action);
        Assert.True(Outbox.Items[0].Blocked);
    }

    // --- Not shown ---

    [Fact]
    public async Task Rate_limited_is_not_shown_to_the_operator()
    {
        var policy = Policy(new ScriptedSender((_, _) => SendResult.Rejected(new RejectDto(OdmpErrorCodes.RateLimited, "slow", 10), 429)));
        Outbox.Enqueue(MatchA, Updated());

        await policy.RunAsync();

        Assert.Empty(policy.Notices);
        Assert.False(Outbox.Items[0].Blocked);
    }

    [Fact]
    public async Task A_lost_answer_is_not_a_reject_and_shows_nothing()
    {
        var policy = Policy();
        _receiver.Inject(Fault.LoseRequest());
        Outbox.Enqueue(MatchA, Updated());

        await policy.RunAsync();

        Assert.Empty(policy.Notices);
    }

    // --- Persistence and bookkeeping ---

    [Fact]
    public async Task After_a_restart_a_blocked_message_is_still_shown_with_its_code()
    {
        var first = Policy(new ScriptedSender((_, _) => Reject(OdmpErrorCodes.FixtureTaken, "taken")));
        Outbox.Enqueue(MatchA, Updated());
        await first.RunAsync();
        Outbox.Dispose();

        var second = Policy(new ScriptedSender((_, _) => Reject(OdmpErrorCodes.FixtureTaken, "taken")));
        await second.RunAsync();

        var notice = Assert.Single(second.Notices);
        Assert.Equal(OdmpErrorCodes.FixtureTaken, notice.Code);
        Assert.Equal(NoticeAction.WaitingForOperator, notice.Action);
    }

    [Fact]
    public async Task Only_the_latest_hundred_notices_are_kept()
    {
        var policy = Policy(new ScriptedSender((_, _) => Reject(OdmpErrorCodes.InvalidMessage)));
        for (var i = 0; i < 105; i++)
        {
            Outbox.Enqueue(MatchA, Updated());
            await policy.RunAsync();
        }

        Assert.Equal(100, policy.Notices.Count);
    }

    [Fact]
    public async Task An_amended_message_keeps_the_revision_in_the_store()
    {
        _source.Build = (_, _, _) => Updated();
        var sender = new ScriptedSender((_, _) => Reject(OdmpErrorCodes.UnsupportedCapability));
        var policy = Policy(sender);
        Outbox.Enqueue(MatchA, Completed());

        await policy.RunAsync();

        Assert.Equal(1, _store.Saved.Entries.Single().Sent!.Revision);
        Assert.Equal(1, RevisionOf(_store.Saved.Entries.Single().Sent!.Bytes));
    }
}
