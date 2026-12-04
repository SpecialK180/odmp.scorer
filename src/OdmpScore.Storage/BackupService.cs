using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using OdmpScore.Core;

namespace OdmpScore.Storage;

/// <summary>What a backup holds or what a restore took over.</summary>
/// <param name="Settings">Whether <c>settings.json</c> is part of it.</param>
/// <param name="HistoryFiles">Matches of the history that were written (backup) or taken over (restore).</param>
/// <param name="HistorySkipped">Matches a restore left alone because the history has them already.</param>
/// <param name="Extras">Language files and the logo.</param>
public sealed record BackupSummary(bool Settings, int HistoryFiles, int HistorySkipped, int Extras);

/// <summary>
/// A backup of what a board needs to move to another PC: <c>settings.json</c>, the history, the logo and the operator's own language
/// files, in one zip. The token is never in it (it is bound to the Windows user and has to be typed again); neither are the running match, the
/// outbox and the CSV files. A restore only takes over what is on the list, checks every file, and keeps the settings it replaces as
/// <c>settings.json.before-restore</c>.
/// </summary>
public static partial class BackupService
{
    /// <summary>The marker file of a backup; a zip without it is not one.</summary>
    public const string Marker = "odmpscore-backup.txt";

    private const string MarkerText = "OdmpScore backup v1";
    private const long MaxEntryBytes = 16L * 1024 * 1024;
    private const long MaxTotalBytes = 256L * 1024 * 1024;
    private const int MaxEntries = 20000;
    private const string SettingsEntry = "settings.json";
    private const string HistoryPrefix = "history/";
    private const string LogoPrefix = "logo/";
    private const string LanguagePrefix = "languages/";

    /// <summary>Writes the backup to <paramref name="zipPath"/> (replacing a file there).</summary>
    public static Result<BackupSummary> Create(StoragePaths paths, string zipPath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);

        var temp = zipPath + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(zipPath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var settings = false;
            var history = 0;
            var extras = 0;
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var marker = zip.CreateEntry(Marker, CompressionLevel.NoCompression);
                using (var writer = new StreamWriter(marker.Open(), new UTF8Encoding(false)))
                {
                    writer.Write(MarkerText);
                }

                if (File.Exists(paths.Settings))
                {
                    zip.CreateEntryFromFile(paths.Settings, SettingsEntry, CompressionLevel.Optimal);
                    settings = true;
                }

                foreach (var file in Files(paths.HistoryDirectory, "*.json").Where(f => HistoryStore.IsHistoryFileName(Path.GetFileName(f))))
                {
                    zip.CreateEntryFromFile(file, HistoryPrefix + Path.GetFileName(file), CompressionLevel.Optimal);
                    history++;
                }

                foreach (var file in Files(paths.LogoDirectory, "*").Where(f => LogoName().IsMatch(Path.GetFileName(f))))
                {
                    zip.CreateEntryFromFile(file, LogoPrefix + Path.GetFileName(file), CompressionLevel.Optimal);
                    extras++;
                }

                foreach (var file in Files(paths.LanguageDirectory, "*.json").Where(f => LanguageName().IsMatch(Path.GetFileName(f))))
                {
                    zip.CreateEntryFromFile(file, LanguagePrefix + Path.GetFileName(file), CompressionLevel.Optimal);
                    extras++;
                }
            }

