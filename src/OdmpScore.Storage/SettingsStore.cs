using System.Text;
using OdmpScore.Sync;

namespace OdmpScore.Storage;

/// <summary>A finding about the settings: which field and what is wrong (or what was changed).</summary>
public sealed record SettingsProblem(string Field, string Message);

/// <summary>Makes loaded settings safe to use and tells what was wrong.</summary>
public static class SettingsSanitizer
{
    private const int MaxNameLength = 80;

    /// <summary>
    /// Fixes what cannot be used (out-of-range numbers, unknown time zone, bad entries of lists) and reports it. Values that are
    /// only possibly wrong, such as an address that does not work yet or two keys on one combination, are kept and reported,
    /// so the operator can correct them instead of losing them.
    /// </summary>
    public static (AppSettings Settings, IReadOnlyList<SettingsProblem> Problems) Sanitize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var problems = new List<SettingsProblem>();
        var s = settings.Completed();

        var baseUrl = string.IsNullOrWhiteSpace(s.BaseUrl) ? null : s.BaseUrl.Trim();
        if (baseUrl is not null && !ReceiverEndpoint.Create(baseUrl, null, allowInsecureLocalhost: true).IsSuccess)
        {
            problems.Add(new SettingsProblem("base_url", "The address of the receiver is not a valid https address."));
        }

        string? device = null;
        if (!string.IsNullOrWhiteSpace(s.Device))
        {
            device = Clean(s.Device, AppSettings.MaxDeviceLength);
            if (device != s.Device)
            {
                problems.Add(new SettingsProblem("device", "The device name was shortened or cleaned (1 to 40 characters, no control characters)."));
            }

            device = string.IsNullOrEmpty(device) ? null : device;
        }

        var timeZone = s.TimeZoneId;
        if (!string.IsNullOrWhiteSpace(timeZone) && !TimeZoneExists(timeZone))
        {
            problems.Add(new SettingsProblem("time_zone_id", $"The time zone '{timeZone}' is unknown; the zone of the computer is used."));
            timeZone = null;
        }

        var rules = s.RuleDefaults;
        if (!rules.ToGameRules().IsSuccess)
        {
            problems.Add(new SettingsProblem("rules", "The rule defaults contradict each other; the factory rules are used."));
            rules = new RuleDefaults();
        }

        var pause = Math.Clamp(s.ComputerThrowPauseMs, 0, AppSettings.MaxThrowPauseMs);
        if (pause != s.ComputerThrowPauseMs)
        {
            problems.Add(new SettingsProblem("computer_throw_pause_ms", $"The pause of the computer must be 0 to {AppSettings.MaxThrowPauseMs} ms."));
        }

        var history = Math.Max(0, s.HistoryLimit);
        if (history != s.HistoryLimit)
        {
            problems.Add(new SettingsProblem("history_limit", "The number of saved games cannot be negative (0 keeps all)."));
        }

        var display = SanitizeDisplay(s.DisplayOptions, problems);
        var shortcuts = SanitizeShortcuts(s.ShortcutList, problems);
        var names = SanitizeNames(s.RecentNameList);

        var csv = s.CsvOptions;
        if (csv.Directory is { } dir && string.IsNullOrWhiteSpace(dir))
        {
            csv = csv with { Directory = null };
        }

        var updateUrl = string.IsNullOrWhiteSpace(s.UpdateUrl) ? null : s.UpdateUrl.Trim();
        if (updateUrl is not null && !IsUpdateSource(updateUrl))
        {
            problems.Add(new SettingsProblem("update_url", "The update address must be an https address or a full path of a folder; no updates are looked for."));
            updateUrl = null;
        }

        var updateChannel = string.IsNullOrWhiteSpace(s.UpdateChannel) ? null : s.UpdateChannel.Trim();
        if (updateChannel is not null && !IsUpdateChannel(updateChannel))
        {
            problems.Add(new SettingsProblem("update_channel", "The update channel may only contain letters, digits, '-', '_' and '.'; the standard channel is used."));
            updateChannel = null;
        }

