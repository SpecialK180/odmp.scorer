using System.Windows;
using OdmpScore.Storage;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.Updates;
using Velopack;

namespace OdmpScore.Wpf;

/// <summary>
/// The entry point: the installer's hooks (install, update, uninstall) run first and end the process, then the application starts —
/// once per Windows user (a second start brings the running window forward) and with a log for errors nobody handled.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build().Run();

        var log = new FileLog(StoragePaths.ForCurrentUser(installedByUpdater: InstallLocation.IsInstalled()).LogDirectory);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Fatal("Unhandled exception; the program ends.", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Error("Unobserved task exception.", e.Exception);
            e.SetObserved();
        };

        App? app = null;
        using var instance = SingleInstance.TryAcquire("OdmpScore", () => app?.Dispatcher.BeginInvoke(() => app.BringToFront()));
        if (instance is null)
        {
            return;
        }

        app = new App { Log = log };
        app.InitializeComponent();
        app.Run();
    }
}
