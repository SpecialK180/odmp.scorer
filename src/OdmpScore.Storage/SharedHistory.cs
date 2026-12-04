namespace OdmpScore.Storage;

/// <summary>One board in the shared statistics folder: its name (the folder's name) and its matches.</summary>
public sealed record SharedBoard(string Name, HistoryStore History);

/// <summary>
/// The shared statistics folder: every board keeps a copy of its finished matches in a folder of its own
/// (<c>{shared folder}\{device name}\</c>, the same files as <c>history\</c>), and reads the folders of the other boards.
/// A board only ever writes into its own folder, so boards never write to the same file; a synchronised folder
/// (OneDrive, a share) is enough. The folders of the other boards are only read (<see cref="HistoryStore.ReadOnly"/>): a file there that
/// cannot be read (perhaps half synchronised) is skipped, never set aside. A board marks its folder with its installation id
/// (<c>.board</c>), so a second board that was given the same device name does not write into it. Nothing here may disturb scoring: an unreachable folder is skipped and noted in
/// <see cref="LastError"/>, and the next change copies what was missed.
/// </summary>
public sealed class SharedHistory
{
    private readonly Func<string?> _directory;
    private readonly Func<string> _device;
    private readonly string? _boardId;
    private readonly object _gate = new();
    private string? _lastError;
    private bool _nameTaken;

    /// <summary>The file in a board's folder that names the installation the folder belongs to.</summary>
    public const string MarkerFileName = ".board";

    /// <param name="directory">The shared folder from the settings (read at every use); <c>null</c> or empty when not set.</param>
    /// <param name="device">The name of this board (read at every use).</param>
    /// <param name="boardId">The id of this installation; with it the board claims its folder and keeps out of a folder another board claimed. <c>null</c>: no claim (tests).</param>
    public SharedHistory(Func<string?> directory, Func<string> device, string? boardId = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(device);
        _directory = directory;
        _device = device;
        _boardId = string.IsNullOrWhiteSpace(boardId) ? null : boardId.Trim();
    }

    /// <summary>Whether a shared folder is set.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_directory());

    /// <summary>What went wrong the last time the folder was written, or <c>null</c>.</summary>
    public string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _lastError;
            }
        }
    }

    /// <summary>
    /// Whether the folder of this board's device name belongs to another board (it was given the same device name); nothing is written
    /// then until the device name is changed.
    /// </summary>
    public bool NameTaken
    {
        get
        {
            lock (_gate)
            {
                return _nameTaken;
            }
        }
    }

    /// <summary>The name of this board's folder: the device name without what a folder name cannot hold.</summary>
    public static string FolderName(string device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. device.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c)]).TrimEnd('.', ' ');
        return name.Length == 0 ? "scorer" : name;
    }

    /// <summary>Takes over a change of the local history: copies the match filed, or removes the copy of the match taken out.</summary>
    public void Apply(HistoryChange change, HistoryStore local)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(local);
        if (OwnFolder() is not { } folder)
        {
            return;
        }

        lock (_gate)
        {
            Guarded(folder, () =>
            {
                var own = new HistoryStore(folder);
                if (change.Removed)
                {
                    own.Remove(change.MatchId);
                }
                else if (change.FileName is { } name && local.ReadFile(name) is { } content)
                {
                    own.Import(name, content);
                }
            });
        }
    }

    /// <summary>
    /// Copies every match of the local history that is not in this board's folder yet (at start, after the folder was set or
    /// was unreachable). Matches that left the local history are not removed from the copy: only taking a match out does that,
    /// so a limit of the history does not shorten the statistics.
    /// </summary>
    public void PublishAll(HistoryStore local)
    {
        ArgumentNullException.ThrowIfNull(local);
        if (OwnFolder() is not { } folder)
        {
            return;
        }

        lock (_gate)
        {
            Guarded(folder, () =>
            {
                var own = new HistoryStore(folder);
                var have = own.FileNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var name in local.FileNames().Where(n => !have.Contains(n)))
                {
                    if (local.ReadFile(name) is { } content)
                    {
                        own.Import(name, content);
                    }
                }
            });
        }
    }

    /// <summary>
    /// The boards in the shared folder, this board included (its copy is the same as the local history). Empty if no folder is set
    /// or it cannot be reached; <paramref name="reachable"/> tells which.
    /// </summary>
    public IReadOnlyList<SharedBoard> Boards(out bool reachable)
    {
        reachable = true;
        var root = _directory();
        if (string.IsNullOrWhiteSpace(root))
        {
            return [];
        }

        try
        {
            if (!Directory.Exists(root))
            {
                reachable = false;
                return [];
            }

            return [.. Directory.GetDirectories(root)
                .OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => new SharedBoard(Path.GetFileName(d), HistoryStore.ReadOnly(d)))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reachable = false;
            return [];
        }
    }

    private string? OwnFolder() =>
        string.IsNullOrWhiteSpace(_directory()) ? null : Path.Combine(_directory()!, FolderName(_device()));

    private void Guarded(string folder, Action action)
    {
        try
        {
            if (!Claim(folder))
            {
                _nameTaken = true;
                _lastError = $"The folder '{Path.GetFileName(folder)}' belongs to another board with the same device name.";
                return;
            }

            _nameTaken = false;
            action();
            _lastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _lastError = ex.Message;
        }
    }

    // True if the folder is this board's: it carries this board's id, or no id yet (a new folder, or one written before
    // folders were marked), in which case this board marks it now. Without an id of its own the board claims nothing.
    private bool Claim(string folder)
    {
        if (_boardId is null)
        {
            return true;
        }

        var marker = Path.Combine(folder, MarkerFileName);
        if (File.Exists(marker))
        {
            var owner = File.ReadAllText(marker).Trim();
            if (owner.Length > 0)
            {
                return string.Equals(owner, _boardId, StringComparison.OrdinalIgnoreCase);
            }
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(marker, _boardId);
        return true;
    }
}
