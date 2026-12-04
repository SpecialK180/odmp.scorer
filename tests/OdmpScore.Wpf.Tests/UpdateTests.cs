using OdmpScore.Wpf.Updates;

namespace OdmpScore.Wpf.Tests;

public sealed class UpdateTests
{
    private sealed class FakeUpdater : IAppUpdater
    {
        public string? PendingVersion { get; set; }

        public string? Available { get; set; }

        public Exception? Failure { get; set; }

        public int Checks { get; private set; }

        public int AppliedAndRestarted { get; private set; }

        public int AppliedOnExit { get; private set; }

        public Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken)
        {
            Checks++;
            if (Failure is not null)
            {
                throw Failure;
            }

            if (Available is not null)
            {
                PendingVersion = Available;
            }

            return Task.FromResult(Available);
        }

        public void ApplyAndRestart()
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            AppliedAndRestarted++;
        }

        public void ApplyOnExit() => AppliedOnExit++;
    }

    [Fact]
    public async Task Without_an_updater_nothing_happens()
    {
        var coordinator = new UpdateCoordinator(null);

        Assert.False(coordinator.IsActive);
        Assert.False(coordinator.ApplyPendingAtStart());
        await coordinator.CheckAsync();
        coordinator.ApplyOnExit();

        Assert.Null(coordinator.DownloadedVersion);
        Assert.Null(coordinator.LastError);
    }

    [Fact]
    public void An_update_downloaded_earlier_is_installed_at_the_start()
    {
        var updater = new FakeUpdater { PendingVersion = "1.1.0" };
        var coordinator = new UpdateCoordinator(updater);

        Assert.True(coordinator.ApplyPendingAtStart());
        Assert.Equal(1, updater.AppliedAndRestarted);
    }

    [Fact]
    public void Without_a_pending_update_the_start_goes_on()
    {
        var updater = new FakeUpdater();
        var coordinator = new UpdateCoordinator(updater);

        Assert.False(coordinator.ApplyPendingAtStart());
        Assert.Equal(0, updater.AppliedAndRestarted);
    }

    [Fact]
    public void A_failing_installation_at_the_start_does_not_stop_the_program()
    {
        var updater = new FakeUpdater { PendingVersion = "1.1.0", Failure = new InvalidOperationException("Update.exe fehlt") };
        var coordinator = new UpdateCoordinator(updater);

        Assert.False(coordinator.ApplyPendingAtStart());
        Assert.Equal("Update.exe fehlt", coordinator.LastError);
    }

    [Fact]
    public async Task A_newer_version_is_downloaded_and_installed_only_at_exit()
    {
        var updater = new FakeUpdater { Available = "1.2.0" };
        var coordinator = new UpdateCoordinator(updater);

        await coordinator.CheckAsync();

        Assert.Equal("1.2.0", coordinator.DownloadedVersion);
        Assert.Equal(0, updater.AppliedAndRestarted);
        Assert.Equal(0, updater.AppliedOnExit);

        coordinator.ApplyOnExit();

        Assert.Equal(1, updater.AppliedOnExit);
        Assert.Equal(0, updater.AppliedAndRestarted);
    }

    [Fact]
    public async Task Without_a_newer_version_nothing_is_installed_at_exit()
    {
        var updater = new FakeUpdater();
        var coordinator = new UpdateCoordinator(updater);

        await coordinator.CheckAsync();
        coordinator.ApplyOnExit();

        Assert.Null(coordinator.DownloadedVersion);
        Assert.Equal(0, updater.AppliedOnExit);
    }

    [Fact]
    public async Task A_failing_check_is_kept_and_not_thrown()
    {
        var updater = new FakeUpdater { Failure = new HttpRequestException("no network") };
        var coordinator = new UpdateCoordinator(updater);

        await coordinator.CheckAsync();

        Assert.Equal("no network", coordinator.LastError);
        Assert.Null(coordinator.DownloadedVersion);
    }

    [Fact]
    public async Task A_check_after_a_failure_clears_the_error()
    {
        var updater = new FakeUpdater { Failure = new HttpRequestException("no network") };
        var coordinator = new UpdateCoordinator(updater);
        await coordinator.CheckAsync();

        updater.Failure = null;
        await coordinator.CheckAsync();

        Assert.Null(coordinator.LastError);
    }

    [Fact]
    public async Task A_cancelled_check_is_not_swallowed()
    {
        var updater = new FakeUpdater { Failure = new OperationCanceledException() };
        var coordinator = new UpdateCoordinator(updater);

        await Assert.ThrowsAsync<OperationCanceledException>(() => coordinator.CheckAsync());
    }

    [Fact]
    public void A_folder_with_update_exe_beside_current_is_an_installation()
    {
        var root = Path.Combine(Path.GetTempPath(), "odmp-install-" + Guid.NewGuid().ToString("N"));
        try
        {
            var current = Path.Combine(root, "current");
            Directory.CreateDirectory(current);

            Assert.False(InstallLocation.IsInstalled(current));

            File.WriteAllText(Path.Combine(root, "Update.exe"), string.Empty);

            Assert.True(InstallLocation.IsInstalled(current));
            Assert.True(InstallLocation.IsInstalled(current + Path.DirectorySeparatorChar));
            Assert.False(InstallLocation.IsInstalled(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
