namespace OdmpScore.Storage;

/// <summary>Writes a whole file so that after a crash either the old or the new content is there, complete.</summary>
internal static class AtomicFile
{
    // A temporary file left by a crash is removed by a later write once it is this old (a younger one may still be in use).
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Writes <paramref name="bytes"/> to a temporary file of its own next to <paramref name="path"/> (<c>{name}.{random}.tmp</c>, so two
    /// writers never share one), flushes it to disk and replaces the file. The hooks run after those steps (tests throw from them to
    /// simulate a crash). If the disk refuses, the temporary file is removed and the error passed on.
    /// </summary>
    public static void Write(string path, byte[] bytes, Action? afterTempWritten = null, Action? afterReplaced = null)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }

            afterTempWritten?.Invoke();

            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw;
        }

        RemoveStale(path);
        afterReplaced?.Invoke();
    }

    /// <summary>The temporary files of <paramref name="path"/> (also the fixed name <c>{name}.tmp</c> of earlier versions).</summary>
    public static IEnumerable<string> TemporaryFiles(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var name = Path.GetFileName(path);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.GetFiles(directory, name + ".*tmp")
            .Where(f =>
            {
                var rest = Path.GetFileName(f)[name.Length..];
                return rest == ".tmp" || (rest.Length == 1 + 32 + 4 && rest.EndsWith(".tmp", StringComparison.Ordinal));
            });
    }

    private static void RemoveStale(string path)
    {
        try
        {
            var limit = DateTime.UtcNow - StaleAfter;
            foreach (var temp in TemporaryFiles(path))
            {
                if (temp.EndsWith(Path.GetFileName(path) + ".tmp", StringComparison.OrdinalIgnoreCase) || File.GetLastWriteTimeUtc(temp) < limit)
                {
                    TryDelete(temp);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tidying up only; the next write tries again.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind; removed by a later write.
        }
    }
}
