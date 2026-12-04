using System.IO.Compression;
using System.Text;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.TestKit;

namespace OdmpScore.Storage.Tests;

/// <summary>The backup of settings, history, logo and languages, and taking it over on another PC.</summary>
public sealed class BackupServiceTests : IDisposable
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

    private StoragePaths Board(string name) => new(Path.Combine(_dir, name));

    private string Zip => Path.Combine(_dir, "backup.zip");

    private static Guid IdOf(int n) => Guid.Parse($"6f1d2c9a-3b7e-4a4c-9e21-{n:D12}");

    private MatchSession Finished(int n)
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Human("Erika").Value!, Side.Human("Max").Value!],
            true,
            _clock,
            new FixedId(IdOf(n))).Value!;
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        _clock.Advance(TimeSpan.FromMinutes(10));
        session.CheckoutRemaining(2);
        return session;
    }

    // A board with settings, two matches, a token, a logo and an own language.
    private StoragePaths FilledBoard(string name)
    {
        var paths = Board(name);
        Assert.True(new SettingsStore(paths).Save(new AppSettings(Device: "board-1", UpdateUrl: "https://example.org/u")).IsSaved);
        var history = new HistoryStore(paths);
        Assert.True(history.Add(Finished(1), new MatchMetadata()).Result.IsSaved);
        Assert.True(history.Add(Finished(2), new MatchMetadata()).Result.IsSaved);
        File.WriteAllBytes(paths.Token, [1, 2, 3]);
        Directory.CreateDirectory(paths.LogoDirectory);
        File.WriteAllBytes(Path.Combine(paths.LogoDirectory, "logo.png"), [9, 9]);
        Directory.CreateDirectory(paths.LanguageDirectory);
        File.WriteAllText(Path.Combine(paths.LanguageDirectory, "fr.json"), "{}");
        return paths;
    }

    private static List<string> Names(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        return [.. archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)];
    }

    private static void Add(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    [Fact]
    public void A_backup_holds_settings_history_logo_and_languages_but_never_the_token()
    {
        var paths = FilledBoard("a");

        var result = BackupService.Create(paths, Zip);

        Assert.True(result.IsSuccess);
        Assert.Equal(new BackupSummary(true, 2, 0, 2), result.Value);
        var names = Names(Zip);
        Assert.Contains("settings.json", names);
        Assert.Contains("logo/logo.png", names);
        Assert.Contains("languages/fr.json", names);
        Assert.Equal(2, names.Count(n => n.StartsWith("history/", StringComparison.Ordinal)));
        Assert.DoesNotContain(names, n => n.Contains("token", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_restore_on_an_empty_board_brings_everything_but_the_token()
    {
        BackupService.Create(FilledBoard("a"), Zip);
        var other = Board("b");

        var result = BackupService.Restore(other, new HistoryStore(other), Zip);

        Assert.True(result.IsSuccess);
        Assert.Equal(new BackupSummary(true, 2, 0, 2), result.Value);
        var settings = new SettingsStore(other).Load().Settings;
        Assert.Equal("board-1", settings.Device);
        Assert.Equal("https://example.org/u", settings.UpdateUrl);
        Assert.Equal(2, new HistoryStore(other).List().Count);
        Assert.True(File.Exists(Path.Combine(other.LogoDirectory, "logo.png")));
        Assert.True(File.Exists(Path.Combine(other.LanguageDirectory, "fr.json")));
        Assert.False(File.Exists(other.Token));
    }

    [Fact]
    public void A_restore_keeps_the_old_settings_aside_and_does_not_double_matches_already_there()
    {
        BackupService.Create(FilledBoard("a"), Zip);
        var other = Board("b");
        new SettingsStore(other).Save(new AppSettings(Device: "old"));
        var history = new HistoryStore(other);
        history.Add(Finished(1), new MatchMetadata());

        var result = BackupService.Restore(other, history, Zip);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.HistoryFiles);
        Assert.Equal(1, result.Value.HistorySkipped);
        Assert.Equal(2, history.List().Count);
        Assert.True(File.Exists(other.Settings + ".before-restore"));
        Assert.Contains("old", File.ReadAllText(other.Settings + ".before-restore"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_zip_without_the_marker_is_not_a_backup_and_nothing_is_written()
    {
        Directory.CreateDirectory(_dir);
        using (var archive = ZipFile.Open(Zip, ZipArchiveMode.Create))
        {
            Add(archive, "settings.json", "{}");
        }

        var other = Board("b");
        var result = BackupService.Restore(other, new HistoryStore(other), Zip);

        Assert.False(result.IsSuccess);
        Assert.Equal("backup.not_a_backup", result.Error.Code);
        Assert.False(File.Exists(other.Settings));
    }

    [Fact]
    public void Entries_outside_the_list_and_paths_that_climb_out_are_ignored()
    {
        Directory.CreateDirectory(_dir);
        using (var archive = ZipFile.Open(Zip, ZipArchiveMode.Create))
        {
            Add(archive, BackupService.Marker, "OdmpScore backup v1");
            Add(archive, "../evil.txt", "x");
            Add(archive, "logo/../../evil.png", "x");
            Add(archive, "languages/..\\evil.json", "x");
            Add(archive, "token.bin", "x");
            Add(archive, "history/not-a-match.json", "{}");
        }

        var other = Board("b");
        var result = BackupService.Restore(other, new HistoryStore(other), Zip);

        Assert.True(result.IsSuccess);
        Assert.Equal(new BackupSummary(false, 0, 0, 0), result.Value);
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));
        Assert.False(File.Exists(other.Token));
        Assert.Empty(new HistoryStore(other).List());
    }

    [Fact]
    public void A_history_file_the_program_cannot_read_is_not_taken_over()
    {
        Directory.CreateDirectory(_dir);
        using (var archive = ZipFile.Open(Zip, ZipArchiveMode.Create))
        {
            Add(archive, BackupService.Marker, "OdmpScore backup v1");
            Add(archive, $"history/20261112T203107_{IdOf(7)}.json", "this is not json");
        }

        var other = Board("b");
        var result = BackupService.Restore(other, new HistoryStore(other), Zip);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.HistoryFiles);
        Assert.Empty(new HistoryStore(other).List());
        Assert.Empty(Directory.GetFiles(other.HistoryDirectory));
    }

    [Fact]
    public void A_backup_whose_settings_cannot_be_read_restores_nothing_not_even_the_matches_before_them()
    {
        BackupService.Create(FilledBoard("a"), Zip);
        using (var archive = ZipFile.Open(Zip, ZipArchiveMode.Update))
        {
            archive.GetEntry("settings.json")!.Delete();
            Add(archive, "settings.json", "not json");
        }

        var other = Board("b");
        var result = BackupService.Restore(other, new HistoryStore(other), Zip);

        Assert.False(result.IsSuccess);
        Assert.Equal("backup.settings_invalid", result.Error.Code);
        Assert.Empty(new HistoryStore(other).List());
        Assert.False(File.Exists(Path.Combine(other.LogoDirectory, "logo.png")));
    }

    [Fact]
    public void A_backup_of_an_empty_board_is_valid_and_empty()
    {
        var result = BackupService.Create(Board("a"), Zip);

        Assert.True(result.IsSuccess);
        Assert.Equal(new BackupSummary(false, 0, 0, 0), result.Value);
    }

    [Fact]
    public void A_file_that_is_no_zip_is_reported_not_thrown()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Zip, "plain text");
        var other = Board("b");

        var result = BackupService.Restore(other, new HistoryStore(other), Zip);

        Assert.False(result.IsSuccess);
        Assert.Equal("backup.unreadable", result.Error.Code);
    }
}
