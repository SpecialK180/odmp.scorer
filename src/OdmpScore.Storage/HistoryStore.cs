using System.Globalization;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.Storage;

/// <summary>A finished match as a file of <c>history\</c> holds it: the match (journal) and what a list needs to show.</summary>
public sealed record StoredHistoryFile(
    StoredSession Match,
    DateTimeOffset EndedAt,
    IReadOnlyList<string> Sides,
    string Outcome,
    IReadOnlyList<int> Legs,
    int? WinnerSide = null);

/// <summary>One line of the history list.</summary>
/// <param name="MatchId">The match.</param>
/// <param name="PlayedAt">When it was set up.</param>
/// <param name="EndedAt">When it ended.</param>
/// <param name="Sides">The names of the sides.</param>
/// <param name="Outcome"><c>won</c>, <c>drawn</c> or <c>abandoned</c>.</param>
/// <param name="WinnerSide">The winner (zero-based) if <paramref name="Outcome"/> is <c>won</c>.</param>
/// <param name="Legs">Legs won per side (with sets: over all sets).</param>
public sealed record HistoryEntry(Guid MatchId, DateTimeOffset PlayedAt, DateTimeOffset EndedAt, IReadOnlyList<string> Sides, string Outcome, int? WinnerSide, IReadOnlyList<int> Legs);

/// <summary>A finished match as the statistics read it: its line of the list and its state, rebuilt once from the file.</summary>
public sealed record HistorySnapshot(HistoryEntry Entry, MatchSnapshot Snapshot);

/// <summary>
/// Remembers the matches read by <see cref="HistoryStore.Snapshots"/> by file (path, time of last change and size), so that reading the
/// history again only rebuilds files that are new or changed. Thread-safe; one instance may serve several histories.
/// </summary>
public sealed class HistoryReadCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTime Written, long Length, HistorySnapshot Match)> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many files are remembered.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    internal bool TryGet(string path, DateTime written, long length, out HistorySnapshot match)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(path, out var entry) && entry.Written == written && entry.Length == length)
            {
                match = entry.Match;
                return true;
            }

            match = null!;
            return false;
        }
    }

    internal void Put(string path, DateTime written, long length, HistorySnapshot match)
    {
        lock (_gate)
        {
            _entries[path] = (written, length, match);
        }
    }
}

/// <summary>What <see cref="HistoryStore.Import"/> did with a file.</summary>
public enum ImportStatus
{
    /// <summary>The match is in the history now.</summary>
    Imported,

    /// <summary>The history has the match already (same or later version).</summary>
    Skipped,

    /// <summary>Not a history file this program can read.</summary>
    Invalid,
}

/// <summary>A change of the history: a match was filed (<paramref name="FileName"/> is its file) or removed.</summary>
public sealed record HistoryChange(Guid MatchId, bool Removed, string? FileName);

/// <summary>What <see cref="HistoryStore.Add"/> did.</summary>
/// <param name="Result">Whether the match is in the history now.</param>
/// <param name="Pruned">The matches that fell out because of the limit, oldest first.</param>
public sealed record HistoryAdd(SaveResult Result, IReadOnlyList<Guid> Pruned);

/// <summary>
/// <c>history\</c>: finished matches as JSON. All of them by default; with a limit above 0 the oldest fall away.
/// A match that is corrected later replaces its file. Files this program cannot read are left alone (newer) or set aside.
/// </summary>
public sealed class HistoryStore
{
    private const int SchemaVersion = 1;

    private readonly string _directory;
    private readonly bool _readOnly;
    private readonly object _gate = new();
    private readonly List<string> _problems = [];

