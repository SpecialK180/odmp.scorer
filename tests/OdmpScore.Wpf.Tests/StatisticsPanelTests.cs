using System.Globalization;
using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class StatisticsPanelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    public StatisticsPanelTests()
    {
        // The figures are compared as text: fix the culture so the decimal sign is known.
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
    }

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

    private AppServices Services()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        return services;
    }

    // The match: 501, A throws 100, 140, 180 and checks out 81 with the third dart; B throws 60 each time.
    private static (MatchSession Session, IReadOnlyList<Leg> Legs) Example(AppServices services, int? setsToWin = null, int legsToWin = 1)
    {
        var sides = new[] { Side.Human("Jane Doe").Value!, Side.Human("John Smith").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(legsToWin, startScore: 501, setsToWin: setsToWin).Value!, sides, true, services.Clock, services.Ids).Value!;
        session.Start(0);
        foreach (var (a, b) in new[] { (100, 60), (140, 60), (180, 60) })
        {
            session.EnterScore(a);
            session.EnterScore(b);
        }

        session.EnterScore(81);
        session.ConfirmCheckout(3);
        return (session, session.Snapshot.Legs);
    }

    private static string Value(StatisticsPanel panel, string label) => panel.Lines.Single(l => l.Label == label).Value;

    // --- The figures ---

    [Fact]
    public void The_panels_show_the_figures_of_the_worked_example_of_the_spec()
    {
        var (session, legs) = Example(Services());

        var panels = StatisticsCatalog.Build(legs, session.Snapshot.Sides, ["average", "first_9", "tons", "tons_100", "tons_140", "tons_180", "high_finish", "best_leg", "checkouts", "winning_average", "keep_percent", "break_percent"]);

        var a = panels[0];
        Assert.Equal("Jane Doe", a.Name);
        Assert.Equal("125,25", Value(a, "Match Avg"));
        Assert.Equal("140,00", Value(a, "First 9"));
        Assert.Equal("3", Value(a, "Tons"));
        Assert.Equal("1", Value(a, "100+"));
        Assert.Equal("1", Value(a, "140+"));
        Assert.Equal("1", Value(a, "180's"));
        Assert.Equal("81", Value(a, "High Out"));
        Assert.Equal("12", Value(a, "Best"));
        Assert.Equal("1", Value(a, "Checkouts"));
        Assert.Equal("125,25", Value(a, "Win Avg"));
        Assert.Equal("100 %", Value(a, "Keep"));
        Assert.Equal("–", Value(a, "Break"));

        var b = panels[1];
        Assert.Equal("60,00", Value(b, "Match Avg"));
        Assert.Equal("60,00", Value(b, "First 9"));
        Assert.Equal("–", Value(b, "Win Avg"));
        Assert.Equal("–", Value(b, "Best"));
        Assert.Equal("0", Value(b, "Checkouts"));
    }

    [Fact]
    public void A_figure_without_a_value_is_a_dash_never_zero_or_not_a_number()
    {
        var services = Services();
        var sides = new[] { Side.Human("A").Value!, Side.Human("B").Value! };
        var session = MatchSession.Create(GameRules.FromFirstTo(1).Value!, sides, true, services.Clock, services.Ids).Value!;
        session.Start(0);

        var panels = StatisticsCatalog.Build(session.Snapshot.Legs, sides, StatisticsCatalog.Keys);

        Assert.All(panels, p => Assert.DoesNotContain(p.Lines, l => l.Value.Contains("NaN", StringComparison.Ordinal) || l.Value.Contains('∞')));
        Assert.Equal("–", Value(panels[0], "Match Avg"));
        Assert.Equal("–", Value(panels[0], "Highscore"));
    }

    [Fact]
    public void The_chosen_keys_decide_the_lines_the_catalog_decides_their_order_and_unknown_keys_are_skipped()
    {
        var (session, legs) = Example(Services());

        var panels = StatisticsCatalog.Build(legs, session.Snapshot.Sides, ["average", "nonsense", "tons_180", "average"]);

        Assert.Equal<string>(["180's", "Match Avg"], [.. panels[0].Lines.Select(l => l.Label)]);
        Assert.Empty(StatisticsCatalog.Build(legs, session.Snapshot.Sides, []).SelectMany(p => p.Lines));
    }

    [Fact]
    public void A_panel_divides_its_figures_into_totals_and_averages_in_the_order_of_the_catalog()
    {
        var (session, legs) = Example(Services());

        var panel = StatisticsCatalog.Build(legs, session.Snapshot.Sides, StatisticsCatalog.Keys, setsWon: null)[0];

        Assert.Equal<string>(
            ["legs_won", "tons", "tons_100", "tons_140", "tons_180", "high_visit", "high_finish", "best_leg", "worst_leg", "checkouts"],
            [.. panel.Totals.Select(l => l.Key)]);
        Assert.Equal<string>(
            ["darts_per_won_leg", "average", "leg_average", "first_9", "points_per_dart", "winning_average", "keep_percent", "break_percent"],
            [.. panel.Averages.Select(l => l.Key)]);
        Assert.Equal(panel.Lines.Count, panel.Totals.Count + panel.Averages.Count);
        Assert.True(panel.HasTotals);
        Assert.True(panel.HasAverages);
    }

    [Fact]
    public void A_block_without_figures_is_empty()
    {
        var (session, legs) = Example(Services());

        var onlyTotals = StatisticsCatalog.Build(legs, session.Snapshot.Sides, ["tons"])[0];
        var onlyAverages = StatisticsCatalog.Build(legs, session.Snapshot.Sides, ["average"])[0];

        Assert.True(onlyTotals.HasTotals);
        Assert.False(onlyTotals.HasAverages);
        Assert.False(onlyAverages.HasTotals);
        Assert.True(onlyAverages.HasAverages);
    }

    [Fact]
    public void The_summary_lists_the_totals_first_and_marks_where_each_block_starts()
    {
        var (session, _) = Example(Services());

        var rows = MatchSummaryBuilder.Build(session.Snapshot).Stats;

        var firstAverage = rows.ToList().FindIndex(r => r.Group == StatisticGroup.Averages);
        Assert.True(firstAverage > 0);
        Assert.All(rows.Take(firstAverage), r => Assert.Equal(StatisticGroup.Totals, r.Group));
        Assert.All(rows.Skip(firstAverage), r => Assert.Equal(StatisticGroup.Averages, r.Group));
        Assert.Equal([0, firstAverage], [.. rows.Select((r, i) => (r, i)).Where(x => x.r.IsGroupStart).Select(x => x.i)]);
        Assert.True(rows[0].IsTotalsStart);
        Assert.True(rows[firstAverage].IsAveragesStart);
    }

    [Fact]
    public void The_figures_come_in_the_order_of_the_panel_totals_before_averages()
    {
        Assert.Equal<string>(
            ["sets_won", "legs_won", "tons", "tons_100", "tons_140", "tons_180", "high_visit", "high_finish", "best_leg", "worst_leg",
                "darts_per_won_leg", "average", "leg_average", "first_9", "points_per_dart", "checkouts", "winning_average", "keep_percent", "break_percent"],
            StatisticsCatalog.Keys);
    }

    [Fact]
    public void The_sets_are_only_shown_when_the_match_is_played_with_sets()
    {
        var services = Services();
        var (plain, plainLegs) = Example(services);
        Assert.DoesNotContain(StatisticsCatalog.Build(plainLegs, plain.Snapshot.Sides, StatisticsCatalog.Keys, plain.Snapshot.Result.Sets)[0].Lines, l => l.Label == "Sets");

        var (session, legs) = Example(services, setsToWin: 2);
        var panels = StatisticsCatalog.Build(legs, session.Snapshot.Sides, StatisticsCatalog.Keys, session.Snapshot.Result.Sets);

        Assert.Equal("1", Value(panels[0], "Sets"));
        Assert.Equal("0", Value(panels[1], "Sets"));
        Assert.Equal(StatisticsCatalog.Keys.Count, panels[0].Lines.Count);
        Assert.Equal("Sets", panels[0].Lines[0].Label);
        Assert.DoesNotContain(StatisticsCatalog.Build(legs, session.Snapshot.Sides, ["sets_won", "average"]).SelectMany(p => p.Lines), l => l.Label == "Sets");
    }

    [Fact]
    public void The_leg_average_is_that_of_the_last_leg_and_the_match_average_that_of_all_legs()
    {
        var (session, _) = Example(Services(), legsToWin: 2);
        session.EnterScore(60);
        session.EnterScore(60);
        session.EnterScore(60);
        var snapshot = session.Snapshot;

        var panels = StatisticsCatalog.Build(snapshot.Legs, snapshot.Sides, ["average", "leg_average"]);

        Assert.Equal(2, snapshot.Legs.Count);
        Assert.Equal("Match Avg", panels[0].Lines[0].Label);
        Assert.Equal("Leg Avg", panels[0].Lines[1].Label);
        Assert.NotEqual(Value(panels[0], "Match Avg"), Value(panels[0], "Leg Avg"));
        Assert.Equal("60,00", Value(panels[0], "Leg Avg"));
    }

    [Fact]
    public void Every_figure_of_the_catalog_has_a_german_name_and_a_value()
    {
        var (session, legs) = Example(Services());
        var panels = StatisticsCatalog.Build(legs, session.Snapshot.Sides, StatisticsCatalog.Keys);

        Assert.Equal(StatisticsCatalog.Keys.Count - 1, panels[0].Lines.Count); // without the sets
        Assert.All(panels[0].Lines, l =>
        {
            Assert.DoesNotContain("!", l.Label, StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(l.Value));
        });
        Assert.Equal("Match Avg", StatisticsCatalog.LabelOf("average"));
        Assert.Equal("unknown", StatisticsCatalog.LabelOf("unknown"));
        Assert.Equal(StatisticsCatalog.Keys.Count, StatisticsCatalog.Keys.Distinct().Count());
        Assert.All(StatisticsCatalog.Defaults, k => Assert.Contains(k, StatisticsCatalog.Keys));
    }

    [Fact]
    public void The_text_equals_what_the_calculators_say()
    {
        var (session, legs) = Example(Services());
        var visits = StatisticsCalculator.ForMatch(legs, 2);
        var finish = FinishStatisticsCalculator.ForMatch(legs, 2);

        Assert.Equal(visits[0].ThreeDartAverage!.Value.ToString("0.00", CultureInfo.CurrentCulture), StatisticsCatalog.ValueOf("average", visits[0], finish[0]));
        Assert.Equal(finish[0].HighFinish!.Value.ToString(CultureInfo.CurrentCulture), StatisticsCatalog.ValueOf("high_finish", visits[0], finish[0]));
        _ = session;
    }

    // --- In the match and the window ---

    private MatchViewModel NewMatch(AppServices services, int players = 2)
    {
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var sides = names.Take(players).Select(n => Side.Human(n).Value!).ToArray();
        var session = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 501).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata());
        _disposables.Add(vm);
        return vm;
    }

    [Fact]
    public void The_match_updates_its_panels_after_every_visit()
    {
        var vm = NewMatch(Services());
        vm.Start(0);
        Assert.Equal("–", Value(vm.Panels[0], "Match Avg"));

        vm.InputText = "100";
        vm.Submit();
        vm.InputText = "60";
        vm.Submit();

        Assert.Equal("100,00", Value(vm.Panels[0], "Match Avg"));
        Assert.Equal("60,00", Value(vm.Panels[1], "Match Avg"));
    }

    [Fact]
    public void The_remaining_scores_mark_the_side_to_throw()
    {
        var vm = NewMatch(Services(), 3);
        Assert.DoesNotContain(vm.RemainingCells, c => c.IsToThrow);

        vm.Start(1);
        Assert.Equal<bool>([false, true, false], [.. vm.RemainingCells.Select(c => c.IsToThrow)]);

        vm.InputText = "60";
        vm.Submit();
        Assert.Equal<bool>([false, false, true], [.. vm.RemainingCells.Select(c => c.IsToThrow)]);
        Assert.Equal<string>(["501", "441", "501"], [.. vm.RemainingCells.Select(c => c.Text)]);
    }

    [Fact]
    public void A_finished_match_marks_nobody()
    {
        var services = Services();
        var (session, _) = Example(services);
        var vm = new MatchViewModel(services, session);
        _disposables.Add(vm);

        Assert.DoesNotContain(vm.RemainingCells, c => c.IsToThrow);
        Assert.Equal("125,25", Value(vm.Panels[0], "Match Avg"));
    }

    [Fact]
    public void The_main_view_model_gives_three_places_and_the_chosen_figures_reach_the_match()
    {
        var services = Services();
        var main = new MainViewModel();
        Assert.Equal(3, main.StatisticPanels.Count);
        Assert.All(main.StatisticPanels, p => Assert.Empty(p.Lines));

        var vm = NewMatch(services);
        main.SetMatch(vm);
        vm.Start(0);

        Assert.Equal(3, main.StatisticPanels.Count);
        Assert.Equal("Jane Doe", main.StatisticPanels[0].Name);
        Assert.Equal("John Smith", main.StatisticPanels[1].Name);
        Assert.Equal(StatisticsCatalog.Defaults.Count, main.StatisticPanels[0].Lines.Count);
        Assert.Empty(main.StatisticPanels[2].Lines);

        foreach (var choice in main.StatisticChoices.Where(c => c.Key != "tons_180"))
        {
            choice.IsSelected = false;
        }

        main.StatisticChoices.Single(c => c.Key == "tons_180").IsSelected = true;

        Assert.Equal<string>(["tons_180"], vm.StatisticKeys);
        Assert.Equal<string>(["180's"], [.. main.StatisticPanels[0].Lines.Select(l => l.Label)]);

        main.SetMatch(null);
        Assert.All(main.StatisticPanels, p => Assert.Empty(p.Lines));
    }

    [Fact]
    public void Choosing_figures_is_a_setting_and_is_reported_with_the_keys_in_catalog_order()
    {
        var saved = new List<DisplaySettings>();
        var main = new MainViewModel(new DisplaySettings(StatisticKeys: ["average"]), saved.Add);

        main.StatisticChoices.Single(c => c.Key == "tons").IsSelected = true;
        main.StatisticChoices.Single(c => c.Key == "first_9").IsSelected = true;

        Assert.Equal<string>(["tons", "average", "first_9"], saved[^1].StatisticKeys!);
        Assert.True(main.StatisticChoices.Single(c => c.Key == "average").IsSelected);
        Assert.False(main.StatisticChoices.Single(c => c.Key == "checkouts").IsSelected);
    }

    [Fact]
    public void The_start_figures_come_from_the_saved_display_settings()
    {
        var services = Services();
        services.UpdateSettings(services.Settings with { Display = new DisplaySettings(StatisticKeys: ["checkouts"]) });

        var vm = NewMatch(services);

        Assert.Equal<string>(["checkouts"], vm.StatisticKeys);
        Assert.Equal<string>(["Checkouts"], [.. vm.Panels[0].Lines.Select(l => l.Label)]);
    }
}
