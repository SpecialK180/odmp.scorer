using OdmpScore.Core;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Sync.Tests;

public class OutboxTests
{
    private const string MatchA = TestMessages.MatchId;
    private const string MatchB = "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly MemoryOutboxStore _store = new();
    private readonly List<OutboxEventArgs> _events = [];

    public OutboxTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("tok", "acc");
    }

    private OdmpHttpTransport Transport() =>
        new(new HttpClient(Handlers.For(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);

    private Outbox Create(IMessageSender? sender = null, IOutboxStore? store = null)
    {
        var outbox = new Outbox(_clock, new SeededRandom(7), sender ?? Transport(), store ?? _store);
        outbox.Progress += (_, e) => _events.Add(e);
        return outbox;
    }

    private static byte[] Updated(string id = MatchA) => TestMessages.Bytes(TestMessages.Updated(matchId: id));

    private static byte[] Completed(string id = MatchA) => TestMessages.Bytes(TestMessages.Completed(matchId: id));

    private sealed class ScriptedSender(Func<byte[], int, Task<SendResult>> answer) : IMessageSender
    {
        public List<byte[]> Sent { get; } = [];

        public Task<SendResult> SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
        {
            Sent.Add(message.ToArray());
            return answer(message.ToArray(), Sent.Count);
        }
    }

    private static long RevisionOf(byte[] message) => OdmpJson.Read<Envelope<MatchDto>>(message).Value!.Payload.Revision;

    // --- Message bytes ---

    [Fact]
    public void Setting_the_revision_changes_only_the_revision()
    {
        var withNine = MessageRevision.With(TestMessages.Bytes(TestMessages.Completed(revision: 1)), 9);

        Assert.Equal(TestMessages.Bytes(TestMessages.Completed(revision: 9)), withNine);
    }

    [Fact]
    public void The_revision_of_a_deletion_can_be_set_too()
    {
        var withFour = MessageRevision.With(TestMessages.Bytes(TestMessages.Deleted(1)), 4);

        Assert.Equal(TestMessages.Bytes(TestMessages.Deleted(4)), withFour);
        Assert.Equal(MatchA, MessageRevision.MatchIdOf(withFour));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"payload\":{\"match_id\":5}}")]
    public void A_message_without_a_match_id_has_none(string json)
    {
        Assert.Null(MessageRevision.MatchIdOf(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Only_a_message_of_the_given_match_can_be_queued()
    {
        using var outbox = Create();

        Assert.Throws<ArgumentException>(() => outbox.Enqueue(MatchB, Updated(MatchA)));
        Assert.Throws<ArgumentException>(() => outbox.Enqueue(MatchA, [1, 2, 3]));
        Assert.Empty(outbox.Items);
    }

    // --- Delivery ---

    [Fact]
    public async Task A_queued_message_is_sent_with_its_first_revision_and_removed_when_acknowledged()
    {
        using var outbox = Create();
        outbox.Enqueue(MatchA, Completed());

        var sent = await outbox.ProcessAsync();

        Assert.Equal(1, sent);
        Assert.Empty(outbox.Items);
        Assert.Equal(1, _receiver.Find("acc", MatchA)!.Revision);
        var e = Assert.Single(_events);
        Assert.Equal(OutboxEventKind.Delivered, e.Kind);
        Assert.Equal(1, e.Revision);
        Assert.Empty(_store.Saved.Entries);
        Assert.Equal(1, _store.Saved.Revisions[MatchA]);
        Assert.Null(outbox.NextDue);
    }

    [Fact]
    public async Task Matches_are_tried_in_the_order_they_were_queued_and_each_takes_its_own_revisions()
    {
        using var outbox = Create();
        outbox.Enqueue(MatchB, Completed(MatchB));
        outbox.Enqueue(MatchA, Completed(MatchA));

        await outbox.ProcessAsync();

        Assert.Equal<string>([MatchB, MatchA], [.. _receiver.Applied.Select(a => a.MatchId)]);
        Assert.All(_receiver.Applied, a => Assert.Equal(1, a.Revision));
    }

    [Fact]
    public async Task Unsent_messages_of_a_match_collapse_to_the_newest_and_take_no_revision_before_sending()
    {
        using var outbox = Create();
        outbox.Enqueue(MatchA, Updated());
        outbox.Enqueue(MatchA, Updated());
        outbox.Enqueue(MatchA, Completed());

        Assert.Single(outbox.Items);
        Assert.Empty(outbox.Revisions);

        await outbox.ProcessAsync();

        var applied = Assert.Single(_receiver.Applied);
        Assert.Equal(1, applied.Revision);
        Assert.Equal("match.completed", applied.Type);
    }

    [Fact]
    public async Task Later_messages_of_a_match_take_the_following_revisions()
    {
        using var outbox = Create();
        outbox.Enqueue(MatchA, Updated());
        await outbox.ProcessAsync();
        outbox.Enqueue(MatchA, Completed());
        await outbox.ProcessAsync();

        Assert.Equal<long>([1, 2], [.. _receiver.Applied.Select(a => a.Revision)]);
    }

    [Fact]
    public async Task A_receiver_with_a_higher_revision_makes_the_outbox_catch_up()
    {
        await new RevisionedSender(Transport(), new RevisionCounters(new Dictionary<string, long> { [MatchA] = 6 }))
            .SendAsync(MatchA, null, r => TestMessages.Bytes(TestMessages.Updated(revision: r)), default);
        using var outbox = Create();
        outbox.Enqueue(MatchA, Completed());

        await outbox.ProcessAsync();

        Assert.Equal(8, _receiver.Find("acc", MatchA)!.Revision);
        Assert.Equal(8, _store.Saved.Revisions[MatchA]);
        Assert.Empty(outbox.Items);
    }

    // --- No answer ---

    [Fact]
    public async Task Without_an_answer_the_same_message_is_sent_again_after_a_pause()
    {
        using var outbox = Create();
        _receiver.Inject(Fault.LoseResponse());
        outbox.Enqueue(MatchA, Completed());

        await outbox.ProcessAsync();
        var item = Assert.Single(outbox.Items);
        Assert.Equal(1, item.Revision);
        Assert.Equal(1, item.Attempts);
        Assert.InRange(item.NextAttemptAt!.Value - _clock.Now, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(1.1));
        Assert.Equal(OutboxEventKind.Retrying, _events[0].Kind);

        Assert.Equal(0, await outbox.ProcessAsync());
        _clock.Advance(TimeSpan.FromSeconds(1.2));
        Assert.Equal(1, await outbox.ProcessAsync());

        Assert.Empty(outbox.Items);
        Assert.Single(_receiver.Applied);
        Assert.Equal(OutboxEventKind.Delivered, _events[^1].Kind);
        Assert.True(_events[^1].Result.Ack!.Stale);
    }

    [Fact]
    public async Task The_pause_doubles_up_to_about_a_minute()
    {
        var scripted = new ScriptedSender((_, _) => Task.FromResult(SendResult.NoAnswer("down")));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Completed());
        var waits = new List<double>();

        for (var i = 0; i < 10; i++)
        {
            await outbox.ProcessAsync();
            var due = outbox.Items[0].NextAttemptAt!.Value;
            waits.Add((due - _clock.Now).TotalSeconds);
            _clock.Now = due;
        }

        double[] bases = [1, 2, 4, 8, 16, 32, 60, 60, 60, 60];
        for (var i = 0; i < bases.Length; i++)
        {
            Assert.InRange(waits[i], bases[i] * 0.9, bases[i] * 1.1);
        }

        Assert.Equal(10, scripted.Sent.Count);
        Assert.All(scripted.Sent, bytes => Assert.Equal(scripted.Sent[0], bytes));
    }

    [Fact]
    public void The_backoff_is_one_two_four_seconds_and_so_on_with_jitter_of_ten_percent()
    {
        Assert.Equal(TimeSpan.FromSeconds(0.9), Outbox.Backoff(1, 0));
        Assert.Equal(TimeSpan.FromSeconds(1.1), Outbox.Backoff(1, 1));
        Assert.Equal(TimeSpan.FromSeconds(4), Outbox.Backoff(3, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(60), Outbox.Backoff(7, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(60), Outbox.Backoff(200, 0.5));
    }

    [Fact]
    public async Task A_newer_message_replaces_the_unanswered_one_and_starts_afresh()
    {
        var scripted = new ScriptedSender((bytes, n) => Task.FromResult(n == 1 ? SendResult.NoAnswer("down") : SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes)))));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());
        await outbox.ProcessAsync();

        outbox.Enqueue(MatchA, Completed());
        var item = Assert.Single(outbox.Items);
        Assert.Null(item.Revision);
        Assert.Equal(0, item.Attempts);
        Assert.Null(item.NextAttemptAt);
        await outbox.ProcessAsync();

        Assert.Equal<long>([1, 2], [.. scripted.Sent.Select(RevisionOf)]);
        Assert.Empty(outbox.Items);
    }

    [Fact]
    public async Task A_message_replaced_while_it_is_on_its_way_ignores_the_old_answer()
    {
        Outbox? outbox = null;
        var scripted = new ScriptedSender((bytes, n) =>
        {
            if (n == 1)
            {
                outbox!.Enqueue(MatchA, Completed());
            }

            return Task.FromResult(SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes))));
        });
        outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());

        await outbox.ProcessAsync();

        // The answer to the first message is dropped; the newer one is still waiting and has no revision yet.
        var item = Assert.Single(outbox.Items);
        Assert.Null(item.Revision);
        Assert.Empty(_events);

        await outbox.ProcessAsync();

        Assert.Equal<long>([1, 2], [.. scripted.Sent.Select(RevisionOf)]);
        Assert.Empty(outbox.Items);
        outbox.Dispose();
    }

    // --- Rate limiting ---

    [Fact]
    public async Task After_rate_limited_nothing_is_sent_until_the_wait_is_over_then_the_same_message_goes_out()
    {
        var scripted = new ScriptedSender((bytes, n) => Task.FromResult(n == 1
            ? SendResult.Rejected(new RejectDto(OdmpErrorCodes.RateLimited, "slow", 30), 429)
            : SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes)))));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());
        outbox.Enqueue(MatchB, Updated(MatchB));

        await outbox.ProcessAsync();
        Assert.Single(scripted.Sent);
        Assert.Equal(OutboxEventKind.RateLimited, _events[0].Kind);
        Assert.Equal(_clock.Now.AddSeconds(30), outbox.NextDue);

        _clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(0, await outbox.ProcessAsync());
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, await outbox.ProcessAsync());

        Assert.Equal(scripted.Sent[0], scripted.Sent[1]);
        Assert.Empty(outbox.Items);
    }

    [Fact]
    public async Task Rate_limited_without_a_wait_uses_the_default_wait()
    {
        var scripted = new ScriptedSender((_, _) => Task.FromResult(SendResult.Rejected(new RejectDto(OdmpErrorCodes.RateLimited, "slow"), 429)));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());

        await outbox.ProcessAsync();

        Assert.Equal(_clock.Now + Outbox.DefaultRateLimitWait, outbox.NextDue);
        Assert.Equal(0, outbox.Items[0].Attempts);
    }

    // --- Other answers wait for a decision ---

    [Fact]
    public async Task A_reject_blocks_the_entry_until_it_is_released_or_discarded()
    {
        var scripted = new ScriptedSender((bytes, n) => Task.FromResult(n == 1
            ? SendResult.Rejected(new RejectDto(OdmpErrorCodes.UnknownFixture, "no such fixture"), 200)
            : SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes)))));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());

        await outbox.ProcessAsync();
        var item = Assert.Single(outbox.Items);
        Assert.True(item.Blocked);
        Assert.Equal(OdmpErrorCodes.UnknownFixture, item.LastError);
        Assert.Equal(OutboxEventKind.Blocked, _events[0].Kind);
        Assert.Null(outbox.NextDue);

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, await outbox.ProcessAsync());

        Assert.True(outbox.Release(MatchA));
        Assert.False(outbox.Release(MatchA));
        Assert.Equal(1, await outbox.ProcessAsync());
        Assert.Equal(scripted.Sent[0], scripted.Sent[1]);
        Assert.Empty(outbox.Items);
    }

    [Fact]
    public async Task A_setup_fault_blocks_too_and_discard_removes_the_entry()
    {
        var scripted = new ScriptedSender((_, _) => Task.FromResult(SendResult.SetupFault(404, "HTTP 404")));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());
        outbox.Enqueue(MatchB, Updated(MatchB));

        await outbox.ProcessAsync();

        Assert.All(outbox.Items, i => Assert.True(i.Blocked));
        Assert.Equal(2, outbox.ReleaseAll());
        Assert.True(outbox.Discard(MatchA));
        Assert.False(outbox.Discard(MatchA));
        Assert.Equal(MatchB, Assert.Single(outbox.Items).MatchId);
    }

    [Fact]
    public async Task A_new_message_of_a_blocked_match_is_tried_normally()
    {
        var scripted = new ScriptedSender((bytes, n) => Task.FromResult(n == 1
            ? SendResult.Rejected(new RejectDto(OdmpErrorCodes.InvalidMessage, "bad"), 200)
            : SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes)))));
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());
        await outbox.ProcessAsync();

        outbox.Enqueue(MatchA, Completed());
        await outbox.ProcessAsync();

        Assert.Empty(outbox.Items);
        Assert.Equal(2, scripted.Sent.Count);
    }

    // --- Persistence ---

    [Fact]
    public async Task A_revision_is_saved_before_the_message_is_sent()
    {
        var seenInStore = new List<long?>();
        var scripted = new ScriptedSender((_, _) =>
        {
            seenInStore.Add(_store.Saved.Entries.Single().Sent?.Revision);
            return Task.FromResult(SendResult.NoAnswer("crash"));
        });
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());

        await outbox.ProcessAsync();

        Assert.Equal<long?>([1], seenInStore);
        Assert.Equal(1, _store.Saved.Revisions[MatchA]);
    }

    [Fact]
    public async Task After_a_restart_unsent_and_unanswered_messages_are_still_there_and_go_out_unchanged()
    {
        // The first run: A is sent, the answer is lost; B is queued but never tried.
        var firstSender = new ScriptedSender((_, _) => Task.FromResult(SendResult.NoAnswer("down")));
        var first = Create(firstSender);
        first.Enqueue(MatchA, Updated());
        await first.ProcessAsync();
        first.Enqueue(MatchB, Updated(MatchB));
        first.Dispose();
        var sentBytes = firstSender.Sent[0];

        // The restart.
        _events.Clear();
        using var second = Create();
        Assert.Equal<string>([MatchA, MatchB], [.. second.Items.Select(i => i.MatchId)]);
        Assert.Equal(1, second.Items[0].Revision);
        Assert.Null(second.Items[1].Revision);
        Assert.Equal(1, second.Revisions[MatchA]);

        _clock.Advance(TimeSpan.FromMinutes(2));
        await second.ProcessAsync();

        Assert.Empty(second.Items);
        Assert.Equal(sentBytes, TestMessages.Bytes(TestMessages.Updated(revision: 1)));
        Assert.Equal(1, _receiver.Find("acc", MatchA)!.Revision);
        Assert.Equal(1, _receiver.Find("acc", MatchB)!.Revision);
    }

    [Fact]
    public async Task After_a_restart_the_counters_continue_where_they_stopped()
    {
        var first = Create();
        first.Enqueue(MatchA, Updated());
        await first.ProcessAsync();
        first.Dispose();

        using var second = Create();
        second.Enqueue(MatchA, Completed());
        await second.ProcessAsync();

        Assert.Equal<long>([1, 2], [.. _receiver.Applied.Select(a => a.Revision)]);
    }

    [Fact]
    public async Task A_blocked_entry_stays_blocked_after_a_restart()
    {
        var scripted = new ScriptedSender((_, _) => Task.FromResult(SendResult.Rejected(new RejectDto(OdmpErrorCodes.FixtureTaken, "taken"), 200)));
        var first = Create(scripted);
        first.Enqueue(MatchA, Updated());
        await first.ProcessAsync();
        first.Dispose();

        using var second = Create(scripted);

        Assert.True(second.Items[0].Blocked);
        Assert.Equal(1, second.Items[0].Revision);
        Assert.Equal(OdmpErrorCodes.FixtureTaken, second.Items[0].LastError);
    }

    // --- Time of the next attempt ---

    [Fact]
    public async Task NextDue_is_now_for_a_fresh_entry_and_the_pause_end_for_a_waiting_one()
    {
        var scripted = new ScriptedSender((_, _) => Task.FromResult(SendResult.NoAnswer("down")));
        using var outbox = Create(scripted);
        Assert.Null(outbox.NextDue);

        outbox.Enqueue(MatchA, Updated());
        Assert.Equal(_clock.Now, outbox.NextDue);

        await outbox.ProcessAsync();
        Assert.Equal(outbox.Items[0].NextAttemptAt, outbox.NextDue);
    }

    // --- Concurrency ---

    [Fact]
    public async Task Concurrent_runs_do_not_send_a_message_twice()
    {
        var release = new TaskCompletionSource();
        var scripted = new ScriptedSender(async (bytes, _) =>
        {
            await release.Task;
            return SendResult.Acknowledged(new AckDto(false, RevisionOf(bytes)));
        });
        using var outbox = Create(scripted);
        outbox.Enqueue(MatchA, Updated());

        var one = outbox.ProcessAsync();
        var two = outbox.ProcessAsync();
        release.SetResult();
        var sent = await Task.WhenAll(one, two);

        Assert.Single(scripted.Sent);
        Assert.Equal(1, sent.Sum());
    }

    [Fact]
    public async Task A_deletion_goes_through_the_outbox_like_any_message()
    {
        using var outbox = Create();
        outbox.Enqueue(MatchA, Completed());
        await outbox.ProcessAsync();

        outbox.Enqueue(MatchA, TestMessages.Bytes(TestMessages.Deleted(1)));
        await outbox.ProcessAsync();

        Assert.Equal(2, _receiver.Find("acc", MatchA)!.Revision);
        Assert.True(_receiver.Find("acc", MatchA)!.Withdrawn);
    }
}

internal sealed class MemoryOutboxStore : IOutboxStore
{
    public OutboxSnapshot Saved { get; private set; } = OutboxSnapshot.Empty;

    public OutboxSnapshot Load() => Saved;

    public void Save(OutboxSnapshot snapshot) => Saved = snapshot;
}
