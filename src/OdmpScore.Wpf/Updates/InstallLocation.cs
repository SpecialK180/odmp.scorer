using System.IO;

namespace OdmpScore.Wpf.Updates;

/// <summary>Tells whether the program runs from an installation made by the setup (it has <c>Update.exe</c> beside the <c>current</c> folder).</summary>
public static class InstallLocation
{
    /// <summary>Whether the program in <paramref name="baseDirectory"/> (default: its own folder) was installed by the setup.</summary>
    public static bool IsInstalled(string? baseDirectory = null)
    {
        var directory = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(directory);
        return parent is not null
            && string.Equals(Path.GetFileName(directory), "current", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(parent, "Update.exe"));
    }
}
