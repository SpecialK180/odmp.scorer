using Velopack;
using Velopack.Sources;

namespace OdmpScore.Wpf.Updates;

/// <summary>
/// Updates the installed program from a feed made by <c>vpk pack</c>: the GitHub Releases of a repository
/// (<c>https://github.com/owner/repo</c>), another https address, or a folder.
/// </summary>
public sealed class VelopackAppUpdater : IAppUpdater
{
    private readonly UpdateManager _manager;
    private VelopackAsset? _downloaded;

    private VelopackAppUpdater(UpdateManager manager) => _manager = manager;

    /// <summary>The updater for <paramref name="source"/>, or <c>null</c> if the program was not installed by the setup (a copy of the folder, a debug run).</summary>
    public static VelopackAppUpdater? Create(string source, string? channel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var options = string.IsNullOrWhiteSpace(channel) ? null : new UpdateOptions { ExplicitChannel = channel.Trim() };
        var manager = new UpdateManager(CreateSource(source, channel), options);
        return manager.IsInstalled ? new VelopackAppUpdater(manager) : null;
    }

    /// <summary>The standard channel of <c>vpk pack</c>; every other channel is taken to be a pre-release channel on GitHub.</summary>
    public const string StandardChannel = "win";

    /// <summary>A GitHub repository address gets the GitHub source (public repository, no token); anything else is a plain feed.</summary>
    public static IUpdateSource CreateSource(string source, string? channel)
    {
        if (TryGetGitHubRepository(source) is { } repository)
        {
            var preRelease = !string.IsNullOrWhiteSpace(channel) && !string.Equals(channel.Trim(), StandardChannel, StringComparison.OrdinalIgnoreCase);
            return new GithubSource(repository, null, preRelease);
        }

        return new SimpleWebSource(source);
    }

    /// <summary><c>https://github.com/owner/repo</c> (a trailing slash or <c>.git</c> is fine) or <c>null</c> if the address is something else.</summary>
    public static string? TryGetGitHubRepository(string source)
    {
        if (!Uri.TryCreate(source.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return null;
        }

        var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        return $"https://github.com/{parts[0]}/{repo}";
    }

    /// <inheritdoc/>
    public string? PendingVersion => (_downloaded ?? _manager.UpdatePendingRestart)?.Version.ToString();

    /// <inheritdoc/>
    public async Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken)
    {
        var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
        if (info is null)
        {
            return null;
        }

        await _manager.DownloadUpdatesAsync(info, cancelToken: cancellationToken).ConfigureAwait(false);
        _downloaded = info.TargetFullRelease;
        return info.TargetFullRelease.Version.ToString();
    }

    /// <inheritdoc/>
    public void ApplyAndRestart()
    {
        if ((_downloaded ?? _manager.UpdatePendingRestart) is { } asset)
        {
            _manager.ApplyUpdatesAndRestart(asset);
        }
    }

    /// <inheritdoc/>
    public void ApplyOnExit()
    {
        if ((_downloaded ?? _manager.UpdatePendingRestart) is { } asset)
        {
            _manager.WaitExitThenApplyUpdates(asset, silent: true, restart: false);
        }
    }
}
