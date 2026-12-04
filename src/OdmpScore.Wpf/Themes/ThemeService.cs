using System.IO;
using System.Windows;
using Microsoft.Win32;
using OdmpScore.Storage;

namespace OdmpScore.Wpf.Themes;

/// <summary>Swaps the colour dictionary of the application (<c>Light.xaml</c> or <c>Dark.xaml</c>).</summary>
public static class ThemeService
{
    private const string ThemeKey = "ThemeName";

    /// <summary>What a choice means now: <see cref="ThemeChoice.System"/> follows the setting of Windows.</summary>
    public static ThemeChoice Effective(ThemeChoice choice) =>
        choice == ThemeChoice.System ? (SystemUsesLightTheme() ? ThemeChoice.Light : ThemeChoice.Dark) : choice;

    /// <summary>Applies the choice to the resources of the application.</summary>
    public static void Apply(Application application, ThemeChoice choice)
    {
        ArgumentNullException.ThrowIfNull(application);
        var effective = Effective(choice);
        var dictionaries = application.Resources.MergedDictionaries;
        foreach (var old in dictionaries.Where(d => d.Contains(ThemeKey)).ToList())
        {
            dictionaries.Remove(old);
        }

        var name = effective == ThemeChoice.Dark ? "Dark" : "Light";
        var theme = new ResourceDictionary { Source = new Uri($"/ODMPScorer;component/Themes/{name}.xaml", UriKind.Relative) };
        theme[ThemeKey] = name;
        dictionaries.Add(theme);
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
