using OdmpScore.Odmp;
using System.Net;
using System.Net.Http;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class CsvUiTests : IDisposable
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

    private AppServices Services()
    {
        var services = AppComposition.Create(new StoragePaths(_dir), new OfflineHandler(), "TESTPC");
        _disposables.Add(services);
        return services;
    }

    private MatchViewModel Match(
        GameRules? rules = null,
        AppServices? services = null,
        int players = 2,
        bool started = true,
        int starter = 0)
    {
        services ??= Services();
        string[] names = ["Jane Doe", "John Smith", "Sam Spade"];
        var sides = names.Take(players).Select(n => Side.Human(n).Value!).ToArray();
        var session = MatchSession.Create(rules ?? GameRules.FromFirstTo(1, startScore: 101).Value!, sides, true, services.Clock, services.Ids).Value!;
        var vm = new MatchViewModel(services, session, new MatchMetadata(Event: "League"));
        _disposables.Add(vm);
        if (started)
        {
            Assert.True(vm.Start(starter));
        }

        return vm;
    }

    private static bool Enter(MatchViewModel vm, string text)
    {
        vm.InputText = text;
        return vm.Submit();
    }

    [Fact]
    public void Saving_now_writes_the_file_into_the_configured_folder_and_names_it()
    {
        var services = Services();
        var vm = Match(services: services);
        Enter(vm, "60");

        Assert.True(vm.SaveCsv());

        var path = services.Csv.PathFor(vm.Session.Snapshot);
        Assert.True(File.Exists(path));
        Assert.Contains(path, vm.Hint, StringComparison.Ordinal);
        Assert.False(vm.HintIsWarning);
    }

    [Fact]
    public void Saving_before_the_start_does_nothing_and_says_so()
    {
        var vm = Match(started: false);

        Assert.False(vm.SaveCsvCommand.CanExecute(null));
        Assert.False(vm.SaveCsv());
        Assert.NotEmpty(vm.Hint);
    }

    [Fact]
    public void A_folder_that_cannot_be_written_gives_a_warning_and_the_match_goes_on()
    {
        var services = Services();
        var blocker = Path.Combine(_dir, "blocked");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(blocker, "x");
        Assert.True(services.UpdateSettings(services.Settings with { Csv = new CsvSettings(false, Path.Combine(blocker, "sub")) }).IsSaved);
        var vm = Match(services: services);
        Enter(vm, "60");

        Assert.False(vm.SaveCsv());

        Assert.True(vm.HintIsWarning);
        Assert.True(Enter(vm, "45"));
    }

    [Fact]
    public void The_export_shortcut_saves_the_file()
    {
        var services = Services();
        var vm = Match(services: services);
        Enter(vm, "60");
        var main = new MainViewModel();
        main.SetMatch(vm);
        var dispatcher = new OdmpScore.Wpf.Input.ShortcutDispatcher(main, DefaultShortcuts.Create);

        Assert.True(dispatcher.Execute(new ShortcutKey("E", Ctrl: true)));

        Assert.True(File.Exists(services.Csv.PathFor(vm.Session.Snapshot)));
    }

    // --- Send match from CSV ---

    private static string WriteCsv(AppServices services, MatchViewModel vm)
    {
        Assert.True(vm.SaveCsv());
        return services.Csv.PathFor(vm.Session.Snapshot);
    }

    [Fact]
    public void A_saved_file_is_queued_for_sending_and_the_operator_is_told_the_players()
    {
        var services = Services();
        var vm = Match(services: services);
        Enter(vm, "60");
        var path = WriteCsv(services, vm);
        var id = vm.Session.Snapshot.MatchId;
        vm.Discard();
        var main = new MainViewModel { PickCsvFile = () => path, SendCsvFile = services.SendCsv };
        var messages = new List<string>();
        main.ShowMessage = messages.Add;

        Assert.True(main.SendCsv());

        Assert.Contains("Jane Doe", Assert.Single(messages), StringComparison.Ordinal);
        Assert.Contains(services.Outbox.Items, i => i.MatchId == id.ToString("D"));
    }

    [Fact]
    public void A_file_that_is_not_a_game_is_refused_with_a_german_sentence_and_nothing_is_queued()
    {
        var services = Services();
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "kaputt.csv");
        File.WriteAllText(path, "this is not a match");
        var main = new MainViewModel { PickCsvFile = () => path, SendCsvFile = services.SendCsv };
        var messages = new List<string>();
        main.ShowMessage = messages.Add;

        Assert.False(main.SendCsv());

        Assert.Contains("cannot be sent", Assert.Single(messages), StringComparison.Ordinal);
        Assert.Empty(services.Outbox.Items);
    }

    [Fact]
    public void A_missing_file_and_a_cancelled_dialog_are_handled()
    {
        var services = Services();
        var main = new MainViewModel { PickCsvFile = () => Path.Combine(_dir, "gibtsnicht.csv"), SendCsvFile = services.SendCsv };
        var messages = new List<string>();
        main.ShowMessage = messages.Add;

        Assert.False(main.SendCsv());
        main.PickCsvFile = () => null;
        Assert.False(main.SendCsv());

        Assert.Single(messages);
        Assert.Contains("read", messages[0], StringComparison.Ordinal);
    }

    [Fact]
    public void The_match_that_is_on_the_screen_is_not_sent_a_second_time_from_its_file()
    {
        var services = Services();
        var vm = Match(services: services);
        Enter(vm, "60");
        var path = WriteCsv(services, vm);
        var main = new MainViewModel { PickCsvFile = () => path, SendCsvFile = services.SendCsv };
        main.SetMatch(vm);
        var messages = new List<string>();
        main.ShowMessage = messages.Add;

        Assert.False(main.SendCsv());

        Assert.Contains("running right now", Assert.Single(messages), StringComparison.Ordinal);
    }
}
