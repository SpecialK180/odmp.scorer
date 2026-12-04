using System.Net;
using System.Text;
using System.Text.Json;
using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Sync;
using OdmpScore.TestKit;

namespace OdmpScore.Storage.Tests;

public sealed class CsvFileStoreTests : IDisposable
{
    private static readonly Guid Id = Guid.Parse("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private CsvSettings _settings = new(true, null);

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

    private CsvFileStore Store() => new(Paths, () => _settings);

    private static string Picture(MatchSnapshot snapshot) => JsonSerializer.Serialize(snapshot);

    private MatchSession NewMatch(Guid? id = null, GameRules? rules = null)
    {
        var session = MatchSession.Create(
            rules ?? GameRules.FromBestOf(3, startScore: 101).Value!,
            [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            true,
            _clock,
            new FixedId(id ?? Id)).Value!;
        session.Start(0);
        return session;
    }

    // One leg: side 0 checks out 41 with two darts after 60; side 1 throws 45.
    private static void PlayLeg(MatchSession session)
    {
        var starter = session.Snapshot.CurrentLeg!.StarterSide;
        var other = 1 - starter;
        session.EnterScore(60);
        session.EnterScore(45);
        _ = other;
        session.CheckoutRemaining(2);
    }

    private string[] CsvFiles() => Directory.Exists(Paths.CsvDirectory) ? [.. Directory.GetFiles(Paths.CsvDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal)!] : [];

    // --- Writing a file ---

    [Fact]
    public void A_match_is_written_to_the_default_directory_under_its_file_name_with_a_byte_order_mark()
    {
        var session = NewMatch();
        PlayLeg(session);

        var saved = Store().Save(session.Snapshot, new CsvMatchInfo(Event: "League"));

        Assert.True(saved.IsSaved);
        var name = Assert.Single(CsvFiles());
        Assert.Equal(CsvExport.FileName(session.Snapshot), name);
        var bytes = File.ReadAllBytes(Path.Combine(Paths.CsvDirectory, name));
        Assert.Equal<byte>([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.StartsWith("#META\r\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), StringComparison.Ordinal);
        Assert.Equal(Path.Combine(Paths.CsvDirectory, name), Store().PathFor(session.Snapshot));
    }

    [Fact]
    public void The_file_reads_back_to_the_same_match()
    {
        var session = NewMatch();
        PlayLeg(session);
        Store().Save(session.Snapshot, new CsvMatchInfo("League, South", "7", "fx-1", true, 4, true));

        var read = CsvFileStore.Read(Store().PathFor(session.Snapshot));

        Assert.True(read.IsSuccess, read.Error?.Message);
        Assert.Equal(Picture(session.Snapshot), Picture(read.Value!.Snapshot));
        Assert.Equal(new CsvMatchInfo("League, South", "7", "fx-1", true, 4, true), read.Value.Info);
    }

    [Fact]
    public void A_configured_directory_is_used_created_and_read_at_every_write()
    {
        var session = NewMatch();
        var first = Path.Combine(_dir, "mine", "csv one");
        var second = Path.Combine(_dir, "other");
        _settings = new CsvSettings(true, first);
        var store = Store();

        store.Save(session.Snapshot, new CsvMatchInfo());
        _settings = new CsvSettings(true, second);
        store.Save(session.Snapshot, new CsvMatchInfo());

        Assert.Single(Directory.GetFiles(first));
        Assert.Single(Directory.GetFiles(second));
        Assert.Empty(CsvFiles());
        Assert.Equal(second, store.Directory);
    }

    [Fact]
    public void A_relative_directory_is_made_absolute_and_a_blank_one_means_the_default()
    {
        _settings = new CsvSettings(true, Path.Combine(".", "relative"));
        Assert.True(Path.IsPathRooted(Store().Directory));

        _settings = new CsvSettings(true, "   ");
        Assert.Equal(Paths.CsvDirectory, Store().Directory);
    }

    [Fact]
    public void A_match_written_again_replaces_its_file_and_leaves_no_temporary_file()
    {
        var session = NewMatch();
        var store = Store();
        store.Save(session.Snapshot, new CsvMatchInfo());
        PlayLeg(session);

        store.Save(session.Snapshot, new CsvMatchInfo());

        var name = Assert.Single(CsvFiles());
        Assert.DoesNotContain(".tmp", name, StringComparison.Ordinal);
        Assert.Equal(Picture(session.Snapshot), Picture(CsvFileStore.Read(Path.Combine(Paths.CsvDirectory, name)).Value!.Snapshot));
    }

    [Fact]
    public void A_leftover_temporary_file_does_not_disturb_the_next_write()
    {
        var session = NewMatch();
        Directory.CreateDirectory(Paths.CsvDirectory);
        File.WriteAllText(Path.Combine(Paths.CsvDirectory, CsvExport.FileName(session.Snapshot) + ".tmp"), "half a fi");

        Assert.True(Store().Save(session.Snapshot, new CsvMatchInfo()).IsSaved);

        Assert.True(CsvFileStore.Read(Store().PathFor(session.Snapshot)).IsSuccess);
    }

    [Fact]
    public void Two_matches_make_two_files()
    {
        var a = NewMatch();
        _clock.Advance(TimeSpan.FromMinutes(5));
        var b = NewMatch(Guid.Parse("7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55"));

        Store().Save(a.Snapshot, new CsvMatchInfo());
        Store().Save(b.Snapshot, new CsvMatchInfo());

        Assert.Equal(2, CsvFiles().Length);
    }

    [Fact]
    public void A_directory_that_cannot_be_used_is_a_failed_save_not_an_exception()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "blocker"), "a file");
        _settings = new CsvSettings(true, Path.Combine(_dir, "blocker", "csv"));

        var saved = Store().Save(NewMatch().Snapshot, new CsvMatchInfo());

        Assert.Equal(SaveStatus.Failed, saved.Status);
        Assert.False(string.IsNullOrEmpty(saved.Detail));
    }

    [Fact]
    public void A_path_with_forbidden_characters_is_a_failed_save()
    {
        _settings = new CsvSettings(true, "bad\0name");

        Assert.Equal(SaveStatus.Failed, Store().Save(NewMatch().Snapshot, new CsvMatchInfo()).Status);
    }

    [Fact]
    public void A_manual_export_writes_to_the_chosen_file()
    {
        var session = NewMatch();
        PlayLeg(session);
        var path = Path.Combine(_dir, "export", "my match.csv");

        var saved = CsvFileStore.SaveTo(path, session.Snapshot, new CsvMatchInfo(Event: "League"));

        Assert.True(saved.IsSaved);
        Assert.Equal("League", CsvFileStore.Read(path).Value!.Info.Event);
        Assert.Equal(SaveStatus.Failed, CsvFileStore.SaveTo(Path.Combine(_dir, "export"), session.Snapshot, new CsvMatchInfo()).Status);
    }

    // --- Reading a file ---

    [Fact]
    public void Reading_a_file_that_is_missing_or_garbage_is_an_error_with_a_code()
    {
        Directory.CreateDirectory(_dir);
        var garbage = Path.Combine(_dir, "garbage.csv");
        File.WriteAllText(garbage, "this is not a match");

        Assert.Equal("csv.io", CsvFileStore.Read(Path.Combine(_dir, "nothing.csv")).Error!.Code);
        Assert.Equal("csv.format", CsvFileStore.Read(garbage).Error!.Code);
    }

    [Fact]
    public void A_file_saved_by_a_spreadsheet_with_plain_line_feeds_still_reads()
    {
        var session = NewMatch();
        PlayLeg(session);
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "edited.csv");
        File.WriteAllText(path, CsvExport.Build(session.Snapshot).Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(true));

        Assert.True(CsvFileStore.Read(path).IsSuccess);
    }

    [Fact]
    public void A_file_that_is_in_use_is_an_io_error()
    {
        var session = NewMatch();
        Store().Save(session.Snapshot, new CsvMatchInfo());
        using var held = new FileStream(Store().PathFor(session.Snapshot), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal("csv.io", CsvFileStore.Read(Store().PathFor(session.Snapshot)).Error!.Code);
    }

    // --- Auto-save ---

    private string ReadCsv(MatchSession session) => File.ReadAllText(Store().PathFor(session.Snapshot), Encoding.UTF8);

    [Fact]
    public void Nothing_is_written_until_a_leg_ends()
    {
        var session = NewMatch();
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);

        session.EnterScore(60);
        session.EnterScore(45);
        session.EnterBust();

        Assert.Empty(CsvFiles());
        Assert.Null(saver.LastResult);
    }

    [Fact]
    public void The_file_is_written_at_the_end_of_a_leg_and_again_at_the_end_of_the_match_but_not_in_between()
    {
        var session = NewMatch();
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);

        PlayLeg(session);
        var afterFirstLeg = ReadCsv(session);
        Assert.Single(CsvFiles());
        Assert.Equal(2, session.Snapshot.Legs.Count);

        // Leg 2 starts with side 1: it throws 10, side 0 60, side 1 10; nothing is written for these visits.
        session.EnterScore(10);
        session.EnterScore(60);
        session.EnterScore(10);
        Assert.Equal(afterFirstLeg, ReadCsv(session));

        session.CheckoutRemaining(2);
        var afterMatch = ReadCsv(session);

        Assert.NotEqual(afterFirstLeg, afterMatch);
        Assert.Single(CsvFiles());
        Assert.Equal(MatchPhase.Finished, session.Snapshot.Phase);
        Assert.Equal(Picture(session.Snapshot), Picture(CsvFileStore.Read(Store().PathFor(session.Snapshot)).Value!.Snapshot));
    }

