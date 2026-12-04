using System.Net;
using System.Text;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Sync;
using OdmpScore.TestKit;

namespace OdmpScore.Storage.Tests;

/// <summary>The whole chain after a crash: the match and the outbox come back from disk and the receiver ends up with the newest state.</summary>
public sealed class RestartTests : IDisposable
{
    private static readonly Guid Id = Guid.Parse("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<IDisposable> _disposables = [];

    public RestartTests()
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

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private sealed class ReceiverHandler(FakeReceiver receiver) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var response = receiver.Handle(new ReceiverRequest(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
            if (response.Lost)
            {
                throw new HttpRequestException("lost");
            }

            var message = new HttpResponseMessage((HttpStatusCode)response.Status);
            if (response.Body is not null)
            {
                message.Content = new StringContent(response.Body, Encoding.UTF8, "application/json");
            }

            return message;
        }
    }

    /// <summary>One run of the program: everything built from the files in the directory.</summary>
    private sealed class Run : IDisposable
    {
        public required SyncOrchestrator Orchestrator { get; init; }

        public required Outbox Outbox { get; init; }

        public required MatchSession Session { get; init; }

        public required SessionRecorder Recorder { get; init; }

        public required List<IDisposable> Owned { get; init; }

        public void Dispose()
        {
            foreach (var d in Owned)
            {
                d.Dispose();
            }
        }
    }

    private static bool Post(ReceiverRequest request) => request.Method == "POST";

    private Run Start(MatchSession? fresh = null)
    {
        var paths = new StoragePaths(_dir);
        var transport = new OdmpHttpTransport(new HttpClient(new ReceiverHandler(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        var outbox = new Outbox(_clock, new SeededRandom(1), transport, new FileOutboxStore(paths));
        var caps = new CapabilitiesProvider(_clock, transport, new CapStore());
        var orchestrator = new SyncOrchestrator(_clock, outbox, caps, new FileMatchSyncStore(paths), () => new SourceInfo("1.0.0", "board-1"));

        var sessions = new SessionStore(paths);
        MatchSession session;
        MatchMetadata metadata;
        if (fresh is not null)
        {
            session = fresh;
            metadata = new MatchMetadata(Event: "League");
        }
        else
        {
            var load = sessions.Load(_clock);
            Assert.Equal(StoreStatus.Ok, load.Status);
            session = load.Match!.Session;
            metadata = load.Match.Metadata;
        }

        var recorder = new SessionRecorder(sessions, session, () => metadata);
        orchestrator.Attach(session, metadata);
        var run = new Run { Orchestrator = orchestrator, Outbox = outbox, Session = session, Recorder = recorder, Owned = [recorder, orchestrator, outbox, caps] };
        _disposables.Add(run);
        return run;
    }

    private sealed class CapStore : ICapabilitiesStore
    {
        public CachedCapabilities? Load() => null;

        public void Save(CachedCapabilities cached)
        {
        }
    }

    private MatchSession NewMatch() =>
        MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            true,
            _clock,
            new FixedId(Id)).Value!;

    private async Task DrainAsync(Run run)
    {
        for (var i = 0; i < 300 && run.Outbox.Items.Count > 0; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            await run.Orchestrator.TickAsync();
        }
    }

    private StoredMatch ReceiverMatch() => _receiver.Find("acc", Id.ToString("D"))!;

    [Fact]
    public async Task After_a_crash_while_offline_the_match_and_the_queue_come_back_and_the_newest_state_is_delivered()
    {
        _receiver.Inject(Fault.LoseRequest(), 1000, Post);
        var first = Start(NewMatch());
        first.Session.Start(0);
        first.Session.EnterScore(60);
        await first.Orchestrator.TickAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        first.Session.EnterScore(45);
        await first.Orchestrator.TickAsync();
        Assert.Null(_receiver.Find("acc", Id.ToString("D")));
        var journalBefore = first.Session.Journal;

        // The crash: nothing is closed properly, everything is built again from the files.
        var second = Start();

        Assert.Equal(journalBefore, second.Session.Journal);
        Assert.Equal(2, second.Session.Snapshot.Legs[0].Visits.Count);
        Assert.Single(second.Outbox.Items);

        // The receiver is reachable again.
        var healthy = new FakeReceiver(_clock);
        healthy.AddToken("tok", "acc");
        var third = StartAgainst(healthy);
        third.Session.EnterScore(30);
        await DrainAsync(third);

        var stored = healthy.Find("acc", Id.ToString("D"))!;
        Assert.Equal(3, stored.Latest!.Payload.Legs![0].Visits!.Count);
        Assert.Equal(Id.ToString("D"), stored.Latest.Payload.MatchId);
        Assert.Equal("League", stored.Latest.Payload.Event);
        Assert.Empty(third.Outbox.Items);
    }

    private Run StartAgainst(FakeReceiver receiver)
    {
        var paths = new StoragePaths(_dir);
        var transport = new OdmpHttpTransport(new HttpClient(new ReceiverHandler(receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        var outbox = new Outbox(_clock, new SeededRandom(1), transport, new FileOutboxStore(paths));
        var caps = new CapabilitiesProvider(_clock, transport, new CapStore());
        var orchestrator = new SyncOrchestrator(_clock, outbox, caps, new FileMatchSyncStore(paths), () => new SourceInfo("1.0.0", "board-1"));
        var sessions = new SessionStore(paths);
        var load = sessions.Load(_clock);
        Assert.Equal(StoreStatus.Ok, load.Status);
        var recorder = new SessionRecorder(sessions, load.Match!.Session, () => load.Match.Metadata);
        orchestrator.Attach(load.Match.Session, load.Match.Metadata);
        var run = new Run { Orchestrator = orchestrator, Outbox = outbox, Session = load.Match.Session, Recorder = recorder, Owned = [recorder, orchestrator, outbox, caps] };
        _disposables.Add(run);
        return run;
    }

    [Fact]
    public async Task A_message_whose_answer_was_lost_before_the_crash_never_has_its_revision_used_twice()
    {
        _receiver.Inject(Fault.LoseResponse(), 1, Post);
        var first = Start(NewMatch());
        first.Session.Start(0);
        await first.Orchestrator.TickAsync();
        var appliedBefore = _receiver.Applied.Select(a => a.Revision).ToList();
        Assert.NotEmpty(appliedBefore);

        var second = Start();
        second.Session.EnterScore(60);
        await DrainAsync(second);

        var revisions = _receiver.Applied.Select(a => a.Revision).ToList();
        Assert.Equal(revisions.Order().Distinct().ToList(), revisions);
        Assert.True(revisions[^1] > appliedBefore[^1]);
        Assert.Single(ReceiverMatch().Latest!.Payload.Legs![0].Visits!);
    }

    [Fact]
    public async Task A_completed_match_that_was_sent_before_the_crash_is_corrected_not_completed_again()
    {
        var first = Start(NewMatch());
        first.Session.Start(0);
        first.Session.EnterScore(60);
        first.Session.EnterScore(45);
        first.Session.CheckoutRemaining(2);
        await DrainAsync(first);
        Assert.Equal("match.completed", ReceiverMatch().LastType);

        var second = Start();
        second.Session.Undo();
        second.Session.CheckoutRemaining(2);
        await DrainAsync(second);

        Assert.Equal("match.corrected", ReceiverMatch().LastType);
        Assert.Equal(MatchPhase.Finished, second.Session.Snapshot.Phase);
    }

    [Fact]
    public async Task The_blocked_state_of_a_message_survives_the_crash()
    {
        _receiver.AddFixture("fx-known");
        var session = NewMatch();
        var paths = new StoragePaths(_dir);
        var transport = new OdmpHttpTransport(new HttpClient(new ReceiverHandler(_receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        var outbox = new Outbox(_clock, new SeededRandom(1), transport, new FileOutboxStore(paths));
        var caps = new CapabilitiesProvider(_clock, transport, new CapStore());
        var orchestrator = new SyncOrchestrator(_clock, outbox, caps, new FileMatchSyncStore(paths), () => new SourceInfo("1.0.0", "board-1"));
        using var recorder = new SessionRecorder(new SessionStore(paths), session, () => new MatchMetadata(FixtureId: "fx-gone"));
        orchestrator.Attach(session, new MatchMetadata(FixtureId: "fx-gone"));
        await orchestrator.TickAsync();
        Assert.Equal(OdmpErrorCodes.UnknownFixture, orchestrator.Policy.WaitingFor(Id.ToString("D")));
        orchestrator.Dispose();
        outbox.Dispose();
        caps.Dispose();

        var reloaded = new FileOutboxStore(paths).Load();

        var item = Assert.Single(reloaded.Entries);
        Assert.True(item.Blocked);
        Assert.Equal(OdmpErrorCodes.UnknownFixture, item.LastError);
        Assert.Equal(1, item.Sent!.Revision);
        Assert.Equal(1, reloaded.Revisions[Id.ToString("D")]);
    }
}