    public HistoryStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _directory = paths.HistoryDirectory;
    }

    /// <summary>A history in <paramref name="directory"/> itself (the folder of a board in the shared statistics folder).</summary>
    public HistoryStore(string directory)
        : this(directory, readOnly: false)
    {
    }

    private HistoryStore(string directory, bool readOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _readOnly = readOnly;
    }

    /// <summary>
    /// A history in <paramref name="directory"/> that is only ever read, never changed: unreadable files are skipped, not set aside.
    /// For the folders of other boards in the shared statistics folder, which belong to those boards (a file may be half synchronised).
    /// </summary>
    public static HistoryStore ReadOnly(string directory) => new(directory, readOnly: true);

    /// <summary>Whether this history is only read (see <see cref="ReadOnly"/>).</summary>
    public bool IsReadOnly => _readOnly;

    /// <summary>
    /// Raised after a match was filed or removed. It is raised while the history is locked, so a handler must return quickly
    /// (hand the work to another thread) and must not call back into the history.
    /// </summary>
    public event EventHandler<HistoryChange>? Changed;

    /// <summary>What was wrong with files when they were read (damaged ones set aside, newer ones left alone).</summary>
    public IReadOnlyList<string> Problems
    {
        get
        {
            lock (_gate)
            {
                return [.. _problems];
            }
        }
    }

    /// <summary>
    /// Puts a finished match into the history, replacing an older version of the same match, then drops the oldest ones beyond
    /// <paramref name="limit"/> (0 keeps all). The match just added is never dropped.
    /// </summary>
    public HistoryAdd Add(MatchSession session, MatchMetadata metadata, int limit = 0)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(metadata);

        ThrowIfReadOnly();
        var snapshot = session.Snapshot;
        if (snapshot.Phase != MatchPhase.Finished || snapshot.EndedAt is not { } endedAt)
        {
            return new HistoryAdd(new SaveResult(SaveStatus.Failed, "The match is not finished."), []);
        }

        lock (_gate)
        {
            var file = new StoredHistoryFile(
                StoredSession.From(session, metadata),
                endedAt,
                [.. snapshot.Sides.Select(s => s.Name)],
                OutcomeName(snapshot.Result.Outcome.Kind),
                snapshot.Result.Legs,
                snapshot.Result.Outcome.WinnerSide);

            var name = FileName(endedAt, snapshot.MatchId);
            try
            {
                Directory.CreateDirectory(_directory);
                var saved = new VersionedJsonFile<StoredHistoryFile>(Path.Combine(_directory, name), SchemaVersion).Save(file);
                if (!saved.IsSaved)
                {
                    return new HistoryAdd(saved, []);
                }

                // An older version of the same match (another end time) goes away.
                foreach (var other in FilesOf(snapshot.MatchId).Where(f => !Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    new VersionedJsonFile<StoredHistoryFile>(other, SchemaVersion).Delete();
                }

                var pruned = limit > 0 ? Prune(limit, name) : [];
                Changed?.Invoke(this, new HistoryChange(snapshot.MatchId, false, name));
                return new HistoryAdd(saved, pruned);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new HistoryAdd(new SaveResult(SaveStatus.Failed, ex.Message), []);
            }
        }
    }

    /// <summary>All matches, newest first by end time. A file that cannot be read is skipped (and noted in <see cref="Problems"/>).</summary>
    public IReadOnlyList<HistoryEntry> List()
    {
        lock (_gate)
        {
            _problems.Clear();
            var entries = new List<HistoryEntry>();
            foreach (var path in AllFiles())
            {
                var read = Read(new VersionedJsonFile<StoredHistoryFile>(path, SchemaVersion));
                if (!read.IsOk)
                {
                    Note(path, read.Status, read.Detail);
                    continue;
                }

                entries.Add(EntryOf(read.Value!));
            }

            return [.. entries.OrderByDescending(e => e.EndedAt).ThenBy(e => e.MatchId)];
        }
    }

    /// <summary>
    /// All matches rebuilt for the statistics, newest first by end time. Each file is read once; with a <paramref name="cache"/> a file that
    /// has not changed since it was last read is not read at all. A file that cannot be read or rebuilt is skipped (and noted in <see cref="Problems"/>).
    /// </summary>
    public IReadOnlyList<HistorySnapshot> Snapshots(IClock clock, HistoryReadCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        lock (_gate)
        {
            _problems.Clear();
            var matches = new List<HistorySnapshot>();
            foreach (var path in AllFiles())
            {
                DateTime written;
                long length;
                try
                {
                    var info = new FileInfo(path);
                    written = info.LastWriteTimeUtc;
                    length = info.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone or locked meanwhile: the next read sees it.
                    continue;
                }

                if (cache is not null && cache.TryGet(path, written, length, out var known))
                {
                    matches.Add(known);
                    continue;
                }

                var file = new VersionedJsonFile<StoredHistoryFile>(path, SchemaVersion);
                var read = Read(file);
                if (!read.IsOk)
                {
                    Note(path, read.Status, read.Detail);
                    continue;
                }

                var f = read.Value!;
                var restored = f.Match.ToSession(clock);
                if (!restored.IsSuccess)
                {
                    if (!_readOnly)
                    {
                        file.MoveAside(restored.Error.Message);
                    }

                    Note(path, StoreStatus.Corrupt, restored.Error.Message);
                    continue;
                }

                var match = new HistorySnapshot(EntryOf(f), restored.Value!.Session.Snapshot);
                cache?.Put(path, written, length, match);
                matches.Add(match);
            }

            return [.. matches.OrderByDescending(m => m.Entry.EndedAt).ThenBy(m => m.Entry.MatchId)];
        }
    }

    /// <summary>Rebuilds a match of the history to look at it, correct it or send it again.</summary>
    public SessionLoad Load(Guid matchId, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        lock (_gate)
        {
            var path = FilesOf(matchId).FirstOrDefault();
            if (path is null)
            {
                return new SessionLoad(StoreStatus.Missing, null);
            }

            var file = new VersionedJsonFile<StoredHistoryFile>(path, SchemaVersion);
            var read = Read(file);
            if (!read.IsOk)
            {
                return new SessionLoad(read.Status, null, read.Detail, read.CorruptPath);
            }

            var restored = read.Value!.Match.ToSession(clock);
            if (restored.IsSuccess)
            {
                return new SessionLoad(StoreStatus.Ok, restored.Value);
            }

            return new SessionLoad(StoreStatus.Corrupt, null, restored.Error.Message, _readOnly ? null : file.MoveAside(restored.Error.Message));
        }
    }

    /// <summary>Whether <paramref name="fileName"/> is the name of a history file (<c>yyyyMMddTHHmmss_{match id}.json</c>).</summary>
    public static bool IsHistoryFileName(string fileName) => TryMatchId(fileName, out _);

    /// <summary>
    /// Takes over a history file of a backup. It must be readable by this program; an older version of the same match goes away, and a
    /// match already filed with the same or a later end time is left alone (the file in the history is newer or the same).
    /// </summary>
    public ImportStatus Import(string fileName, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(content);
        ThrowIfReadOnly();
        if (!TryMatchId(fileName, out var matchId))
        {
            return ImportStatus.Invalid;
        }

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                if (FilesOf(matchId).Any(f => string.CompareOrdinal(Path.GetFileName(f), fileName) >= 0))
                {
                    return ImportStatus.Skipped;
                }

                var temp = Path.Combine(_directory, fileName + ".restoring");
                File.WriteAllBytes(temp, content);
                var read = new VersionedJsonFile<StoredHistoryFile>(temp, SchemaVersion).Load();
                if (!read.IsOk || read.Value!.Match.MatchId != matchId)
                {
                    File.Delete(temp);
                    if (read.CorruptPath is { } corrupt)
                    {
                        File.Delete(corrupt);
                    }

                    return ImportStatus.Invalid;
                }

                foreach (var older in FilesOf(matchId))
                {
                    new VersionedJsonFile<StoredHistoryFile>(older, SchemaVersion).Delete();
                }

                File.Move(temp, Path.Combine(_directory, fileName), overwrite: true);
                return ImportStatus.Imported;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ImportStatus.Invalid;
            }
        }
    }

    private static bool TryMatchId(string fileName, out Guid matchId)
    {
        matchId = Guid.Empty;
        var separator = fileName.IndexOf('_', StringComparison.Ordinal);
        return separator == 15
            && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            && fileName.AsSpan(0, 15).IndexOfAnyExceptInRange('0', 'Z') < 0
            && Guid.TryParseExact(fileName.AsSpan(16, fileName.Length - 16 - 5), "D", out matchId);
    }

    /// <summary>Takes a match out of the history (it was taken back into play, or the operator removed it). Returns whether it was there.</summary>
    public bool Remove(Guid matchId)
    {
        ThrowIfReadOnly();
        lock (_gate)
        {
            var removed = false;
            foreach (var path in FilesOf(matchId))
            {
                removed |= new VersionedJsonFile<StoredHistoryFile>(path, SchemaVersion).Delete();
            }

            if (removed)
            {
                Changed?.Invoke(this, new HistoryChange(matchId, true, null));
            }

            return removed;
        }
    }

    /// <summary>The names of the history files, oldest first.</summary>
    public IReadOnlyList<string> FileNames()
    {
        lock (_gate)
        {
            return [.. AllFiles().Select(Path.GetFileName).OfType<string>()];
        }
    }

    /// <summary>The bytes of a history file by its name, or <c>null</c> if there is none (or it cannot be read).</summary>
    public byte[]? ReadFile(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        lock (_gate)
        {
            if (!IsHistoryFileName(fileName))
            {
                return null;
            }

            try
            {
                var path = Path.Combine(_directory, fileName);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>How many match files the history holds (readable or not).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return AllFiles().Count;
            }
        }
    }

    private static string OutcomeName(OutcomeKind kind) => kind switch
    {
        OutcomeKind.Won => "won",
        OutcomeKind.Drawn => "drawn",
        _ => "abandoned",
    };

    // Sortable by end time (UTC), then match id; the match id is the end of the name.
    private static string FileName(DateTimeOffset endedAt, Guid matchId) =>
        endedAt.UtcDateTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture) + "_" + matchId.ToString("D") + ".json";

    private List<string> AllFiles() =>
        Directory.Exists(_directory) ? [.. Directory.GetFiles(_directory, "*.json").Order(StringComparer.Ordinal)] : [];

    private List<string> FilesOf(Guid matchId) =>
        [.. AllFiles().Where(f => Path.GetFileName(f).EndsWith("_" + matchId.ToString("D") + ".json", StringComparison.OrdinalIgnoreCase))];

    // Oldest first by name; a file that cannot be removed (newer version) is skipped, the one just written is kept.
    private List<Guid> Prune(int limit, string keep)
    {
        var pruned = new List<Guid>();
        var files = AllFiles();
        var excess = files.Count - limit;
        foreach (var path in files)
        {
            if (excess <= 0)
            {
                break;
            }

            var name = Path.GetFileName(path);
            if (name.Equals(keep, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (new VersionedJsonFile<StoredHistoryFile>(path, SchemaVersion).Delete())
            {
                excess--;
                if (Guid.TryParse(name[(name.IndexOf('_', StringComparison.Ordinal) + 1)..^5], out var id))
                {
                    pruned.Add(id);
                }
            }
        }

        return pruned;
    }

    private static HistoryEntry EntryOf(StoredHistoryFile f) =>
        new(f.Match.MatchId, f.Match.PlayedAt, f.EndedAt, f.Sides, f.Outcome, f.WinnerSide, f.Legs);

    private StoreRead<StoredHistoryFile> Read(VersionedJsonFile<StoredHistoryFile> file) => _readOnly ? file.Peek() : file.Load();

    private void ThrowIfReadOnly()
    {
        if (_readOnly)
        {
            throw new InvalidOperationException("This history is only read; it belongs to another board.");
        }
    }

    private void Note(string path, StoreStatus status, string? detail) =>
        _problems.Add($"{Path.GetFileName(path)}: {detail} " + (_readOnly || status is StoreStatus.NewerVersion or StoreStatus.MigrationFailed ? "The file is left alone." : "The file was set aside."));
}
