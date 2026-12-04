using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OdmpScore.Storage;

/// <summary>The JSON options of the files in <c>%LOCALAPPDATA%\OdmpScore\</c>: snake_case, indented, unknown members ignored.</summary>
public static class StorageJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };
}

/// <summary>What became of reading a versioned file.</summary>
public enum StoreStatus
{
    /// <summary>Read (and migrated in memory if it was older).</summary>
    Ok,

    /// <summary>There is no file.</summary>
    Missing,

    /// <summary>The file is unreadable; it was moved aside (see <see cref="StoreRead{T}.CorruptPath"/>) and not deleted.</summary>
    Corrupt,

    /// <summary>The file was written by a newer program. It is left alone and never overwritten.</summary>
    NewerVersion,

    /// <summary>The file is older but cannot be migrated. It is left alone.</summary>
    MigrationFailed,
}

/// <summary>The outcome of <see cref="VersionedJsonFile{T}.Load"/>.</summary>
public sealed record StoreRead<T>(StoreStatus Status, T? Value, string? Detail = null, string? CorruptPath = null)
    where T : class
{
    public bool IsOk => Status == StoreStatus.Ok;
}

/// <summary>What became of writing a versioned file.</summary>
public enum SaveStatus
{
    Saved,

    /// <summary>A file of a newer version is there; it was not touched.</summary>
    BlockedByNewerVersion,

    /// <summary>The disk refused (full, locked, no access); the file is as it was.</summary>
    Failed,
}

public sealed record SaveResult(SaveStatus Status, string? Detail = null)
{
    public bool IsSaved => Status == SaveStatus.Saved;
}

/// <summary>The steps of an atomic write, for tests that simulate a crash in between.</summary>
public enum WriteStage
{
    /// <summary>The temporary file is complete and flushed; nothing is replaced yet.</summary>
    TempWritten,

    /// <summary>The temporary file has replaced the file.</summary>
    Replaced,
}

