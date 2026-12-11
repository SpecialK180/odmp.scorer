using System.Windows;
using System.Windows.Media;
using OdmpScore.Storage;
using OdmpScore.Wpf.Themes;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>The own colours: the colour maths and the editor (without a window).</summary>
public sealed class CustomColorTests
{
    private static Dictionary<string, Color> Palette(ThemeChoice choice) =>
        ThemeColors.Names.ToDictionary(n => n, n => choice == ThemeChoice.Dark ? Colors.Black : Colors.White);

    [Theory]
    [InlineData("#FF8800", 255, 136, 0)]
    [InlineData("ff8800", 255, 136, 0)]
    [InlineData("#f80", 255, 136, 0)]
    public void Hex_is_read_in_the_usual_forms(string text, byte r, byte g, byte b)
    {
        Assert.True(ThemeColors.TryParse(text, out var color));
        Assert.Equal(Color.FromRgb(r, g, b), color);
        Assert.Equal("#FF8800", ThemeColors.ToHex(color));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12")]
    [InlineData("#GG0000")]
    [InlineData("#1234567")]
    public void Wrong_hex_is_refused(string text) => Assert.False(ThemeColors.TryParse(text, out _));

    [Fact]
    public void Contrast_is_21_for_black_on_white_and_1_for_equal_colours()
    {
        Assert.Equal(21, ThemeColors.Contrast(Colors.Black, Colors.White), 1);
        Assert.Equal(1, ThemeColors.Contrast(Colors.Gray, Colors.Gray), 3);
    }

    [Fact]
    public void Editor_reports_only_the_colours_that_differ_from_the_base()
    {
        var editor = new ColorEditorViewModel(Palette, ThemeChoice.Light, null);
        Assert.Empty(editor.Overrides());

        IReadOnlyDictionary<string, string>? seen = null;
        editor.Changed += (_, colors) => seen = colors;
        editor.Selected = editor.Entries.Single(e => e.Name == "Accent");
        editor.HexText = "#112233";

        Assert.Equal("#112233", Assert.Single(seen!).Value);
        Assert.Equal("Accent", seen!.Keys.Single());
        Assert.Equal(0x11, editor.Red);
        Assert.True(editor.Selected.IsModified);

        editor.ResetSelectedCommand.Execute(null);
        Assert.Empty(editor.Overrides());
    }

    [Fact]
    public void Changing_the_base_keeps_the_colours_changed_by_hand()
    {
        var editor = new ColorEditorViewModel(Palette, ThemeChoice.Light, new Dictionary<string, string> { ["Accent"] = "#FF0000" });

        editor.Base = ThemeChoice.Dark;

        Assert.Equal("#FF0000", editor.Entries.Single(e => e.Name == "Accent").Hex);
        Assert.Equal("#000000", editor.Entries.Single(e => e.Name == "Text").Hex);
    }

    [Fact]
    public void Editor_warns_when_text_and_background_are_alike_and_not_otherwise()
    {
        var editor = new ColorEditorViewModel(Palette, ThemeChoice.Light, null);
        Assert.NotEmpty(editor.Warning); // all white: no contrast at all

        var good = new ColorEditorViewModel(
            Palette, ThemeChoice.Light,
            ThemeColors.Names.Where(n => n.Contains("Text") || n is "Label" or "OnAccent").ToDictionary(n => n, _ => "#000000"));
        Assert.Empty(good.Warning);
    }

    [Fact]
    public void Export_and_import_give_the_same_colours_and_junk_is_refused()
    {
        var editor = new ColorEditorViewModel(Palette, ThemeChoice.Dark, new Dictionary<string, string> { ["Card"] = "#123456" });
        var json = editor.Export();

        var other = new ColorEditorViewModel(Palette, ThemeChoice.Light, null);
        Assert.True(other.TryImport(json));
        Assert.Equal(ThemeChoice.Dark, other.Base);
        Assert.Equal("#123456", Assert.Single(other.Overrides()).Value);

        Assert.False(other.TryImport("not json"));
        Assert.False(other.TryImport("""{ "colors": { "Nope": "#000000" } }"""));
    }

    [Fact]
    public void Custom_colours_are_saved_with_the_display_settings()
    {
        DisplaySettings? saved = null;
        var vm = new MainViewModel(null, d => saved = d);

        vm.SetCustomColors(ThemeChoice.Dark, new Dictionary<string, string> { ["Accent"] = "#00FF00" });

        Assert.Equal(ThemeChoice.Custom, vm.Theme);
        Assert.True(vm.IsThemeCustom);
        Assert.Equal(ThemeChoice.Custom, saved!.Theme);
        Assert.Equal(ThemeChoice.Dark, saved.CustomBase);
        Assert.Equal("#00FF00", saved.CustomColors!["Accent"]);
    }

    [Fact]
    public void Every_scheme_defines_every_colour_and_the_names_match_the_files()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                _ = System.IO.Packaging.PackUriHelper.UriSchemePack; // registers the pack:// scheme
                _ = Application.Current ?? (Application.ResourceAssembly is null ? null : new Application());
                foreach (var choice in ColorEditorViewModel.BaseChoices)
                {
                    var theme = new ResourceDictionary { Source = new Uri($"pack://application:,,,/ODMPScorer;component/Themes/{choice}.xaml") };
                    foreach (var name in ThemeColors.Names)
                    {
                        Assert.True(theme[ThemeColors.BrushKey(name)] is SolidColorBrush, $"{choice} lacks {name}");
                    }

                    Assert.Equal(ThemeColors.Names.Count, theme.Keys.Count);
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void The_built_in_schemes_are_readable()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                _ = System.IO.Packaging.PackUriHelper.UriSchemePack; // registers the pack:// scheme
                _ = Application.Current ?? (Application.ResourceAssembly is null ? null : new Application());
                foreach (var choice in ColorEditorViewModel.BaseChoices)
                {
                    var theme = new ResourceDictionary { Source = new Uri($"pack://application:,,,/ODMPScorer;component/Themes/{choice}.xaml") };
                    var colors = ThemeColors.Names.ToDictionary(n => n, n => ((SolidColorBrush)theme[ThemeColors.BrushKey(n)]).Color);
                    Assert.True(ThemeColors.LowContrast(colors).Count == 0, $"{choice}: {string.Join(", ", ThemeColors.LowContrast(colors))}");
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }
}
