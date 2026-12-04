using System.Text.Json;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Storage.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private static readonly Guid Id = Guid.Parse("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly Clock _clock = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1));
    }

    private sealed class FixedId(Guid id) : IIdGenerator
    {
        public Guid NewId() => id;
    }

    private StoragePaths Paths => new(_dir);

    private SessionStore Store() => new(Paths);

    private MatchSession NewMatch(GameRules? rules = null, Side[]? sides = null) =>
        MatchSession.Create(
            rules ?? GameRules.FromBestOf(3, startScore: 101).Value!,
            sides ?? [Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value!],
            true,
            _clock,
            new FixedId(Id)).Value!;

    private static string Picture(MatchSession session) => JsonSerializer.Serialize(session.Snapshot);

    private void Advance(int seconds) => _clock.Now = _clock.Now.AddSeconds(seconds);

    private MatchSession PlayedMatch()
    {
        var session = NewMatch();
        session.Start(0);
        foreach (var score in new[] { 60, 45, 41, 36 })
        {
            Advance(30);
            session.EnterScore(score);
        }

        Advance(30);
        session.EnterScore(20);
        session.CheckoutRemaining(2);
        session.EnterBust();
        session.Undo();
        return session;
    }

    // --- The stored form ---

    [Fact]
    public void A_match_survives_the_stored_form_and_a_text_round_trip()
    {
        var live = PlayedMatch();
        var stored = StoredSession.From(live, new MatchMetadata("League", "7", "fx-1", true));

        var json = JsonSerializer.Serialize(stored, StorageJson.Options);
        var back = JsonSerializer.Deserialize<StoredSession>(json, StorageJson.Options)!;
        var restored = back.ToSession(new Clock { Now = _clock.Now.AddDays(3) });

        Assert.True(restored.IsSuccess, restored.Error?.Message);
        Assert.Equal(Picture(live), Picture(restored.Value!.Session));
        Assert.Equal(live.Journal, restored.Value.Session.Journal);
        Assert.Equal(new MatchMetadata("League", "7", "fx-1", true), restored.Value.Metadata);
    }

    [Fact]
    public void A_doubles_match_with_recorded_throwers_survives_the_stored_form()
    {
        var sides = new[] { Side.Team("Jane Doe", "Jack Sample", 401).Value!, Side.Team("John Smith", "Lena Test").Value! };
        var live = MatchSession.Create(GameRules.FromBestOf(3, startScore: 101).Value!, sides, true, _clock, new FixedId(Id), recordThrowers: true).Value!;
        live.Start(1);
        live.ChooseThrowers([1, 0]);
        live.EnterScore(60);
        live.EnterScore(45);
        live.EnterScore(30);

        var json = JsonSerializer.Serialize(StoredSession.From(live, new MatchMetadata()), StorageJson.Options);
        var restored = JsonSerializer.Deserialize<StoredSession>(json, StorageJson.Options)!.ToSession(new Clock { Now = _clock.Now.AddDays(3) });

        Assert.True(restored.IsSuccess, restored.Error?.Message);
        var match = restored.Value!.Session;
        Assert.Equal(Picture(live), Picture(match));
        Assert.Equal(live.Journal, match.Journal);
        Assert.True(match.RecordThrowers);
        Assert.True(match.Snapshot.Sides[0].IsTeam);
        Assert.Equal(401, match.Snapshot.Sides[0].StartScore);
        Assert.Equal([1, 0], match.Snapshot.Legs[0].ThrowerStarts);
    }

    [Fact]
    public void Session_with_player_ids_survives_a_save_and_load()
    {
        var sides = new[] { Side.Human("Jane Doe", null, "p-1").Value!, Side.Team("John Smith", "Lena Test", null, "p-2", "p-3").Value! };
        var live = MatchSession.Create(GameRules.FromBestOf(3, startScore: 101).Value!, sides, true, _clock, new FixedId(Id), recordThrowers: true).Value!;
        live.Start(1);
        live.ChooseThrowers([0, 1]);
        live.EnterScore(60);
        live.EnterScore(45);
        live.EnterScore(30);
        Store().Save(live, new MatchMetadata());

        var loaded = Store().Load(new Clock { Now = _clock.Now.AddDays(1) });

        Assert.Equal(StoreStatus.Ok, loaded.Status);
        var snapshot = loaded.Match!.Session.Snapshot;
        Assert.Equal(Picture(live), Picture(loaded.Match.Session));
        Assert.Equal("p-1", snapshot.Sides[0].Players[0].ExternalId);
        Assert.Equal("p-2", snapshot.Sides[1].Players[0].ExternalId);
        Assert.Equal("p-3", snapshot.Sides[1].Players[1].ExternalId);
        var visits = snapshot.Legs[0].Visits;
        Assert.Equal("p-1", visits[1].Player!.ExternalId);
        Assert.Equal("p-3", visits[0].Player!.ExternalId);
        Assert.Equal("p-2", visits[2].Player!.ExternalId);
    }

    [Fact]
    public void A_session_file_from_before_doubles_is_still_read()
    {
        var live = PlayedMatch();
        var json = JsonSerializer.Serialize(StoredSession.From(live, new MatchMetadata()), StorageJson.Options);

        // The older files know neither a partner nor recorded throwers.
        var older = json.Replace(",\"partner\":null", string.Empty, StringComparison.Ordinal).Replace(",\"record_throwers\":false", string.Empty, StringComparison.Ordinal);
        var restored = JsonSerializer.Deserialize<StoredSession>(older, StorageJson.Options)!.ToSession(_clock);

        Assert.True(restored.IsSuccess, restored.Error?.Message);
        Assert.Equal(Picture(live), Picture(restored.Value!.Session));
    }

    [Fact]
    public void Computer_sides_handicaps_sets_and_limits_are_kept()
    {
        var rules = GameRules.FromFirstTo(2, startScore: 301, inRule: InRule.Double, outRule: OutRule.Master, bull: BullRule.FiftyFifty, maxLegs: 5, setsToWin: 2, maxRounds: 12).Value!;
        var sides = new[] { Side.Human("Jane Doe", 401).Value!, Side.Computer(7).Value!, Side.Human("Sam Spade").Value! };
        var live = NewMatch(rules, sides);
        live.Start(2);
        live.EnterScore(100);

        var restored = StoredSession.From(live, new MatchMetadata()).ToSession(_clock).Value!.Session;

        Assert.Equal(Picture(live), Picture(restored));
        Assert.Equal(7, restored.Snapshot.Sides[1].ComputerLevel);
        Assert.Equal(401, restored.Snapshot.Sides[0].StartScore);
        Assert.Equal(12, restored.Snapshot.Rules.MaxRounds);
        Assert.True(restored.ChangeStarterAtNewSet);
    }

    [Fact]
    public void A_rule_that_does_not_change_the_starter_is_kept()
    {
        var live = MatchSession.Create(GameRules.FromFirstTo(1).Value!, [Side.Human("A").Value!, Side.Human("B").Value!], false, _clock, new FixedId(Id)).Value!;

        var restored = StoredSession.From(live, new MatchMetadata()).ToSession(_clock).Value!.Session;

        Assert.False(restored.ChangeStarterAtNewSet);
    }

    // --- The file ---

    [Fact]
    public void The_session_is_saved_and_loaded()
    {
        var live = PlayedMatch();

        Assert.True(Store().Save(live, new MatchMetadata(FixtureId: "fx-9")).IsSaved);
        var load = Store().Load(_clock);

        Assert.Equal(StoreStatus.Ok, load.Status);
        Assert.Equal(Picture(live), Picture(load.Match!.Session));
        Assert.Equal("fx-9", load.Match.Metadata.FixtureId);
    }

    [Fact]
    public void The_file_is_readable_and_shows_the_journal()
    {
        var live = NewMatch();
        live.Start(1);
        live.EnterScore(60);

        Store().Save(live, new MatchMetadata());
        var text = File.ReadAllText(Paths.Session);

        Assert.Contains("\"schema_version\": 1", text, StringComparison.Ordinal);
        Assert.Contains("\"match_id\": \"6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55\"", text, StringComparison.Ordinal);
        Assert.Contains("\"journal\"", text, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"start\"", text, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"score\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Without_a_file_there_is_nothing_to_go_on_with()
    {
        var load = Store().Load(_clock);

        Assert.Equal(StoreStatus.Missing, load.Status);
        Assert.Null(load.Match);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_not_deleted()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Session, "{ \"schema_version\": 1, \"match_id\": ");

        var load = Store().Load(_clock);

        Assert.Equal(StoreStatus.Corrupt, load.Status);
        Assert.Equal(Paths.Session + ".corrupt", load.CorruptPath);
        Assert.True(File.Exists(Paths.Session + ".corrupt"));
        Assert.False(File.Exists(Paths.Session));
    }

    [Fact]
    public void A_file_of_a_newer_version_is_left_alone()
    {
        Directory.CreateDirectory(_dir);
        const string newer = "{ \"schema_version\": 5, \"match_id\": \"x\" }";
        File.WriteAllText(Paths.Session, newer);

        var load = Store().Load(_clock);
        var saved = Store().Save(PlayedMatch(), new MatchMetadata());

        Assert.Equal(StoreStatus.NewerVersion, load.Status);
        Assert.Equal(SaveStatus.BlockedByNewerVersion, saved.Status);
        Assert.Equal(newer, File.ReadAllText(Paths.Session));
    }

    [Fact]
    public void A_journal_that_cannot_be_played_again_sets_the_file_aside_and_says_why()
    {
        var live = NewMatch();
        live.Start(0);
        live.EnterScore(60);
        var stored = StoredSession.From(live, new MatchMetadata());
        var broken = stored with { Journal = [stored.Journal[0], stored.Journal[1] with { Value = 999 }] };
        new VersionedJsonFile<StoredSession>(Paths.Session, StoredSession.SchemaVersion).Save(broken);

        var load = Store().Load(_clock);

        Assert.Equal(StoreStatus.Corrupt, load.Status);
        Assert.Contains("Step 2", load.Detail!, StringComparison.Ordinal);
        Assert.True(File.Exists(load.CorruptPath!));
        Assert.False(File.Exists(Paths.Session));
    }

    [Fact]
    public void Stored_rules_that_the_program_does_not_accept_set_the_file_aside()
    {
        var live = NewMatch();
        var stored = StoredSession.From(live, new MatchMetadata());
        new VersionedJsonFile<StoredSession>(Paths.Session, StoredSession.SchemaVersion).Save(stored with { Rules = stored.Rules with { StartScore = 1 } });

        var load = Store().Load(_clock);

        Assert.Equal(StoreStatus.Corrupt, load.Status);
        Assert.False(File.Exists(Paths.Session));
    }

    [Fact]
    public void Stored_sides_that_do_not_make_a_match_set_the_file_aside()
    {
        var live = NewMatch();
        var stored = StoredSession.From(live, new MatchMetadata());
        new VersionedJsonFile<StoredSession>(Paths.Session, StoredSession.SchemaVersion).Save(stored with { Sides = [new StoredSide("Only One")] });

        Assert.Equal(StoreStatus.Corrupt, Store().Load(_clock).Status);
    }

    [Fact]
    public void Delete_removes_the_file()
    {
        Store().Save(NewMatch(), new MatchMetadata());

        Assert.True(Store().Delete());

        Assert.Equal(StoreStatus.Missing, Store().Load(_clock).Status);
        Assert.False(Store().Delete());
    }

    // --- The recorder ---

    [Fact]
    public void The_recorder_writes_at_once_and_after_every_change_so_a_crash_loses_nothing()
    {
        var live = NewMatch();
        using var recorder = new SessionRecorder(Store(), live, () => new MatchMetadata());
        Assert.Equal(MatchPhase.Setup, Store().Load(_clock).Match!.Session.Snapshot.Phase);

        live.Start(0);
        live.EnterScore(60);
        Advance(30);
        live.EnterScore(45);

        // "Crash": nothing else is done; a fresh store reads what is on disk.
        var after = Store().Load(_clock).Match!.Session;
        Assert.Equal(Picture(live), Picture(after));
        Assert.Equal(3, after.Journal.Count);

        live.Undo();
        Assert.Equal(2, Store().Load(_clock).Match!.Session.Journal.Count);
    }

    [Fact]
    public void A_finished_match_is_written_too_until_the_app_moves_it_away()
    {
        var live = NewMatch(GameRules.FromFirstTo(1, startScore: 101).Value!);
        using var recorder = new SessionRecorder(Store(), live, () => new MatchMetadata());

        live.Start(0);
        live.EnterScore(60);
        live.EnterScore(45);
        live.CheckoutRemaining(2);

        var restored = Store().Load(_clock).Match!.Session;
        Assert.Equal(MatchPhase.Finished, restored.Snapshot.Phase);
        Assert.Equal(live.Snapshot.EndedAt, restored.Snapshot.EndedAt);
    }

    [Fact]
    public void The_recorder_reports_a_failed_write_and_tries_again_at_the_next_change()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Session, "{ \"schema_version\": 9 }");
        var live = NewMatch();
        var failures = new List<SaveResult>();

        using var recorder = new SessionRecorder(Store(), live, () => new MatchMetadata());
        recorder.SaveFailed += (_, e) => failures.Add(e.Result);
        Assert.Equal(SaveStatus.BlockedByNewerVersion, recorder.LastResult!.Status);

        live.Start(0);

        Assert.Single(failures);
        Assert.Equal(SaveStatus.BlockedByNewerVersion, failures[0].Status);
        Assert.False(recorder.LastResult!.IsSaved);
        Assert.Equal("{ \"schema_version\": 9 }", File.ReadAllText(Paths.Session));
    }

    [Fact]
    public void A_disposed_recorder_writes_no_more()
    {
        var live = NewMatch();
        var recorder = new SessionRecorder(Store(), live, () => new MatchMetadata());
        recorder.Dispose();

        live.Start(0);

        Assert.Equal(MatchPhase.Setup, Store().Load(_clock).Match!.Session.Snapshot.Phase);
    }

    [Fact]
    public void The_metadata_is_read_again_for_every_write()
    {
        var live = NewMatch();
        var metadata = new MatchMetadata(Event: "League");
        using var recorder = new SessionRecorder(Store(), live, () => metadata);

        metadata = new MatchMetadata(Event: "Pokal");
        live.Start(0);

        Assert.Equal("Pokal", Store().Load(_clock).Match!.Metadata.Event);
    }

    [Fact]
    public void A_restored_match_goes_on_where_it_stopped_with_the_new_clock()
    {
        var live = NewMatch(GameRules.FromFirstTo(1, startScore: 101).Value!);
        using (var recorder = new SessionRecorder(Store(), live, () => new MatchMetadata()))
        {
            live.Start(0);
            live.EnterScore(60);
            live.EnterScore(45);
        }

        var later = new Clock { Now = _clock.Now.AddHours(2) };
        var restored = Store().Load(later).Match!.Session;
        restored.CheckoutRemaining(2);

        Assert.Equal(MatchPhase.Finished, restored.Snapshot.Phase);
        Assert.Equal(later.Now, restored.Snapshot.EndedAt);
        Assert.Equal(Id, restored.Snapshot.MatchId);
    }
}
