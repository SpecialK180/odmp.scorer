using System.Globalization;
using OdmpScore.Core;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>
/// File → "Create backup" and "Restore backup": asks for a file (the dialogs are given by the program), calls
/// <see cref="BackupService"/> and says in a sentence what became of it.
/// </summary>
/// <param name="services">Where the files are.</param>
/// <param name="pickSavePath">Asks where to save, given a suggested file name; <c>null</c> if the operator cancels.</param>
/// <param name="pickOpenPath">Asks which backup to take over; <c>null</c> if the operator cancels.</param>
/// <param name="confirmRestore">Asks whether to go on, as a restore replaces the settings.</param>
/// <param name="show">Shows a sentence (a message box).</param>
public sealed class BackupActions(
    AppServices services,
    Func<string, string?> pickSavePath,
    Func<string?> pickOpenPath,
    Func<bool> confirmRestore,
    Action<string> show)
{
    /// <summary>Writes a backup to a file the operator chose. Returns whether one was written.</summary>
    public bool Create()
    {
        var suggested = "ODMPScorer-" + services.Clock.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".zip";
        if (pickSavePath(suggested) is not { Length: > 0 } path)
        {
            return false;
        }

        var result = BackupService.Create(services.Paths, path);
        if (!result.IsSuccess)
        {
            show(Describe(result.Error));
            return false;
        }

        var summary = result.Value;
        show(Strings.Format("Backup.Created", path, YesNo(summary.Settings), summary.HistoryFiles, summary.Extras));
        return true;
    }

    /// <summary>Takes over a backup the operator chose, after asking. Returns whether one was taken over.</summary>
    public bool Restore()
    {
        if (pickOpenPath() is not { Length: > 0 } path || !confirmRestore())
        {
            return false;
        }

        var result = BackupService.Restore(services.Paths, services.History, path);
        if (!result.IsSuccess)
        {
            show(Describe(result.Error));
            return false;
        }

        var summary = result.Value;
        show(Strings.Format("Backup.Restored", YesNo(summary.Settings), summary.HistoryFiles, summary.HistorySkipped, summary.Extras));
        return true;
    }

    private static string YesNo(bool value) => Strings.Get(value ? "Backup.Yes" : "Backup.No");

    private static string Describe(DomainError error) => error.Code switch
    {
        "backup.not_a_backup" => Strings.Get("Backup.Error.NotABackup"),
        "backup.newer" => Strings.Get("Backup.Error.Newer"),
        "backup.too_large" => Strings.Get("Backup.Error.TooLarge"),
        "backup.settings_invalid" => Strings.Get("Backup.Error.SettingsInvalid"),
        _ => Strings.Format("Backup.Failed", error.Message),
    };
}
