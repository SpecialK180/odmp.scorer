using System.Text;
using OdmpScore.Odmp;
using OdmpScore.Sync;

namespace OdmpScore.Storage;

/// <summary>The last valid capabilities as <c>capabilities.json</c> holds them: the receiver's document as text and when it was read.</summary>
public sealed record CapabilitiesCacheFile(string Json, DateTimeOffset FetchedAt);

/// <summary><see cref="ICapabilitiesStore"/> as a file (<c>capabilities.json</c>): the last valid capabilities of the receiver survive a restart.</summary>
public sealed class FileCapabilitiesStore : ICapabilitiesStore
{
    private readonly VersionedJsonFile<CapabilitiesCacheFile> _file;

    public FileCapabilitiesStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _file = new VersionedJsonFile<CapabilitiesCacheFile>(paths.Capabilities, 1);
    }

    /// <summary>The result of the last write.</summary>
    public SaveResult? LastResult { get; private set; }

    /// <summary>The cached document, or <c>null</c> if there is none or it cannot be used (a damaged file is set aside, a newer one left alone).</summary>
    public CachedCapabilities? Load()
    {
        var read = _file.Load();
        return read.IsOk ? new CachedCapabilities(read.Value!.Json, read.Value.FetchedAt) : null;
    }

    /// <summary>Writes the document; a failure is kept in <see cref="LastResult"/> and never stops the program (the cache is only a convenience).</summary>
    public void Save(CachedCapabilities cached)
    {
        ArgumentNullException.ThrowIfNull(cached);
        LastResult = _file.Save(new CapabilitiesCacheFile(cached.Json, cached.FetchedAt));
    }
}

/// <summary>What <see cref="CapabilitiesDefaultsFile.Load"/> found.</summary>
/// <param name="Json">The text of the edited defaults if the file is there and usable; otherwise <c>null</c> (the built-in values apply).</param>
/// <param name="Problem">Why the file is not used, if it exists but is not usable.</param>
public sealed record DefaultsLoad(string? Json, string? Problem);

/// <summary>
/// The editable copy of the delivered default capabilities (<c>capabilities.defaults.json</c>):
/// copied from the built-in text on the first start, never overwritten afterwards, used while the receiver is unknown.
/// </summary>
public static class CapabilitiesDefaultsFile
{
    private const long MaxBytes = 1 << 20;

    /// <summary>Copies the built-in defaults to the file if there is none. Returns whether it was written now.</summary>
    public static bool EnsureCopied(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            if (File.Exists(paths.CapabilitiesDefaults))
            {
                return false;
            }

            Directory.CreateDirectory(paths.Root);
            AtomicFile.Write(paths.CapabilitiesDefaults, new UTF8Encoding(false).GetBytes(BuiltInDefaults.Json()));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the copy the built-in values apply; nothing else depends on it.
            return false;
        }
    }

    /// <summary>Reads the edited file. A file that is too big, not JSON or not a usable capabilities document is reported and not used.</summary>
    public static DefaultsLoad Load(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            var info = new FileInfo(paths.CapabilitiesDefaults);
            if (!info.Exists)
            {
                return new DefaultsLoad(null, null);
            }

            if (info.Length > MaxBytes)
            {
                return new DefaultsLoad(null, "The file with the default capabilities is too large.");
            }

            var text = File.ReadAllText(paths.CapabilitiesDefaults, Encoding.UTF8);
            var read = OdmpJson.Read<CapabilitiesDto>(text);
            if (!read.IsSuccess)
            {
                return new DefaultsLoad(null, $"The file with the default capabilities is not valid: {read.Error.Message}");
            }

            return CapabilitiesProvider.Validate(read.Value!) is { } problem
                ? new DefaultsLoad(null, $"The file with the default capabilities cannot be used ({problem}).")
                : new DefaultsLoad(text, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DefaultsLoad(null, $"The file with the default capabilities cannot be read: {ex.Message}");
        }
    }
}
