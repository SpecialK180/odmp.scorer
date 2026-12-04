using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OdmpScore.Wpf.Tests;

/// <summary>The fonts of the design (Inter for text, Space Grotesk for names and figures) are embedded and found by the font dictionary.</summary>
public sealed class FontTests
{
    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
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

    private static GlyphTypeface Resolve(string key, FontWeight weight)
    {
        var dictionary = new ResourceDictionary { Source = new Uri("pack://application:,,,/ODMPScorer;component/Fonts/Fonts.xaml") };
        var family = (FontFamily)dictionary[key];
        Assert.True(new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var glyphs), $"{key} {weight}");
        return glyphs;
    }

    private static string FamilyOf(GlyphTypeface glyphs) => glyphs.Win32FamilyNames[CultureInfo.GetCultureInfo("en-US")];

    [Fact]
    public void The_text_font_is_Inter_in_the_weights_of_the_design()
    {
        Sta(() =>
        {
            Assert.Equal(FontWeights.Normal, Resolve("UiFont", FontWeights.Normal).Weight);
            Assert.Equal(FontWeights.Medium, Resolve("UiFont", FontWeights.Medium).Weight);
            Assert.Equal(FontWeights.SemiBold, Resolve("UiFont", FontWeights.SemiBold).Weight);
            Assert.Equal(FontWeights.Bold, Resolve("UiFont", FontWeights.Bold).Weight);
            Assert.StartsWith("Inter", FamilyOf(Resolve("UiFont", FontWeights.Normal)), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_number_font_is_Space_Grotesk()
    {
        Sta(() =>
        {
            Assert.Equal("Space Grotesk", FamilyOf(Resolve("NumberFont", FontWeights.Bold)));
            Assert.Equal(FontWeights.Bold, Resolve("NumberFont", FontWeights.Bold).Weight);
        });
    }

    [Fact]
    public void The_licences_of_the_fonts_are_copied_next_to_the_program()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "licenses");
        Assert.True(File.Exists(Path.Combine(folder, "Inter-OFL.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "SpaceGrotesk-OFL.txt")));
    }
}
