namespace OdmpScore.Storage;

/// <summary>Where the files of the program live. Tests pass a temporary directory, never the real profile.</summary>
public sealed class StoragePaths
{
    /// <param name="root">The directory of the program's data.</param>
    /// <param name="settingsDirectory">Where <c>settings.json</c> lives; <c>null</c> for <paramref name="root"/>.</param>
    public StoragePaths(string root, string? settingsDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = root;
        SettingsDirectory = string.IsNullOrWhiteSpace(settingsDirectory) ? root : settingsDirectory;
    }

    /// <summary>The directory of the program's files.</summary>
    public string Root { get; }

    /// <summary>The directory of <c>settings.json</c>; the program's own directory in the installed program, so a copy of the folder carries the settings.</summary>
    public string SettingsDirectory { get; }

    public string Settings => Path.Combine(SettingsDirectory, "settings.json");

    /// <summary>The place the settings had before they moved next to the program.</summary>
    public string LegacySettings => Path.Combine(Root, "settings.json");

    /// <summary>Takes over the settings of the profile directory once, if there are none next to the program yet. Returns whether it did.</summary>
    public bool MigrateLegacySettings()
    {
        if (File.Exists(Settings) || !File.Exists(LegacySettings))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.Copy(LegacySettings, Settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The token, protected for the current Windows user; binary.</summary>
    public string Token => Path.Combine(Root, "token.bin");

    /// <summary>The id of this installation (see <see cref="OdmpScore.Storage.BoardId"/>).</summary>
    public string BoardId => Path.Combine(Root, "board.id");

    public string Session => Path.Combine(Root, "session.json");

    /// <summary>What the synchronisation remembers of each match (completed sent, anything sent).</summary>
    public string SyncState => Path.Combine(Root, "sync_state.json");

    public string OutboxDirectory => Path.Combine(Root, "outbox");

    /// <summary>The last valid capabilities of the receiver.</summary>
    public string Capabilities => Path.Combine(Root, "capabilities.json");

    /// <summary>The editable copy of the delivered default capabilities.</summary>
    public string CapabilitiesDefaults => Path.Combine(Root, "capabilities.defaults.json");

    /// <summary>The last player list loaded from the receiver (valid for one base URL and token only).</summary>
    public string Players => Path.Combine(Root, "players.json");

    public string HistoryDirectory => Path.Combine(Root, "history");

    public string CsvDirectory => Path.Combine(Root, "csv");

    public string LogDirectory => Path.Combine(Root, "logs");

    /// <summary>Language files of the operator (<c>xx.json</c>), in addition to the delivered ones.</summary>
    public string LanguageDirectory => Path.Combine(Root, "languages");

    /// <summary>Folder of the optional logo (<c>logo.png</c> or <c>logo.jpg</c>) of the operator.</summary>
    public string LogoDirectory => Path.Combine(Root, "logo");

    /// <summary>
    /// <c>%LOCALAPPDATA%\OdmpScore\</c> of the current user; only <c>settings.json</c> lives next to the program.
    /// </summary>
    /// <param name="installedByUpdater">
    /// The program was installed by the updater, which replaces the program folder with every update: the settings then stay in
    /// the profile directory too, or an update would delete them.
    /// </param>
    public static StoragePaths ForCurrentUser(bool installedByUpdater = false) =>
        new(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdmpScore"),
            installedByUpdater ? null : AppContext.BaseDirectory);
}
