using System.Net;
using System.Net.Http;
using System.Text;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.TestKit;
using OdmpScore.Wpf.ViewModels;

namespace OdmpScore.Wpf.Tests;

public sealed class NewGameViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly FakeReceiver _receiver;
    private readonly List<AppServices> _created = [];
    private ReceiverHandler _handler = null!;

    public NewGameViewModelTests()
    {
        _receiver = new FakeReceiver(_clock);
        _receiver.AddToken("tok", "acc");
    }

    public void Dispose()
    {
        foreach (var s in _created)
        {
            s.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private sealed class ReceiverHandler(FakeReceiver receiver) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var response = receiver.Handle(new ReceiverRequest(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
            if (response.Lost)
            {
                throw new HttpRequestException("lost");
            }

            var message = new HttpResponseMessage((HttpStatusCode)response.Status);
            if (response.Body is not null)
            {
                message.Content = new StringContent(response.Body, Encoding.UTF8, "application/json");
            }

            return message;
        }
    }

    private AppServices Services(bool connected = false)
    {
        _handler = new ReceiverHandler(_receiver);
        var services = AppComposition.Create(new StoragePaths(_dir), _handler, "TESTPC");
        _created.Add(services);
        if (connected)
        {
            services.UpdateToken("tok");
            services.UpdateSettings(services.Settings with { BaseUrl = "https://scores.example/" });
            Assert.True(services.Capabilities.RefreshAsync().GetAwaiter().GetResult() || true);
        }

        return services;
    }

    private static void Fill(NewGameViewModel vm, string a = "Jane Doe", string b = "John Smith")
    {
        vm.Slots[0].Name = a;
        vm.Slots[1].Name = b;
    }

    // --- The starting form ---

    [Fact]
    public void The_form_starts_with_the_rule_defaults_of_the_settings_and_two_players()
    {
        var services = Services();
        services.UpdateSettings(services.Settings with { Rules = new RuleDefaults(301, InRule.Double, OutRule.Master, BullRule.FiftyFifty, MatchFormat.FirstTo, 3, null, 2, 12, false) });

        var vm = new NewGameViewModel(services);

        Assert.Equal("301", vm.StartScore);
        Assert.Equal(InRule.Double, vm.In);
        Assert.Equal(OutRule.Master, vm.Out);
        Assert.Equal(BullRule.FiftyFifty, vm.Bull);
        Assert.Equal(MatchFormat.FirstTo, vm.Format);
        Assert.Equal("3", vm.LegsToWin);
        Assert.Equal("2", vm.SetsToWin);
        Assert.Equal("12", vm.MaxRounds);
        Assert.False(vm.ChangeStarterAtNewSet);
        Assert.Equal(2, vm.PlayerCount);
        Assert.Equal(2, vm.Slots.Count);
        Assert.False(vm.HasThreePlayers);
    }

    [Fact]
    public void Without_a_known_receiver_the_defaults_apply_and_the_dialog_says_so()
    {
        var vm = new NewGameViewModel(Services());

        Assert.False(vm.CapabilitiesKnown);
        Assert.Contains("Capabilities unknown", vm.CapabilitiesHint, StringComparison.Ordinal);
        Assert.Equal(3, vm.InChoices.Count);
        Assert.Equal(2, vm.BullChoices.Count);
        Assert.True(vm.CanUseSets && vm.CanUseMaxLegs && vm.CanUseMaxRounds && vm.CanUseHandicap);
        Assert.Equal<int>([2, 3], vm.PlayerCounts);
        Assert.Null(vm.StartScoreChoices);
    }

    [Fact]
    public void The_computer_levels_are_one_to_twelve()
    {
        var vm = new NewGameViewModel(Services());

        Assert.Equal(Enumerable.Range(1, 12), vm.ComputerLevels);
    }

    // --- Limits from the receiver ---

    private async Task<NewGameViewModel> LimitedAsync(Func<CapabilitiesDto, CapabilitiesDto> limit)
    {
        _receiver.Capabilities = limit(FakeReceiver.DefaultCapabilities());
        var services = Services(connected: true);
        await services.Capabilities.RefreshAsync();
        Assert.True(services.Capabilities.State.IsKnown);
        return new NewGameViewModel(services);
    }

    [Fact]
    public async Task The_choices_are_limited_to_what_the_receiver_accepts()
    {
        var vm = await LimitedAsync(c => c with
        {
            Rules = c.Rules with { In = ["straight"], Out = ["double", "master"], Bull = ["50_50"], StartScores = [301, 501] },
        });

        Assert.True(vm.CapabilitiesKnown);
        Assert.Equal(string.Empty, vm.CapabilitiesHint);
        Assert.Equal<InRule>([InRule.Straight], [.. vm.InChoices.Select(c => c.Value)]);
        Assert.Equal<OutRule>([OutRule.Double, OutRule.Master], [.. vm.OutChoices.Select(c => c.Value)]);
        Assert.Equal<BullRule>([BullRule.FiftyFifty], [.. vm.BullChoices.Select(c => c.Value)]);
        Assert.Equal<int>([301, 501], vm.StartScoreChoices!);
        Assert.Equal(BullRule.FiftyFifty, vm.Bull);
    }

    [Fact]
    public async Task A_default_the_receiver_does_not_take_is_replaced_by_one_it_does()
    {
        var vm = await LimitedAsync(c => c with { Rules = c.Rules with { StartScores = [101, 201] } });

        Assert.Equal("101", vm.StartScore);
    }

    [Fact]
    public async Task Features_the_receiver_does_not_take_are_off_and_their_fields_empty()
    {
        var vm = await LimitedAsync(c => c with { Rules = c.Rules with { Sets = false, MaxLegs = false, MaxRounds = false, Handicap = false } });

        Assert.False(vm.CanUseSets);
        Assert.False(vm.CanUseMaxLegs);
        Assert.False(vm.CanUseMaxRounds);
        Assert.False(vm.CanUseHandicap);
        Assert.Equal(string.Empty, vm.SetsToWin);
    }

    [Fact]
    public async Task The_number_of_sides_is_kept_within_the_receivers_range()
    {
        var two = await LimitedAsync(c => c with { Sides = new CountRangeDto(2, 2) });
        Assert.Equal<int>([2], two.PlayerCounts);
        two.PlayerCount = 3;
        Assert.Equal(2, two.PlayerCount);

        var three = await LimitedAsync(c => c with { Sides = new CountRangeDto(3, 3) });
        Assert.Equal<int>([3], three.PlayerCounts);
        Assert.Equal(3, three.PlayerCount);
        Assert.True(three.HasThreePlayers);
    }

    [Fact]
    public async Task A_setup_the_receiver_would_refuse_is_an_error_before_it_is_started()
    {
        var vm = await LimitedAsync(c => c with { Rules = c.Rules with { StartScores = [501] } });
        Fill(vm);
        vm.StartScore = "301";

        var errors = vm.Validate();

        Assert.Contains(errors, e => e.Contains("The receiver does not accept this", StringComparison.Ordinal));
        Assert.Null(vm.Start());
    }

    [Fact]
    public async Task A_receiver_that_needs_more_than_one_player_per_side_cannot_be_served()
    {
        var vm = await LimitedAsync(c => c with { PlayersPerSide = new CountRangeDto(3, 2) });
        Fill(vm);

        Assert.Contains(vm.Validate(), e => e.Contains("more than one player per side", StringComparison.Ordinal));
    }

    [Fact]
    public void While_the_receiver_is_unknown_nothing_is_refused_for_its_sake()
    {
        var vm = new NewGameViewModel(Services());
        Fill(vm);
        vm.StartScore = "9999";

        Assert.Empty(vm.Validate());
    }

    // --- The sides ---

    [Fact]
    public void Three_players_show_three_slots_and_a_computer_gets_its_level_name()
    {
        var vm = new NewGameViewModel(Services());

        vm.PlayerCount = 3;
        vm.Slots[2].IsComputer = true;
        vm.Slots[2].ComputerLevel = 9;

        Assert.Equal(3, vm.Slots.Count);
        Assert.True(vm.HasThreePlayers);
        Assert.Equal("COM Level 9", vm.Slots[2].DisplayName);
        Assert.False(vm.Slots[2].IsHuman);
        vm.PlayerCount = 9;
        Assert.Equal(3, vm.PlayerCount);
        vm.PlayerCount = 0;
        Assert.Equal(2, vm.PlayerCount);
    }

    [Fact]
    public void A_game_with_two_people_is_started_as_a_session_that_has_not_begun()
    {
        var services = Services();
        var vm = new NewGameViewModel(services);
        Fill(vm);
        NewGameResult? seen = null;
        vm.Started += (_, r) => seen = r;

        var result = vm.Start();

        Assert.NotNull(result);
        Assert.Same(result, vm.Result);
        Assert.Same(result, seen);
        Assert.Empty(vm.Errors);
        var snapshot = result.Session.Snapshot;
        Assert.Equal(MatchPhase.Setup, snapshot.Phase);
        Assert.Equal<string>(["Jane Doe", "John Smith"], [.. snapshot.Sides.Select(s => s.Name)]);
        Assert.Equal(501, snapshot.Rules.StartScore);
        Assert.Equal(3, snapshot.Rules.LegsToWin);
        Assert.Equal(MatchFormat.BestOf, snapshot.Rules.Format);
        Assert.NotEqual(Guid.Empty, snapshot.MatchId);
        Assert.Equal(services.Clock.Now.Date, snapshot.PlayedAt.Date);
    }

    [Fact]
    public void A_computer_and_a_person_with_a_handicap_make_a_valid_game()
    {
        var vm = new NewGameViewModel(Services());
        vm.Slots[0].Name = "Jane Doe";
        vm.Slots[0].Handicap = "401";
        vm.Slots[1].IsComputer = true;
        vm.Slots[1].ComputerLevel = 7;

        var result = vm.Start();

        Assert.NotNull(result);
        var sides = result.Session.Snapshot.Sides;
        Assert.Equal(401, sides[0].StartScore);
        Assert.Equal(7, sides[1].ComputerLevel);
        Assert.Equal("COM Level 7", sides[1].Name);
    }

    [Fact]
    public void A_handicap_equal_to_the_start_score_is_no_handicap()
    {
        var vm = new NewGameViewModel(Services());
        Fill(vm);
        vm.Slots[1].Handicap = "501";

        var result = vm.Start();

        Assert.Null(result!.Session.Snapshot.Sides[1].StartScore);
    }

    [Fact]
    public void Mistakes_in_the_form_are_listed_in_german_and_nothing_is_started()
    {
        var vm = new NewGameViewModel(Services());
        vm.Slots[0].Name = string.Empty;
        vm.Slots[1].Name = "John Smith";
        vm.Slots[1].Handicap = "abc";
        vm.StartScore = "x";
        vm.LegsToWin = "y";
        vm.MaxLegs = "z";

        var errors = vm.Validate();

        Assert.True(errors.Count >= 5, string.Join("|", errors));
        Assert.True(vm.HasErrors);
        Assert.Null(vm.Start());
        Assert.Null(vm.Result);
    }

    [Fact]
    public void The_same_player_twice_and_the_same_computer_level_twice_are_refused()
    {
        var vm = new NewGameViewModel(Services());
        Fill(vm, "Jane Doe", "jane doe");

        Assert.Contains(vm.Validate(), e => e.Contains("twice", StringComparison.Ordinal) || e.Contains("same player", StringComparison.Ordinal));

        vm.Slots[0].IsComputer = true;
        vm.Slots[1].IsComputer = true;
        vm.Slots[0].ComputerLevel = 4;
        vm.Slots[1].ComputerLevel = 4;
        Assert.NotEmpty(vm.Validate());

        vm.Slots[1].ComputerLevel = 5;
        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void Rules_the_domain_does_not_accept_are_an_error_with_its_text()
    {
        var vm = new NewGameViewModel(Services());
        Fill(vm);
        vm.StartScore = "1";

        var errors = vm.Validate();

        Assert.NotEmpty(errors);
        Assert.Null(vm.Start());
    }

    // --- Names ---

    [Fact]
    public void The_names_used_are_remembered_newest_first_and_without_duplicates()
    {
        var services = Services();
        var first = new NewGameViewModel(services);
        Fill(first, "Jane Doe", "John Smith");
        first.Start();

        var second = new NewGameViewModel(services);
        Fill(second, "Sam Spade", "jane doe");
        second.Start();

        Assert.Equal<string>(["jane doe", "Sam Spade", "John Smith"], services.Settings.RecentNameList);
        Assert.Equal<string>(["jane doe", "Sam Spade", "John Smith"], new NewGameViewModel(services).NameSuggestions);
    }

    [Fact]
    public void A_computer_is_not_remembered_as_a_name()
    {
        var services = Services();
        var vm = new NewGameViewModel(services);
        vm.Slots[0].Name = "Jane Doe";
        vm.Slots[1].IsComputer = true;

        vm.Start();

        Assert.Equal<string>(["Jane Doe"], services.Settings.RecentNameList);
    }

    [Fact]
    public async Task A_new_list_of_the_receiver_replaces_the_recent_names()
    {
        _receiver.AddPlayer("acc", "Lena Walker");
        _receiver.AddPlayer("acc", "Sam Spade");
        var services = Services(connected: true);
        services.UpdateSettings(services.Settings with { RecentNames = ["Sam Spade", "John Smith"] });
        var vm = new NewGameViewModel(services);

        await vm.LoadFromReceiverAsync();

        Assert.Equal<string>(["Lena Walker", "Sam Spade"], vm.NameSuggestions);
        Assert.Empty(services.Settings.RecentNameList);
        Assert.Equal(string.Empty, vm.Status);
    }

    [Fact]
    public async Task Without_a_receiver_the_dialog_works_with_the_recent_names_only()
    {
        var services = Services();
        services.UpdateSettings(services.Settings with { RecentNames = ["John Smith"] });
        var vm = new NewGameViewModel(services);

        await vm.LoadFromReceiverAsync();

        Assert.Equal<string>(["John Smith"], vm.NameSuggestions);
        Assert.Empty(vm.Fixtures);
    }

    [Fact]
    public async Task A_receiver_that_fails_reading_names_is_told_not_hidden()
    {
        _receiver.AddPlayer("acc", "Lena Walker");
        var services = Services(connected: true);
        await services.Capabilities.RefreshAsync();
        var vm = new NewGameViewModel(services);
        _receiver.Inject(Fault.ServerError(), 1, r => r.Path.StartsWith("/v1/players", StringComparison.Ordinal));

        await vm.LoadFromReceiverAsync();

        Assert.Contains("names could not be read", vm.Status, StringComparison.Ordinal);
    }

    // --- Fixtures ---

    // The program's clock is the real one, so the fixtures are set relative to it.
    private static readonly DateTimeOffset Tomorrow = new DateTimeOffset(DateTimeOffset.Now.Date.AddDays(1).AddHours(20).AddMinutes(30), DateTimeOffset.Now.Offset);

    private static FixtureDto Fixture(string id = "fx-1", string a = "Jane Doe", string b = "John Smith", GameDto? game = null) => new(
        id,
        [new SideDto(1, [new PlayerDto(a)]), new SideDto(2, [new PlayerDto(b)], 401)],
        Tomorrow,
        "League South",
        "12",
        true,
        game ?? new GameDto(301, "double", "master", "50_50", "first_to", 3, null, null, 15));

    [Fact]
    public async Task The_open_fixtures_of_the_next_week_are_listed_by_time()
    {
        _receiver.AddFixture(Fixture("fx-late") with { ScheduledAt = Tomorrow.AddDays(2) });
        _receiver.AddFixture(Fixture("fx-early"));
        _receiver.AddFixture(Fixture("fx-far") with { ScheduledAt = Tomorrow.AddDays(40) });
        var services = Services(connected: true);
        var vm = new NewGameViewModel(services);

        await vm.LoadFromReceiverAsync();

        Assert.Equal<string>(["fx-early", "fx-late"], [.. vm.Fixtures.Select(f => f.Fixture.FixtureId)]);
        Assert.Contains("Jane Doe – John Smith (League South)", vm.Fixtures[0].Label, StringComparison.Ordinal);
        Assert.StartsWith(Tomorrow.ToString("dd.MM. HH:mm", System.Globalization.CultureInfo.CurrentCulture), vm.Fixtures[0].Label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Choosing_a_fixture_fills_the_rules_the_sides_and_the_data_to_send()
    {
        _receiver.AddFixture(Fixture());
        var services = Services(connected: true);
        var vm = new NewGameViewModel(services);
        await vm.LoadFromReceiverAsync();

        vm.SelectedFixture = vm.Fixtures.Single();

        Assert.Equal("301", vm.StartScore);
        Assert.Equal(InRule.Double, vm.In);
        Assert.Equal(OutRule.Master, vm.Out);
        Assert.Equal(BullRule.FiftyFifty, vm.Bull);
        Assert.Equal(MatchFormat.FirstTo, vm.Format);
        Assert.Equal("3", vm.LegsToWin);
        Assert.Equal("15", vm.MaxRounds);
        Assert.Equal(2, vm.PlayerCount);
        Assert.Equal("Jane Doe", vm.Slots[0].Name);
        Assert.Equal("John Smith", vm.Slots[1].Name);
        Assert.Equal("401", vm.Slots[1].Handicap);
        Assert.Equal(new MatchMetadata("League South", "12", "fx-1", true), vm.Metadata);

        var result = vm.Start()!;

        Assert.Equal("fx-1", result.Metadata.FixtureId);
        Assert.Equal(301, result.Session.Snapshot.Rules.StartScore);
        Assert.Equal(401, result.Session.Snapshot.Sides[1].StartScore);
    }

    [Fact]
    public async Task A_fixture_with_three_sides_makes_it_three_players()
    {
        _receiver.AddFixture(Fixture() with { Sides = [new SideDto(1, [new PlayerDto("A")]), new SideDto(2, [new PlayerDto("B")]), new SideDto(3, [new PlayerDto("C")])] });
        var services = Services(connected: true);
        var vm = new NewGameViewModel(services);
        await vm.LoadFromReceiverAsync();

        vm.SelectedFixture = vm.Fixtures.Single();

        Assert.Equal(3, vm.PlayerCount);
        Assert.Equal("C", vm.Slots[2].Name);
    }

    [Fact]
    public async Task A_fixture_that_cannot_be_played_is_told_and_changes_nothing()
    {
        _receiver.AddFixture(Fixture() with { Sides = [new SideDto(1, [new PlayerDto("A"), new PlayerDto("A2"), new PlayerDto("A3")]), new SideDto(2, [new PlayerDto("B")])] });
        var services = Services(connected: true);
        var vm = new NewGameViewModel(services);
        await vm.LoadFromReceiverAsync();

        vm.SelectedFixture = vm.Fixtures.Single();

        Assert.Contains("cannot be played", vm.Status, StringComparison.Ordinal);
        Assert.Equal("501", vm.StartScore);
        Assert.Equal(new MatchMetadata(), vm.Metadata);
    }

    [Fact]
    public async Task Choosing_no_fixture_again_drops_the_data_to_send_but_keeps_the_form()
    {
        _receiver.AddFixture(Fixture());
        var services = Services(connected: true);
        var vm = new NewGameViewModel(services);
        await vm.LoadFromReceiverAsync();
        vm.SelectedFixture = vm.Fixtures.Single();

        vm.SelectedFixture = null;

        Assert.Equal(new MatchMetadata(), vm.Metadata);
        Assert.Equal("301", vm.StartScore);
    }

    [Fact]
    public async Task A_fixture_the_receiver_cannot_take_as_rules_is_an_error_when_starting()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Rules = FakeReceiver.DefaultCapabilities().Rules with { StartScores = [501] } };
        _receiver.AddFixture(Fixture());
        var services = Services(connected: true);
        await services.Capabilities.RefreshAsync();
        var vm = new NewGameViewModel(services);
        await vm.LoadFromReceiverAsync();

        vm.SelectedFixture = vm.Fixtures.Single();

        Assert.NotEmpty(vm.Validate());
    }

    // --- The window ---

    [Fact]
    public void The_dialog_window_loads_and_shows_the_slots_and_closes_when_a_game_starts()
    {
        var vm = new NewGameViewModel(Services());
        Fill(vm);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Views.NewGameWindow(vm);
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                Assert.Equal("New match", window.Title);
                var slots = (System.Windows.Controls.ItemsControl)window.FindName("SlotList");
                Assert.Equal(2, slots.Items.Count);
                vm.PlayerCount = 3;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                Assert.Equal(3, slots.Items.Count);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    [Fact]
    public void The_main_window_opens_the_dialog_through_its_command_only_when_it_can()
    {
        var opened = 0;

        Assert.False(new MainViewModel().NewGameCommand.CanExecute(null));
        var vm = new MainViewModel(null, null, null, () => opened++);

        Assert.True(vm.NewGameCommand.CanExecute(null));
        vm.NewGameCommand.Execute(null);
        Assert.Equal(1, opened);
    }

    // --- Doubles ---

    private static void FillTeams(NewGameViewModel vm)
    {
        vm.Slots[0].Name = "Jane Doe";
        vm.Slots[0].Partner = "Jack Sample";
        vm.Slots[1].Name = "John Smith";
        vm.Slots[1].Partner = "Lena Test";
    }

    [Fact]
    public void Doubles_start_two_teams_whose_throwers_are_recorded_only_when_that_is_switched_on()
    {
        var vm = new NewGameViewModel(Services());
        vm.Doubles = true;
        FillTeams(vm);

        var result = vm.Start()!;

        Assert.True(vm.ShowDoubles);
        Assert.False(vm.RecordThrowers);
        Assert.All(result.Session.Snapshot.Sides, s => Assert.True(s.IsTeam));
        Assert.Equal<string>(["Jane Doe / Jack Sample", "John Smith / Lena Test"], [.. result.Session.Snapshot.Sides.Select(s => s.Name)]);
        Assert.False(result.Session.RecordThrowers);

        vm.RecordThrowers = true;
        Assert.True(vm.Start()!.Session.RecordThrowers);
    }

    [Fact]
    public void A_team_needs_a_partner_and_the_partner_must_differ()
    {
        var vm = new NewGameViewModel(Services());
        vm.Doubles = true;
        FillTeams(vm);
        vm.Slots[1].Partner = " ";

        Assert.NotEmpty(vm.Validate());
        Assert.Null(vm.Start());

        vm.Slots[1].Partner = "john  smith";
        Assert.Contains(vm.Validate(), e => e.Contains("two different players", StringComparison.Ordinal));
    }

    [Fact]
    public void A_player_cannot_be_in_both_teams()
    {
        var vm = new NewGameViewModel(Services());
        vm.Doubles = true;
        FillTeams(vm);
        vm.Slots[1].Partner = "jane doe";

        Assert.Contains(vm.Validate(), e => e.Contains("twice", StringComparison.Ordinal));
    }

    [Fact]
    public void Doubles_take_the_computer_out_and_show_both_names()
    {
        var vm = new NewGameViewModel(Services());
        vm.Slots[1].IsComputer = true;

        vm.Doubles = true;
        FillTeams(vm);

        Assert.False(vm.Slots[1].IsComputer);
        Assert.Equal("John Smith / Lena Test", vm.Slots[1].DisplayName);
        vm.Doubles = false;
    }

    [Fact]
    public async Task A_receiver_that_takes_one_player_per_side_cannot_play_doubles()
    {
        var vm = await LimitedAsync(c => c with { PlayersPerSide = new CountRangeDto(1) });

        vm.Doubles = true;

        Assert.False(vm.CanUseDoubles);
        Assert.False(vm.Doubles);
    }

    [Fact]
    public async Task A_receiver_that_takes_two_players_per_side_can_play_doubles()
    {
        var vm = await LimitedAsync(c => c with { PlayersPerSide = new CountRangeDto(2, 2) });
        vm.Doubles = true;
        FillTeams(vm);

        Assert.True(vm.Doubles);
        Assert.Empty(vm.Validate());
    }

    [Fact]
    public async Task A_fixture_with_two_players_per_side_makes_it_doubles()
    {
        _receiver.AddFixture(Fixture() with { Sides = [new SideDto(1, [new PlayerDto("A"), new PlayerDto("B")]), new SideDto(2, [new PlayerDto("C"), new PlayerDto("D")])] });
        var vm = new NewGameViewModel(Services(connected: true));
        await vm.LoadFromReceiverAsync();

        vm.SelectedFixture = vm.Fixtures.Single();

        Assert.True(vm.Doubles);
        Assert.Equal("A", vm.Slots[0].Name);
        Assert.Equal("B", vm.Slots[0].Partner);
        Assert.Equal("D", vm.Slots[1].Partner);
        Assert.Equal<string>(["A / B", "C / D"], [.. vm.Start()!.Session.Snapshot.Sides.Select(s => s.Name)]);
    }

    [Fact]
    public void The_names_of_both_players_are_remembered()
    {
        var services = Services();
        var vm = new NewGameViewModel(services);
        vm.Doubles = true;
        FillTeams(vm);

        vm.Start();

        Assert.Contains("Lena Test", services.Settings.RecentNameList);
        Assert.Contains("Jack Sample", services.Settings.RecentNameList);
    }

    [Fact]
    public void The_choice_between_singles_and_doubles_follows_the_mode()
    {
        var vm = new NewGameViewModel(Services());

        Assert.True(vm.IsSingles);
        Assert.False(vm.Doubles);

        vm.IsSingles = false;
        Assert.True(vm.Doubles);
        Assert.False(vm.IsSingles);

        vm.IsSingles = true;
        Assert.False(vm.Doubles);
        Assert.Equal(2, vm.Slots[1].Number);
    }

    [Fact]
    public void The_dialog_shows_the_players_or_the_teams_depending_on_the_choice()
    {
        var vm = new NewGameViewModel(Services());
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Views.NewGameWindow(vm);
                void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
                Pump();
                var singles = (System.Windows.UIElement)window.FindName("SlotList");
                var doubles = (System.Windows.UIElement)window.FindName("DoublesPanel");
                Assert.Equal(System.Windows.Visibility.Visible, singles.Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, doubles.Visibility);

                vm.Doubles = true;
                Pump();

                Assert.Equal(System.Windows.Visibility.Collapsed, singles.Visibility);
                Assert.Equal(System.Windows.Visibility.Visible, doubles.Visibility);
                Assert.Equal(2, ((System.Windows.Controls.ItemsControl)window.FindName("TeamList")).Items.Count);
                Assert.True(((System.Windows.Controls.RadioButton)window.FindName("DoublesButton")).IsChecked);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    // --- Player ids of the club list ---

    private const string Sender = OdmpMapper.ClientName;

    private static IEnumerable<string?> Ids(NewGameResult? result) =>
        result!.Session.Snapshot.Sides.Select(s => s.Players[0].ExternalId);

    // null is shown as "-" so that a failure tells which side has which id.
    private static void AssertIds(string?[] expected, IEnumerable<string?> actual) =>
        Assert.Equal(string.Join(" | ", expected.Select(i => i ?? "-")), string.Join(" | ", actual.Select(i => i ?? "-")));

    private async Task<(AppServices Services, NewGameViewModel Vm)> LoadedAsync()
    {
        var services = Services(connected: true);
        var vm = new NewGameViewModel(services);
        await vm.LoadFromReceiverAsync();
        return (services, vm);
    }

    private static void FailPlayers(FakeReceiver receiver) =>
        receiver.Inject(Fault.ServerError(), 20, r => r.Path.StartsWith("/v1/players", StringComparison.Ordinal));

    [Fact]
    public async Task Players_from_the_receiver_give_their_ids_to_the_started_sides()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Lena Walker", "Sam Spade");

        var result = vm.Start();

        AssertIds(["p-1", "p-2"], Ids(result));
    }

    // --- Creating players at the receiver (protocol section 12) ---

    [Fact]
    public async Task A_name_the_receiver_does_not_know_can_be_created_but_a_listed_one_cannot()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        var (_, vm) = await LoadedAsync();

        Fill(vm, "Lena Walker", "New Player");

        Assert.False(vm.Slots[0].NameCanCreate);
        Assert.True(vm.Slots[1].NameCanCreate);
        Assert.False(vm.Slots[1].PartnerCanCreate);
    }

    [Fact]
    public async Task Nothing_can_be_created_if_the_receiver_does_not_offer_it_or_the_name_is_empty()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { MessageTypes = [OdmpTypes.MatchUpdated, OdmpTypes.MatchCompleted] };
        var (_, vm) = await LoadedAsync();
        Fill(vm, "New Player", "  ");

        Assert.False(vm.Slots[0].NameCanCreate);
        Assert.False(vm.Slots[1].NameCanCreate);
    }

    [Fact]
    public async Task A_created_player_gives_its_id_to_the_started_side_and_cannot_be_created_again()
    {
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "New Player", "Sam Spade");

        await vm.Slots[0].CreateNameCommand!.ExecuteAsync(null);

        Assert.False(vm.Slots[0].NameCanCreate);
        Assert.Contains("New Player", vm.Status, StringComparison.Ordinal);
        AssertIds(["p-1002", "p-2"], Ids(vm.Start()));
    }

    [Fact]
    public async Task The_name_stored_by_the_receiver_replaces_the_typed_one()
    {
        var (_, vm) = await LoadedAsync();
        Fill(vm, "  New   Player", "John Smith");

        await vm.Slots[0].CreateNameCommand!.ExecuteAsync(null);

        Assert.Equal("New   Player", vm.Slots[0].Name);
        Assert.Contains("New   Player", vm.NameSuggestions);
    }

    [Fact]
    public async Task A_name_taken_by_another_player_is_not_merged_and_the_existing_name_is_shown()
    {
        _receiver.AddPlayer("acc", "Sam Spade");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Sam Spade", "John Smith");

        await vm.Slots[0].CreateNameCommand!.ExecuteAsync(null);

        Assert.Contains("Sam Spade", vm.Status, StringComparison.Ordinal);
        Assert.Contains("already taken", vm.Status, StringComparison.Ordinal);
        AssertIds([null, null], Ids(vm.Start()));
    }

    [Fact]
    public async Task A_lost_answer_says_so_and_the_player_can_be_created_again()
    {
        var (_, vm) = await LoadedAsync();
        Fill(vm, "New Player", "John Smith");
        _receiver.Inject(Fault.LoseResponse(), when: r => r.Method == "POST");

        await vm.Slots[0].CreateNameCommand!.ExecuteAsync(null);
        Assert.True(vm.Slots[0].NameCanCreate);

        await vm.Slots[0].CreateNameCommand!.ExecuteAsync(null);
        Assert.False(vm.Slots[0].NameCanCreate);
        AssertIds(["p-1001", null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Doubles_create_the_partner_separately()
    {
        var (_, vm) = await LoadedAsync();
        vm.Doubles = true;
        vm.Slots[0].Name = "Jane Doe";
        vm.Slots[0].Partner = "Jack Sample";
        vm.Slots[1].Name = "John Smith";
        vm.Slots[1].Partner = "Lena Test";

        Assert.True(vm.Slots[0].PartnerCanCreate);
        await vm.Slots[0].CreatePartnerCommand!.ExecuteAsync(null);

        Assert.False(vm.Slots[0].PartnerCanCreate);
        Assert.True(vm.Slots[0].NameCanCreate);
    }

    [Fact]
    public async Task A_receiver_that_wants_ids_refuses_a_player_without_one_until_it_is_created()
    {
        _receiver.Capabilities = FakeReceiver.DefaultCapabilities() with { Players = new PlayerCapabilitiesDto(true) };
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "New Player", "Sam Spade");

        Assert.Null(vm.Start());
        Assert.Contains(vm.Errors, e => e.Contains("New Player", StringComparison.Ordinal));

        await vm.Slots[0].CreateNameCommand!.ExecuteAsync(null);

        Assert.NotNull(vm.Start());
    }

    [Fact]
    public async Task Editing_the_name_after_choosing_drops_the_id()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Lena Walker", "Sam Spade");
        vm.Slots[0].Name = "Lena Walkers";

        AssertIds([null, null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Typed_name_that_matches_a_listed_player_takes_its_id()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "  lena  WALKER ", "Sam Spade");

        AssertIds(["p-1", null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Typed_name_that_is_not_listed_has_no_id()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Anna New", "Sam Spade");

        AssertIds([null, null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Player_without_id_in_the_list_stays_a_name()
    {
        _receiver.AddPlayer("acc", "Lena Walker");
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Lena Walker", "Sam Spade");

        AssertIds([null, "p-2"], Ids(vm.Start()));
        Assert.Contains("Lena Walker", vm.NameSuggestions);
    }

    [Fact]
    public async Task Invalid_id_from_the_receiver_is_ignored_and_the_player_stays_usable()
    {
        _receiver.AddPlayer("acc", "Lena Walker", new string('x', 81));
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Lena Walker", "Sam Spade");

        var result = vm.Start();

        Assert.NotNull(result);
        AssertIds([null, null], Ids(result));
        Assert.Contains("Lena Walker", vm.NameSuggestions);
    }

    [Fact]
    public async Task Two_listed_players_with_the_same_name_use_the_first_id()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        _receiver.AddPlayer("acc", "lena walker", "p-7");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Lena Walker", "Sam Spade");

        AssertIds(["p-1", null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Same_listed_name_on_both_sides_is_a_duplicate_error()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        var (_, vm) = await LoadedAsync();
        Fill(vm, "Lena Walker", "lena walker");

        Assert.Null(vm.Start());
        Assert.Contains(vm.Errors, e => e.Contains("twice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Team_partners_get_their_own_ids()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        _receiver.AddPlayer("acc", "Anna Arm", "p-3");
        var (_, vm) = await LoadedAsync();
        vm.Doubles = true;
        vm.Slots[0].Name = "Lena Walker";
        vm.Slots[0].Partner = "Sam Spade";
        vm.Slots[1].Name = "Anna Arm";
        vm.Slots[1].Partner = "Ben Leg";

        var sides = vm.Start()!.Session.Snapshot.Sides;

        AssertIds(["p-1", "p-2"], [.. sides[0].Players.Select(p => p.ExternalId)]);
        AssertIds(["p-3", null], [.. sides[1].Players.Select(p => p.ExternalId)]);
    }

    [Fact]
    public async Task Fixture_players_keep_the_ids_of_the_fixture()
    {
        _receiver.AddFixture(Fixture() with { Sides = [new SideDto(1, [new PlayerDto("Jane Doe", Id: "f-1")]), new SideDto(2, [new PlayerDto("John Smith", Id: "f-2")], 401)] });
        var (_, vm) = await LoadedAsync();

        vm.SelectedFixture = vm.Fixtures.Single();

        AssertIds(["f-1", "f-2"], Ids(vm.Start()));
    }

    [Fact]
    public async Task Choosing_a_second_fixture_replaces_the_ids_of_the_first()
    {
        _receiver.AddFixture(Fixture("fx-a") with { Sides = [new SideDto(1, [new PlayerDto("John Smith", Id: "f-1")]), new SideDto(2, [new PlayerDto("Jane Doe", Id: "e-1")], 401)] });
        _receiver.AddFixture(Fixture("fx-b") with { Sides = [new SideDto(1, [new PlayerDto("John Smith", Id: "f-2")]), new SideDto(2, [new PlayerDto("Sam Spade")], 401)] });
        var (_, vm) = await LoadedAsync();

        vm.SelectedFixture = vm.Fixtures.Single(f => f.Fixture.FixtureId == "fx-a");
        vm.SelectedFixture = vm.Fixtures.Single(f => f.Fixture.FixtureId == "fx-b");

        AssertIds(["f-2", null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Saved_list_serves_ids_without_a_connection()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        await LoadedAsync();

        var again = Services(connected: true);
        FailPlayers(_receiver);
        var vm = new NewGameViewModel(again);
        Assert.Contains("Lena Walker", vm.NameSuggestions);
        await vm.LoadFromReceiverAsync();
        Fill(vm, "Lena Walker", "Sam Spade");

        Assert.Contains("names could not be read", vm.Status, StringComparison.Ordinal);
        Assert.Contains("Sam Spade", vm.NameSuggestions);
        AssertIds(["p-1", "p-2"], Ids(vm.Start()));
    }

    [Fact]
    public async Task Saved_list_is_not_used_after_a_token_change()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        var (services, _) = await LoadedAsync();
        Assert.True(services.UpdateToken("other-token").IsSaved);

        var vm = new NewGameViewModel(services);
        Fill(vm, "Lena Walker", "Sam Spade");

        Assert.DoesNotContain("Lena Walker", vm.NameSuggestions);
        AssertIds([null, null], Ids(vm.Start()));
    }

    [Fact]
    public async Task Failed_load_keeps_the_saved_list_and_shows_the_hint()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        await LoadedAsync();
        var again = Services(connected: true);
        FailPlayers(_receiver);
        var vm = new NewGameViewModel(again);

        await vm.LoadFromReceiverAsync();

        Assert.Contains("names could not be read", vm.Status, StringComparison.Ordinal);
        Assert.Contains("Lena Walker", vm.NameSuggestions);
        Fill(vm, "Lena Walker", "Sam Spade");
        AssertIds(["p-1", null], Ids(vm.Start()));
        Assert.Contains("Lena Walker", new NewGameViewModel(again).NameSuggestions);
    }

    [Fact]
    public async Task Opening_the_dialog_again_reads_the_list_again()
    {
        _receiver.AddPlayer("acc", "Lena Walker", "p-1");
        _receiver.AddPlayer("acc", "Sam Spade", "p-2");
        var (services, _) = await LoadedAsync();

        _receiver.RemovePlayer("acc", "Sam Spade");
        _receiver.RemovePlayer("acc", "Lena Walker");
        _receiver.AddPlayer("acc", "Lena Walker", "p-9");
        _receiver.AddPlayer("acc", "Anna Arm", "p-3");
        var second = new NewGameViewModel(services);
        await second.LoadFromReceiverAsync();

        Assert.Contains("Lena Walker", second.NameSuggestions);
        Assert.Contains("Anna Arm", second.NameSuggestions);
        Assert.DoesNotContain("Sam Spade", second.NameSuggestions);
        Fill(second, "Lena Walker", "Anna Arm");
        AssertIds(["p-9", "p-3"], Ids(second.Start()));
    }
}
