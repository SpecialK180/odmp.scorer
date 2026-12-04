namespace OdmpScore.Wpf.Updates;

/// <summary>
/// When updates happen: an update that was downloaded earlier is installed at the next start, before anything is shown; the check
/// for a newer one runs in the background and never disturbs the program (no network, no feed, a broken file: it goes on as it is).
/// An update downloaded meanwhile is installed when the program ends, so a running match is never interrupted.
/// </summary>
public sealed class UpdateCoordinator
{
    private readonly IAppUpdater? _updater;

    /// <param name="updater">The updater; <c>null</c> if there is nothing to update (not installed, no address).</param>
    public UpdateCoordinator(IAppUpdater? updater) => _updater = updater;

    /// <summary>Whether updates are looked for at all.</summary>
    public bool IsActive => _updater is not null;

    /// <summary>The version downloaded in this run, which is installed at exit.</summary>
    public string? DownloadedVersion { get; private set; }

    /// <summary>Why the last check failed, or <c>null</c>.</summary>
    public string? LastError { get; private set; }

    /// <summary>Installs an update that is already downloaded and restarts. Returns whether it did (the process is about to end).</summary>
    public bool ApplyPendingAtStart()
    {
        if (_updater?.PendingVersion is null)
        {
            return false;
        }

        try
        {
            _updater.ApplyAndRestart();
            return true;
        }
        catch (Exception ex) when (IsUpdaterFailure(ex))
        {
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>Looks for a newer version and downloads it; failures are kept in <see cref="LastError"/>, never thrown.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (_updater is null)
        {
            return;
        }

        try
        {
            LastError = null;
            DownloadedVersion = await _updater.CheckAndDownloadAsync(cancellationToken).ConfigureAwait(false) ?? DownloadedVersion;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsUpdaterFailure(ex))
        {
            LastError = ex.Message;
        }
    }

    /// <summary>Hands a downloaded update to the installer, which runs after the program has ended.</summary>
    public void ApplyOnExit()
    {
        if (_updater?.PendingVersion is null)
        {
            return;
        }

        try
        {
            _updater.ApplyOnExit();
        }
        catch (Exception ex) when (IsUpdaterFailure(ex))
        {
            LastError = ex.Message;
        }
    }

    // The updater talks to the network, the disk and a helper program; whatever goes wrong there must not stop the scorer.
#pragma warning disable CA1031
    private static bool IsUpdaterFailure(Exception ex) => ex is not OutOfMemoryException;
#pragma warning restore CA1031
}
