using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Themes;

/// <summary>Swaps the colour dictionary of the application (one of the files in <c>Themes</c>, with own colours over it).</summary>
public static class ThemeService
{
    private const string ThemeKey = "ThemeName";

    /// <summary>What a choice means now: <see cref="ThemeChoice.System"/> follows the setting of Windows.</summary>
    public static ThemeChoice Effective(ThemeChoice choice) =>
        choice == ThemeChoice.System ? (SystemUsesLightTheme() ? ThemeChoice.Light : ThemeChoice.Dark) : choice;

    /// <summary>The scheme a custom scheme starts from: the base itself, but never <see cref="ThemeChoice.System"/> or <see cref="ThemeChoice.Custom"/>.</summary>
    public static ThemeChoice Concrete(ThemeChoice choice) =>
        choice == ThemeChoice.Custom ? ThemeChoice.Light : Effective(choice);

    /// <summary>Applies the choice to the resources of the application.</summary>
    /// <param name="custom">The own colours (name → <c>#RRGGBB</c>), used with <see cref="ThemeChoice.Custom"/>.</param>
    /// <param name="customBase">The scheme the own colours are laid over.</param>
    public static void Apply(Application application, ThemeChoice choice, IReadOnlyDictionary<string, string>? custom = null, ThemeChoice customBase = ThemeChoice.Light)
    {
        ArgumentNullException.ThrowIfNull(application);
        var effective = Effective(choice);
        var file = effective == ThemeChoice.Custom ? Concrete(customBase) : effective;
        var dictionaries = application.Resources.MergedDictionaries;
        foreach (var old in dictionaries.Where(d => d.Contains(ThemeKey)).ToList())
        {
            dictionaries.Remove(old);
        }

        var name = file.ToString();
        var theme = new ResourceDictionary { Source = new Uri($"/ODMPScorer;component/Themes/{name}.xaml", UriKind.Relative) };
        theme[ThemeKey] = name;
        if (effective == ThemeChoice.Custom && custom is not null)
        {
            foreach (var (colorName, hex) in custom)
            {
                if (ThemeColors.Names.Contains(colorName) && ThemeColors.TryParse(hex, out var color))
                {
                    theme[ThemeColors.BrushKey(colorName)] = new SolidColorBrush(color);
                }
            }
        }

        dictionaries.Add(theme);
    }

    /// <summary>The colours of a built-in scheme.</summary>
    public static IReadOnlyDictionary<string, Color> Palette(ThemeChoice choice)
    {
        var theme = new ResourceDictionary { Source = new Uri($"/ODMPScorer;component/Themes/{Concrete(choice)}.xaml", UriKind.Relative) };
        return ThemeColors.Names.ToDictionary(n => n, n => ((SolidColorBrush)theme[ThemeColors.BrushKey(n)]).Color);
    }

    /// <summary>Whether the window background of the scheme now applied is dark (what the built-in logo needs to know).</summary>
    public static bool IsDark(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return application.Resources["WindowBackgroundBrush"] is SolidColorBrush brush && ThemeColors.Luminance(brush.Color) < 0.4;
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }
}
