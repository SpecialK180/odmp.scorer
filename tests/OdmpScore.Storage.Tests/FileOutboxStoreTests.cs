using System.Text;
using OdmpScore.Sync;

namespace OdmpScore.Storage.Tests;

public sealed class FileOutboxStoreTests : IDisposable
{
    private static readonly byte[] Template = Encoding.UTF8.GetBytes("{\"payload\":{\"match_id\":\"MATCH\",\"revision\":1,\"event\":\"Süd – 😀\"}}");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private StoragePaths Paths => new(_dir);

    private string OutboxDir => Paths.OutboxDirectory;

    private FileOutboxStore Store() => new(Paths);

    private static byte[] Message(string id, long revision = 1) =>
        Encoding.UTF8.GetBytes($"{{\"payload\":{{\"match_id\":\"{id}\",\"revision\":{revision},\"event\":\"Süd – 😀\"}}}}");

    private static OutboxEntryData Entry(string id, SentMessage? sent = null, int attempts = 0, DateTimeOffset? next = null, bool blocked = false, string? error = null) =>
        new(id, Message(id), sent, attempts, next, blocked, error);

    private static OutboxSnapshot Snapshot(params OutboxEntryData[] entries) =>
        new(entries, entries.Where(e => e.Sent is not null).ToDictionary(e => e.MatchId, e => e.Sent!.Revision));

    private const string A = "6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";
    private const string B = "7a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";
    private const string C = "8a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55";

    [Fact]
    public void Without_a_directory_the_outbox_is_empty()
    {
        var snapshot = Store().Load();

        Assert.Empty(snapshot.Entries);
        Assert.Empty(snapshot.Revisions);
        Assert.Empty(Store().Problems);
    }

    [Fact]
    public void Entries_and_counters_survive_a_round_trip_exactly()
    {
        var when = new DateTimeOffset(2026, 11, 13, 9, 15, 30, TimeSpan.FromHours(1));
        var sent = new SentMessage(4, Message(A, 4));
        var store = Store();
        store.Save(new OutboxSnapshot(
            [Entry(A, sent, 3, when, false, "down"), Entry(B, null, 0, null, true, "fixture_taken")],
            new Dictionary<string, long> { [A] = 4, [B] = 2, ["old-match"] = 9 }));

        var snapshot = Store().Load();

        Assert.Equal<string>([A, B], [.. snapshot.Entries.Select(e => e.MatchId)]);
        var first = snapshot.Entries[0];
        Assert.Equal(Message(A), first.Template);
        Assert.Equal(4, first.Sent!.Revision);
        Assert.Equal(Message(A, 4), first.Sent.Bytes);
        Assert.Equal(3, first.Attempts);
        Assert.Equal(when, first.NextAttemptAt);
        Assert.False(first.Blocked);
        Assert.Equal("down", first.LastError);
        Assert.True(snapshot.Entries[1].Blocked);
        Assert.Null(snapshot.Entries[1].Sent);
        Assert.Equal(4, snapshot.Revisions[A]);
        Assert.Equal(2, snapshot.Revisions[B]);
        Assert.Equal(9, snapshot.Revisions["old-match"]);
    }

    [Fact]
    public void Each_waiting_message_has_its_own_file_and_a_removed_one_loses_it()
    {
        var store = Store();
        store.Save(Snapshot(Entry(A), Entry(B)));

        Assert.Equal<string>([A + ".json", B + ".json", "revisions.json"], [.. Directory.GetFiles(OutboxDir).Select(Path.GetFileName).Order()!]);

        store.Save(Snapshot(Entry(B)));

        Assert.Equal<string>([B + ".json", "revisions.json"], [.. Directory.GetFiles(OutboxDir).Select(Path.GetFileName).Order()!]);
        Assert.Equal(B, Assert.Single(Store().Load().Entries).MatchId);
    }

    [Fact]
    public void The_order_is_kept_when_an_entry_is_replaced_and_new_ones_come_last()
    {
        var store = Store();
        store.Save(Snapshot(Entry(A), Entry(B)));
        store.Save(Snapshot(Entry(A, attempts: 2), Entry(B), Entry(C)));

        Assert.Equal<string>([A, B, C], [.. Store().Load().Entries.Select(e => e.MatchId)]);

        // After a restart the next new entry still comes last.
        var again = Store();
        var loaded = again.Load();
        again.Save(new OutboxSnapshot([.. loaded.Entries, Entry("9a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")], loaded.Revisions));
        Assert.Equal("9a1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55", Store().Load().Entries[^1].MatchId);
    }

    [Fact]
    public void An_unchanged_entry_is_not_written_again()
    {
        var store = Store();
        store.Save(Snapshot(Entry(A), Entry(B)));
        var path = Path.Combine(OutboxDir, A + ".json");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, old);

        store.Save(Snapshot(Entry(A), Entry(B, attempts: 1)));

