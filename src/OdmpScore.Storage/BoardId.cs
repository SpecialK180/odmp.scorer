namespace OdmpScore.Storage;

/// <summary>
/// The id of this installation (<c>board.id</c> in the profile): made once, then kept. It tells the folders of the boards in the shared
/// statistics folder apart when two boards were given the same device name.
/// </summary>
public static class BoardId
{
    /// <summary>Reads the id, or makes and saves a new one; if it cannot be saved, a new one is used for this run only.</summary>
    public static string LoadOrCreate(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path).Trim(), out var existing))
            {
                return existing.ToString("N");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Made anew below.
        }

        var id = Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            AtomicFile.Write(path, System.Text.Encoding.UTF8.GetBytes(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Used for this run; the claim of the shared folder then fails next time and says so.
        }

        return id;
    }
}
