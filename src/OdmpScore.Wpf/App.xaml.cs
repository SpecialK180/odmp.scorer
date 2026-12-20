using System.IO;
using System.Windows;
using OdmpScore.Storage;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.Resources;
using OdmpScore.Wpf.Themes;
using OdmpScore.Wpf.Updates;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf;

/// <summary>The application: builds the parts (<see cref="AppComposition"/>), the window and its view model, and nothing else.</summary>
public partial class App : Application
{
    private AppServices? _services;
    private MainViewModel? _main;
    private System.Windows.Media.ImageSource? _ownLogo;
    private Action? _stopSync;
    private UpdateCoordinator? _updates;
    private Func<SharedSettings, string, Task<int>>? _sendSettings;
    private Action? _stopSettingsSync;
    private bool _settingsDialogOpen;
    private DateTimeOffset _lastErrorShown = DateTimeOffset.MinValue;

    /// <summary>Where errors nobody handled are written; set by <see cref="Program"/>.</summary>
    public FileLog? Log { get; init; }

    /// <summary>Brings the main window forward (another copy of the program was started).</summary>
    public void BringToFront()
    {
        if (MainWindow is not { } window)
        {
            return;
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Show();
        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        Log?.Info($"Start, version {AppServices.Version}.");

        try
        {
            var paths = StoragePaths.ForCurrentUser(installedByUpdater: InstallLocation.IsInstalled());
            paths.MigrateLegacySettings();
            _services = AppComposition.Create(paths);
            _services.UseBackgroundWrites();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log?.Error("The program could not start.", ex);
            MessageBox.Show(ex.Message, Strings.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var services = _services;
        _updates = CreateUpdates(services.Settings);
        if (_updates.ApplyPendingAtStart())
        {
            // The installer takes over; the program starts again in the new version.
            Shutdown();
            return;
        }

        Strings.Use(services.Settings.Language, LanguageFolders(services.Paths));
        var viewModel = new MainViewModel(
            services.Settings.DisplayOptions,
            display => services.UpdateSettings(services.Settings with { Display = display }),
            () => OpenSettings(services),
            () => OpenNewGame(services),
            () => Shutdown());
        _main = viewModel;
        _ownLogo = LogoLoader.Load(LogoLoader.Folders(services.Paths));
        viewModel.Logo = _ownLogo ?? DefaultLogo.Create(false);
        viewModel.PickCsvFile = () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Strings.Get("Csv.Send.Filter"), InitialDirectory = services.Csv.Directory };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        };
        viewModel.SendCsvFile = services.SendCsv;
        Views.StatisticsWindow? statisticsWindow = null;
        viewModel.OpenStatistics = () =>
        {
            if (statisticsWindow is not null)
            {
                statisticsWindow.Activate();
                return;
            }

            statisticsWindow = new Views.StatisticsWindow(viewModel) { Owner = MainWindow };
            statisticsWindow.Closed += (_, _) => statisticsWindow = null;
            statisticsWindow.Show();
        };
        Views.HistoryWindow? historyWindow = null;
        viewModel.OpenHistory = () =>
        {
            if (historyWindow is not null)
            {
                // Already open: read the list again (a match may have ended) and bring it forward.
                (historyWindow.DataContext as HistoryViewModel)?.Refresh();
                historyWindow.Activate();
                return;
            }

            historyWindow = new Views.HistoryWindow(new HistoryViewModel(services.History, services.Clock)) { Owner = MainWindow };
            historyWindow.Closed += (_, _) => historyWindow = null;
            historyWindow.Show();
        };
        Views.PlayerStatsWindow? playerStatsWindow = null;

        // Matches already read stay remembered while the program runs, so opening the window again only reads new or changed files.
        var historyCache = new HistoryReadCache();
        viewModel.OpenPlayerStats = () =>
        {
            if (playerStatsWindow is not null)
            {
                if (playerStatsWindow.DataContext is PlayerStatsViewModel open)
                {
                    _ = open.RefreshAsync();
                }

                playerStatsWindow.Activate();
                return;
            }

            var stats = new PlayerStatsViewModel(services.History, services.Clock, services.Shared, services.Device, historyCache, loadNow: false);
            playerStatsWindow = new Views.PlayerStatsWindow(stats) { Owner = MainWindow };
            playerStatsWindow.Closed += (_, _) => playerStatsWindow = null;
            playerStatsWindow.Show();
            _ = stats.RefreshAsync();
        };
        var backup = new BackupActions(
            services,
            suggested =>
            {
                var dialog = new Microsoft.Win32.SaveFileDialog { Filter = Strings.Get("Backup.Filter"), FileName = suggested, DefaultExt = ".zip", AddExtension = true };
                return dialog.ShowDialog() == true ? dialog.FileName : null;
            },
            () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Strings.Get("Backup.Filter") };
                return dialog.ShowDialog() == true ? dialog.FileName : null;
            },
            () => MessageBox.Show(Strings.Get("Backup.Restore.Confirm"), Strings.Get("App.Title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes,
            text => MessageBox.Show(text, Strings.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Information));
        viewModel.CreateBackup = () => backup.Create();
        viewModel.RestoreBackup = () => backup.Restore();
        viewModel.ShowMessage = text => MessageBox.Show(text, Strings.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Information);
        viewModel.PromptLegShot = (text, answer) => Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => answer(MessageBox.Show(MainWindow, text, Strings.Get("App.Title"), MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.OK) == MessageBoxResult.OK)));
        viewModel.ConfirmDiscard = () => MessageBox.Show(Strings.Get("Discard.Confirm"), Strings.Get("App.Title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        void ApplyTheme(ThemeChoice choice, IReadOnlyDictionary<string, string>? colors, ThemeChoice colorBase)
        {
            ThemeService.Apply(this, choice, colors, colorBase);
            if (_ownLogo is null)
            {
                viewModel.Logo = DefaultLogo.Create(ThemeService.IsDark(this));
            }
        }

        void ApplyCurrentTheme() => ApplyTheme(viewModel.Theme, viewModel.CustomColors, viewModel.CustomBase);

        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.Theme) or nameof(MainViewModel.CustomColors) or nameof(MainViewModel.CustomBase))
            {
                ApplyCurrentTheme();
            }
        };
        viewModel.OpenAbout = () => new Views.AboutWindow(services.Paths.Root) { Owner = MainWindow }.ShowDialog();
        viewModel.OpenColorEditor = () =>
        {
            // Starts from the own colours, or from the scheme in use now.
            var custom = viewModel.Theme == ThemeChoice.Custom;
            var start = custom ? viewModel.CustomBase : ThemeService.Concrete(viewModel.Theme);
            var editor = new ColorEditorViewModel(ThemeService.Palette, start, custom ? viewModel.CustomColors : null);
            editor.Changed += (colorBase, colors) => ApplyTheme(ThemeChoice.Custom, colors, colorBase);
            var window = new Views.ColorEditorWindow(editor) { Owner = MainWindow };
            if (window.ShowDialog() == true)
            {
                viewModel.SetCustomColors(editor.Base, editor.Overrides());
            }

            ApplyCurrentTheme();
        };

        ApplyCurrentTheme();
        StartSettingsSharing(services, viewModel);
        var status = new SyncStatusViewModel(services);
        viewModel.SetSync(status);
        var pump = new SyncPump(services);
        pump.Ticked += (_, error) =>
        {
            if (error is not null)
            {
                Log?.Error("A round of sending failed.", error);
            }

            Dispatcher.BeginInvoke(() => status.Refresh());
        };
        _stopSync = () =>
        {
            pump.Dispose();
            status.Dispose();
        };
        MainWindow = new MainWindow(viewModel, () => services.Settings.ShortcutList);
        MainWindow.Show();
        AskAboutRunningMatch(services, viewModel);
        pump.Start();
        _ = _updates.CheckAsync();

        // No match running (none found, or it was thrown away): go straight to setting one up.
        if (!viewModel.HasMatch)
        {
            OpenNewGame(services);
        }
    }

    // An error nobody handled on the UI thread: written to the log, and the program goes on, because every entry of the match is
    // already saved and stopping in the middle of a match is worse. The operator is told, at most once a minute.
    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        Log?.Error("Unhandled exception on the UI thread.", e.Exception);
        e.Handled = true;
        var now = DateTimeOffset.Now;
        if (now - _lastErrorShown < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _lastErrorShown = now;
        MessageBox.Show(
            Strings.Format("App.UnexpectedError", e.Exception.Message, Log?.CurrentFile ?? string.Empty),
            Strings.Get("App.Title"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    // Updates only for an installed program (the address defaults to the GitHub releases); otherwise a coordinator that does nothing.
    private static UpdateCoordinator CreateUpdates(AppSettings settings)
    {
        if (!settings.AutoUpdate || !InstallLocation.IsInstalled())
        {
            return new UpdateCoordinator(null);
        }

        try
        {
            return new UpdateCoordinator(VelopackAppUpdater.Create(AppSettings.ResolveUpdateUrl(settings.UpdateUrl), settings.UpdateChannel));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        {
            return new UpdateCoordinator(null);
        }
    }

    /// <summary>Where language files are looked for: next to the program (German), then the settings folder (the operator's own).</summary>
    public static IReadOnlyList<string> LanguageFolders(StoragePaths paths) =>
        [Path.Combine(AppContext.BaseDirectory, "languages"), paths.LanguageDirectory];

    // A match that was not finished: continue it or throw it away, before anything else happens.
    private void AskAboutRunningMatch(AppServices services, MainViewModel viewModel)
    {
        var resume = new ResumeViewModel(services);
        if (!resume.HasSession)
        {
            return;
        }

        var dialog = new Views.ResumeWindow(resume) { Owner = MainWindow };
        dialog.ShowDialog();
        if (resume.Match is { } match)
        {
            viewModel.SetMatch(match);
        }
    }

    private void OpenNewGame(AppServices services)
    {
        var viewModel = new NewGameViewModel(services);
        var dialog = new Views.NewGameWindow(viewModel) { Owner = MainWindow };
        if (dialog.ShowDialog() == true && viewModel.Result is { } result)
        {
            _main?.SetMatch(new MatchViewModel(services, result.Session, result.Metadata));
        }
    }

    // Settings of the other boards arrive over the home network (UDP, signed with the shared passphrase). They are not applied while the
    // settings dialog is open, so the dialog does not overwrite them with older values when it is saved.
    private void StartSettingsSharing(AppServices services, MainViewModel viewModel)
    {
        var sync = new SettingsSyncService(
            SettingsSyncService.DefaultPort,
            () => services.Settings.SyncPassphrase,
            () => services.Settings.SyncReceive,
            () => services.Device,
            (shared, sender) => Dispatcher.BeginInvoke(() => TakeOverSettings(services, viewModel, shared, sender)),
            log: text => Log?.Info(text));
        _sendSettings = (shared, passphrase) => sync.SendAsync(shared, passphrase);
        _stopSettingsSync = sync.Dispose;
        if (!sync.Start())
        {
            Log?.Info("Settings sharing is not available (the port could not be opened).");
        }
    }

    private void TakeOverSettings(AppServices services, MainViewModel viewModel, SharedSettings shared, string sender)
    {
        if (_settingsDialogOpen)
        {
            Log?.Info($"Settings from '{sender}' were not taken over: the settings dialog is open.");
            return;
        }

        var before = services.Settings;
        var updated = SettingsSharing.Apply(before, shared);
        if (!services.UpdateSettings(updated).IsSaved)
        {
            Log?.Info($"Settings from '{sender}' could not be saved.");
            return;
        }

        viewModel.ApplySharedDisplay(services.Settings.DisplayOptions);
        viewModel.ShowFunctionKeys(services.Settings.ShortcutList);
        var languageChanged = !string.Equals(before.Language, services.Settings.Language, StringComparison.Ordinal);
        viewModel.StatusText = Strings.Format(languageChanged ? "Settings.Net.ReceivedRestart" : "Settings.Net.Received", sender);
        Log?.Info($"Settings taken over from '{sender}'.");
    }

    private void OpenSettings(AppServices services)
    {
        var dialog = new Views.SettingsWindow(new SettingsViewModel(services, null)) { Owner = MainWindow };
        if (dialog.DataContext is SettingsViewModel vm)
        {
            vm.Closing += (_, _) => dialog.Close();
            vm.LogoChanged = () => ReloadLogo(services);
            vm.SendToNetwork = (shared, passphrase) => _sendSettings?.Invoke(shared, passphrase) ?? Task.FromResult(0);
        }

        _settingsDialogOpen = true;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            _settingsDialogOpen = false;
        }

        if (dialog.DataContext is SettingsViewModel { Saved: true, RestartNeeded: true })
        {
            MessageBox.Show(Strings.Get("Settings.Restart.Message"), Strings.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    /// <summary>Shows the logo of the operator again after it was replaced or removed (the built-in one if none is left).</summary>
    private void ReloadLogo(AppServices services)
    {
        _ownLogo = LogoLoader.Load(LogoLoader.Folders(services.Paths));
        if (_main is not null)
        {
            _main.Logo = _ownLogo ?? DefaultLogo.Create(ThemeService.IsDark(this));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stopSync?.Invoke();
        _stopSettingsSync?.Invoke();
        OdmpScore.Core.BackgroundWriter.Shared.Flush(TimeSpan.FromSeconds(5));
        _services?.Dispose();
        _updates?.ApplyOnExit();
        base.OnExit(e);
    }
}
