using System.Security.Cryptography;
using System.Text;
using OdmpScore.Sync;

namespace OdmpScore.Storage;

/// <summary>One waiting message as <c>outbox\{match}.json</c> holds it.</summary>
/// <param name="MatchId">The match.</param>
/// <param name="Sequence">The place in the queue; rising, so the order survives a restart.</param>
/// <param name="Template">The newest message of the match as JSON text (revision not fixed).</param>
/// <param name="SentRevision">The revision, once the message was sent (or was about to be).</param>
/// <param name="SentMessage">The exact JSON text that was (or may have been) sent under that revision.</param>
public sealed record OutboxEntryFile(
    string MatchId,
    long Sequence,
    string Template,
    long? SentRevision = null,
    string? SentMessage = null,
    int Attempts = 0,
    DateTimeOffset? NextAttemptAt = null,
    bool Blocked = false,
    string? LastError = null);

/// <summary>The revision counters as <c>outbox\revisions.json</c> holds them.</summary>
public sealed record RevisionsFile(Dictionary<string, long> Revisions);

/// <summary>
/// The outbox on disk: one file per waiting message plus the revision counters, each written atomically.
/// A crash between two files costs at most the newest queued message, never a revision: the counters are raised to the highest
/// revision found in a message file when reading. Files this program cannot read are left alone (newer version) or set aside.
/// </summary>
public sealed class FileOutboxStore : IOutboxStore
{
    private const int SchemaVersion = 1;
    private const string RevisionsName = "revisions.json";

    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly string _directory;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _sequences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _written = new(StringComparer.Ordinal);
    private readonly HashSet<string> _foreignFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _problems = [];
    private string? _writtenRevisions;
    private long _nextSequence = 1;

