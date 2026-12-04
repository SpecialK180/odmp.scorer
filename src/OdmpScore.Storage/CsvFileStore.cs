using System.Text;
using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;

namespace OdmpScore.Storage;

/// <summary>
/// The CSV files of matches: one file per match, named by <see cref="CsvExport.FileName"/>, UTF-8 with a byte order
/// mark (Excel), written atomically so a crash leaves the old or the new file complete. The directory is a setting
/// (<see cref="CsvSettings.Directory"/>, default <c>csv\</c> next to the settings). Works without any network.
/// </summary>
public sealed class CsvFileStore
{
    private static readonly UTF8Encoding Utf8WithBom = new(true);

    private readonly StoragePaths _paths;
    private readonly Func<CsvSettings> _settings;

    /// <param name="settings">Read at every write, so a changed directory applies at once.</param>
    public CsvFileStore(StoragePaths paths, Func<CsvSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        _paths = paths;
        _settings = settings;
    }

    /// <summary>The directory files are written to now.</summary>
    public string Directory => ResolveDirectory(_settings().Directory);

    /// <summary>The full path of the file of a match.</summary>
    public string PathFor(MatchSnapshot snapshot) => Path.Combine(Directory, CsvExport.FileName(snapshot));

    /// <summary>Writes the file of a match (replacing its earlier version) and returns where it went; never throws for disk or path problems.</summary>
    public SaveResult Save(MatchSnapshot snapshot, CsvMatchInfo info)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(info);
        try
        {
            var directory = Directory;
            System.IO.Directory.CreateDirectory(directory);
            WriteFile(Path.Combine(directory, CsvExport.FileName(snapshot)), snapshot, info);
            return new SaveResult(SaveStatus.Saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new SaveResult(SaveStatus.Failed, ex.Message);
        }
    }

    /// <summary>Writes the match to a file the operator chose (manual export).</summary>
    public static SaveResult SaveTo(string path, MatchSnapshot snapshot, CsvMatchInfo info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(info);
        try
        {
            var full = Path.GetFullPath(path);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            WriteFile(full, snapshot, info);
            return new SaveResult(SaveStatus.Saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new SaveResult(SaveStatus.Failed, ex.Message);
        }
    }

    /// <summary>Reads a file written by this program (or by hand); problems come back as <c>csv.io</c>, <c>csv.too_large</c> or the codes of <see cref="CsvImport"/>.</summary>
    public static Result<CsvImportResult> Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return Result<CsvImportResult>.Fail("csv.io", "The file does not exist.");
            }

            // Every character is at most four bytes in UTF-8; a file beyond that cannot be below the limit of the parser.
            if (info.Length > (long)CsvImport.MaxChars * 4)
            {
                return Result<CsvImportResult>.Fail("csv.too_large", "The file is too large.");
            }

            return CsvImport.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Result<CsvImportResult>.Fail("csv.io", $"The file cannot be read: {ex.Message}");
        }
    }

    private static void WriteFile(string path, MatchSnapshot snapshot, CsvMatchInfo info)
    {
        var text = CsvExport.Build(snapshot, info);
        AtomicFile.Write(path, [.. Utf8WithBom.GetPreamble(), .. Utf8WithBom.GetBytes(text)]);
    }

    private string ResolveDirectory(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? _paths.CsvDirectory : Path.GetFullPath(configured.Trim());
}

/// <summary>
/// Writes the CSV of a match when a leg or the match ends: the same file every time, so after a crash or without
/// a receiver the match is still saved. A file that exists is also brought up to date when a visit is corrected or the end is taken
/// back. Switched off by <see cref="CsvSettings.AutoSave"/>, read at every change. A failed write is reported and tried again at the
/// next change; it never stops the game.
/// </summary>
public sealed class CsvAutoSaver : IDisposable
{
    private readonly CsvFileStore _store;
    private readonly MatchSession _session;
    private readonly Func<CsvMatchInfo> _info;
    private readonly Func<CsvSettings> _settings;
    private bool _written;

    public CsvAutoSaver(CsvFileStore store, MatchSession session, Func<CsvMatchInfo> info, Func<CsvSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(settings);
        _store = store;
        _session = session;
        _info = info;
        _settings = settings;
        _session.MatchChanged += OnChanged;
    }

    /// <summary>Raised when the file could not be written.</summary>
    public event EventHandler<SessionSaveFailedEventArgs>? SaveFailed;

    /// <summary>The result of the last write, or <c>null</c> if nothing was written yet.</summary>
    public SaveResult? LastResult { get; private set; }

    /// <summary>Writes the file now (e.g. "export now"), whatever the setting says.</summary>
    public SaveResult SaveNow()
    {
        var result = _store.Save(_session.Snapshot, _info());
        LastResult = result;
        if (result.IsSaved)
        {
            _written = true;
        }
        else
        {
            SaveFailed?.Invoke(this, new SessionSaveFailedEventArgs(result));
        }

        return result;
    }

    /// <inheritdoc/>
    public void Dispose() => _session.MatchChanged -= OnChanged;

    private void OnChanged(object? sender, MatchChangedEventArgs e)
    {
        if (!_settings().AutoSave)
        {
            return;
        }

        var due = e.Reason is MatchChangeReason.LegEnded or MatchChangeReason.MatchEnded
            || (e.Reason is MatchChangeReason.Edited or MatchChangeReason.Undone or MatchChangeReason.Redone && _written);
        if (due)
        {
            SaveNow();
        }
    }
}
