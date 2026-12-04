using System.Net;
using System.Text;
using System.Text.Json;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Sync;
using OdmpScore.TestKit;

namespace OdmpScore.Storage.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private StoragePaths Paths => new(_dir);

    private HistoryStore History() => new(Paths);

    private static Guid IdOf(int n) => Guid.Parse($"6f1d2c9a-3b7e-4a4c-9e21-{n:D12}");

    private static string Picture(MatchSession session) => JsonSerializer.Serialize(session.Snapshot);

    // A match that is over: 101, first to 1 leg; side `winner` checks out.
    private MatchSession Finished(int n, int winner = 0, int minutes = 0)
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            true,
            _clock,
            new FixedId(IdOf(n))).Value!;
        session.Start(winner);
        session.EnterScore(60);
        session.EnterScore(45);
        _clock.Advance(TimeSpan.FromMinutes(minutes == 0 ? 10 : minutes));
        session.CheckoutRemaining(2);
        return session;
    }

    private string[] Files() => Directory.Exists(Paths.HistoryDirectory)
        ? [.. Directory.GetFiles(Paths.HistoryDirectory, "*.json").Select(Path.GetFileName).Order(StringComparer.Ordinal)!]
        : [];

    // --- Adding and listing ---

    [Fact]
    public void A_finished_match_is_filed_and_listed_with_what_a_list_shows()
    {
        var session = Finished(1);

        var added = History().Add(session, new MatchMetadata(Event: "League"));

        Assert.True(added.Result.IsSaved);
        Assert.Empty(added.Pruned);
        var entry = Assert.Single(History().List());
        Assert.Equal(IdOf(1), entry.MatchId);
        Assert.Equal(session.Snapshot.PlayedAt, entry.PlayedAt);
        Assert.Equal(session.Snapshot.EndedAt, entry.EndedAt);
        Assert.Equal<string>(["Jane Doe", "John Smith"], entry.Sides);
        Assert.Equal("won", entry.Outcome);
        Assert.Equal(0, entry.WinnerSide);
        Assert.Equal<int>([1, 0], entry.Legs);
    }

    [Fact]
    public void History_entry_keeps_the_player_ids()
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Human("Jane Doe", null, "p-1").Value!, Side.Team("John Smith", "Lena Test", null, "p-2", "p-3").Value!],
            true,
            _clock,
            new FixedId(IdOf(1)),
            recordThrowers: true).Value!;
        session.Start(0);
        session.ChooseThrowers([0, 1]);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);
        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);

        History().Add(session, new MatchMetadata());
        var loaded = History().Load(IdOf(1), _clock);

        Assert.Equal(StoreStatus.Ok, loaded.Status);
        var snapshot = loaded.Match!.Session.Snapshot;
        Assert.Equal(Picture(session), Picture(loaded.Match.Session));
        Assert.Equal("p-1", snapshot.Sides[0].Players[0].ExternalId);
        Assert.Equal("p-2", snapshot.Sides[1].Players[0].ExternalId);
        Assert.Equal("p-3", snapshot.Sides[1].Players[1].ExternalId);
        Assert.Equal("p-1", snapshot.Legs[0].Visits[0].Player!.ExternalId);
    }

    [Fact]
    public void The_file_name_sorts_by_end_time_and_ends_with_the_match_id()
    {
        var session = Finished(1);

        History().Add(session, new MatchMetadata());

        var name = Assert.Single(Files());
        Assert.EndsWith("_" + IdOf(1) + ".json", name, StringComparison.Ordinal);
        Assert.Matches(@"^\d{8}T\d{6}_", name);
        Assert.StartsWith(session.Snapshot.EndedAt!.Value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss", System.Globalization.CultureInfo.InvariantCulture), name, StringComparison.Ordinal);
    }

    [Fact]
    public void The_list_is_newest_first_by_the_end_of_the_match()
    {
        var store = History();
        var old = Finished(1, minutes: 5);
        _clock.Advance(TimeSpan.FromHours(1));
        var middle = Finished(2, minutes: 5);
        _clock.Advance(TimeSpan.FromHours(1));
        var recent = Finished(3, minutes: 5);

        store.Add(middle, new MatchMetadata());
        store.Add(recent, new MatchMetadata());
        store.Add(old, new MatchMetadata());

        Assert.Equal<Guid>([IdOf(3), IdOf(2), IdOf(1)], [.. store.List().Select(e => e.MatchId)]);
    }

    [Fact]
    public void A_draw_and_an_abandoned_match_have_no_winner()
    {
        var drawn = Finished(1);
        var rules = GameRules.FromFirstTo(2, startScore: 101).Value!;
        var open = MatchSession.Create(rules, [Side.Human("A").Value!, Side.Human("B").Value!], true, _clock, new FixedId(IdOf(2))).Value!;
        open.Start(0);
        open.EnterScore(20);
        open.EndMatch(MatchOutcome.Abandoned);
        var store = History();

        store.Add(drawn, new MatchMetadata());
        store.Add(open, new MatchMetadata());

        var abandoned = store.List().Single(e => e.MatchId == IdOf(2));
        Assert.Equal("abandoned", abandoned.Outcome);
        Assert.Null(abandoned.WinnerSide);
    }

    [Fact]
    public void A_match_that_is_not_over_does_not_go_into_the_history()
    {
        var running = MatchSession.Create(GameRules.FromFirstTo(1).Value!, [Side.Human("A").Value!, Side.Human("B").Value!], true, _clock, new FixedId(IdOf(1))).Value!;
        running.Start(0);

        var added = History().Add(running, new MatchMetadata());

        Assert.Equal(SaveStatus.Failed, added.Result.Status);
        Assert.Empty(Files());
    }

    [Fact]
    public void The_same_match_added_again_replaces_its_file_even_if_it_ended_at_another_time()
    {
        var store = History();
        var session = Finished(1);
        store.Add(session, new MatchMetadata());
        var first = Assert.Single(Files());

        // The end is taken back and the match ends again, later.
        session.Undo();
        _clock.Advance(TimeSpan.FromMinutes(7));
        session.CheckoutRemaining(2);
        store.Add(session, new MatchMetadata());

        var second = Assert.Single(Files());
        Assert.NotEqual(first, second);
        Assert.Equal(session.Snapshot.EndedAt, Assert.Single(store.List()).EndedAt);
    }

    [Fact]
    public void A_correction_of_a_finished_match_rewrites_the_same_file()
    {
        var store = History();
        var session = Finished(1);
        store.Add(session, new MatchMetadata());

        session.EditVisit(0, 1, 55);
        store.Add(session, new MatchMetadata());

        Assert.Single(Files());
        var restored = store.Load(IdOf(1), _clock).Match!.Session;
        Assert.Equal(55, restored.Snapshot.Legs[0].Visits[1].Score);
    }

    // --- The limit ---

    [Fact]
    public void Without_a_limit_all_matches_are_kept()
    {
        var store = History();

        for (var i = 1; i <= 12; i++)
        {
            _clock.Advance(TimeSpan.FromHours(1));
            Assert.Empty(store.Add(Finished(i), new MatchMetadata(), 0).Pruned);
        }

        Assert.Equal(12, store.Count);
        Assert.Equal(12, store.List().Count);
    }

    [Fact]
    public void With_a_limit_the_oldest_fall_away_and_are_reported()
    {
        var store = History();
        for (var i = 1; i <= 5; i++)
        {
            _clock.Advance(TimeSpan.FromHours(1));
            store.Add(Finished(i), new MatchMetadata(), 3);
        }

        Assert.Equal<Guid>([IdOf(5), IdOf(4), IdOf(3)], [.. store.List().Select(e => e.MatchId)]);
        _clock.Advance(TimeSpan.FromHours(1));
        var added = store.Add(Finished(6), new MatchMetadata(), 3);

        Assert.Equal<Guid>([IdOf(3)], added.Pruned);
        Assert.Equal(3, store.Count);
    }

    [Fact]
    public void A_smaller_limit_takes_effect_at_the_next_match()
    {
        var store = History();
        for (var i = 1; i <= 6; i++)
        {
            _clock.Advance(TimeSpan.FromHours(1));
            store.Add(Finished(i), new MatchMetadata(), 0);
        }

        _clock.Advance(TimeSpan.FromHours(1));
        var added = store.Add(Finished(7), new MatchMetadata(), 2);

        Assert.Equal<Guid>([IdOf(1), IdOf(2), IdOf(3), IdOf(4), IdOf(5)], added.Pruned);
        Assert.Equal<Guid>([IdOf(7), IdOf(6)], [.. store.List().Select(e => e.MatchId)]);
    }

    [Fact]
    public void A_match_replaced_in_the_history_does_not_count_twice()
    {
        var store = History();
        var a = Finished(1);
        _clock.Advance(TimeSpan.FromHours(1));
        var b = Finished(2);
        store.Add(a, new MatchMetadata(), 2);
        store.Add(b, new MatchMetadata(), 2);

        Assert.Equal(EntryStatus.Accepted, a.EditVisit(0, 1, 50).Status);
        var added = store.Add(a, new MatchMetadata(), 2);

        Assert.Empty(added.Pruned);
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public void The_match_just_added_is_never_dropped_even_if_it_is_the_oldest()
    {
        var store = History();
        var newer = Finished(1);
        _clock.Advance(TimeSpan.FromHours(5));
        store.Add(Finished(2, minutes: 5), new MatchMetadata(), 1);
        store.Add(newer, new MatchMetadata(), 1);

        Assert.Equal(IdOf(1), Assert.Single(store.List()).MatchId);
    }

    [Fact]
    public void A_file_of_a_newer_version_is_neither_dropped_nor_read()
    {
        var store = History();
        Directory.CreateDirectory(Paths.HistoryDirectory);
        const string newer = "{ \"schema_version\": 9, \"match\": {} }";
        var newerPath = Path.Combine(Paths.HistoryDirectory, "20200101T000000_" + IdOf(99) + ".json");
        File.WriteAllText(newerPath, newer);
        _clock.Advance(TimeSpan.FromHours(1));
        store.Add(Finished(1), new MatchMetadata(), 0);
        _clock.Advance(TimeSpan.FromHours(1));

        var added = store.Add(Finished(2), new MatchMetadata(), 1);

        Assert.Equal<Guid>([IdOf(1)], added.Pruned);
        Assert.Equal(newer, File.ReadAllText(newerPath));
        Assert.Equal(IdOf(2), Assert.Single(store.List()).MatchId);
        Assert.Contains("left alone", Assert.Single(store.Problems), StringComparison.Ordinal);
    }

    // --- Reading back ---

    [Fact]
    public void A_match_of_the_history_is_rebuilt_exactly()
    {
        var session = Finished(1);
        var store = History();
        store.Add(session, new MatchMetadata(Event: "League", FixtureId: "fx-1"));

        var load = store.Load(IdOf(1), new ManualClock { Now = _clock.Now.AddDays(2) });

        Assert.Equal(StoreStatus.Ok, load.Status);
        Assert.Equal(Picture(session), Picture(load.Match!.Session));
        Assert.Equal("fx-1", load.Match.Metadata.FixtureId);
        Assert.Equal(session.Snapshot.EndedAt, load.Match.Session.Snapshot.EndedAt);
    }

    [Fact]
    public void An_unknown_match_is_missing()
    {
        Assert.Equal(StoreStatus.Missing, History().Load(IdOf(5), _clock).Status);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_when_listed_or_loaded()
    {
        var store = History();
        store.Add(Finished(1), new MatchMetadata());
        _clock.Advance(TimeSpan.FromHours(1));
        store.Add(Finished(2), new MatchMetadata());
        var damaged = Path.Combine(Paths.HistoryDirectory, Files().First(f => f.Contains(IdOf(1).ToString(), StringComparison.Ordinal)));
        File.WriteAllText(damaged, "{ broken");

        var list = store.List();

        Assert.Equal(IdOf(2), Assert.Single(list).MatchId);
        Assert.True(File.Exists(damaged + ".corrupt"));
        Assert.Single(store.Problems);

        store.Add(Finished(3), new MatchMetadata());
        var loaded = History().Load(IdOf(3), _clock);
        Assert.Equal(StoreStatus.Ok, loaded.Status);
    }

    [Fact]
    public void A_stored_match_that_cannot_be_played_again_is_set_aside()
    {
        var store = History();
        store.Add(Finished(1), new MatchMetadata());
        var path = Directory.GetFiles(Paths.HistoryDirectory, "*.json").Single();
        var file = new VersionedJsonFile<StoredHistoryFile>(path, 1);
        var stored = file.Load().Value!;
        file.Save(stored with { Match = stored.Match with { Journal = [stored.Match.Journal[0], stored.Match.Journal[1] with { Value = 999 }] } });

        var load = store.Load(IdOf(1), _clock);

        Assert.Equal(StoreStatus.Corrupt, load.Status);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(load.CorruptPath!));
    }

    [Fact]
    public void A_match_can_be_removed_from_the_history()
    {
        var store = History();
        store.Add(Finished(1), new MatchMetadata());

        Assert.True(store.Remove(IdOf(1)));

        Assert.Empty(Files());
        Assert.False(store.Remove(IdOf(1)));
    }

    // --- The recorder moves matches in and out ---

    private MatchSession Running(int n)
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            true,
            _clock,
            new FixedId(IdOf(n))).Value!;
        session.Start(0);
        return session;
    }

    [Fact]
    public void At_the_end_of_a_match_the_session_file_goes_and_the_match_goes_into_the_history()
    {
        var session = Running(1);
        var sessions = new SessionStore(Paths);
        using var recorder = new SessionRecorder(sessions, session, () => new MatchMetadata(), History(), () => 0);
        Assert.True(File.Exists(Paths.Session));

        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        Assert.False(File.Exists(Paths.Session));
        Assert.Equal(IdOf(1), Assert.Single(History().List()).MatchId);
        Assert.Equal(StoreStatus.Missing, sessions.Load(_clock).Status);
    }

    [Fact]
    public void Taking_back_the_end_puts_the_match_back_into_play_and_out_of_the_history()
    {
        var session = Running(1);
        using var recorder = new SessionRecorder(new SessionStore(Paths), session, () => new MatchMetadata(), History(), () => 0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        session.Undo();

        Assert.True(File.Exists(Paths.Session));
        Assert.Empty(History().List());
        Assert.Equal(MatchPhase.Running, new SessionStore(Paths).Load(_clock).Match!.Session.Snapshot.Phase);

        session.CheckoutRemaining(2);

        Assert.False(File.Exists(Paths.Session));
        Assert.Single(History().List());
    }

    [Fact]
    public void A_correction_after_the_end_updates_the_history_and_leaves_no_session_file()
    {
        var session = Running(1);
        using var recorder = new SessionRecorder(new SessionStore(Paths), session, () => new MatchMetadata(), History(), () => 0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        Assert.Equal(EntryStatus.Accepted, session.EditVisit(0, 1, 50).Status);

        Assert.False(File.Exists(Paths.Session));
        Assert.Equal(50, History().Load(IdOf(1), _clock).Match!.Session.Snapshot.Legs[0].Visits[1].Score);
        Assert.Single(Files());
    }

    [Fact]
    public void If_the_history_cannot_be_written_the_session_file_stays()
    {
        var session = Running(1);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "history"), "a file where the directory should be");
        using var recorder = new SessionRecorder(new SessionStore(Paths), session, () => new MatchMetadata(), History(), () => 0);
        var failures = new List<SaveResult>();
        recorder.SaveFailed += (_, e) => failures.Add(e.Result);

        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        Assert.True(File.Exists(Paths.Session));
        Assert.NotEmpty(failures);
        Assert.Equal(MatchPhase.Finished, new SessionStore(Paths).Load(_clock).Match!.Session.Snapshot.Phase);
    }

    [Fact]
    public void The_limit_is_read_at_every_write()
    {
        var limit = 0;
        var history = History();
        for (var n = 1; n <= 3; n++)
        {
            _clock.Advance(TimeSpan.FromHours(1));
            var session = Running(n);
            using var recorder = new SessionRecorder(new SessionStore(Paths), session, () => new MatchMetadata(), history, () => limit);
            session.EnterScore(60);
            session.EnterScore(45);
            if (n == 2)
            {
                limit = 1;
            }

            session.CheckoutRemaining(2);
        }

        Assert.Equal(IdOf(3), Assert.Single(history.List()).MatchId);
    }

    // --- Sending a match of the history again ---

    private sealed class ReceiverHandler(FakeReceiver receiver) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var response = receiver.Handle(new ReceiverRequest(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
            var message = new HttpResponseMessage((HttpStatusCode)response.Status);
            if (response.Body is not null)
            {
                message.Content = new StringContent(response.Body, Encoding.UTF8, "application/json");
            }

            return message;
        }
    }

    private sealed class NoCapStore : ICapabilitiesStore
    {
        public CachedCapabilities? Load() => null;

        public void Save(CachedCapabilities cached)
        {
        }
    }

    private (SyncOrchestrator O, Outbox Outbox, FakeReceiver Receiver, IDisposable Cleanup) Sync(FakeReceiver? receiver = null)
    {
        receiver ??= new FakeReceiver(_clock);
        receiver.AddToken("tok", "acc");
        var transport = new OdmpHttpTransport(new HttpClient(new ReceiverHandler(receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        var outbox = new Outbox(_clock, new SeededRandom(1), transport, new FileOutboxStore(Paths));
        var caps = new CapabilitiesProvider(_clock, transport, new NoCapStore());
        var o = new SyncOrchestrator(_clock, outbox, caps, new FileMatchSyncStore(Paths), () => new SourceInfo("1.0.0", "board-1"));
        return (o, outbox, receiver, new Cleanup(o, outbox, caps));
    }

    private sealed class Cleanup(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items)
            {
                item.Dispose();
            }
        }
    }

    [Fact]
    public async Task A_match_of_the_history_sent_again_is_a_correction_when_the_completion_went_out()
    {
        var (o, outbox, receiver, cleanup) = Sync();
        using var _ = cleanup;
        var session = Running(1);
        using (var recorder = new SessionRecorder(new SessionStore(Paths), session, () => new MatchMetadata(), History(), () => 0))
        {
            o.Attach(session);
            session.EnterScore(60);
            session.EnterScore(45);
            session.CheckoutRemaining(2);
            for (var i = 0; i < 5 && outbox.Items.Count > 0; i++)
            {
                await o.TickAsync();
            }
        }

        Assert.Equal("match.completed", receiver.Find("acc", IdOf(1).ToString("D"))!.LastType);

        var fromHistory = History().Load(IdOf(1), _clock).Match!;
        o.Resend(fromHistory.Session, fromHistory.Metadata);
        for (var i = 0; i < 5 && outbox.Items.Count > 0; i++)
        {
            await o.TickAsync();
        }

        var stored = receiver.Find("acc", IdOf(1).ToString("D"))!;
        Assert.Equal("match.corrected", stored.LastType);
        Assert.True(stored.Revision >= 2);
        Assert.Equal("finished", stored.Latest!.Payload.Result.Outcome == "won" ? "finished" : "other");
    }

    [Fact]
    public async Task A_match_of_the_history_that_never_went_out_is_sent_as_completed()
    {
        var session = Finished(1);
        History().Add(session, new MatchMetadata(Event: "League"));
        var (o, outbox, receiver, cleanup) = Sync();
        using var _ = cleanup;

        var fromHistory = History().Load(IdOf(1), _clock).Match!;
        o.Resend(fromHistory.Session, fromHistory.Metadata);
        for (var i = 0; i < 5 && outbox.Items.Count > 0; i++)
        {
            await o.TickAsync();
        }

        var stored = receiver.Find("acc", IdOf(1).ToString("D"))!;
        Assert.Equal("match.completed", stored.LastType);
        Assert.Equal("League", stored.Latest!.Payload.Event);
        Assert.NotNull(stored.Latest.Payload.EndedAt);
    }

    [Fact]
    public async Task Sending_again_does_not_keep_following_the_match()
    {
        var (o, outbox, receiver, cleanup) = Sync();
        using var _ = cleanup;
        var session = Finished(1);

        o.Resend(session);
        await o.TickAsync();
        Assert.Equal(EntryStatus.Accepted, session.EditVisit(0, 1, 50).Status);
        await o.TickAsync();

        Assert.Empty(outbox.Items);
        Assert.Equal(1, receiver.Find("acc", IdOf(1).ToString("D"))!.Revision);
    }
}