/// <summary>
/// One JSON file: written atomically (temporary file, flush, replace), carries <c>schema_version</c>, is migrated
/// when older, is never overwritten when newer, and is set aside as <c>.corrupt</c> (never deleted) when unreadable.
/// Thread-safe within one instance. Tests use a temporary directory as the path, never the real profile.
/// </summary>
/// <typeparam name="T">The content; serialised with <see cref="StorageJson.Options"/>.</typeparam>
public sealed class VersionedJsonFile<T>
    where T : class
{
    private const string VersionMember = "schema_version";

    private readonly string _path;
    private readonly int _currentVersion;
    private readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> _migrations;
    private readonly Action<WriteStage>? _stageHook;
    private readonly object _gate = new();

    /// <param name="path">The file.</param>
    /// <param name="currentVersion">The version this program writes (at least 1).</param>
    /// <param name="migrations">Step <c>n</c> turns the content of version <c>n</c> into that of <c>n + 1</c> (without <c>schema_version</c>).</param>
    /// <param name="stageHook">Called after each stage of a write; a test throws from it to simulate a crash.</param>
    public VersionedJsonFile(
        string path,
        int currentVersion = 1,
        IReadOnlyDictionary<int, Func<JsonObject, JsonObject>>? migrations = null,
        Action<WriteStage>? stageHook = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(currentVersion, 1);
        _path = path;
        _currentVersion = currentVersion;
        _migrations = migrations ?? new Dictionary<int, Func<JsonObject, JsonObject>>();
        _stageHook = stageHook;
    }

    /// <summary>The path of the file.</summary>
    public string Path => _path;

    /// <summary>Reads the file; an unreadable one is moved aside, a newer or unmigratable one stays untouched.</summary>
    public StoreRead<T> Load() => Read(setAside: true);

    /// <summary>
    /// Reads the file without ever changing it: an unreadable one is reported as <see cref="StoreStatus.Corrupt"/> but stays where it is
    /// (no <see cref="StoreRead{T}.CorruptPath"/>). For files that belong to someone else, such as another board's copy in a synchronised folder.
    /// </summary>
    public StoreRead<T> Peek() => Read(setAside: false);

    private StoreRead<T> Read(bool setAside)
    {
        lock (_gate)
        {
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(_path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new StoreRead<T>(StoreStatus.Missing, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Cannot even be read: nothing is known about it, so nothing is touched.
                return new StoreRead<T>(StoreStatus.MigrationFailed, null, $"The file cannot be read: {ex.Message}");
            }

            var parsed = Parse(bytes, out var version, out var content, out var problem);
            if (!parsed)
            {
                return Unreadable(setAside, $"The file is not valid: {problem}");
            }

            if (version > _currentVersion)
            {
                return new StoreRead<T>(StoreStatus.NewerVersion, null, $"The file has version {version}, this program knows up to {_currentVersion}.");
            }

            if (version < _currentVersion && !TryMigrate(content!, version, out content, out problem))
            {
                return new StoreRead<T>(StoreStatus.MigrationFailed, null, problem);
            }

            try
            {
                var value = content.Deserialize<T>(StorageJson.Options);
                return value is null ? Unreadable(setAside, "The file has no content.") : new StoreRead<T>(StoreStatus.Ok, value);
            }
            catch (JsonException ex)
            {
                return Unreadable(setAside, $"The content does not fit: {ex.Message}");
            }
        }
    }

    /// <summary>Writes the value atomically; never overwrites a newer file; keeps the file of an older version once as <c>.v{n}.bak</c>.</summary>
    public SaveResult Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            try
            {
                var existing = ReadVersionOfExisting();
                if (existing > _currentVersion)
                {
                    return new SaveResult(SaveStatus.BlockedByNewerVersion, $"The file has version {existing}, this program writes {_currentVersion}.");
                }

                var node = JsonSerializer.SerializeToNode(value, StorageJson.Options)?.AsObject()
                    ?? throw new InvalidOperationException("The value has no JSON object form.");
                var document = new JsonObject { [VersionMember] = _currentVersion };
                foreach (var (name, child) in node.ToList())
                {
                    node.Remove(name);
                    document[name] = child;
                }

                var bytes = new UTF8Encoding(false).GetBytes(document.ToJsonString(StorageJson.Options));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path))!);
                if (existing == -1)
                {
                    // An unreadable file is never overwritten silently: it is set aside first.
                    SetAside("The file was not valid when it was about to be replaced.");
                }
                else if (existing is { } older && older < _currentVersion)
                {
                    KeepBackup(older);
                }

                WriteAtomically(bytes);
                return new SaveResult(SaveStatus.Saved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new SaveResult(SaveStatus.Failed, ex.Message);
            }
        }
    }

    /// <summary>Sets the file aside as <c>.corrupt</c> although it parsed (its content turned out to be unusable); returns the new path, or <c>null</c> if it could not be moved.</summary>
    public string? MoveAside(string reason)
    {
        lock (_gate)
        {
            return File.Exists(_path) ? SetAside(reason).CorruptPath : null;
        }
    }

    /// <summary>Removes the file (e.g. when a match ends); a file of a newer version is kept. Returns whether a file was removed.</summary>
    public bool Delete()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path) || ReadVersionOfExisting() > _currentVersion)
                {
                    return false;
                }

                File.Delete(_path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private static bool Parse(byte[] bytes, out int version, out JsonObject? content, out string problem)
    {
        version = 0;
        content = null;
        try
        {
            if (JsonNode.Parse(bytes, null, new JsonDocumentOptions { AllowTrailingCommas = false }) is not JsonObject root)
            {
                problem = "the top level is not an object";
                return false;
            }

            if (!root.TryGetPropertyValue(VersionMember, out var node)
                || node is not JsonValue number
                || !number.TryGetValue(out version)
                || version < 1)
            {
                problem = $"'{VersionMember}' is missing or not a whole number from 1";
                return false;
            }

            root.Remove(VersionMember);
            content = root;
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // ArgumentException: a member name that appears twice.
            problem = ex.Message;
            return false;
        }
    }

    private bool TryMigrate(JsonObject content, int from, out JsonObject migrated, out string problem)
    {
        migrated = content;
        for (var step = from; step < _currentVersion; step++)
        {
            if (!_migrations.TryGetValue(step, out var migrate))
            {
                problem = $"There is no migration from version {step} to {step + 1}.";
                return false;
            }

            try
            {
                migrated = migrate(migrated);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or NullReferenceException or FormatException)
            {
                problem = $"The migration from version {step} failed: {ex.Message}";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    // The version of the file on disk; null if there is none, -1 if it cannot be read as a versioned file.
    private int? ReadVersionOfExisting()
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        return Parse(File.ReadAllBytes(_path), out var version, out _, out _) ? version : -1;
    }

    private void KeepBackup(int version)
    {
        var backup = $"{_path}.v{version}.bak";
        if (!File.Exists(backup))
        {
            File.Copy(_path, backup);
        }
    }

    private void WriteAtomically(byte[] bytes) =>
        AtomicFile.Write(_path, bytes, _stageHook is null ? null : () => _stageHook(WriteStage.TempWritten), _stageHook is null ? null : () => _stageHook(WriteStage.Replaced));

    private StoreRead<T> Unreadable(bool setAside, string detail) =>
        setAside ? SetAside(detail) : new StoreRead<T>(StoreStatus.Corrupt, null, detail);

    // Moves the unreadable file aside under a name that is free, so nothing is ever overwritten or lost.
    private StoreRead<T> SetAside(string detail)
    {
        var target = _path + ".corrupt";
        for (var n = 2; File.Exists(target); n++)
        {
            target = $"{_path}.corrupt{n}";
        }

        try
        {
            File.Move(_path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new StoreRead<T>(StoreStatus.Corrupt, null, $"{detail} It could not be set aside: {ex.Message}");
        }

        return new StoreRead<T>(StoreStatus.Corrupt, null, detail, target);
    }
}
