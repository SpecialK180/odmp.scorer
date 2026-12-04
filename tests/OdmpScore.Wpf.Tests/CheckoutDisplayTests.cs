using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

/// <summary>The remaining-score cards with the way to finish, and the score and rules in the header.</summary>
public sealed class CheckoutDisplayTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            d.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private MatchViewModel NewMatch()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 501).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata());
        _disposables.Add(vm);
        return vm;
    }

    private static void Throw(MatchViewModel vm, params int[] scores)
    {
        foreach (var score in scores)
        {
            vm.InputText = score.ToString(System.Globalization.CultureInfo.InvariantCulture);
            vm.Submit();
        }
    }

    [Fact]
    public void A_finishable_remaining_score_comes_with_its_path()
    {
        var vm = NewMatch();
        Assert.All(vm.RemainingCells, c => Assert.Equal(string.Empty, c.Checkout));

        vm.Start(0);
        Assert.All(vm.RemainingCells, c => Assert.Equal(string.Empty, c.Checkout));

        Throw(vm, 180, 60, 180, 60);

        Assert.Equal<string>(["141", "381"], [.. vm.RemainingCells.Select(c => c.Text)]);
        Assert.Equal<string>(["T20 T19 D12", string.Empty], [.. vm.RemainingCells.Select(c => c.Checkout)]);
    }

    [Fact]
    public void Paths_follow_the_out_rule_of_the_match()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        var rules = GameRules.Create(501, InRule.Straight, OutRule.Straight, BullRule.TwentyFiveFifty, MatchFormat.FirstTo, 1, null, null, null).Value!;
        var sides = new[] { Side.Human("A").Value!, Side.Human("B").Value! };
        var vm = new MatchViewModel(services, MatchSession.Create(rules, sides, true, services.Clock, services.Ids).Value!, new MatchMetadata());
        _disposables.Add(vm);
        vm.Start(0);

        Throw(vm, 180, 60, 180, 60);

        Assert.Equal("141", vm.RemainingCells[0].Text);
        Assert.Equal(CheckoutPaths.SuggestText(141, OutRule.Straight, BullRule.TwentyFiveFifty), vm.RemainingCells[0].Checkout);
    }

    [Fact]
    public void The_header_shows_the_score_and_the_rules()
    {
        var vm = NewMatch();
        vm.Start(0);

        Assert.Equal("0 : 0", vm.ScoreText);
        Assert.Equal("Leg 1 · 501 Double Out · First to 1", vm.InfoText);
    }

    [Fact]
    public void The_main_view_model_passes_the_header_texts_on()
    {
        var main = new MainViewModel();
        Assert.Equal(string.Empty, main.ScoreText);
        Assert.False(main.ShowHeaderScore);

        var vm = NewMatch();
        main.SetMatch(vm);
        vm.Start(0);

        Assert.Equal("0 : 0", main.ScoreText);
        Assert.Equal(vm.InfoText, main.InfoText);
        Assert.True(main.ShowHeaderScore);

        main.SetMatch(null);
        Assert.Equal(string.Empty, main.ScoreText);
    }

    [Fact]
    public void Visits_of_a_hundred_or_more_are_marked()
    {
        var vm = NewMatch();
        vm.Start(0);

        Throw(vm, 100, 99, 60, 45);

        var cells = vm.Rows.SelectMany(r => r.Items!).ToList();
        Assert.Equal<bool>([true, false, false, false], [.. cells.Select(c => c.IsHigh)]);
    }

    [Fact]
    public void Showing_the_paths_is_a_display_setting_that_is_on_by_default()
    {
        var saved = new List<DisplaySettings>();
        var main = new MainViewModel(null, saved.Add);
        Assert.True(main.ShowCheckoutPaths);

        main.ShowCheckoutPaths = false;

        Assert.False(saved[^1].ShowCheckoutPaths);
        Assert.False(main.ToDisplaySettings().ShowCheckoutPaths);
        Assert.False(new MainViewModel(new DisplaySettings(ShowCheckoutPaths: false)).ShowCheckoutPaths);
    }
}
