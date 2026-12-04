using System.Text;
using System.Text.Json.Nodes;

namespace OdmpScore.Storage.Tests;

public sealed class VersionedJsonFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed record Sample(string Name, int Count = 0, List<string>? Tags = null);

    private sealed class SimulatedCrash : Exception;

    private string FilePath => Path.Combine(_dir, "sample.json");

    private VersionedJsonFile<Sample> File1(int version = 1, IReadOnlyDictionary<int, Func<JsonObject, JsonObject>>? migrations = null, Action<WriteStage>? hook = null) =>
        new(FilePath, version, migrations, hook);

    private void Put(string text)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, text, new UTF8Encoding(false));
    }

    private string Read() => File.ReadAllText(FilePath);

    // --- Round trip ---

    [Fact]
    public void A_value_is_saved_and_read_back()
    {
        var file = File1();

        var saved = file.Save(new Sample("Erika", 3, ["a", "b"]));
        var read = file.Load();

        Assert.True(saved.IsSaved);
        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal("Erika", read.Value!.Name);
        Assert.Equal(3, read.Value.Count);
        Assert.Equal<string>(["a", "b"], read.Value.Tags!);
    }

    [Fact]
    public void The_file_is_indented_snake_case_utf8_without_bom_and_starts_with_the_version()
    {
        File1(2, new Dictionary<int, Func<JsonObject, JsonObject>> { [1] = o => o }).Save(new Sample("Müller – 😀", 7));

        var bytes = File.ReadAllBytes(FilePath);
        var text = Encoding.UTF8.GetString(bytes);

        Assert.NotEqual(0xEF, bytes[0]);
        Assert.StartsWith("{\n  \"schema_version\": 2,", text.Replace("\r\n", "\n"), StringComparison.Ordinal);
        // Letters stay readable; characters outside the basic plane may be written as escapes and read back unchanged.
        Assert.Contains("\"name\": \"Müller – ", text, StringComparison.Ordinal);
        Assert.Equal("Müller – 😀", File.ReadAllText(FilePath).Contains("Müller", StringComparison.Ordinal) ? new VersionedJsonFile<Sample>(FilePath, 2, new Dictionary<int, Func<JsonObject, JsonObject>> { [1] = o => o }).Load().Value!.Name : null);
        Assert.Contains("\"count\": 7", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_creates_missing_directories_and_leaves_no_temporary_file()
    {
        var deep = new VersionedJsonFile<Sample>(Path.Combine(_dir, "a", "b", "s.json"));

        Assert.True(deep.Save(new Sample("x")).IsSaved);
        Assert.True(deep.Save(new Sample("y")).IsSaved);

        Assert.Equal("y", deep.Load().Value!.Name);
        Assert.Equal<string>(["s.json"], [.. Directory.GetFiles(Path.Combine(_dir, "a", "b")).Select(Path.GetFileName)!]);
    }

    [Fact]
    public void A_file_that_is_not_there_is_missing_not_corrupt()
    {
        var read = File1().Load();

        Assert.Equal(StoreStatus.Missing, read.Status);
        Assert.Null(read.Value);
    }

    [Fact]
    public void Unknown_members_in_a_current_file_are_ignored_and_missing_optional_ones_take_their_default()
    {
        Put("{ \"schema_version\": 1, \"name\": \"A\", \"future_field\": [1, 2] }");

        var read = File1().Load();

        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal(0, read.Value!.Count);
        Assert.Null(read.Value.Tags);
    }

    // --- Atomic writing and simulated crashes ---

    [Fact]
    public void A_crash_after_the_temporary_file_was_written_leaves_the_old_content_complete()
    {
        File1().Save(new Sample("old", 1));
        var crashing = File1(hook: stage => { if (stage == WriteStage.TempWritten) { throw new SimulatedCrash(); } });

        Assert.Throws<SimulatedCrash>(() => crashing.Save(new Sample("new", 2)));

        var read = File1().Load();
        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal("old", read.Value!.Name);
        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, Path.GetFileName(FilePath) + ".*tmp"));
    }

    [Fact]
    public void A_crash_during_the_very_first_write_leaves_no_file_at_all()
    {
        var crashing = File1(hook: stage => { if (stage == WriteStage.TempWritten) { throw new SimulatedCrash(); } });

        Assert.Throws<SimulatedCrash>(() => crashing.Save(new Sample("new")));

        Assert.Equal(StoreStatus.Missing, File1().Load().Status);
    }

    [Fact]
    public void A_crash_right_after_the_replacement_leaves_the_new_content_complete()
    {
        File1().Save(new Sample("old", 1));
        var crashing = File1(hook: stage => { if (stage == WriteStage.Replaced) { throw new SimulatedCrash(); } });

        Assert.Throws<SimulatedCrash>(() => crashing.Save(new Sample("new", 2)));

        Assert.Equal("new", File1().Load().Value!.Name);
    }

    [Fact]
    public void A_leftover_temporary_file_does_not_disturb_reading_or_the_next_write()
    {
        File1().Save(new Sample("old"));
        File.WriteAllText(FilePath + ".tmp", "{ \"schema_version\": 1, \"na");

        Assert.Equal("old", File1().Load().Value!.Name);
        Assert.True(File1().Save(new Sample("newer")).IsSaved);

        Assert.Equal("newer", File1().Load().Value!.Name);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, Path.GetFileName(FilePath) + ".*tmp"));
    }

    [Fact]
    public void The_stages_of_a_write_come_in_order()
    {
        var stages = new List<WriteStage>();

        File1(hook: stages.Add).Save(new Sample("x"));

        Assert.Equal<WriteStage>([WriteStage.TempWritten, WriteStage.Replaced], stages);
    }

    // --- Damaged files are set aside, never deleted ---

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{ \"schema_version\": 1, \"name\": \"cut off")]
    [InlineData("[1, 2, 3]")]
    [InlineData("\"text\"")]
    [InlineData("{ \"name\": \"no version\" }")]
    [InlineData("{ \"schema_version\": \"1\", \"name\": \"A\" }")]
    [InlineData("{ \"schema_version\": 1.5, \"name\": \"A\" }")]
    [InlineData("{ \"schema_version\": 0, \"name\": \"A\" }")]
    [InlineData("{ \"schema_version\": -3, \"name\": \"A\" }")]
    [InlineData("{ \"schema_version\": 1 }")]
    [InlineData("{ \"schema_version\": 1, \"name\": 5 }")]
    [InlineData("{ \"schema_version\": 1, \"name\": \"A\", \"name\": \"B\" }")]
    [InlineData("{ \"schema_version\": null, \"name\": \"A\" }")]
    public void An_unreadable_file_is_moved_aside_with_its_content_and_reading_goes_on(string content)
    {
        Put(content);

        var read = File1().Load();

        Assert.Equal(StoreStatus.Corrupt, read.Status);
        Assert.Null(read.Value);
        Assert.False(string.IsNullOrEmpty(read.Detail));
        Assert.Equal(FilePath + ".corrupt", read.CorruptPath);
        Assert.False(File.Exists(FilePath));
        Assert.Equal(content, File.ReadAllText(read.CorruptPath!));
        Assert.Equal(StoreStatus.Missing, File1().Load().Status);
        Assert.True(File1().Save(new Sample("fresh")).IsSaved);
    }

    [Fact]
    public void A_second_damaged_file_never_overwrites_the_first_one_set_aside()
    {
        Put("first damage");
        File1().Load();
        Put("second damage");

        var read = File1().Load();

        Assert.Equal(FilePath + ".corrupt2", read.CorruptPath);
        Assert.Equal("first damage", File.ReadAllText(FilePath + ".corrupt"));
        Assert.Equal("second damage", File.ReadAllText(FilePath + ".corrupt2"));
    }

    [Fact]
    public void Saving_over_an_unreadable_file_sets_it_aside_first()
    {
        Put("{ garbage");

        var saved = File1().Save(new Sample("fresh"));

        Assert.True(saved.IsSaved);
        Assert.Equal("{ garbage", File.ReadAllText(FilePath + ".corrupt"));
        Assert.Equal("fresh", File1().Load().Value!.Name);
    }

    // --- A newer file is left alone ---

    [Fact]
    public void A_newer_file_is_reported_untouched_and_never_overwritten_or_deleted()
    {
        const string newer = "{ \"schema_version\": 9, \"name\": \"from the future\", \"extra\": true }";
        Put(newer);
        var file = File1(2, new Dictionary<int, Func<JsonObject, JsonObject>> { [1] = o => o });

        var read = file.Load();
        var saved = file.Save(new Sample("mine"));
        var deleted = file.Delete();

        Assert.Equal(StoreStatus.NewerVersion, read.Status);
        Assert.Null(read.Value);
        Assert.Contains('9', read.Detail!);
        Assert.Equal(SaveStatus.BlockedByNewerVersion, saved.Status);
        Assert.False(saved.IsSaved);
        Assert.False(deleted);
        Assert.Equal(newer, Read());
        Assert.DoesNotContain(Directory.GetFiles(_dir), f => !f.EndsWith("sample.json", StringComparison.Ordinal));
    }

    // --- Migration ---

    private static Dictionary<int, Func<JsonObject, JsonObject>> Steps() => new()
    {
        [1] = o =>
        {
            // Version 2 calls "title" what version 1 called "name".
            o["name"] = o["title"]!.GetValue<string>();
            o.Remove("title");
            return o;
        },
        [2] = o =>
        {
            o["count"] = o["count"]?.GetValue<int>() ?? 10;
            return o;
        },
    };

    [Fact]
    public void An_older_file_is_migrated_step_by_step_in_memory_and_stays_as_it_was_until_saved()
    {
        const string v1 = "{ \"schema_version\": 1, \"title\": \"Erika\" }";
        Put(v1);

        var read = File1(3, Steps()).Load();

        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal("Erika", read.Value!.Name);
        Assert.Equal(10, read.Value.Count);
        Assert.Equal(v1, Read());
    }

    [Fact]
    public void Saving_after_a_migration_writes_the_current_version_and_keeps_the_old_file_once()
    {
        const string v1 = "{ \"schema_version\": 1, \"title\": \"Erika\" }";
        Put(v1);
        var file = File1(3, Steps());
        var value = file.Load().Value!;

        Assert.True(file.Save(value with { Count = 11 }).IsSaved);
        Assert.True(file.Save(value with { Count = 12 }).IsSaved);

        Assert.Contains("\"schema_version\": 3", Read(), StringComparison.Ordinal);
        Assert.Equal(12, file.Load().Value!.Count);
        Assert.Equal(v1, File.ReadAllText(FilePath + ".v1.bak"));
        Assert.Single(Directory.GetFiles(_dir, "*.bak"));
    }

    [Fact]
    public void A_file_of_the_previous_version_migrates_with_the_last_step_only()
    {
        Put("{ \"schema_version\": 2, \"name\": \"A\" }");

        var read = File1(3, Steps()).Load();

        Assert.Equal("A", read.Value!.Name);
        Assert.Equal(10, read.Value.Count);
    }

    [Fact]
    public void A_missing_step_leaves_the_file_alone_and_reports_it()
    {
        const string v1 = "{ \"schema_version\": 1, \"name\": \"A\" }";
        Put(v1);
        var onlyLast = new Dictionary<int, Func<JsonObject, JsonObject>> { [2] = o => o };

        var read = File1(3, onlyLast).Load();

        Assert.Equal(StoreStatus.MigrationFailed, read.Status);
        Assert.Contains("version 1", read.Detail!, StringComparison.Ordinal);
        Assert.Equal(v1, Read());
        Assert.False(File.Exists(FilePath + ".corrupt"));
    }

    [Fact]
    public void A_failing_migration_leaves_the_file_alone_and_reports_it()
    {
        const string v1 = "{ \"schema_version\": 1, \"name\": \"A\" }";
        Put(v1);

        // Step 1 expects "title", which this file does not have.
        var read = File1(2, new Dictionary<int, Func<JsonObject, JsonObject>> { [1] = o => { o["name"] = o["title"]!.GetValue<string>(); return o; } }).Load();

        Assert.Equal(StoreStatus.MigrationFailed, read.Status);
        Assert.Equal(v1, Read());
    }

    // --- Failing disks, deleting, threads ---

    [Fact]
    public void A_disk_that_refuses_is_a_failed_save_not_an_exception()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "blocker"), "a file where a directory is needed");
        var file = new VersionedJsonFile<Sample>(Path.Combine(_dir, "blocker", "s.json"));

        var saved = file.Save(new Sample("x"));

        Assert.Equal(SaveStatus.Failed, saved.Status);
        Assert.False(string.IsNullOrEmpty(saved.Detail));
    }

    [Fact]
    public void A_failed_replacement_keeps_the_old_file()
    {
        File1().Save(new Sample("old"));
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);

        var saved = File1().Save(new Sample("new"));

        Assert.Equal(SaveStatus.Failed, saved.Status);
        held.Dispose();
        Assert.Equal("old", File1().Load().Value!.Name);
    }

    [Fact]
    public void Delete_removes_the_file_and_says_whether_there_was_one()
    {
        var file = File1();
        Assert.False(file.Delete());
        file.Save(new Sample("x"));

        Assert.True(file.Delete());

        Assert.False(File.Exists(FilePath));
        Assert.Equal(StoreStatus.Missing, file.Load().Status);
    }

    [Fact]
    public void An_old_temporary_file_of_a_crash_is_removed_by_the_next_write_but_a_young_one_is_left()
    {
        File1().Save(new Sample("old"));
        var old = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        var young = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(old, "half");
        File.WriteAllText(young, "half");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));

        Assert.True(File1().Save(new Sample("newer")).IsSaved);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
    }

    [Fact]
    public void Concurrent_saves_leave_one_complete_valid_file()
    {
        var file = File1();

        Parallel.For(0, 40, i => Assert.True(file.Save(new Sample($"writer {i}", i)).IsSaved));

        var read = file.Load();
        Assert.Equal(StoreStatus.Ok, read.Status);
        Assert.Equal($"writer {read.Value!.Count}", read.Value.Name);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, Path.GetFileName(FilePath) + ".*tmp"));
    }

    [Fact]
    public void The_version_to_write_must_be_at_least_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VersionedJsonFile<Sample>(FilePath, 0));
        Assert.Throws<ArgumentException>(() => new VersionedJsonFile<Sample>(" "));
    }
}