        var sharedStats = string.IsNullOrWhiteSpace(s.SharedStatsDirectory) ? null : s.SharedStatsDirectory.Trim();
        if (sharedStats is not null && !Path.IsPathFullyQualified(sharedStats))
        {
            problems.Add(new SettingsProblem("shared_stats_directory", "The shared statistics folder must be a full path; it is not used."));
            sharedStats = null;
        }

        var passphrase = string.IsNullOrWhiteSpace(s.SyncPassphrase) ? null : Clean(s.SyncPassphrase, 64);
        if (passphrase is not null && !SettingsSharing.IsUsablePassphrase(passphrase))
        {
            problems.Add(new SettingsProblem("sync_passphrase", $"The network passphrase needs at least {SettingsSharing.MinPassphraseLength} characters; settings are neither sent nor received."));
            passphrase = null;
        }

        var cleaned = s with
        {
            SyncPassphrase = passphrase,
            SharedStatsDirectory = sharedStats,
            UpdateUrl = updateUrl,
            UpdateChannel = updateChannel,
            BaseUrl = baseUrl,
            Device = device,
            TimeZoneId = timeZone,
            Rules = rules,
            Display = display,
            ComputerThrowPauseMs = pause,
            HistoryLimit = history,
            Csv = csv,
            Shortcuts = shortcuts,
            ShortcutsRevision = AppSettings.CurrentShortcutsRevision,
            RecentNames = names,
            Language = string.IsNullOrWhiteSpace(s.Language) ? null : s.Language.Trim().ToLowerInvariant(),
        };
        return (cleaned, problems);
    }

    /// <summary>Where updates may come from: an https address (never plain http, the packages are code) or a full path of a folder or share.</summary>
    public static bool IsUpdateSource(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        || Path.IsPathFullyQualified(source);

    /// <summary>The name of a release channel: letters, digits, <c>-</c>, <c>_</c> and <c>.</c>, at most 40 characters.</summary>
    public static bool IsUpdateChannel(string channel) =>
        channel.Length is > 0 and <= 40 && channel.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>A device name as the settings keep it: control characters removed, at most 40 characters.</summary>
    public static string CleanDevice(string text) => Clean(text, AppSettings.MaxDeviceLength);

    /// <summary>A device name for a machine: cleaned, at most 40 characters, never empty.</summary>
    public static string DeviceFromMachine(string? machineName)
    {
        var name = Clean(machineName ?? string.Empty, AppSettings.MaxDeviceLength);
        return string.IsNullOrEmpty(name) ? "scorer" : name;
    }

    /// <summary>Removes control characters and surrounding blanks and cuts to <paramref name="maxCodepoints"/> (not UTF-16 units).</summary>
    internal static string Clean(string text, int maxCodepoints)
    {
        var withoutControls = new StringBuilder();
        foreach (var rune in text.EnumerateRunes().Where(r => !Rune.IsControl(r)))
        {
            withoutControls.Append(rune.ToString());
        }

        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in withoutControls.ToString().Trim().EnumerateRunes())
        {
            if (count == maxCodepoints)
            {
                break;
            }

            builder.Append(rune.ToString());
            count++;
        }

        return builder.ToString().TrimEnd();
    }

    private static bool TimeZoneExists(string id)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    private static DisplaySettings SanitizeDisplay(DisplaySettings display, List<SettingsProblem> problems)
    {
        var keys = display.StatisticKeys?.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Distinct(StringComparer.Ordinal).ToList()
            ?? [.. AppSettings.DefaultStatisticKeys];
        var colors = display.CustomColors?
            .Where(c => !string.IsNullOrWhiteSpace(c.Key) && c.Value is not null && System.Text.RegularExpressions.Regex.IsMatch(c.Value, "^#[0-9A-Fa-f]{6}$"))
            .ToDictionary(c => c.Key, c => c.Value.ToUpperInvariant(), StringComparer.Ordinal);
        var colorBase = display.CustomBase is ThemeChoice.System or ThemeChoice.Custom ? ThemeChoice.Light : display.CustomBase;
        return display with { StatisticKeys = keys, CustomColors = colors, CustomBase = colorBase };
    }

    private static List<ShortcutBinding> SanitizeShortcuts(IReadOnlyList<ShortcutBinding> bindings, List<SettingsProblem> problems)
    {
        var kept = new List<ShortcutBinding>();
        foreach (var binding in bindings)
        {
            var problem = binding is null ? "empty entry" : ShortcutRules.Problem(binding);
            if (problem is null)
            {
                kept.Add(binding!);
            }
            else
            {
                problems.Add(new SettingsProblem("shortcuts", $"An entry was dropped: {problem}."));
            }
        }

        foreach (var group in ShortcutRules.Conflicts(kept))
        {
            problems.Add(new SettingsProblem("shortcuts", $"{group[0].Key.Display} is used by {group.Count} actions."));
        }

        return kept;
    }

    private static List<string> SanitizeNames(IReadOnlyList<string> names)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            var name = Clean(raw ?? string.Empty, MaxNameLength);
            if (name.Length > 0 && seen.Add(name))
            {
                result.Add(name);
            }

            if (result.Count == AppSettings.MaxRecentNames)
            {
                break;
            }
        }

        return result;
    }
}

