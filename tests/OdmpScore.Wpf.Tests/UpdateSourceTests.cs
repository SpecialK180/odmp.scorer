using OdmpScore.Storage;
using OdmpScore.Wpf.Updates;
using Velopack.Sources;

namespace OdmpScore.Wpf.Tests;

public sealed class UpdateSourceTests
{
    [Theory]
    [InlineData("https://github.com/SpecialK180/odmp.scorer", "https://github.com/SpecialK180/odmp.scorer")]
    [InlineData("https://github.com/SpecialK180/odmp.scorer/", "https://github.com/SpecialK180/odmp.scorer")]
    [InlineData("  https://GitHub.com/SpecialK180/odmp.scorer.git ", "https://github.com/SpecialK180/odmp.scorer")]
    [InlineData("https://github.com/SpecialK180", null)]
    [InlineData("https://github.com/SpecialK180/odmp.scorer/releases", null)]
    [InlineData("https://example.org/odmp-scorer/updates", null)]
    [InlineData("http://github.com/SpecialK180/odmp.scorer", null)]
    [InlineData(@"D:\Releases", null)]
    public void A_github_repository_address_is_recognised(string source, string? repository)
    {
        Assert.Equal(repository, VelopackAppUpdater.TryGetGitHubRepository(source));
    }

    [Fact]
    public void The_default_update_address_is_a_github_repository()
    {
        Assert.NotNull(VelopackAppUpdater.TryGetGitHubRepository(AppSettings.DefaultUpdateUrl));
        Assert.True(SettingsSanitizer.IsUpdateSource(AppSettings.DefaultUpdateUrl));
        Assert.Equal(AppSettings.DefaultUpdateUrl, AppSettings.ResolveUpdateUrl(null));
        Assert.Equal(AppSettings.DefaultUpdateUrl, AppSettings.ResolveUpdateUrl("  "));
        Assert.Equal("https://example.org/u", AppSettings.ResolveUpdateUrl(" https://example.org/u "));
    }

    [Fact]
    public void GitHub_gets_the_github_source_and_other_addresses_a_plain_feed()
    {
        Assert.IsType<GithubSource>(VelopackAppUpdater.CreateSource(AppSettings.DefaultUpdateUrl, null));
        Assert.IsType<GithubSource>(VelopackAppUpdater.CreateSource(AppSettings.DefaultUpdateUrl, "beta"));
        Assert.IsType<SimpleWebSource>(VelopackAppUpdater.CreateSource("https://example.org/updates", null));
        Assert.IsType<SimpleWebSource>(VelopackAppUpdater.CreateSource(@"D:\Releases", null));
    }
}