    public FileOutboxStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _directory = paths.OutboxDirectory;
    }

    /// <summary>Raised when something could not be written (the game goes on, the next change tries again).</summary>
    public event EventHandler<SessionSaveFailedEventArgs>? SaveFailed;

    /// <summary>What was wrong with files when they were read: damaged ones set aside, newer ones left alone.</summary>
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

    /// <summary>The result of the last write.</summary>
    public SaveResult? LastResult { get; private set; }

    /// <inheritdoc/>
    public OutboxSnapshot Load()
    {
        lock (_gate)
        {
            _problems.Clear();
            _foreignFiles.Clear();
            var entries = new List<(OutboxEntryFile Entry, string File)>();
            var revisions = new Dictionary<string, long>(StringComparer.Ordinal);

            if (Directory.Exists(_directory))
            {
                var revisionsFile = new VersionedJsonFile<RevisionsFile>(Path.Combine(_directory, RevisionsName), SchemaVersion);
                var revisionsRead = revisionsFile.Load();
                if (revisionsRead.IsOk)
                {
                    foreach (var (id, revision) in revisionsRead.Value!.Revisions)
                    {
                        revisions[id] = revision;
                    }
                }
                else if (revisionsRead.Status != StoreStatus.Missing)
                {
                    Note(RevisionsName, revisionsRead.Status, revisionsRead.Detail);
                }

                foreach (var path in Directory.GetFiles(_directory, "*.json").Where(p => !Path.GetFileName(p).Equals(RevisionsName, StringComparison.OrdinalIgnoreCase)))
                {
                    var name = Path.GetFileName(path);
                    var file = new VersionedJsonFile<OutboxEntryFile>(path, SchemaVersion);
                    var read = file.Load();
                    if (!read.IsOk)
                    {
                        Note(name, read.Status, read.Detail);
                        continue;
                    }

                    var entry = read.Value!;
                    if (MessageRevision.MatchIdOf(Utf8.GetBytes(entry.Template)) != entry.MatchId || FileNameFor(entry.MatchId) != name)
                    {
                        file.MoveAside("The message does not belong to its match or file.");
                        _problems.Add($"{name}: the message does not belong to its match; the file was set aside.");
                        continue;
                    }

                    entries.Add((entry, name));
                }
            }

            _sequences.Clear();
            _written.Clear();
            var ordered = entries.OrderBy(e => e.Entry.Sequence).ThenBy(e => e.Entry.MatchId, StringComparer.Ordinal).ToList();
            foreach (var (entry, name) in ordered)
            {
                _sequences[entry.MatchId] = entry.Sequence;
                _written[name] = Serialize(entry);

                // A revision in a message file counts even if the counters file did not get the update (crash in between).
                if (entry.SentRevision is { } sent && sent > revisions.GetValueOrDefault(entry.MatchId))
                {
                    revisions[entry.MatchId] = sent;
                }
            }

            _nextSequence = ordered.Count == 0 ? 1 : ordered.Max(e => e.Entry.Sequence) + 1;
            _writtenRevisions = null;
            return new OutboxSnapshot([.. ordered.Select(e => ToData(e.Entry))], revisions);
        }
    }

    /// <inheritdoc/>
    public void Save(OutboxSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var data in snapshot.Entries)
                {
                    var name = FileNameFor(data.MatchId);
                    wanted.Add(name);
                    if (_foreignFiles.Contains(name))
                    {
                        continue;
                    }

                    if (!_sequences.TryGetValue(data.MatchId, out var sequence))
                    {
                        _sequences[data.MatchId] = sequence = _nextSequence++;
                    }

                    var entry = ToFile(data, sequence);
                    var text = Serialize(entry);
                    if (_written.TryGetValue(name, out var before) && before == text)
                    {
                        continue;
                    }

                    var saved = new VersionedJsonFile<OutboxEntryFile>(Path.Combine(_directory, name), SchemaVersion).Save(entry);
                    if (!saved.IsSaved)
                    {
                        Fail(saved);
                        return;
                    }

                    _written[name] = text;
                }

                var revisions = new RevisionsFile(new Dictionary<string, long>(snapshot.Revisions, StringComparer.Ordinal));
                var revisionsText = System.Text.Json.JsonSerializer.Serialize(revisions, StorageJson.Options);
                if (revisionsText != _writtenRevisions)
                {
                    var saved = new VersionedJsonFile<RevisionsFile>(Path.Combine(_directory, RevisionsName), SchemaVersion).Save(revisions);
                    if (!saved.IsSaved)
                    {
                        Fail(saved);
                        return;
                    }

                    _writtenRevisions = revisionsText;
                }

                foreach (var name in _written.Keys.Where(n => !wanted.Contains(n)).ToList())
                {
                    if (!_foreignFiles.Contains(name))
                    {
                        File.Delete(Path.Combine(_directory, name));
                    }

                    _written.Remove(name);
                }

                foreach (var gone in _sequences.Keys.Where(id => !wanted.Contains(FileNameFor(id))).ToList())
                {
                    _sequences.Remove(gone);
                }

                LastResult = new SaveResult(SaveStatus.Saved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Fail(new SaveResult(SaveStatus.Failed, ex.Message));
            }
        }
    }

    /// <summary>The file name for a match: its id if that is a plain id, else a hash, so a name from outside never reaches the file system.</summary>
    public static string FileNameFor(string matchId)
    {
        var plain = matchId.Length is > 0 and <= 64 && matchId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
        return plain
            ? matchId.ToLowerInvariant() + ".json"
            : "x-" + Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(matchId)))[..32].ToLowerInvariant() + ".json";
    }

    private void Note(string name, StoreStatus status, string? detail)
    {
        if (status is StoreStatus.NewerVersion or StoreStatus.MigrationFailed)
        {
            _foreignFiles.Add(name);
            _problems.Add($"{name}: {detail} The file is left alone.");
        }
        else
        {
            _problems.Add($"{name}: {detail} The file was set aside.");
        }
    }

    private void Fail(SaveResult result)
    {
        LastResult = result;
        SaveFailed?.Invoke(this, new SessionSaveFailedEventArgs(result));
    }

    private static string Serialize(OutboxEntryFile entry) => System.Text.Json.JsonSerializer.Serialize(entry, StorageJson.Options);

    private static OutboxEntryFile ToFile(OutboxEntryData data, long sequence) => new(
        data.MatchId,
        sequence,
        Utf8.GetString(data.Template),
        data.Sent?.Revision,
        data.Sent is null ? null : Utf8.GetString(data.Sent.Bytes),
        data.Attempts,
        data.NextAttemptAt,
        data.Blocked,
        data.LastError);

    private static OutboxEntryData ToData(OutboxEntryFile file) => new(
        file.MatchId,
        Utf8.GetBytes(file.Template),
        file.SentRevision is { } revision && file.SentMessage is { } message ? new SentMessage(revision, Utf8.GetBytes(message)) : null,
        file.Attempts,
        file.NextAttemptAt,
        file.Blocked,
        file.LastError);
}

/// <summary>What the synchronisation remembers of the matches, as <c>sync_state.json</c>.</summary>
public sealed record SyncStateFile(Dictionary<string, MatchSyncState> Matches);

/// <summary><see cref="IMatchSyncStore"/> as a file: whether a completed message has gone out and whether anything has, per match.</summary>
public sealed class FileMatchSyncStore : IMatchSyncStore
{
    private readonly VersionedJsonFile<SyncStateFile> _file;

    public FileMatchSyncStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _file = new VersionedJsonFile<SyncStateFile>(paths.SyncState, 1);
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, MatchSyncState> Load()
    {
        var read = _file.Load();
        return read.IsOk ? new Dictionary<string, MatchSyncState>(read.Value!.Matches, StringComparer.Ordinal) : new Dictionary<string, MatchSyncState>();
    }

    /// <inheritdoc/>
    public void Save(IReadOnlyDictionary<string, MatchSyncState> states) =>
        _file.Save(new SyncStateFile(new Dictionary<string, MatchSyncState>(states, StringComparer.Ordinal)));
}