        Assert.Equal(old, File.GetLastWriteTimeUtc(path));
        Assert.Equal(1, Store().Load().Entries[1].Attempts);
    }

    [Fact]
    public void A_revision_in_a_message_file_counts_even_if_the_counters_file_is_behind()
    {
        var store = Store();
        store.Save(Snapshot(Entry(A, new SentMessage(5, Message(A, 5)))));
        File.Delete(Path.Combine(OutboxDir, "revisions.json"));

        var snapshot = Store().Load();

        Assert.Equal(5, snapshot.Revisions[A]);
    }

    [Fact]
    public void A_counter_that_is_ahead_of_the_message_file_stays()
    {
        var store = Store();
        store.Save(new OutboxSnapshot([Entry(A, new SentMessage(2, Message(A, 2)))], new Dictionary<string, long> { [A] = 7 }));

        Assert.Equal(7, Store().Load().Revisions[A]);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_others_are_read()
    {
        Store().Save(Snapshot(Entry(A), Entry(B)));
        File.WriteAllText(Path.Combine(OutboxDir, A + ".json"), "{ broken");
        var store = Store();

        var snapshot = store.Load();

        Assert.Equal(B, Assert.Single(snapshot.Entries).MatchId);
        Assert.True(File.Exists(Path.Combine(OutboxDir, A + ".json.corrupt")));
        Assert.Contains(A, Assert.Single(store.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_in_the_file_of_another_match_is_set_aside()
    {
        Store().Save(Snapshot(Entry(A), Entry(B)));
        File.Copy(Path.Combine(OutboxDir, B + ".json"), Path.Combine(OutboxDir, A + ".json"), true);
        var store = Store();

        var snapshot = store.Load();

        Assert.Equal(B, Assert.Single(snapshot.Entries).MatchId);
        Assert.NotEmpty(store.Problems);
        Assert.True(File.Exists(Path.Combine(OutboxDir, A + ".json.corrupt")));
    }

    [Fact]
    public void A_file_of_a_newer_version_is_left_alone_even_when_the_entry_goes_away()
    {
        Store().Save(Snapshot(Entry(A), Entry(B)));
        const string newer = "{ \"schema_version\": 9, \"match_id\": \"x\", \"template\": \"?\" }";
        File.WriteAllText(Path.Combine(OutboxDir, A + ".json"), newer);
        var store = Store();

        var snapshot = store.Load();
        store.Save(Snapshot(Entry(B)));
        store.Save(Snapshot(Entry(A), Entry(B)));
        store.Save(Snapshot());

        Assert.Equal(B, Assert.Single(snapshot.Entries).MatchId);
        Assert.Equal(newer, File.ReadAllText(Path.Combine(OutboxDir, A + ".json")));
        Assert.Contains("left alone", Assert.Single(store.Problems), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(OutboxDir, B + ".json")));
    }

    [Fact]
    public void A_match_id_from_outside_never_chooses_a_path()
    {
        var store = Store();
        var evil = "../../evil";
        store.Save(new OutboxSnapshot([new OutboxEntryData(evil, Encoding.UTF8.GetBytes($"{{\"payload\":{{\"match_id\":\"{evil}\"}}}}"), null, 0, null, false, null)], new Dictionary<string, long>()));

        var files = Directory.GetFiles(OutboxDir).Select(Path.GetFileName).ToList();

        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f!.StartsWith("x-", StringComparison.Ordinal));
        Assert.Equal(evil, Assert.Single(Store().Load().Entries).MatchId);
        Assert.False(File.Exists(Path.Combine(_dir, "evil.json")));
    }

    [Fact]
    public void File_names_are_stable_lower_case_and_safe()
    {
        Assert.Equal(A + ".json", FileOutboxStore.FileNameFor(A.ToUpperInvariant()));
        Assert.StartsWith("x-", FileOutboxStore.FileNameFor("a/b"), StringComparison.Ordinal);
        Assert.Equal(FileOutboxStore.FileNameFor("a/b"), FileOutboxStore.FileNameFor("a/b"));
        Assert.NotEqual(FileOutboxStore.FileNameFor("a/b"), FileOutboxStore.FileNameFor("a/c"));
        Assert.StartsWith("x-", FileOutboxStore.FileNameFor(string.Empty), StringComparison.Ordinal);
        Assert.StartsWith("x-", FileOutboxStore.FileNameFor(new string('a', 200)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_write_that_fails_is_reported_and_does_not_throw()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.OutboxDirectory, "a file where the directory should be");
        var store = Store();
        var failures = new List<SaveResult>();
        store.SaveFailed += (_, e) => failures.Add(e.Result);

        store.Save(Snapshot(Entry(A)));

        Assert.Single(failures);
        Assert.Equal(SaveStatus.Failed, store.LastResult!.Status);
    }

    [Fact]
    public void The_exact_bytes_of_a_sent_message_are_kept()
    {
        var bytes = Encoding.UTF8.GetBytes("{\"payload\":{\"match_id\":\"" + A + "\",\"revision\":3,\"event\":\"Ä\\u00e4  spaced\",\"n\":1.0}}");
        var store = Store();
        store.Save(new OutboxSnapshot([new OutboxEntryData(A, bytes, new SentMessage(3, bytes), 0, null, false, null)], new Dictionary<string, long> { [A] = 3 }));

        var back = Store().Load().Entries[0];

        Assert.Equal(bytes, back.Sent!.Bytes);
        Assert.Equal(bytes, back.Template);
    }

    // --- Sync state ---

    [Fact]
    public void The_sync_state_survives_and_a_damaged_file_means_an_empty_state()
    {
        var store = new FileMatchSyncStore(Paths);
        Assert.Empty(store.Load());

        store.Save(new Dictionary<string, MatchSyncState> { [A] = new(true, true), [B] = new(false, true) });
        var back = new FileMatchSyncStore(Paths).Load();

        Assert.Equal(new MatchSyncState(true, true), back[A]);
        Assert.Equal(new MatchSyncState(false, true), back[B]);

        File.WriteAllText(Paths.SyncState, "nonsense");
        Assert.Empty(new FileMatchSyncStore(Paths).Load());
        Assert.True(File.Exists(Paths.SyncState + ".corrupt"));
    }

    [Fact]
    public void The_template_helper_text_is_valid_for_the_tests_above()
    {
        Assert.Equal("MATCH", MessageRevision.MatchIdOf(Template));
    }
}
