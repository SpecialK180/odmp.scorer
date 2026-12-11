using System.Text;
using OdmpScore.Core.Domain;

namespace OdmpScore.Storage.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private StoragePaths Paths => new(_dir);

    private SettingsStore Store() => new(Paths);

    // Settings hold lists, so two equal settings are compared by what they look like in the file.
    private static string Json(AppSettings settings) => System.Text.Json.JsonSerializer.Serialize(settings, StorageJson.Options);

    // --- Paths ---

    [Fact]
    public void The_files_live_where_the_spec_says()
    {
        var paths = new StoragePaths(Path.Combine("x", "OdmpScore"));

        Assert.Equal(Path.Combine("x", "OdmpScore", "settings.json"), paths.Settings);
        Assert.Equal(Path.Combine("x", "OdmpScore", "token.bin"), paths.Token);
        Assert.Equal(Path.Combine("x", "OdmpScore", "session.json"), paths.Session);
        Assert.Equal(Path.Combine("x", "OdmpScore", "outbox"), paths.OutboxDirectory);
        Assert.Equal(Path.Combine("x", "OdmpScore", "capabilities.json"), paths.Capabilities);
        Assert.Equal(Path.Combine("x", "OdmpScore", "capabilities.defaults.json"), paths.CapabilitiesDefaults);
        Assert.Equal(Path.Combine("x", "OdmpScore", "history"), paths.HistoryDirectory);
        Assert.Equal(Path.Combine("x", "OdmpScore", "csv"), paths.CsvDirectory);
        Assert.Equal(Path.Combine("x", "OdmpScore", "logs"), paths.LogDirectory);
    }

    [Fact]
    public void The_settings_of_the_installed_program_live_next_to_it()
    {
        var paths = StoragePaths.ForCurrentUser();

        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "settings.json"), paths.Settings);
        Assert.Equal(Path.Combine(paths.Root, "settings.json"), paths.LegacySettings);
        Assert.Equal(Path.Combine(paths.Root, "token.bin"), paths.Token);
    }

    [Fact]
    public void The_settings_of_a_program_installed_by_the_updater_stay_in_the_profile()
    {
        var paths = StoragePaths.ForCurrentUser(installedByUpdater: true);

        Assert.Equal(Path.Combine(paths.Root, "settings.json"), paths.Settings);
        Assert.False(paths.MigrateLegacySettings());
    }

    [Theory]
    [InlineData("https://example.org/odmp-scorer/updates", true)]
    [InlineData(@"D:\Releases", true)]
    [InlineData(@"\\server\share\releases", true)]
    [InlineData("http://example.org/updates", false)]
    [InlineData("releases", false)]
    [InlineData("ftp://example.org/updates", false)]
    public void An_update_address_is_an_https_address_or_a_full_path(string source, bool valid)
    {
        var (settings, problems) = SettingsSanitizer.Sanitize(new AppSettings(UpdateUrl: "  " + source + "  ", UpdateChannel: " test "));

        Assert.Equal(valid ? source : null, settings.UpdateUrl);
        Assert.Equal("test", settings.UpdateChannel);
        Assert.Equal(!valid, problems.Any(p => p.Field == "update_url"));
    }

    [Fact]
    public void Legacy_settings_are_taken_over_once_and_never_overwrite_new_ones()
    {
        var root = Path.Combine(Path.GetTempPath(), "odmp-settings-" + Guid.NewGuid().ToString("N"));
        var program = Path.Combine(root, "program");
        try
        {
            var paths = new StoragePaths(Path.Combine(root, "profile"), program);
            Directory.CreateDirectory(paths.Root);
            File.WriteAllText(paths.LegacySettings, "old");

            Assert.True(paths.MigrateLegacySettings());
            Assert.Equal("old", File.ReadAllText(paths.Settings));

            File.WriteAllText(paths.Settings, "new");
            Assert.False(paths.MigrateLegacySettings());
            Assert.Equal("new", File.ReadAllText(paths.Settings));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_profile_directory_is_local_app_data_odmp_score()
    {
        var paths = StoragePaths.ForCurrentUser();

        Assert.EndsWith(Path.Combine("", "OdmpScore"), paths.Root, StringComparison.Ordinal);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), paths.Root, StringComparison.Ordinal);
    }

    // --- Defaults ---

    [Fact]
    public void The_factory_settings_are_complete_and_valid()
    {
        var s = AppSettings.Default;

        Assert.Null(s.BaseUrl);
        Assert.Null(s.Device);
        Assert.Equal(501, s.RuleDefaults.StartScore);
        Assert.Equal(InRule.Straight, s.RuleDefaults.In);
        Assert.Equal(OutRule.Double, s.RuleDefaults.Out);
        Assert.Equal(BullRule.TwentyFiveFifty, s.RuleDefaults.Bull);
        Assert.Equal(MatchFormat.BestOf, s.RuleDefaults.Format);
        Assert.Equal(3, s.RuleDefaults.LegsToWin); // Best of 5
        Assert.True(s.RuleDefaults.ChangeStarterAtNewSet);
        Assert.True(s.RuleDefaults.ToGameRules().IsSuccess);
        Assert.Equal(ImpossibleScorePolicy.Warn, s.ImpossibleScores);
        Assert.Equal(AppSettings.DefaultThrowPauseMs, s.ComputerThrowPauseMs);
        Assert.Equal(0, s.HistoryLimit);
        Assert.True(s.CsvOptions.AutoSave);
        Assert.True(s.AutoUpdate);
        Assert.Null(s.CsvOptions.Directory);
        Assert.Empty(s.RecentNameList);
        Assert.NotEmpty(s.DisplayOptions.StatisticKeys!);
        Assert.NotEmpty(s.ShortcutList);
        Assert.Empty(SettingsSanitizer.Sanitize(s).Problems);
    }

    [Fact]
    public void Without_a_file_the_factory_settings_are_used()
    {
        var load = Store().Load();

        Assert.Equal(StoreStatus.Missing, load.Status);
        Assert.Equal(Json(AppSettings.Default), Json(load.Settings));
        Assert.False(load.IsReadOnly);
    }

    // --- Saving and loading ---

    [Fact]
    public void Custom_colours_survive_and_wrong_ones_are_dropped()
    {
        var colors = new Dictionary<string, string> { ["Accent"] = "#aabbcc", ["Text"] = "red", ["Card"] = "#112233" };
        var settings = new AppSettings(Display: new DisplaySettings(Theme: ThemeChoice.Custom, CustomColors: colors, CustomBase: ThemeChoice.Dark));

        Assert.True(Store().Save(settings).IsSaved);
        var display = Store().Load().Settings.DisplayOptions;

        Assert.Equal(ThemeChoice.Custom, display.Theme);
        Assert.Equal(ThemeChoice.Dark, display.CustomBase);
        Assert.Equal(2, display.CustomColors!.Count);
        Assert.Equal("#AABBCC", display.CustomColors["Accent"]);
        Assert.False(display.CustomColors.ContainsKey("Text"));
    }

    [Fact]
    public void Settings_survive_a_round_trip_with_every_group()
    {
        var settings = new AppSettings(
            BaseUrl: "https://scores.example/odmp",
            Device: "board-1",
            TimeZoneId: "UTC",
            Rules: new RuleDefaults(301, InRule.Double, OutRule.Master, BullRule.FiftyFifty, MatchFormat.FirstTo, 4, 9, 2, 20, false),
            Display: new DisplaySettings(FontSizeStep.Large, ThemeChoice.Dark, true, false, true, false, ["average", "tons"]),
            ImpossibleScores: ImpossibleScorePolicy.Block,
            ComputerThrowPauseMs: 1200,
            HistoryLimit: 50,
            Csv: new CsvSettings(false, "D:\\Darts\\csv"),
            Shortcuts: [new ShortcutBinding(ShortcutAction.ScoreValue, new ShortcutKey("F5", Ctrl: true, Shift: true), 99)],
            ShortcutsRevision: AppSettings.CurrentShortcutsRevision,
            RecentNames: ["Jane Doe", "John Smith"]);

        Assert.True(Store().Save(settings).IsSaved);
        var load = Store().Load();

        Assert.Equal(StoreStatus.Ok, load.Status);
        Assert.Empty(load.Problems);
        Assert.Equal(settings.BaseUrl, load.Settings.BaseUrl);
        Assert.Equal("board-1", load.Settings.Device);
        Assert.Equal("UTC", load.Settings.TimeZoneId);
        Assert.Equal(settings.Rules, load.Settings.Rules);
        Assert.Equal(FontSizeStep.Large, load.Settings.DisplayOptions.FontSize);
        Assert.Equal(ThemeChoice.Dark, load.Settings.DisplayOptions.Theme);
        Assert.Equal<string>(["average", "tons"], load.Settings.DisplayOptions.StatisticKeys!);
        Assert.Equal(ImpossibleScorePolicy.Block, load.Settings.ImpossibleScores);
        Assert.Equal(1200, load.Settings.ComputerThrowPauseMs);
        Assert.Equal(50, load.Settings.HistoryLimit);
        Assert.Equal(new CsvSettings(false, "D:\\Darts\\csv"), load.Settings.Csv);
        Assert.Equal(new ShortcutBinding(ShortcutAction.ScoreValue, new ShortcutKey("F5", true, false, true), 99), Assert.Single(load.Settings.ShortcutList));
        Assert.Equal<string>(["Jane Doe", "John Smith"], load.Settings.RecentNameList);
    }

    [Fact]
    public void The_file_shows_every_option_with_readable_names_and_never_holds_a_token()
    {
        Store().Save(new AppSettings(BaseUrl: "https://scores.example/"));

        var text = File.ReadAllText(Paths.Settings);

        foreach (var member in new[] { "schema_version", "base_url", "device", "rules", "display", "impossible_scores", "computer_throw_pause_ms", "history_limit", "csv", "shortcuts", "recent_names" })
        {
            Assert.Contains($"\"{member}\"", text, StringComparison.Ordinal);
        }

        Assert.Contains("\"best_of\"", text, StringComparison.Ordinal);
        Assert.Contains("\"twenty_five_fifty\"", text, StringComparison.Ordinal);
        Assert.Contains("\"warn\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_older_file_with_fewer_members_gets_defaults_for_the_rest()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Settings, "{ \"schema_version\": 1, \"base_url\": \"https://scores.example/\", \"history_limit\": 25 }");

        var load = Store().Load();

        Assert.Equal(StoreStatus.Ok, load.Status);
        Assert.Equal("https://scores.example/", load.Settings.BaseUrl);
        Assert.Equal(25, load.Settings.HistoryLimit);
        Assert.Equal(AppSettings.DefaultThrowPauseMs, load.Settings.ComputerThrowPauseMs);
        Assert.Equal(DefaultShortcuts.Create().Count, load.Settings.ShortcutList.Count);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_factory_settings_are_used()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Settings, "{ broken");

        var load = Store().Load();

        Assert.Equal(StoreStatus.Corrupt, load.Status);
        Assert.Equal(Json(AppSettings.Default), Json(load.Settings));
        Assert.True(File.Exists(Paths.Settings + ".corrupt"));
        Assert.False(load.IsReadOnly);
    }

    [Fact]
    public void A_newer_file_is_used_read_only_and_never_overwritten()
    {
        Directory.CreateDirectory(_dir);
        const string newer = "{ \"schema_version\": 7, \"base_url\": \"https://scores.example/\" }";
        File.WriteAllText(Paths.Settings, newer);
        var store = Store();

        var load = store.Load();
        var saved = store.Save(new AppSettings(BaseUrl: "https://other.example/"));

        Assert.Equal(StoreStatus.NewerVersion, load.Status);
        Assert.True(load.IsReadOnly);
        Assert.Equal(Json(AppSettings.Default), Json(load.Settings));
        Assert.Equal(SaveStatus.BlockedByNewerVersion, saved.Status);
        Assert.Equal(newer, File.ReadAllText(Paths.Settings));
    }

    // --- Sanitising ---

    [Fact]
    public void Numbers_out_of_range_are_corrected_and_reported()
    {
        var (s, problems) = SettingsSanitizer.Sanitize(new AppSettings(ComputerThrowPauseMs: 99999, HistoryLimit: -4));

        Assert.Equal(AppSettings.MaxThrowPauseMs, s.ComputerThrowPauseMs);
        Assert.Equal(0, s.HistoryLimit);
        Assert.Equal<string>(["computer_throw_pause_ms", "history_limit"], [.. problems.Select(p => p.Field).Order()]);
        Assert.Equal(0, SettingsSanitizer.Sanitize(new AppSettings(ComputerThrowPauseMs: -5)).Settings.ComputerThrowPauseMs);
    }

    [Fact]
    public void A_device_name_is_cleaned_and_cut_to_forty_characters()
    {
        var (s, problems) = SettingsSanitizer.Sanitize(new AppSettings(Device: "  Board\t1 " + new string('x', 60)));

        Assert.Equal(40, s.Device!.EnumerateRunes().Count());
        Assert.StartsWith("Board1 xxx", s.Device, StringComparison.Ordinal);
        Assert.Contains(problems, p => p.Field == "device");
        Assert.Null(SettingsSanitizer.Sanitize(new AppSettings(Device: "   ")).Settings.Device);
        Assert.Empty(SettingsSanitizer.Sanitize(new AppSettings(Device: "board-1")).Problems);
    }

    [Fact]
    public void A_device_name_is_cut_by_characters_not_by_utf16_units()
    {
        var emoji = string.Concat(Enumerable.Repeat("😀", 45));

        var device = SettingsSanitizer.Sanitize(new AppSettings(Device: emoji)).Settings.Device!;

        Assert.Equal(40, device.EnumerateRunes().Count());
    }

    [Theory]
    [InlineData("MY-PC", "MY-PC")]
    [InlineData("", "scorer")]
    [InlineData(null, "scorer")]
    [InlineData("\t\n", "scorer")]
    public void Without_a_device_name_one_is_made_of_the_machine_name(string? machine, string expected)
    {
        Assert.Equal(expected, new AppSettings().EffectiveDevice(machine!));
        Assert.Equal("board-1", new AppSettings(Device: "board-1").EffectiveDevice("MY-PC"));
        Assert.Equal(40, SettingsSanitizer.DeviceFromMachine(new string('m', 90)).Length);
    }

    [Fact]
    public void An_unknown_time_zone_is_dropped_a_known_one_is_kept()
    {
        var (bad, problems) = SettingsSanitizer.Sanitize(new AppSettings(TimeZoneId: "Mars/Olympus"));
        var (good, none) = SettingsSanitizer.Sanitize(new AppSettings(TimeZoneId: "UTC"));

        Assert.Null(bad.TimeZoneId);
        Assert.Contains(problems, p => p.Field == "time_zone_id");
        Assert.Equal("UTC", good.TimeZoneId);
        Assert.Empty(none);
    }

    [Theory]
    [InlineData("https://scores.example/", false)]
    [InlineData("http://localhost:8080/", false)]
    [InlineData("http://scores.example/", true)]
    [InlineData("not a url", true)]
    public void An_address_that_does_not_work_is_kept_but_reported(string url, bool reported)
    {
        var (s, problems) = SettingsSanitizer.Sanitize(new AppSettings(BaseUrl: url));

        Assert.Equal(url, s.BaseUrl);
        Assert.Equal(reported, problems.Any(p => p.Field == "base_url"));
    }

    [Fact]
    public void Rule_defaults_that_contradict_each_other_fall_back_to_the_factory_rules()
    {
        var (s, problems) = SettingsSanitizer.Sanitize(new AppSettings(Rules: new RuleDefaults(StartScore: 1)));

        Assert.Equal(new RuleDefaults(), s.Rules);
        Assert.Contains(problems, p => p.Field == "rules");
    }

    [Fact]
    public void Recent_names_are_cleaned_unique_and_limited()
    {
        var many = Enumerable.Range(1, 50).Select(i => $"Player {i}").ToList();
        var (s, _) = SettingsSanitizer.Sanitize(new AppSettings(RecentNames: ["  Jane\tDoe ", "jane doe", "", "   ", .. many]));

        Assert.Equal("JaneDoe", s.RecentNameList[0]);
        Assert.Equal(AppSettings.MaxRecentNames, s.RecentNameList.Count);
        Assert.Equal(s.RecentNameList.Count, s.RecentNameList.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void A_name_used_just_now_moves_to_the_front()
    {
        var names = SettingsStore.WithRecentName(["Max", "erika", "Hans"], "ERIKA");

        Assert.Equal<string>(["ERIKA", "Max", "Hans"], names);
        Assert.Equal<string>(["Max", "erika", "Hans"], SettingsStore.WithRecentName(["Max", "erika", "Hans"], "  "));
        Assert.Equal(AppSettings.MaxRecentNames, SettingsStore.WithRecentName([.. Enumerable.Range(0, 30).Select(i => $"n{i}")], "new").Count);
    }

    [Fact]
    public void An_empty_csv_directory_means_the_default()
    {
        Assert.Null(SettingsSanitizer.Sanitize(new AppSettings(Csv: new CsvSettings(true, "  "))).Settings.CsvOptions.Directory);
    }

    // --- Shortcuts ---

    [Fact]
    public void The_default_shortcuts_are_valid_and_free_of_conflicts()
    {
        var defaults = DefaultShortcuts.Create();

        Assert.All(defaults, b => Assert.Null(ShortcutRules.Problem(b)));
        Assert.Empty(ShortcutRules.Conflicts(defaults));
        Assert.Equal<int?>([0, 26, 41, 45, 60, 81, 85, 100, 140, 180], [.. defaults.Where(b => b.Action == ShortcutAction.ScoreValue).Select(b => b.Value)]);
        foreach (var action in new[] { ShortcutAction.Bust, ShortcutAction.Undo, ShortcutAction.NewGame, ShortcutAction.Options, ShortcutAction.RemainingIn1Dart, ShortcutAction.RemainingIn2Darts, ShortcutAction.RemainingIn3Darts, ShortcutAction.ExportCsv })
        {
            Assert.Single(defaults, b => b.Action == action);
        }
    }

    [Theory]
    [InlineData("F1", true)]
    [InlineData("F12", true)]
    [InlineData("F24", true)]
    [InlineData("F25", false)]
    [InlineData("F0", false)]
    [InlineData("Fx", false)]
    [InlineData("A", true)]
    [InlineData("a", false)]
    [InlineData("7", true)]
    [InlineData("Escape", true)]
    [InlineData("pageup", true)]
    [InlineData("Add", true)]
    [InlineData("Ctrl", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_real_keys_can_be_bound(string? key, bool valid)
    {
        Assert.Equal(valid, ShortcutRules.IsValidKey(key));
    }

    [Fact]
    public void A_score_value_needs_a_value_between_0_and_180_and_other_actions_take_none()
    {
        static ShortcutBinding Score(int? v) => new(ShortcutAction.ScoreValue, new ShortcutKey("F1"), v);

        Assert.Null(ShortcutRules.Problem(Score(0)));
        Assert.Null(ShortcutRules.Problem(Score(180)));
        Assert.NotNull(ShortcutRules.Problem(Score(181)));
        Assert.NotNull(ShortcutRules.Problem(Score(-1)));
        Assert.NotNull(ShortcutRules.Problem(Score(null)));
        Assert.NotNull(ShortcutRules.Problem(new ShortcutBinding(ShortcutAction.Undo, new ShortcutKey("F1"), 5)));
        Assert.NotNull(ShortcutRules.Problem(new ShortcutBinding((ShortcutAction)999, new ShortcutKey("F1"))));
        Assert.NotNull(ShortcutRules.Problem(new ShortcutBinding(ShortcutAction.Undo, new ShortcutKey("Hyper"))));
    }

    [Fact]
    public void The_same_combination_twice_is_a_conflict_other_modifiers_are_not()
    {
        var a = new ShortcutBinding(ShortcutAction.Undo, new ShortcutKey("z", Ctrl: true));
        var b = new ShortcutBinding(ShortcutAction.NewGame, new ShortcutKey("Z", Ctrl: true));
        var c = new ShortcutBinding(ShortcutAction.Bust, new ShortcutKey("Z", Ctrl: true, Shift: true));

        var conflicts = ShortcutRules.Conflicts([a, b, c]);

        var group = Assert.Single(conflicts);
        Assert.Equal<ShortcutAction>([ShortcutAction.Undo, ShortcutAction.NewGame], [.. group.Select(x => x.Action)]);
        Assert.Equal("Ctrl+Shift+Z", c.Key.Display);
        Assert.Equal("F5", new ShortcutKey("F5").Display);
    }

    [Fact]
    public void Several_score_keys_may_use_the_same_value_on_different_keys()
    {
        var list = new[]
        {
            new ShortcutBinding(ShortcutAction.ScoreValue, new ShortcutKey("F1"), 60),
            new ShortcutBinding(ShortcutAction.ScoreValue, new ShortcutKey("F2"), 60),
        };

        Assert.Empty(ShortcutRules.Conflicts(list));
    }

    [Fact]
    public void Bad_shortcut_entries_are_dropped_and_conflicts_are_reported_but_kept()
    {
        var list = new[]
        {
            new ShortcutBinding(ShortcutAction.ScoreValue, new ShortcutKey("F1"), 999),
            new ShortcutBinding(ShortcutAction.Undo, new ShortcutKey("Z", Ctrl: true)),
            new ShortcutBinding(ShortcutAction.NewGame, new ShortcutKey("Z", Ctrl: true)),
            new ShortcutBinding(ShortcutAction.Bust, new ShortcutKey("Nope")),
        };

        var (s, problems) = SettingsSanitizer.Sanitize(new AppSettings(Shortcuts: list));

        // The saved list is from before "Wiederherstellen": it gets its key (Ctrl+Y) added once.
        Assert.Equal<ShortcutAction>([ShortcutAction.Undo, ShortcutAction.NewGame, ShortcutAction.Redo], [.. s.ShortcutList.Select(b => b.Action)]);
        Assert.Equal(3, problems.Count(p => p.Field == "shortcuts"));
        Assert.Contains(problems, p => p.Message.Contains("Ctrl+Z", StringComparison.Ordinal));
    }

    [Fact]
    public void A_list_saved_before_redo_gets_ctrl_y_once_and_a_later_removal_is_kept()
    {
        var old = new AppSettings(Shortcuts: [new ShortcutBinding(ShortcutAction.Undo, new ShortcutKey("Z", Ctrl: true))]);
        Assert.Contains(old.ShortcutList, b => b.Action == ShortcutAction.Redo && b.Key == new ShortcutKey("Y", Ctrl: true));

        var current = old with { Shortcuts = [new ShortcutBinding(ShortcutAction.Undo, new ShortcutKey("Z", Ctrl: true))], ShortcutsRevision = AppSettings.CurrentShortcutsRevision };
        Assert.DoesNotContain(current.ShortcutList, b => b.Action == ShortcutAction.Redo);

        var taken = new AppSettings(Shortcuts: [new ShortcutBinding(ShortcutAction.Bust, new ShortcutKey("Y", Ctrl: true))]);
        Assert.DoesNotContain(taken.ShortcutList, b => b.Action == ShortcutAction.Redo);
    }

    [Fact]
    public void An_empty_list_of_shortcuts_stays_empty_and_a_missing_one_means_the_defaults()
    {
        Assert.Empty(SettingsSanitizer.Sanitize(new AppSettings(Shortcuts: [])).Settings.ShortcutList);
        Assert.Equal(DefaultShortcuts.Create().Count, SettingsSanitizer.Sanitize(new AppSettings()).Settings.ShortcutList.Count);
    }

    [Fact]
    public void Shortcuts_are_written_and_read_with_readable_action_names()
    {
        Store().Save(new AppSettings(Shortcuts: [new ShortcutBinding(ShortcutAction.RemainingIn2Darts, new ShortcutKey("F2", Ctrl: true))]));

        var text = File.ReadAllText(Paths.Settings, Encoding.UTF8);

        Assert.Contains("\"remaining_in2_darts\"", text, StringComparison.Ordinal);
        Assert.Equal(ShortcutAction.RemainingIn2Darts, Store().Load().Settings.ShortcutList[0].Action);
    }
}
