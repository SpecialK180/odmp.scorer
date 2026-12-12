using OdmpScore.Core;
using OdmpScore.Core.Domain;

namespace OdmpScore.Storage;

/// <summary>The size of the text in the main window.</summary>
public enum FontSizeStep
{
    Small,
    Medium,
    Large,
}

/// <summary>The colour scheme.</summary>
public enum ThemeChoice
{
    /// <summary>Follow Windows.</summary>
    System,
    Light,
    Dark,
    BlueNight,
    Green,
    Sepia,
    HighContrast,

    /// <summary>The operator's own colours (<see cref="DisplaySettings.CustomColors"/>) on top of <see cref="DisplaySettings.CustomBase"/>.</summary>
    Custom,
}

/// <summary>The rules a new game starts with; the player can change them per game.</summary>
public sealed record RuleDefaults(
    int StartScore = 501,
    InRule In = InRule.Straight,
    OutRule Out = OutRule.Double,
    BullRule Bull = BullRule.TwentyFiveFifty,
    MatchFormat Format = MatchFormat.BestOf,
    int LegsToWin = 3,
    int? MaxLegs = null,
    int? SetsToWin = null,
    int? MaxRounds = null,
    bool ChangeStarterAtNewSet = true)
{
    /// <summary>The rules as the domain knows them; fails if the defaults contradict each other.</summary>
    public Result<GameRules> ToGameRules() =>
        GameRules.Create(StartScore, In, Out, Bull, Format, LegsToWin, MaxLegs, SetsToWin, MaxRounds);
}

/// <summary>
/// What the main window shows. <paramref name="CustomColors"/> maps the name of a colour to <c>#RRGGBB</c>; a colour that is not in it
/// keeps the value of <paramref name="CustomBase"/> (used when <paramref name="Theme"/> is <see cref="ThemeChoice.Custom"/>).
/// </summary>
public sealed record DisplaySettings(
    FontSizeStep FontSize = FontSizeStep.Medium,
    ThemeChoice Theme = ThemeChoice.System,
    bool Fullscreen = false,
    bool ShowStatistics = true,
    bool ShowScoreTable = true,
    bool ShowSyncStatus = true,
    IReadOnlyList<string>? StatisticKeys = null,
    bool ShowCheckoutPaths = true,
    bool ShowDebugStatus = false,
    IReadOnlyDictionary<string, string>? CustomColors = null,
    ThemeChoice CustomBase = ThemeChoice.Light);

/// <summary>Saving matches as CSV.</summary>
/// <param name="AutoSave">Write the file at the end of every leg and match.</param>
/// <param name="Directory">Where; <c>null</c> for the default (<c>csv\</c> next to the settings).</param>
public sealed record CsvSettings(bool AutoSave = true, string? Directory = null);

/// <summary>
/// Everything the operator can set, without the token. A missing member takes its default,
/// so an older file stays readable when members are added.
/// </summary>
public sealed record AppSettings(
    string? BaseUrl = null,
    string? Device = null,
    string? TimeZoneId = null,
    RuleDefaults? Rules = null,
    DisplaySettings? Display = null,
    ImpossibleScorePolicy ImpossibleScores = ImpossibleScorePolicy.Warn,
    int ComputerThrowPauseMs = AppSettings.DefaultThrowPauseMs,
    int HistoryLimit = 0,
    CsvSettings? Csv = null,
    IReadOnlyList<ShortcutBinding>? Shortcuts = null,
    IReadOnlyList<string>? RecentNames = null,
    string? Language = null,
    int? ShortcutsRevision = null,
    string? UpdateUrl = null,
    string? UpdateChannel = null,
    bool AutoUpdate = true,
    string? SharedStatsDirectory = null,
    bool SyncReceive = false,
    string? SyncPassphrase = null)
{
    /// <summary>
    /// The state of the list of keys a file is written with: 1 = it knows the keys of "Wiederherstellen". A saved list of an older file
    /// (no revision) gets the keys that came later (<see cref="DefaultShortcuts.WithNewActions"/>) once.
    /// </summary>
    public const int CurrentShortcutsRevision = 1;

    /// <summary>Where the releases are published (GitHub Releases); used when <see cref="UpdateUrl"/> is not set, so a board needs no configuration.</summary>
    public const string DefaultUpdateUrl = "https://github.com/SpecialK180/odmp.scorer";

    /// <summary>The address updates are fetched from: the configured one, else <see cref="DefaultUpdateUrl"/>.</summary>
    public static string ResolveUpdateUrl(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultUpdateUrl : configured.Trim();

    /// <summary>The version of the <c>settings.json</c> format this program writes.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The pause between the darts of the computer opponent, in milliseconds.</summary>
    public const int DefaultThrowPauseMs = 700;

    public const int MaxThrowPauseMs = 5000;

    /// <summary>How many player names the list of recent names keeps.</summary>
    public const int MaxRecentNames = 30;

    /// <summary>The longest <c>source.device</c> of the protocol, in characters.</summary>
    public const int MaxDeviceLength = 40;

    /// <summary>The factory settings.</summary>
    public static AppSettings Default => new AppSettings().Completed();

    /// <summary>The rules of a new game.</summary>
    public RuleDefaults RuleDefaults => Rules ?? new RuleDefaults();

    public DisplaySettings DisplayOptions => Display ?? new DisplaySettings();

    public CsvSettings CsvOptions => Csv ?? new CsvSettings();

    /// <summary>The keys: the saved list (with the keys of actions that came later), or the defaults.</summary>
    public IReadOnlyList<ShortcutBinding> ShortcutList =>
        Shortcuts is null ? DefaultShortcuts.Create()
        : ShortcutsRevision is { } revision && revision >= CurrentShortcutsRevision ? Shortcuts
        : DefaultShortcuts.WithNewActions(Shortcuts);

    public IReadOnlyList<string> RecentNameList => RecentNames ?? [];

    /// <summary>The device name to send: the one set, else one made of the machine name.</summary>
    public string EffectiveDevice(string machineName) =>
        string.IsNullOrWhiteSpace(Device) ? SettingsSanitizer.DeviceFromMachine(machineName) : Device;

    /// <summary>The same settings with every optional group filled with its defaults (what is written to the file).</summary>
    public AppSettings Completed() => this with
    {
        Rules = RuleDefaults,
        Display = DisplayOptions with { StatisticKeys = DisplayOptions.StatisticKeys ?? DefaultStatisticKeys },
        Csv = CsvOptions,
        Shortcuts = ShortcutList,
        ShortcutsRevision = CurrentShortcutsRevision,
        RecentNames = RecentNameList,
    };

    /// <summary>The key figures the statistics panel shows by default.</summary>
    public static IReadOnlyList<string> DefaultStatisticKeys { get; } = ["average", "first_9", "tons", "high_finish"];
}
