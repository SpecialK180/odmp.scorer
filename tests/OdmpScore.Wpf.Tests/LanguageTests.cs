using System.Resources;
using System.Text.RegularExpressions;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.Tests;

/// <summary>Language files: finding them, choosing one, and the delivered German file being complete.</summary>
public sealed class LanguageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-lang-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private string Folder(string name)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(string folder, string file, string content) => File.WriteAllText(Path.Combine(folder, file), content);

    private static string DeliveredFolder() => Path.Combine(AppContext.BaseDirectory, "languages");

    private static string DeliveredFile(string code) => Path.Combine(DeliveredFolder(), code + ".json");

    private static IEnumerable<string> ResourceKeys()
    {
        var manager = new ResourceManager("OdmpScore.Wpf.Resources.Strings", typeof(Strings).Assembly);
        var set = manager.GetResourceSet(System.Globalization.CultureInfo.InvariantCulture, true, true)!;
        return set.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key);
    }

    private static Dictionary<string, string> Texts(string path)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("texts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    private static string Placeholders(string text) =>
        string.Join(",", Regex.Matches(text, @"\{(\d+)\}").Select(m => m.Groups[1].Value).Distinct().Order());

    [Fact]
    public void English_is_always_there_and_a_file_with_texts_adds_a_language()
    {
        var folder = Folder("a");
        Write(folder, "fr.json", """{ "language": "Français", "texts": { "App.Title": "Marqueur" } }""");

        var found = LanguageFiles.Discover([folder]);

        Assert.Equal<string>(["en", "fr"], [.. found.Select(l => l.Code).Order()]);
        Assert.Equal("Français", found.Single(l => l.Code == "fr").Name);
        Assert.Null(found.Single(l => l.Code == "en").Path);
        Assert.Equal("Marqueur", LanguageFiles.Load(found.Single(l => l.Code == "fr"))!.Find("App.Title"));
    }

    [Fact]
    public void A_file_that_is_no_language_file_is_left_out()
    {
        var folder = Folder("b");
        Write(folder, "broken.json", "{ not json");
        Write(folder, "empty.json", "{}");
        Write(folder, "list.json", "[1,2]");
        Write(folder, "bad name!.json", """{ "texts": { "a": "b" } }""");
        Write(folder, "ok.json", """{ "texts": { "a": "b" } }""");

        var found = LanguageFiles.Discover([folder, Path.Combine(_dir, "missing")]);

        Assert.Equal<string>(["en", "ok"], [.. found.Select(l => l.Code).Order()]);
        Assert.Equal("ok", found.Single(l => l.Code == "ok").Name);
    }

    [Fact]
    public void The_folder_of_the_operator_wins_over_the_delivered_file_of_the_same_code()
    {
        var delivered = Folder("delivered");
        var own = Folder("own");
        Write(delivered, "de.json", """{ "language": "Deutsch", "texts": { "App.Title": "Delivered" } }""");
        Write(own, "de.json", """{ "language": "Deutsch (club)", "texts": { "App.Title": "Club" } }""");

        var de = LanguageFiles.Discover([delivered, own]).Single(l => l.Code == "de");

        Assert.Equal("Deutsch (club)", de.Name);
        Assert.Equal("Club", LanguageFiles.Load(de)!.Find("App.Title"));
    }

    [Fact]
    public void A_key_the_file_lacks_or_leaves_empty_is_not_found_so_English_fills_in()
    {
        var folder = Folder("c");
        Write(folder, "xx.json", """{ "texts": { "A": "a", "B": "" } }""");
        var catalog = LanguageFiles.Load(LanguageFiles.Discover([folder]).Single(l => l.Code == "xx"))!;

        Assert.Equal("a", catalog.Find("A"));
        Assert.Null(catalog.Find("B"));
        Assert.Null(catalog.Find("C"));
    }

    [Fact]
    public void The_language_is_the_requested_one_else_that_of_windows_else_English()
    {
        var folder = Folder("d");
        Write(folder, "de.json", """{ "language": "Deutsch", "texts": { "a": "b" } }""");
        Write(folder, "fr.json", """{ "language": "Français", "texts": { "a": "b" } }""");
        var available = LanguageFiles.Discover([folder]);

        Assert.Equal("fr", LanguageFiles.Choose(available, "FR", "de").Code);
        Assert.Equal("de", LanguageFiles.Choose(available, null, "de").Code);
        Assert.Equal("de", LanguageFiles.Choose(available, "", "DE").Code);
        Assert.Equal("en", LanguageFiles.Choose(available, "xx", "es").Code);
        Assert.Equal("fr", LanguageFiles.Choose(available, "xx", "fr").Code);
    }

    [Fact]
    public void Delivered_German_file_has_every_built_in_text_with_the_same_placeholders()
    {
        var file = DeliveredFile("de");
        Assert.True(File.Exists(file), file);
        var german = Texts(file);

        Assert.Equal<string>([.. ResourceKeys().Order(StringComparer.Ordinal)], [.. german.Keys.Order(StringComparer.Ordinal)]);
        Assert.All(german, t => Assert.False(string.IsNullOrWhiteSpace(t.Value), t.Key));
        Assert.All(german, t => Assert.True(Placeholders(Strings.GetBuiltIn(t.Key)!) == Placeholders(t.Value), $"{t.Key}: {Strings.GetBuiltIn(t.Key)} / {t.Value}"));
    }

    [Fact]
    public void The_delivered_files_are_found_next_to_the_program()
    {
        var found = LanguageFiles.Discover([DeliveredFolder()]);

        Assert.Contains(found, l => l.Code == "en" && l.Name == "English" && l.Path is null);
        Assert.Contains(found, l => l.Code == "de" && l.Name == "Deutsch");
    }
}
