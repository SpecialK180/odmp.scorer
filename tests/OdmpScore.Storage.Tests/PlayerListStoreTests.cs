using System.Text;
using OdmpScore.Core.Domain;

namespace OdmpScore.Storage.Tests;

public sealed class PlayerListStoreTests : IDisposable
{
    private static readonly DateTimeOffset LoadedAt = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private StoragePaths Paths => new(_dir);

    private PlayerListStore Store() => new(Paths);

    private static string Scope(string token = "secret-token", string url = "https://rcv.example/odmp") =>
        PlayerListStore.ScopeKey(url, token);

    [Fact]
    public void Saved_list_is_loaded_for_the_same_scope()
    {
        var store = Store();
        var scope = Scope();

        var saved = store.Save(scope, LoadedAt, [new KnownPlayer("Jane Smith", "p-1"), new KnownPlayer("Max", null), new KnownPlayer("Anna", "p-3")]);
        var loaded = Store().Load(scope);

        Assert.True(saved.IsSaved);
        Assert.Equal(["Jane Smith", "Max", "Anna"], loaded.Select(p => p.Name));
        Assert.Equal(["p-1", null, "p-3"], loaded.Select(p => p.ExternalId));
    }

    [Fact]
    public void List_of_another_scope_is_not_returned()
    {
        var store = Store();
        store.Save(Scope(), LoadedAt, [new KnownPlayer("Erika", "p-1")]);

        Assert.Empty(store.Load(Scope(token: "other-token")));
        Assert.Empty(store.Load(Scope(url: "https://other.example/odmp")));
        Assert.Single(store.Load(Scope()));
    }

    [Fact]
    public void ScopeKey_ignores_a_trailing_slash_and_surrounding_spaces_of_the_url()
    {
        var plain = PlayerListStore.ScopeKey("https://rcv.example/odmp", "t");

        Assert.Equal(plain, PlayerListStore.ScopeKey("https://rcv.example/odmp/", "t"));
        Assert.Equal(plain, PlayerListStore.ScopeKey("  https://rcv.example/odmp/  ", "t"));
    }

    [Fact]
    public void ScopeKey_differs_per_token()
    {
        Assert.NotEqual(Scope(token: "a"), Scope(token: "b"));
        Assert.Matches("^[0-9A-F]{64}$", Scope());
    }

    [Fact]
    public void Missing_file_gives_an_empty_list()
    {
        Assert.Empty(Store().Load(Scope()));
    }

    [Fact]
    public void Corrupt_file_gives_an_empty_list_and_is_set_aside()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Paths.Players, "{ garbage", new UTF8Encoding(false));

        var loaded = Store().Load(Scope());

        Assert.Empty(loaded);
        Assert.False(File.Exists(Paths.Players));
        Assert.Equal("{ garbage", File.ReadAllText(Paths.Players + ".corrupt"));
    }

    [Fact]
    public void Saving_again_replaces_the_list()
    {
        var store = Store();
        var scope = Scope();
        store.Save(scope, LoadedAt, [new KnownPlayer("Erika", "p-1"), new KnownPlayer("Max", "p-2")]);

        store.Save(scope, LoadedAt.AddHours(1), [new KnownPlayer("Anna", "p-3")]);

        Assert.Equal(["Anna"], store.Load(scope).Select(p => p.Name));
    }

    [Fact]
    public void File_does_not_contain_the_token()
    {
        Store().Save(Scope(token: "very-secret-token-123"), LoadedAt, [new KnownPlayer("Erika", "p-1")]);

        var text = File.ReadAllText(Paths.Players);

        Assert.DoesNotContain("very-secret-token-123", text, StringComparison.Ordinal);
        Assert.Contains("Erika", text, StringComparison.Ordinal);
    }
}
