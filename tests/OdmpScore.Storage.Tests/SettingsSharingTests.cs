using System.Text;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;

namespace OdmpScore.Storage.Tests;

public sealed class SettingsSharingTests
{
    private const string Pass = "heimnetz";
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);
    private static readonly Guid Sender = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Receiver = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static AppSettings Source() => AppSettings.Default with
    {
        BaseUrl = "https://example.org/odmp",
        Device = "board-1",
        Language = "fr",
        Rules = new RuleDefaults(StartScore: 301, Out: OutRule.Master, LegsToWin: 5),
        ComputerThrowPauseMs = 1200,
        ImpossibleScores = ImpossibleScorePolicy.Block,
        Csv = new CsvSettings(false, @"C:\only-here"),
        Display = new DisplaySettings(
            FontSize: FontSizeStep.Large,
            Theme: ThemeChoice.Custom,
            Fullscreen: true,
            ShowDebugStatus: true,
            CustomColors: new Dictionary<string, string> { ["Accent"] = "#112233" },
            CustomBase: ThemeChoice.Dark),
    };

    [Fact]
    public void A_message_survives_the_trip_and_carries_rules_and_colours()
    {
        var bytes = SettingsSharing.Pack(SettingsSharing.From(Source()), Pass, Sender, "board-1", Now);

        var read = SettingsSharing.Unpack(bytes, Pass, Receiver, Now);

        Assert.Equal(SharingOutcome.Ok, read.Outcome);
        Assert.Equal("board-1", read.Sender);
        Assert.Equal(Sender, read.Origin);
        Assert.Equal(301, read.Settings!.Rules.StartScore);
        Assert.Equal(OutRule.Master, read.Settings.Rules.Out);
        Assert.Equal(1200, read.Settings.ComputerThrowPauseMs);
        Assert.Equal(ThemeChoice.Custom, read.Settings.Display.Theme);
        Assert.Equal("#112233", read.Settings.Display.CustomColors!["Accent"]);
        Assert.Equal(ThemeChoice.Dark, read.Settings.Display.CustomBase);
    }

    [Fact]
    public void Apply_takes_the_shared_values_and_keeps_what_belongs_to_the_computer()
    {
        var local = AppSettings.Default with
        {
            BaseUrl = "https://mine.example/odmp",
            Device = "board-2",
            Language = "de",
            Csv = new CsvSettings(true, @"D:\mine"),
            Display = new DisplaySettings(Fullscreen: false, ShowDebugStatus: false),
        };

        var applied = SettingsSharing.Apply(local, SettingsSharing.From(Source()));

        Assert.Equal(301, applied.RuleDefaults.StartScore);
        Assert.Equal(FontSizeStep.Large, applied.DisplayOptions.FontSize);
        Assert.Equal(ThemeChoice.Custom, applied.DisplayOptions.Theme);
        Assert.False(applied.CsvOptions.AutoSave);
        Assert.Equal(@"D:\mine", applied.CsvOptions.Directory);
        Assert.Equal("https://mine.example/odmp", applied.BaseUrl);
        Assert.Equal("board-2", applied.Device);
        Assert.Equal("fr", applied.Language);
        Assert.False(applied.DisplayOptions.Fullscreen);
        Assert.False(applied.DisplayOptions.ShowDebugStatus);
    }

    [Fact]
    public void Language_and_shortcuts_travel_and_are_applied()
    {
        var keys = new List<ShortcutBinding> { new(ShortcutAction.ScoreValue, new ShortcutKey("F5"), 100) };
        var source = Source() with { Language = "de", Shortcuts = keys, ShortcutsRevision = AppSettings.CurrentShortcutsRevision };
        var bytes = SettingsSharing.Pack(SettingsSharing.From(source), Pass, Sender, "board-1", Now);

        var read = SettingsSharing.Unpack(bytes, Pass, Receiver, Now);
        var applied = SettingsSharing.Apply(AppSettings.Default with { Language = "en" }, read.Settings!);

        Assert.Equal(SharingOutcome.Ok, read.Outcome);
        Assert.Equal("de", applied.Language);
        Assert.Equal(keys, applied.ShortcutList);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("de\\x")]
    public void A_language_that_is_not_a_plain_code_is_not_taken(string language)
    {
        var bad = SettingsSharing.From(Source()) with { Language = language };
        var bytes = SettingsSharing.Pack(bad, Pass, Sender, "board-1", Now);

        Assert.Equal(SharingOutcome.Malformed, SettingsSharing.Unpack(bytes, Pass, Receiver, Now).Outcome);
    }

    [Fact]
    public void A_shortcut_that_is_not_valid_is_not_taken()
    {
        var bad = SettingsSharing.From(Source()) with { Shortcuts = [new ShortcutBinding(ShortcutAction.ScoreValue, new ShortcutKey("F5"), 999)] };
        var bytes = SettingsSharing.Pack(bad, Pass, Sender, "board-1", Now);

        Assert.Equal(SharingOutcome.Malformed, SettingsSharing.Unpack(bytes, Pass, Receiver, Now).Outcome);
    }

    [Fact]
    public void The_message_never_contains_local_values_or_the_passphrase()
    {
        var text = Encoding.UTF8.GetString(SettingsSharing.Pack(SettingsSharing.From(Source()), Pass, Sender, "board-1", Now));

        Assert.DoesNotContain("example.org", text);
        Assert.DoesNotContain("only-here", text);
        Assert.DoesNotContain(Pass, text);
    }

    [Fact]
    public void Another_passphrase_is_not_believed()
    {
        var bytes = SettingsSharing.Pack(SettingsSharing.From(Source()), Pass, Sender, "board-1", Now);

        var read = SettingsSharing.Unpack(bytes, "anderes-kennwort", Receiver, Now);

        Assert.Equal(SharingOutcome.WrongSignature, read.Outcome);
        Assert.Null(read.Settings);
    }

    [Fact]
    public void A_changed_message_is_not_believed()
    {
        var bytes = SettingsSharing.Pack(SettingsSharing.From(Source()), Pass, Sender, "board-1", Now);
        var text = Encoding.UTF8.GetString(bytes).Replace("301", "901", StringComparison.Ordinal);

        var read = SettingsSharing.Unpack(Encoding.UTF8.GetBytes(text), Pass, Receiver, Now);

        Assert.Equal(SharingOutcome.WrongSignature, read.Outcome);
    }

    [Fact]
    public void A_program_does_not_take_over_its_own_message()
    {
        var bytes = SettingsSharing.Pack(SettingsSharing.From(Source()), Pass, Sender, "board-1", Now);

        Assert.Equal(SharingOutcome.OwnMessage, SettingsSharing.Unpack(bytes, Pass, Sender, Now).Outcome);
    }

    [Fact]
    public void An_old_message_is_not_played_back_later()
    {
        var bytes = SettingsSharing.Pack(SettingsSharing.From(Source()), Pass, Sender, "board-1", Now);

        Assert.Equal(SharingOutcome.Expired, SettingsSharing.Unpack(bytes, Pass, Receiver, Now.AddMinutes(11)).Outcome);
        Assert.Equal(SharingOutcome.Expired, SettingsSharing.Unpack(bytes, Pass, Receiver, Now.AddMinutes(-11)).Outcome);
        Assert.Equal(SharingOutcome.Ok, SettingsSharing.Unpack(bytes, Pass, Receiver, Now.AddMinutes(9)).Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("{}")]
    [InlineData("{\"app\":\"odmp-scorer-settings\",\"v\":1}")]
    [InlineData("[1,2,3]")]
    public void Garbage_is_malformed_and_never_throws(string text)
    {
        var read = SettingsSharing.Unpack(Encoding.UTF8.GetBytes(text), Pass, Receiver, Now);

        Assert.Equal(SharingOutcome.Malformed, read.Outcome);
    }

    [Fact]
    public void A_huge_message_is_not_read()
    {
        var read = SettingsSharing.Unpack(new byte[SettingsSharing.MaxMessageBytes + 1], Pass, Receiver, Now);

        Assert.Equal(SharingOutcome.Malformed, read.Outcome);
    }

    [Fact]
    public void Rules_that_contradict_each_other_are_not_taken()
    {
        var bad = SettingsSharing.From(Source()) with { Rules = new RuleDefaults(StartScore: 1) };
        var bytes = SettingsSharing.Pack(bad, Pass, Sender, "board-1", Now);

        Assert.Equal(SharingOutcome.Malformed, SettingsSharing.Unpack(bytes, Pass, Receiver, Now).Outcome);
    }

    [Fact]
    public void A_short_passphrase_cannot_be_used()
    {
        Assert.False(SettingsSharing.IsUsablePassphrase("abc"));
        Assert.False(SettingsSharing.IsUsablePassphrase("   "));
        Assert.False(SettingsSharing.IsUsablePassphrase(null));
        Assert.True(SettingsSharing.IsUsablePassphrase("abcd"));
        Assert.Throws<ArgumentException>(() => SettingsSharing.Pack(SettingsSharing.From(Source()), "abc", Sender, "x", Now));
    }

    [Fact]
    public void The_passphrase_setting_is_cleaned_and_a_too_short_one_is_dropped()
    {
        var kept = SettingsSharing.IsUsablePassphrase(SettingsSanitizer.Sanitize(AppSettings.Default with { SyncPassphrase = "  heimnetz " }).Settings.SyncPassphrase);
        var (dropped, problems) = SettingsSanitizer.Sanitize(AppSettings.Default with { SyncPassphrase = "ab" });

        Assert.True(kept);
        Assert.Null(dropped.SyncPassphrase);
        Assert.Contains(problems, p => p.Field == "sync_passphrase");
    }
}
