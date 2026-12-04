using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public class RevisionTests
{
    private const string Token = "tok";
    private const string Match = TestMessages.MatchId;

    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;

    public RevisionTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken(Token, "acc");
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
        new(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => Token, _clock);

    private static byte[] Build(long revision) => TestMessages.Bytes(TestMessages.Completed(revision: revision));

    // --- Counters ---

    [Fact]
    public void Revisions_count_up_from_1_for_every_match_on_its_own()
    {
        var counters = new RevisionCounters();

        Assert.Equal(0, counters.Last("a"));
        Assert.Equal(1, counters.Next("a"));
        Assert.Equal(2, counters.Next("a"));
        Assert.Equal(1, counters.Next("b"));
        Assert.Equal(2, counters.Last("a"));
    }

    [Fact]
    public void RaiseTo_puts_the_next_revision_above_a_given_one_and_never_lowers()
    {
        var counters = new RevisionCounters();
        counters.Next("a");

        counters.RaiseTo("a", 7);
        counters.RaiseTo("a", 3);

        Assert.Equal(7, counters.Last("a"));
        Assert.Equal(8, counters.Next("a"));
    }

    [Fact]
    public void Counters_survive_a_round_trip_through_a_dictionary()
    {
        var counters = new RevisionCounters();
        counters.Next("a");
        counters.Next("a");
        counters.Next("b");

        var restored = new RevisionCounters(counters.ToDictionary());

        Assert.Equal(3, restored.Next("a"));
        Assert.Equal(2, restored.Next("b"));
    }

    [Fact]
    public void A_copy_of_the_counters_does_not_change_with_them()
    {
        var counters = new RevisionCounters();
        counters.Next("a");
        var copy = counters.ToDictionary();

        counters.Next("a");

        Assert.Equal(1, copy["a"]);
    }

    [Fact]
    public void The_maximum_revision_of_the_protocol_is_never_exceeded()
    {
        var counters = new RevisionCounters(new Dictionary<string, long> { ["a"] = RevisionCounters.MaxRevision - 1 });

        Assert.Equal(RevisionCounters.MaxRevision, counters.Next("a"));
        Assert.Null(counters.Next("a"));
        Assert.Equal(RevisionCounters.MaxRevision, counters.Last("a"));
    }

    [Fact]
    public void Concurrent_callers_never_get_the_same_revision()
    {
        var counters = new RevisionCounters();

        var taken = Enumerable.Range(0, 500).AsParallel().Select(_ => counters.Next("a")!.Value).ToArray();

        Assert.Equal(500, taken.Distinct().Count());
        Assert.Equal(500, counters.Last("a"));
    }

    // --- Reading an ack ---

    [Theory]
    [InlineData(1, false, 1, AckDisposition.Accepted)]
    [InlineData(4, true, 4, AckDisposition.Accepted)]
    [InlineData(1, true, 7, AckDisposition.Resynchronise)]
    [InlineData(9, true, 3, AckDisposition.Inconsistent)]
    [InlineData(1, true, long.MaxValue, AckDisposition.Inconsistent)]
    public void An_ack_is_read_against_the_revision_that_was_sent(long sent, bool stale, long revision, AckDisposition expected)
    {
        Assert.Equal(expected, RevisionCounters.Classify(sent, new AckDto(stale, revision)));
    }

    // --- First sending ---

    [Fact]
    public async Task The_first_message_of_a_match_takes_revision_1_and_is_built_for_it()
    {
        var counters = new RevisionCounters();
        var sender = new RevisionedSender(Transport(), counters);
        var built = new List<long>();

        var sent = await sender.SendAsync(Match, null, r => { built.Add(r); return Build(r); }, default);

        Assert.Equal(SendKind.Acknowledged, sent.Result.Kind);
        Assert.Equal(1, sent.Message!.Revision);
        Assert.Equal<long>([1], built);
        Assert.Equal(0, sent.Resyncs);
        Assert.Equal(1, counters.Last(Match));
        Assert.Equal(1, _receiver.Find("acc", Match)!.Revision);
    }

    [Fact]
    public async Task Every_further_message_takes_the_next_revision()
    {
        var sender = new RevisionedSender(Transport(), new RevisionCounters());

        await sender.SendAsync(Match, null, Build, default);
        var second = await sender.SendAsync(Match, null, Build, default);

        Assert.Equal(2, second.Message!.Revision);
        Assert.Equal(2, _receiver.Find("acc", Match)!.Revision);
    }

    // --- Stale at the first sending: resynchronise ---

    [Fact]
    public async Task A_stale_answer_at_first_sending_raises_the_counter_above_the_receivers_and_sends_again()
    {
        // Another installation (or a lost counter) brought the receiver to revision 7.
        await new RevisionedSender(Transport(), new RevisionCounters(new Dictionary<string, long> { [Match] = 6 }))
            .SendAsync(Match, null, r => TestMessages.Bytes(TestMessages.Updated(revision: r)), default);
        var counters = new RevisionCounters();
        var sender = new RevisionedSender(Transport(), counters);
        var built = new List<long>();

        var sent = await sender.SendAsync(Match, null, r => { built.Add(r); return Build(r); }, default);

        Assert.Equal(SendKind.Acknowledged, sent.Result.Kind);
        Assert.False(sent.Result.Ack!.Stale);
        Assert.Equal(1, sent.Resyncs);
        Assert.Equal(8, sent.Message!.Revision);
        Assert.Equal<long>([1, 8], built);
        Assert.Equal(8, counters.Last(Match));
        Assert.Equal(8, _receiver.Find("acc", Match)!.Revision);
        Assert.Equal("match.completed", _receiver.Find("acc", Match)!.LastType);
    }

    [Fact]
    public async Task A_receiver_that_withdrew_the_match_still_forces_a_higher_revision()
    {
        var first = new RevisionedSender(Transport(), new RevisionCounters(new Dictionary<string, long> { [Match] = 3 }));
        await first.SendAsync(Match, null, Build, default);
        var deletion = TestMessages.Bytes(TestMessages.Deleted(5));
        await Transport().SendAsync(deletion, default);

        var sent = await new RevisionedSender(Transport(), new RevisionCounters()).SendAsync(Match, null, Build, default);

        Assert.Equal(6, sent.Message!.Revision);
        Assert.Equal(1, sent.Resyncs);
    }

    [Fact]
    public async Task Resynchronising_stops_after_a_limit_and_counts_as_no_answer()
    {
        var scripted = new ScriptedSender((_, n) => SendResult.Acknowledged(new AckDto(true, n * 100)));
        var sender = new RevisionedSender(scripted, new RevisionCounters());

        var sent = await sender.SendAsync(Match, null, Build, default);

        Assert.Equal(SendKind.NoAnswer, sent.Result.Kind);
        Assert.Equal("revision.resync_limit", sent.Result.Detail);
        Assert.Equal(RevisionedSender.MaxResyncs + 1, scripted.Sent.Count);
    }

    [Fact]
    public async Task A_stale_answer_naming_a_lower_revision_is_no_answer_and_the_message_is_kept()
    {
        var scripted = new ScriptedSender((_, _) => SendResult.Acknowledged(new AckDto(true, 0)));
        var sender = new RevisionedSender(scripted, new RevisionCounters());

        var sent = await sender.SendAsync(Match, null, Build, default);

        Assert.Equal(SendKind.NoAnswer, sent.Result.Kind);
        Assert.Equal("revision.inconsistent_ack", sent.Result.Detail);
        Assert.Equal(1, sent.Message!.Revision);
        Assert.Single(scripted.Sent);
    }

    // --- Messages are never altered once sent ---

    [Fact]
    public async Task An_unanswered_message_is_resent_with_the_same_bytes_and_a_duplicate_counts_as_accepted()
    {
        var counters = new RevisionCounters();
        var sender = new RevisionedSender(Transport(), counters);
        _receiver.Inject(Fault.LoseResponse());

        var first = await sender.SendAsync(Match, null, Build, default);
        var builds = 0;
        var again = await sender.SendAsync(Match, first.Message, r => { builds++; return Build(r); }, default);

        Assert.Equal(SendKind.NoAnswer, first.Result.Kind);
        Assert.Equal(SendKind.Acknowledged, again.Result.Kind);
        Assert.True(again.Result.Ack!.Stale);
        Assert.Equal(first.Message!.Revision, again.Message!.Revision);
        Assert.Same(first.Message.Bytes, again.Message.Bytes);
        Assert.Equal(0, builds);
        Assert.Equal(0, again.Resyncs);
        Assert.Equal(1, counters.Last(Match));
        Assert.Single(_receiver.Applied);
    }

    [Fact]
    public async Task A_lost_request_is_resent_and_then_applied_once()
    {
        var sender = new RevisionedSender(Transport(), new RevisionCounters());
        _receiver.Inject(Fault.LoseRequest());

        var first = await sender.SendAsync(Match, null, Build, default);
        var again = await sender.SendAsync(Match, first.Message, Build, default);

        Assert.False(again.Result.Ack!.Stale);
        Assert.Single(_receiver.Applied);
    }

    [Fact]
    public async Task A_resent_message_that_is_now_stale_because_the_receiver_moved_on_is_replaced_by_the_latest_state()
    {
        var counters = new RevisionCounters();
        var sender = new RevisionedSender(Transport(), counters);
        var lost = new SentMessage(1, Build(1));
        await new RevisionedSender(Transport(), new RevisionCounters(new Dictionary<string, long> { [Match] = 4 }))
            .SendAsync(Match, null, Build, default);
        counters.RaiseTo(Match, 1);

        var again = await sender.SendAsync(Match, lost, Build, default);

        Assert.Equal(1, again.Resyncs);
        Assert.Equal(6, again.Message!.Revision);
        Assert.False(again.Result.Ack!.Stale);
    }

    [Fact]
    public async Task A_reject_leaves_the_message_with_its_revision_to_be_kept_or_resent()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { DetailLevels = ["result"] };
        var counters = new RevisionCounters();
        var sender = new RevisionedSender(Transport(), counters);

        var sent = await sender.SendAsync(Match, null, Build, default);

        Assert.Equal(SendKind.Rejected, sent.Result.Kind);
        Assert.Equal(OdmpErrorCodes.UnsupportedCapability, sent.Result.Reject!.Code);
        Assert.Equal(1, sent.Message!.Revision);

        // Rule 10: a snapshot that fits goes out under the same revision.
        var fitting = new SentMessage(1, TestMessages.Bytes(TestMessages.Completed(revision: 1, detail: MatchDetail.Result)));
        var retry = await sender.SendAsync(Match, fitting, Build, default);
        Assert.Equal(SendKind.Acknowledged, retry.Result.Kind);
        Assert.False(retry.Result.Ack!.Stale);
        Assert.Equal(1, counters.Last(Match));
    }

    [Fact]
    public async Task A_new_installation_catches_up_for_every_match_independently()
    {
        var other = "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";
        var old = new RevisionedSender(Transport(), new RevisionCounters(new Dictionary<string, long> { [Match] = 9 }));
        await old.SendAsync(Match, null, Build, default);
        var sender = new RevisionedSender(Transport(), new RevisionCounters());

        var a = await sender.SendAsync(Match, null, Build, default);
        var b = await sender.SendAsync(other, null, r => TestMessages.Bytes(TestMessages.Completed(revision: r, matchId: other)), default);

        Assert.Equal(11, a.Message!.Revision);
        Assert.Equal(1, b.Message!.Revision);
        Assert.Equal(0, b.Resyncs);
    }

    [Fact]
    public async Task When_the_revisions_are_used_up_nothing_is_sent()
    {
        var scripted = new ScriptedSender((_, _) => SendResult.Acknowledged(new AckDto(false, 1)));
        var counters = new RevisionCounters(new Dictionary<string, long> { [Match] = RevisionCounters.MaxRevision });

        var sent = await new RevisionedSender(scripted, counters).SendAsync(Match, null, Build, default);

        Assert.Empty(scripted.Sent);
        Assert.Equal(SendKind.SetupFault, sent.Result.Kind);
        Assert.Equal("revision.exhausted", sent.Result.Detail);
        Assert.Null(sent.Message);
    }
}