    [Fact]
    public void A_correction_or_a_taken_back_end_after_the_first_write_updates_the_file()
    {
        var session = NewMatch(rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);
        PlayLeg(session);
        var finished = ReadCsv(session);

        Assert.Equal(EntryStatus.Accepted, session.EditVisit(0, 1, 50).Status);
        var corrected = ReadCsv(session);
        Assert.NotEqual(finished, corrected);
        Assert.Equal(50, CsvFileStore.Read(Store().PathFor(session.Snapshot)).Value!.Snapshot.Legs[0].Visits[1].Score);

        session.Undo();
        Assert.Equal(MatchPhase.Finished, CsvFileStore.Read(Store().PathFor(session.Snapshot)).Value!.Snapshot.Phase);
        Assert.Equal(45, CsvFileStore.Read(Store().PathFor(session.Snapshot)).Value!.Snapshot.Legs[0].Visits[1].Score);

        // The second undo takes the end back.
        session.Undo();
        Assert.Equal(MatchPhase.Running, CsvFileStore.Read(Store().PathFor(session.Snapshot)).Value!.Snapshot.Phase);
    }

    [Fact]
    public void A_correction_before_anything_was_written_does_not_create_a_file()
    {
        var session = NewMatch();
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);
        session.EnterScore(60);
        session.EnterScore(45);

