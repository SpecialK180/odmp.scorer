using System.Globalization;
using System.Reflection;
using System.Resources;

namespace OdmpScore.Wpf.Resources;

/// <summary>
/// The texts of the interface (code in English, texts from a resource, so a translation is possible). <c>Strings.resx</c> is
/// English and the built-in language; a language file (<see cref="LanguageFiles"/>) can replace it, and a key it lacks falls back to English.
/// A missing key shows as <c>!key!</c>, never as an exception.
/// </summary>
public static class Strings
{
    private static readonly ResourceManager Manager = new("OdmpScore.Wpf.Resources.Strings", Assembly.GetExecutingAssembly());
    private static TextCatalog? _catalog;

    /// <summary>The language in use (English until <see cref="Use"/> chose another).</summary>
    public static LanguageInfo Current { get; private set; } = LanguageFiles.BuiltIn;

    /// <summary>The languages that can be chosen.</summary>
    public static IReadOnlyList<LanguageInfo> Available { get; private set; } = [LanguageFiles.BuiltIn];

    /// <summary>The text for a key, or <c>!key!</c> if there is none.</summary>
    public static string Get(string key) => _catalog?.Find(key) ?? Manager.GetString(key, CultureInfo.CurrentUICulture) ?? $"!{key}!";

    /// <summary>The text of the built-in English resource for a key, or <c>null</c>.</summary>
    public static string? GetBuiltIn(string key) => Manager.GetString(key, CultureInfo.InvariantCulture);

    /// <summary>The text for a key with <see cref="string.Format(IFormatProvider, string, object?[])"/> arguments.</summary>
    public static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// Looks for language files in the folders (later folders win over earlier ones for the same code) and switches to a language: the
    /// requested one, else the language of Windows if there is a file for it, else English. Call once at the start of the program.
    /// </summary>
    /// <returns>The language now in use.</returns>
    public static LanguageInfo Use(string? requestedCode, IEnumerable<string> directories, string? systemLanguage = null)
    {
        ArgumentNullException.ThrowIfNull(directories);
        var available = LanguageFiles.Discover(directories);
        var wanted = LanguageFiles.Choose(available, requestedCode, systemLanguage ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

        _catalog = wanted.Path is null ? null : LanguageFiles.Load(wanted);
        Available = available;
        Current = _catalog is null ? LanguageFiles.BuiltIn : wanted;
        return Current;
    }

    /// <summary>For XAML bindings: <c>{Binding Source={x:Static res:Strings.Texts}, Path=[Key]}</c>.</summary>
    public static StringsIndexer Texts { get; } = new();

    /// <summary>Gives the texts by key.</summary>
    public sealed class StringsIndexer
    {
        // Keys in XAML use underscores (App_Title); the file has dots (App.Title).
        public string this[string key] => Get(key.Replace('_', '.'));
    }
}
