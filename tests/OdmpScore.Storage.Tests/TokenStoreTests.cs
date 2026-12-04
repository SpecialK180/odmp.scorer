using System.Security.Cryptography;
using System.Text;

namespace OdmpScore.Storage.Tests;

public sealed class TokenStoreTests : IDisposable
{
    private const string Token = "s3cr3t-T0ken_value.123";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private string TokenPath => Path.Combine(_dir, "token.bin");

    // A stand-in protector that changes the bytes recognisably (the real one is tested below).
    private sealed class ReversingProtector : IDataProtector
    {
        public bool Fail { get; set; }

        public byte[] Protect(byte[] data) => [.. Enumerable.Reverse(data).Select(b => (byte)(b ^ 0x5A))];

        public byte[] Unprotect(byte[] protectedData) =>
            Fail ? throw new CryptographicException("wrong user") : [.. Enumerable.Reverse(protectedData.Select(b => (byte)(b ^ 0x5A)))];
    }

    // --- Rules ---

    [Theory]
    [InlineData("abc", true)]
    [InlineData("a.b-c_d~e", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("with space", false)]
    [InlineData("tab\there", false)]
    [InlineData("line\r\nbreak", false)]
    [InlineData("umlaut-ä", false)]
    [InlineData("nul\0", false)]
    public void A_token_must_be_usable_in_a_header(string? token, bool valid)
    {
        Assert.Equal(valid, TokenRules.Problem(token) is null);
    }

    [Fact]
    public void A_token_has_a_length_limit()
    {
        Assert.Null(TokenRules.Problem(new string('a', TokenRules.MaxLength)));
        Assert.NotNull(TokenRules.Problem(new string('a', TokenRules.MaxLength + 1)));
    }

    // --- In memory ---

    [Fact]
    public void The_in_memory_store_keeps_and_forgets_a_token()
    {
        var store = new InMemoryTokenStore();
        Assert.Equal(TokenStatus.Missing, store.Load().Status);
        Assert.False(store.Delete());

        Assert.True(store.Save(Token).IsSaved);
        var load = store.Load();

        Assert.Equal(TokenStatus.Ok, load.Status);
        Assert.Equal(Token, load.Token);
        Assert.True(store.Delete());
        Assert.Equal(TokenStatus.Missing, store.Load().Status);
    }

    [Fact]
    public void The_in_memory_store_refuses_a_token_with_control_characters()
    {
        var store = new InMemoryTokenStore();

        var saved = store.Save("abc\r\nX-Evil: 1");

        Assert.Equal(SaveStatus.Failed, saved.Status);
        Assert.Equal(TokenStatus.Missing, store.Load().Status);
    }

    [Fact]
    public void Printing_a_load_result_never_shows_the_token()
    {
        var text = new TokenLoad(TokenStatus.Ok, Token).ToString();

        Assert.DoesNotContain(Token, text, StringComparison.Ordinal);
        Assert.Contains("***", text, StringComparison.Ordinal);
        Assert.Contains("none", new TokenLoad(TokenStatus.Missing).ToString(), StringComparison.Ordinal);
    }

    // --- The file ---

    [Fact]
    public void The_token_is_saved_to_a_file_that_does_not_contain_it_in_clear_text()
    {
        var store = new ProtectedFileTokenStore(TokenPath, new ReversingProtector());

        Assert.True(store.Save(Token).IsSaved);

        var bytes = File.ReadAllBytes(TokenPath);
        Assert.DoesNotContain(Token, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(Token, new ProtectedFileTokenStore(TokenPath, new ReversingProtector()).Load().Token);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(TokenPath)!, Path.GetFileName(TokenPath) + ".*tmp"));
    }

    [Fact]
    public void A_missing_file_is_a_missing_token()
    {
        var load = new ProtectedFileTokenStore(TokenPath, new ReversingProtector()).Load();

        Assert.Equal(TokenStatus.Missing, load.Status);
        Assert.Null(load.Token);
    }

    [Fact]
    public void A_token_protected_for_another_user_is_unreadable_and_set_aside_not_deleted()
    {
        var protector = new ReversingProtector();
        var store = new ProtectedFileTokenStore(TokenPath, protector);
        store.Save(Token);
        var original = File.ReadAllBytes(TokenPath);
        protector.Fail = true;

        var load = store.Load();

        Assert.Equal(TokenStatus.Unreadable, load.Status);
        Assert.Null(load.Token);
        Assert.False(File.Exists(TokenPath));
        Assert.Equal(original, File.ReadAllBytes(TokenPath + ".corrupt"));
        protector.Fail = false;
        Assert.Equal(TokenStatus.Missing, store.Load().Status);
        Assert.True(store.Save("another-token").IsSaved);
    }

    [Fact]
    public void Random_bytes_in_the_file_are_unreadable()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(TokenPath, [0x5A, 0x5A]);

        // These bytes unprotect to NUL characters: not a usable token, so the file is set aside.
        var load = new ProtectedFileTokenStore(TokenPath, new ReversingProtector()).Load();

        Assert.Equal(TokenStatus.Unreadable, load.Status);
        Assert.True(File.Exists(TokenPath + ".corrupt"));
    }

    [Fact]
    public void Saving_again_replaces_the_token_and_deleting_removes_the_file()
    {
        var store = new ProtectedFileTokenStore(TokenPath, new ReversingProtector());
        store.Save("first-token");
        store.Save("second-token");

        Assert.Equal("second-token", store.Load().Token);
        Assert.True(store.Delete());
        Assert.False(File.Exists(TokenPath));
        Assert.False(store.Delete());
    }

    [Fact]
    public void A_token_that_cannot_be_used_is_not_written()
    {
        var store = new ProtectedFileTokenStore(TokenPath, new ReversingProtector());

        var saved = store.Save("bad token");

        Assert.Equal(SaveStatus.Failed, saved.Status);
        Assert.False(File.Exists(TokenPath));
        Assert.DoesNotContain("bad token", saved.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failing_disk_is_a_failed_save_and_the_old_token_stays()
    {
        var store = new ProtectedFileTokenStore(TokenPath, new ReversingProtector());
        store.Save("old-token");
        using var held = new FileStream(TokenPath, FileMode.Open, FileAccess.Read, FileShare.None);

        var saved = store.Save("new-token");

        Assert.Equal(SaveStatus.Failed, saved.Status);
        Assert.DoesNotContain("new-token", saved.Detail, StringComparison.Ordinal);
        held.Dispose();
        Assert.Equal("old-token", store.Load().Token);
    }

    // --- The real protection of Windows ---

    [Fact]
    public void Windows_data_protection_round_trips_and_hides_the_token()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var store = new ProtectedFileTokenStore(TokenPath, new DpapiDataProtector());

        Assert.True(store.Save(Token).IsSaved);

        var bytes = File.ReadAllBytes(TokenPath);
        Assert.DoesNotContain(Token, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.NotEmpty(bytes);
        Assert.Equal(Token, new ProtectedFileTokenStore(TokenPath, new DpapiDataProtector()).Load().Token);
    }

    [Fact]
    public void Windows_data_protection_rejects_damaged_data()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var store = new ProtectedFileTokenStore(TokenPath, new DpapiDataProtector());
        store.Save(Token);
        var bytes = File.ReadAllBytes(TokenPath);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(TokenPath, bytes);

        var load = store.Load();

        Assert.Equal(TokenStatus.Unreadable, load.Status);
        Assert.True(File.Exists(TokenPath + ".corrupt"));
    }
}
