namespace OdmpScore.Wpf.Updates;

/// <summary>What the program needs from an updater; <see cref="VelopackAppUpdater"/> is the real one, tests use a fake.</summary>
public interface IAppUpdater
{
    /// <summary>The version of an update that is downloaded and waits to be installed, or <c>null</c>.</summary>
    string? PendingVersion { get; }

    /// <summary>Looks for a newer version and downloads it; returns its version, or <c>null</c> if the program is up to date.</summary>
    Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken);

    /// <summary>Installs the pending update now and starts the program again; the process ends.</summary>
    void ApplyAndRestart();

    /// <summary>Installs the pending update once this process has ended (no restart).</summary>
    void ApplyOnExit();
}