            File.Move(temp, zipPath, overwrite: true);
            return Result<BackupSummary>.Success(new BackupSummary(settings, history, 0, extras));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            TryDelete(temp);
            return Result<BackupSummary>.Fail("backup.write_failed", ex.Message);
        }
    }

    /// <summary>
    /// Takes over a backup. Settings replace the current ones (the old file is kept); history files are added to the history (a match
    /// that is there already stays); logo and languages replace files of the same name. Nothing outside the list is written.
    /// </summary>
    public static Result<BackupSummary> Restore(StoragePaths paths, HistoryStore history, string zipPath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (!IsBackup(zip, out var failure))
            {
                return Result<BackupSummary>.Fail(failure.Code, failure.Message);
            }

            // The settings first: if they cannot be read, nothing at all is restored (not half a backup).
            var settings = false;
            if (zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == SettingsEntry) is { } settingsEntry)
            {
                if (!RestoreSettings(paths, settingsEntry))
                {
                    return Result<BackupSummary>.Fail("backup.settings_invalid", "settings.json in the backup cannot be read.");
                }

                settings = true;
            }

            var imported = 0;
            var skipped = 0;
            var extras = 0;
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name == SettingsEntry)
                {
                    continue;
                }
                else if (name.StartsWith(HistoryPrefix, StringComparison.Ordinal) && name.IndexOf('/', HistoryPrefix.Length) < 0)
                {
                    switch (history.Import(entry.Name, Read(entry)))
                    {
                        case ImportStatus.Imported:
                            imported++;
                            break;
                        case ImportStatus.Skipped:
                            skipped++;
                            break;
                    }
                }
                else if (name.StartsWith(LogoPrefix, StringComparison.Ordinal) && name.IndexOf('/', LogoPrefix.Length) < 0 && LogoName().IsMatch(entry.Name))
                {
                    extras += Write(Path.Combine(paths.LogoDirectory, entry.Name), entry) ? 1 : 0;
                }
                else if (name.StartsWith(LanguagePrefix, StringComparison.Ordinal) && name.IndexOf('/', LanguagePrefix.Length) < 0 && LanguageName().IsMatch(entry.Name))
                {
                    extras += Write(Path.Combine(paths.LanguageDirectory, entry.Name), entry) ? 1 : 0;
                }
            }

            return Result<BackupSummary>.Success(new BackupSummary(settings, imported, skipped, extras));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return Result<BackupSummary>.Fail("backup.unreadable", ex.Message);
        }
    }

    // The marker must be there and the zip must not be absurdly large (a zip bomb would otherwise fill the disk).
    private static bool IsBackup(ZipArchive zip, out DomainError failure)
    {
        if (zip.Entries.Count > MaxEntries || zip.Entries.Sum(e => e.Length) > MaxTotalBytes || zip.Entries.Any(e => e.Length > MaxEntryBytes))
        {
            failure = new DomainError("backup.too_large", "The backup is too large.");
            return false;
        }

        var marker = zip.GetEntry(Marker);
        if (marker is null || !Encoding.UTF8.GetString(Read(marker)).StartsWith("OdmpScore backup", StringComparison.Ordinal))
        {
            failure = new DomainError("backup.not_a_backup", "The file is not a backup of this program.");
            return false;
        }

        if (!Encoding.UTF8.GetString(Read(marker)).Equals(MarkerText, StringComparison.Ordinal))
        {
            failure = new DomainError("backup.newer", "The backup was made by a newer program.");
            return false;
        }

        failure = default!;
        return true;
    }

    private static bool RestoreSettings(StoragePaths paths, ZipArchiveEntry entry)
    {
        Directory.CreateDirectory(paths.SettingsDirectory);
        var temp = Path.Combine(paths.SettingsDirectory, "settings.restoring.json");
        File.WriteAllBytes(temp, Read(entry));
        var read = new VersionedJsonFile<AppSettings>(temp, AppSettings.SchemaVersion).Load();
        if (!read.IsOk)
        {
            TryDelete(temp);
            if (read.CorruptPath is { } corrupt)
            {
                TryDelete(corrupt);
            }

            return false;
        }

        if (File.Exists(paths.Settings))
        {
            File.Copy(paths.Settings, paths.Settings + ".before-restore", overwrite: true);
        }

        File.Move(temp, paths.Settings, overwrite: true);
        return true;
    }

    private static bool Write(string path, ZipArchiveEntry entry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Read(entry));
        return true;
    }

    // Reads at most MaxEntryBytes: the size a zip declares for an entry is not trusted, a forged one would otherwise fill the memory.
    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaxEntryBytes)
            {
                throw new InvalidDataException("An entry of the backup is larger than it claims.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static IEnumerable<string> Files(string directory, string pattern) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, pattern).Order(StringComparer.Ordinal) : [];

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp file is harmless.
        }
    }

    [GeneratedRegex(@"^logo\.(png|jpg)$", RegexOptions.IgnoreCase)]
    private static partial Regex LogoName();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}\.json$")]
    private static partial Regex LanguageName();
}