/// <summary>What <see cref="SettingsStore.Load"/> found: settings that can be used in every case, and what the file was like.</summary>
/// <param name="Settings">Usable settings: those of the file, or the factory settings if there was none or it could not be read.</param>
/// <param name="Status">What became of the file.</param>
/// <param name="Detail">The reason for a file that could not be used.</param>
/// <param name="Problems">What had to be corrected or should be looked at.</param>
public sealed record SettingsLoad(AppSettings Settings, StoreStatus Status, string? Detail, IReadOnlyList<SettingsProblem> Problems)
{
    /// <summary>Whether saving would overwrite a file this program must not touch (newer version).</summary>
    public bool IsReadOnly => Status is StoreStatus.NewerVersion or StoreStatus.MigrationFailed;
}

/// <summary><c>settings.json</c>: never blocks the start, never loses an unreadable file (<see cref="VersionedJsonFile{T}"/>).</summary>
public sealed class SettingsStore
{
    private readonly VersionedJsonFile<AppSettings> _file;

    public SettingsStore(StoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _file = new VersionedJsonFile<AppSettings>(paths.Settings, AppSettings.SchemaVersion);
    }

    /// <summary>Reads the settings; whatever the file is like, the result can be used.</summary>
    public SettingsLoad Load()
    {
        var read = _file.Load();
        if (!read.IsOk)
        {
            return new SettingsLoad(AppSettings.Default, read.Status, read.Detail, []);
        }

        var (settings, problems) = SettingsSanitizer.Sanitize(read.Value!);
        return new SettingsLoad(settings, StoreStatus.Ok, null, problems);
    }

    /// <summary>Writes the settings (with all groups filled in, so the file shows every option).</summary>
    public SaveResult Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _file.Save(SettingsSanitizer.Sanitize(settings).Settings);
    }

    /// <summary>The recent names with <paramref name="name"/> in front (case-insensitive, no duplicates, at most 30).</summary>
    public static IReadOnlyList<string> WithRecentName(IReadOnlyList<string> names, string name)
    {
        ArgumentNullException.ThrowIfNull(names);
        var cleaned = SettingsSanitizer.Clean(name ?? string.Empty, 80);
        if (cleaned.Length == 0)
        {
            return names;
        }

        return [.. new[] { cleaned }
            .Concat(names.Where(n => !string.Equals(n, cleaned, StringComparison.OrdinalIgnoreCase)))
            .Take(AppSettings.MaxRecentNames)];
    }
}
