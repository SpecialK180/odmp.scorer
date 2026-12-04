using System.IO;
using System.Text.Json;

namespace OdmpScore.Wpf.Resources;

/// <summary>A language the interface can speak: its code (the file name without <c>.json</c>), its name and its file (none for the built-in English).</summary>
public sealed record LanguageInfo(string Code, string Name, string? Path);

/// <summary>The texts of a language file, by key.</summary>
public sealed class TextCatalog(IReadOnlyDictionary<string, string> texts)
{
    public int Count => texts.Count;

    /// <summary>The text for a key, or <c>null</c> if the file does not have it.</summary>
    public string? Find(string key) => texts.TryGetValue(key, out var text) && text.Length > 0 ? text : null;
}

/// <summary>
/// Language files (<c>languages\xx.json</c>): <c>{ "language": "English", "texts": { "App.Title": "…" } }</c>, the keys of
/// <c>Strings.resx</c>. German comes with the program; anybody can add a file (named with the code of the language) in the
/// <c>languages</c> folder of the settings, which wins over the delivered file of the same code.
/// </summary>
public static class LanguageFiles
{
    /// <summary>The largest language file that is read.</summary>
    public const int MaxFileBytes = 2 * 1024 * 1024;

    /// <summary>English from the resource of the program.</summary>
    public static LanguageInfo BuiltIn { get; } = new("en", "English", null);

    /// <summary>The languages found in the folders, by name; English is always there.</summary>
    public static IReadOnlyList<LanguageInfo> Discover(IEnumerable<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        var found = new Dictionary<string, LanguageInfo>(StringComparer.OrdinalIgnoreCase) { [BuiltIn.Code] = BuiltIn };
        foreach (var directory in directories)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                var code = Path.GetFileNameWithoutExtension(file).Trim().ToLowerInvariant();
                if (code.Length is 0 or > 16 || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                {
                    continue;
                }

                if (Read(file) is { } read)
                {
                    found[code] = new LanguageInfo(code, read.Name, file);
                }
            }
        }

        return [.. found.Values.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The language to use: the requested code if there is one, else the language of Windows if there is a file for it, else English.</summary>
    public static LanguageInfo Choose(IReadOnlyList<LanguageInfo> available, string? requestedCode, string? systemLanguage)
    {
        ArgumentNullException.ThrowIfNull(available);
        return new[] { requestedCode, systemLanguage }
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => available.FirstOrDefault(l => string.Equals(l.Code, c!.Trim(), StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(l => l is not null)
            ?? available.FirstOrDefault(l => l.Code == BuiltIn.Code)
            ?? BuiltIn;
    }

    /// <summary>Reads the file of a language; <c>null</c> if it has none or cannot be read.</summary>
    public static TextCatalog? Load(LanguageInfo language)
    {
        ArgumentNullException.ThrowIfNull(language);
        return language.Path is null ? null : Read(language.Path)?.Texts;
    }

    private static (string Name, TextCatalog Texts)? Read(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("texts", out var texts) || texts.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var name = root.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(language.GetString())
                ? language.GetString()!.Trim()
                : Path.GetFileNameWithoutExtension(path);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in texts.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String))
            {
                map[item.Name] = item.Value.GetString()!;
            }

            return (name, new TextCatalog(map));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