        session.EditVisit(0, 0, 50);
        session.Undo();

        Assert.Empty(CsvFiles());
    }

    [Fact]
    public void Auto_save_can_be_switched_off_and_on_while_playing()
    {
        var session = NewMatch();
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);
        _settings = new CsvSettings(false, null);

        PlayLeg(session);
        Assert.Empty(CsvFiles());

        _settings = new CsvSettings(true, null);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        Assert.Single(CsvFiles());
    }

    [Fact]
    public void The_data_to_save_along_is_read_at_every_write()
    {
        var session = NewMatch();
        var info = new CsvMatchInfo(Event: "League", LastRevision: 3);
        using var saver = new CsvAutoSaver(Store(), session, () => info, () => _settings);
        PlayLeg(session);
        Assert.Contains("last_revision,3", ReadCsv(session), StringComparison.Ordinal);

        info = new CsvMatchInfo(Event: "Pokal", LastRevision: 8);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        var text = ReadCsv(session);
        Assert.Contains("last_revision,8", text, StringComparison.Ordinal);
        Assert.Contains("event,Pokal", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_write_is_reported_and_the_next_leg_end_tries_again()
    {
        var session = NewMatch();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "blocker"), "a file");
        _settings = new CsvSettings(true, Path.Combine(_dir, "blocker", "csv"));
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);
        var failures = new List<SaveResult>();
        saver.SaveFailed += (_, e) => failures.Add(e.Result);

        PlayLeg(session);

        Assert.Single(failures);
        Assert.Equal(SaveStatus.Failed, saver.LastResult!.Status);
        Assert.Equal(MatchPhase.Running, session.Snapshot.Phase);

        _settings = new CsvSettings(true, null);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);

        Assert.True(saver.LastResult.IsSaved);
        Assert.Single(CsvFiles());
        Assert.Single(failures);
    }

    [Fact]
    public void Saving_now_writes_whatever_the_setting_says()
    {
        var session = NewMatch();
        _settings = new CsvSettings(false, null);
        using var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);

        Assert.True(saver.SaveNow().IsSaved);

        Assert.Single(CsvFiles());
    }

    [Fact]
    public void A_disposed_saver_writes_no_more()
    {
        var session = NewMatch();
        var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings);
        saver.Dispose();

        PlayLeg(session);

        Assert.Empty(CsvFiles());
    }

    [Fact]
    public void A_restored_match_keeps_writing_to_the_same_file()
    {
        var session = NewMatch();
        using (var saver = new CsvAutoSaver(Store(), session, () => new CsvMatchInfo(), () => _settings))
        {
            PlayLeg(session);
        }

        var restored = MatchSession.Restore(session.Snapshot.Rules, [.. session.Snapshot.Sides], true, Id, session.Snapshot.PlayedAt, session.Journal, _clock).Value!;
        using var again = new CsvAutoSaver(Store(), restored, () => new CsvMatchInfo(), () => _settings);
        restored.EnterScore(60);
        restored.EnterScore(45);
        restored.CheckoutRemaining(2);

        Assert.Single(CsvFiles());
        Assert.Equal(Picture(restored.Snapshot), Picture(CsvFileStore.Read(Store().PathFor(restored.Snapshot)).Value!.Snapshot));
    }

    // --- Sending a match from a CSV file ---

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

    private async Task<(FakeReceiver Receiver, string Id)> SendFromFileAsync(string path, FakeReceiver? receiver = null)
    {
        receiver ??= new FakeReceiver(_clock);
        receiver.AddToken("tok", "acc");
        var transport = new OdmpHttpTransport(new HttpClient(new ReceiverHandler(receiver)), ReceiverEndpoint.Create("https://scores.example/").Value!, () => "tok", _clock);
        using var outbox = new Outbox(_clock, new SeededRandom(1), transport, new FileOutboxStore(Paths));
        using var caps = new CapabilitiesProvider(_clock, transport, new NoCapStore());
        using var orchestrator = new SyncOrchestrator(_clock, outbox, caps, new FileMatchSyncStore(Paths), () => new SourceInfo("1.0.0", "board-1"));

        var imported = CsvFileStore.Read(path);
        Assert.True(imported.IsSuccess, imported.Error?.Message);
        orchestrator.Resend(imported.Value!);
        for (var i = 0; i < 5 && outbox.Items.Count > 0; i++)
        {
            await orchestrator.TickAsync();
        }

        return (receiver, imported.Value!.Snapshot.MatchId.ToString("D"));
    }

    [Fact]
    public async Task A_saved_match_sent_from_its_file_arrives_as_completed_with_its_data_and_then_as_a_correction()
    {
        var session = NewMatch(rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        PlayLeg(session);
        Store().Save(session.Snapshot, new CsvMatchInfo("League", "12", "fx-1", true, 0, true));
        var path = Store().PathFor(session.Snapshot);

        var (receiver, id) = await SendFromFileAsync(path);
        var stored = receiver.Find("acc", id)!;

        Assert.Equal("match.completed", stored.LastType);
        Assert.Equal(1, stored.Revision);
        Assert.Equal("League", stored.Latest!.Payload.Event);
        Assert.Equal("12", stored.Latest.Payload.MatchNumber);
        Assert.Equal("fx-1", stored.Latest.Payload.FixtureId);
        Assert.True(stored.Latest.Payload.Ranked);
        Assert.Equal(session.Snapshot.EndedAt, stored.Latest.Payload.EndedAt);
        Assert.Equal("visits", stored.Latest.Payload.DetailLevel);
        Assert.Equal(3, stored.Latest.Payload.Legs![0].Visits!.Count);

        var again = await SendFromFileAsync(path, receiver);

        var second = again.Receiver.Find("acc", id)!;
        Assert.Equal("match.corrected", second.LastType);
        Assert.Equal(2, second.Revision);
    }

    [Fact]
    public async Task The_message_made_from_a_file_equals_the_one_made_from_the_session()
    {
        var session = NewMatch(rules: GameRules.FromFirstTo(1, startScore: 101).Value!);
        PlayLeg(session);
        var info = new CsvMatchInfo("League", null, null, false);
        Store().Save(session.Snapshot, info);

        var (receiver, id) = await SendFromFileAsync(Store().PathFor(session.Snapshot));

        var direct = OdmpMapper.MapMatch(session.Snapshot, MatchDetail.Visits, new MatchMetadata("League", null, null, false), 1, _clock.Now, new SourceInfo("1.0.0", "board-1"), OdmpTypes.MatchCompleted);
        Assert.Equal(OdmpJson.Serialize(direct.Payload), OdmpJson.Serialize(receiver.Find("acc", id)!.Latest!.Payload));
    }

    [Fact]
    public async Task A_file_with_a_match_that_is_not_over_goes_out_as_an_update()
    {
        var session = NewMatch();
        session.EnterScore(60);
        CsvFileStore.SaveTo(Path.Combine(_dir, "running.csv"), session.Snapshot, new CsvMatchInfo());

        var (receiver, id) = await SendFromFileAsync(Path.Combine(_dir, "running.csv"));

        Assert.Equal("match.updated", receiver.Find("acc", id)!.LastType);
    }
}
