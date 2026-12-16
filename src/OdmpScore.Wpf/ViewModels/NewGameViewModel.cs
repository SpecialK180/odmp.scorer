using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>A new match that is set up and not started: the session (the starter is chosen next) and the data to send along.</summary>
public sealed record NewGameResult(MatchSession Session, MatchMetadata Metadata);

/// <summary>A fixture of the receiver as an entry of a list.</summary>
public sealed record FixtureChoice(FixtureDto Fixture, string Label);

/// <summary>One of the two or three sides of a new game: a person (by name) or the computer (by level).</summary>
public sealed class PlayerSlotViewModel : ObservableObject
{
    private bool _isComputer;
    private string _name = string.Empty;
    private string _partner = string.Empty;
    private int _level = 5;
    private string _handicap = string.Empty;
    private bool _isDoubles;
    private bool _nameCanCreate;
    private bool _partnerCanCreate;

    public PlayerSlotViewModel(int index) => Index = index;

    /// <summary>The number of the side as shown, from 1.</summary>
    public int Number => Index + 1;

    /// <summary>The place of the side, from 0.</summary>
    public int Index { get; }

    public bool IsComputer
    {
        get => _isComputer;
        set
        {
            if (SetProperty(ref _isComputer, value))
            {
                OnPropertyChanged(nameof(IsHuman));
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    /// <summary>The opposite of <see cref="IsComputer"/> (for enabling the name field).</summary>
    public bool IsHuman => !_isComputer;

    /// <summary>The name of a person; ignored for the computer.</summary>
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    /// <summary>The name can be created at the receiver: it offers that and does not know the name.</summary>
    public bool NameCanCreate
    {
        get => _nameCanCreate;
        internal set => SetProperty(ref _nameCanCreate, value);
    }

    /// <summary>The same for the partner of a doubles team.</summary>
    public bool PartnerCanCreate
    {
        get => _partnerCanCreate;
        internal set => SetProperty(ref _partnerCanCreate, value);
    }

    /// <summary>Creates <see cref="Name"/> at the receiver.</summary>
    public IAsyncRelayCommand? CreateNameCommand { get; internal set; }

    /// <summary>Creates <see cref="Partner"/> at the receiver.</summary>
    public IAsyncRelayCommand? CreatePartnerCommand { get; internal set; }

    /// <summary>The second player of a doubles team; ignored when the match is not played as doubles.</summary>
    public string Partner
    {
        get => _partner;
        set => SetProperty(ref _partner, value);
    }

    /// <summary>The match is played as doubles: this side is a team of <see cref="Name"/> and <see cref="Partner"/>, never the computer.</summary>
    public bool IsDoubles
    {
        get => _isDoubles;
        set
        {
            if (SetProperty(ref _isDoubles, value))
            {
                if (value)
                {
                    IsComputer = false;
                }

            }
        }
    }

    /// <summary>The level of the computer, 1 to 12.</summary>
    public int ComputerLevel
    {
        get => _level;
        set => SetProperty(ref _level, value);
    }

    /// <summary>A different start score for this side (handicap); empty for none.</summary>
    public string Handicap
    {
        get => _handicap;
        set => SetProperty(ref _handicap, value);
    }

    /// <summary>What is shown for the side in headers and lists.</summary>
    public string DisplayName => _isComputer ? Strings.Format("NewGame.ComputerName", _level) : _isDoubles ? $"{_name.Trim()} / {_partner.Trim()}" : _name.Trim();
}

/// <summary>
/// The dialog "New match": the rules from the settings, limited to what the receiver accepts (its capabilities, or the
/// default file while it is unknown), two or three sides, each a person or a computer level, names suggested from the receiver and the
/// recent ones, and optionally a fixture that fills everything. Starting builds the session; the starter is chosen right after.
/// </summary>
public sealed class NewGameViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly CapabilitiesDto _caps;
    private readonly bool _capsKnown;
    private readonly List<PlayerSlotViewModel> _slots;
    private PlayerDirectory _directory;
    private PlayerDirectory _fixturePlayers = new([]);
    private InRule _in;
    private OutRule _out;
    private BullRule _bull;
    private MatchFormat _format;
    private string _startScore;
    private string _legsToWin;
    private string _maxLegs;
    private string _setsToWin;
    private string _maxRounds;
    private bool _changeStarter;
    private bool _doubles;
    private bool _recordThrowers = true;
    private int _playerCount;
    private FixtureChoice? _selectedFixture;
    private MatchMetadata _metadata = new();
    private IReadOnlyList<string> _suggestions;
    private IReadOnlyList<FixtureChoice> _fixtures = [];
    private IReadOnlyList<string> _errors = [];
    private string _status = string.Empty;

    public NewGameViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        var state = services.Capabilities.State;
        _caps = state.Capabilities;
        _capsKnown = state.IsKnown;

        var defaults = services.Settings.RuleDefaults;
        InChoices = [.. InFor(_caps.Rules.In)];
        OutChoices = [.. OutFor(_caps.Rules.Out)];
        BullChoices = [.. BullFor(_caps.Rules.Bull)];
        FormatChoices =
        [
            new Choice<MatchFormat>(MatchFormat.BestOf, Strings.Get("Rule.BestOf")),
            new Choice<MatchFormat>(MatchFormat.FirstTo, Strings.Get("Rule.FirstTo")),
        ];

        _in = Pick(InChoices, defaults.In);
        _out = Pick(OutChoices, defaults.Out);
        _bull = Pick(BullChoices, defaults.Bull);
        _format = defaults.Format;
        _startScore = (_caps.Rules.StartScores is { Count: > 0 } scores && !scores.Contains(defaults.StartScore) ? scores[0] : defaults.StartScore).ToString(CultureInfo.InvariantCulture);
        _legsToWin = LegsInput.ToText(defaults.Format, defaults.LegsToWin);
        _maxLegs = _caps.Rules.MaxLegs ? Text(defaults.MaxLegs) : string.Empty;
        _setsToWin = _caps.Rules.Sets ? Text(defaults.SetsToWin) : string.Empty;
        _maxRounds = _caps.Rules.MaxRounds ? Text(defaults.MaxRounds) : string.Empty;
        _changeStarter = defaults.ChangeStarterAtNewSet;

        MinPlayers = Math.Clamp(_caps.Sides.Min ?? 2, 2, 3);
        MaxPlayers = Math.Clamp(_caps.Sides.Max, MinPlayers, 3);
        _playerCount = Math.Clamp(2, MinPlayers, MaxPlayers);
        _slots = [new PlayerSlotViewModel(0), new PlayerSlotViewModel(1), new PlayerSlotViewModel(2)];
        _directory = new PlayerDirectory(services.PlayerList.Load(services.PlayerScopeKey));
        _suggestions = Merge(services.Settings.RecentNameList, _directory.Players.Select(p => p.Name));

        StartCommand = new RelayCommand(() => Start(), () => true);

        foreach (var slot in _slots)
        {
            var captured = slot;
            slot.CreateNameCommand = new AsyncRelayCommand(() => CreatePlayerAsync(captured, partner: false));
            slot.CreatePartnerCommand = new AsyncRelayCommand(() => CreatePlayerAsync(captured, partner: true));
            slot.PropertyChanged += (_, _) => RefreshCreatable();
        }

        RefreshCreatable();
    }

    // --- What the receiver allows ---

    /// <summary>Whether the capabilities come from the receiver; otherwise the delivered defaults are used and the dialog says so.</summary>
    public bool CapabilitiesKnown => _capsKnown;

    public string CapabilitiesHint => _capsKnown ? string.Empty : Strings.Get("NewGame.CapabilitiesUnknown");

    public IReadOnlyList<Choice<InRule>> InChoices { get; }

    public IReadOnlyList<Choice<OutRule>> OutChoices { get; }

    public IReadOnlyList<Choice<BullRule>> BullChoices { get; }

    public IReadOnlyList<Choice<MatchFormat>> FormatChoices { get; }

    /// <summary>The start scores the receiver takes; <c>null</c> when any from 2 to 9999 is accepted.</summary>
    public IReadOnlyList<int>? StartScoreChoices => _caps.Rules.StartScores;

    public bool CanUseSets => _caps.Rules.Sets;

    public bool CanUseMaxLegs => _caps.Rules.MaxLegs;

    public bool CanUseMaxRounds => _caps.Rules.MaxRounds;

    public bool CanUseHandicap => _caps.Rules.Handicap;

    public int MinPlayers { get; }

    public int MaxPlayers { get; }

    /// <summary>Whether doubles can be played: the receiver takes two players per side (or is not known yet, then it is not asked).</summary>
    public bool CanUseDoubles => !_capsKnown || _caps.PlayersPerSide.Max >= 2;

    /// <summary>Two players per side: every side is a team; the computer cannot take part.</summary>
    public bool Doubles
    {
        get => _doubles;
        set
        {
            if (SetProperty(ref _doubles, value && CanUseDoubles))
            {
                foreach (var slot in _slots)
                {
                    slot.IsDoubles = _doubles;
                }

                OnPropertyChanged(nameof(ShowDoubles));
                OnPropertyChanged(nameof(IsSingles));
                OnPropertyChanged(nameof(Slots));
            }
        }
    }

    public bool ShowDoubles => _doubles;

    /// <summary>The choice "Einzel" (the opposite of <see cref="Doubles"/>): one person or the computer per side.</summary>
    public bool IsSingles
    {
        get => !_doubles;
        set => Doubles = !value;
    }

    /// <summary>With doubles: the first thrower of every team is chosen at the start of every leg, so every visit has its player.</summary>
    public bool RecordThrowers
    {
        get => _recordThrowers;
        set => SetProperty(ref _recordThrowers, value);
    }

    // --- Rules ---

    public InRule In
    {
        get => _in;
        set => SetProperty(ref _in, value);
    }

    public OutRule Out
    {
        get => _out;
        set => SetProperty(ref _out, value);
    }

    public BullRule Bull
    {
        get => _bull;
        set => SetProperty(ref _bull, value);
    }

    public MatchFormat Format
    {
        get => _format;
        set
        {
            var old = _format;
            if (SetProperty(ref _format, value))
            {
                // The same legs to win stay: Best of 5 becomes First to 3.
                LegsToWin = LegsInput.Convert(_legsToWin, old, value);
            }
        }
    }

    public string StartScore
    {
        get => _startScore;
        set => SetProperty(ref _startScore, value);
    }

    public string LegsToWin
    {
        get => _legsToWin;
        set => SetProperty(ref _legsToWin, value);
    }

    public string MaxLegs
    {
        get => _maxLegs;
        set => SetProperty(ref _maxLegs, value);
    }

    public string SetsToWin
    {
        get => _setsToWin;
        set => SetProperty(ref _setsToWin, value);
    }

    public string MaxRounds
    {
        get => _maxRounds;
        set => SetProperty(ref _maxRounds, value);
    }

    public bool ChangeStarterAtNewSet
    {
        get => _changeStarter;
        set => SetProperty(ref _changeStarter, value);
    }

    // --- Sides ---

    /// <summary>How many sides play (two or three, within what the receiver takes).</summary>
    public int PlayerCount
    {
        get => _playerCount;
        set
        {
            var clamped = Math.Clamp(value, MinPlayers, MaxPlayers);
            if (SetProperty(ref _playerCount, clamped))
            {
                OnPropertyChanged(nameof(Slots));
                OnPropertyChanged(nameof(HasThreePlayers));
            }
        }
    }

    public bool HasThreePlayers => _playerCount == 3;

    /// <summary>The numbers of sides to choose from, within what the receiver takes.</summary>
    public IReadOnlyList<int> PlayerCounts => [.. Enumerable.Range(MinPlayers, MaxPlayers - MinPlayers + 1)];

    /// <summary>The sides that play now (the first <see cref="PlayerCount"/>).</summary>
    public IReadOnlyList<PlayerSlotViewModel> Slots => [.. _slots.Take(_playerCount)];

    /// <summary>Names to pick from: those of the receiver and the ones used last, the latter first.</summary>
    public IReadOnlyList<string> NameSuggestions
    {
        get => _suggestions;
        private set => SetProperty(ref _suggestions, value);
    }

    public IReadOnlyList<int> ComputerLevels { get; } = [.. Enumerable.Range(Side.MinComputerLevel, Side.MaxComputerLevel)];

    // --- Fixtures ---

    /// <summary>The fixtures of the receiver (empty if it offers none or they were not read).</summary>
    public IReadOnlyList<FixtureChoice> Fixtures
    {
        get => _fixtures;
        private set => SetProperty(ref _fixtures, value);
    }

    /// <summary>The fixture to play; choosing one fills the rules and the sides, choosing none keeps what is there.</summary>
    public FixtureChoice? SelectedFixture
    {
        get => _selectedFixture;
        set
        {
            if (SetProperty(ref _selectedFixture, value))
            {
                if (value is null)
                {
                    _metadata = new MatchMetadata();
                }
                else
                {
                    ApplyFixture(value.Fixture);
                }
            }
        }
    }

    /// <summary>The data sent along with the match (fixture, event, number, ranked).</summary>
    public MatchMetadata Metadata => _metadata;

    // --- State ---

    /// <summary>What is wrong, one line each; empty when the game can start.</summary>
    public IReadOnlyList<string> Errors
    {
        get => _errors;
        private set
        {
            if (SetProperty(ref _errors, value))
            {
                OnPropertyChanged(nameof(HasErrors));
            }
        }
    }

    public bool HasErrors => _errors.Count > 0;

    /// <summary>The line under the form (reading names and fixtures, a fixture that cannot be played).</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Set when a game was started.</summary>
    public NewGameResult? Result { get; private set; }

    public event EventHandler<NewGameResult>? Started;

    public IRelayCommand StartCommand { get; }

    // --- Reading names and fixtures ---

    /// <summary>
    /// Reads the names of the receiver (for suggestions) and its open fixtures of the next week, if it offers them. A failure leaves
    /// the recent names and says so in <see cref="Status"/>; the dialog works without the receiver.
    /// </summary>
    public async Task LoadFromReceiverAsync(CancellationToken cancellationToken = default)
    {
        var scopeKey = _services.PlayerScopeKey;
        await _services.Capabilities.RefreshIfDueAsync(cancellationToken).ConfigureAwait(true);
        var client = new ResourceClient(_services.Connection, _services.Capabilities);
        var notes = new List<string>();

        if (client.OffersPlayers)
        {
            var players = await client.GetPlayersAsync(cancellationToken).ConfigureAwait(true);
            if (players.IsOk)
            {
                // The list of the receiver replaces the old names: the remembered list and the recent names (removed players are gone, changed ids apply).
                var known = players.Items.Select(ToKnownPlayer).ToList();
                _directory = new PlayerDirectory(known);
                _services.PlayerList.Save(scopeKey, _services.Clock.Now, known);
                if (_services.Settings.RecentNameList.Count > 0)
                {
                    _services.UpdateSettings(_services.Settings with { RecentNames = [] });
                }

                NameSuggestions = Merge([], known.Select(p => p.Name));
            }
            else
            {
                notes.Add(Strings.Get("NewGame.PlayersFailed"));
            }
        }

        if (client.OffersFixtures)
        {
            var today = DateOnly.FromDateTime(_services.Clock.Now.DateTime);
            var fixtures = await client.GetFixturesAsync(new FixtureQuery(today, today.AddDays(7)), cancellationToken).ConfigureAwait(true);
            if (fixtures.IsOk)
            {
                Fixtures = [.. fixtures.Items.OrderBy(f => f.ScheduledAt ?? DateTimeOffset.MaxValue).Select(f => new FixtureChoice(f, Label(f)))];
            }
            else
            {
                notes.Add(Strings.Get("NewGame.FixturesFailed"));
            }
        }

        Status = string.Join(" ", notes);
        RefreshCreatable();
    }

    // --- Creating players ---

    // A name can be created if the receiver offers it, the name is valid and the receiver (list or fixture) has no id for it.
    private bool CanCreate(string name) =>
        _services.PlayerCreator.IsOffered && PlayerRef.Create(name).IsSuccess && FindId(name) is null;

    private void RefreshCreatable()
    {
        foreach (var slot in _slots)
        {
            var person = !slot.IsComputer;
            slot.NameCanCreate = person && CanCreate(slot.Name);
            slot.PartnerCanCreate = person && _doubles && CanCreate(slot.Partner);
        }
    }

    /// <summary>
    /// Creates the named player at the receiver (<c>player.create</c>) and remembers the id it assigned. A name that exists under another
    /// identity is not merged: the existing names are shown and the operator picks one or changes the name.
    /// </summary>
    private async Task CreatePlayerAsync(PlayerSlotViewModel slot, bool partner)
    {
        var typed = (partner ? slot.Partner : slot.Name).Trim();
        var result = await _services.PlayerCreator.CreateAsync(typed).ConfigureAwait(true);

        switch (result.Status)
        {
            case PlayerCreateStatus.Created or PlayerCreateStatus.Existing:
                var stored = result.Player!;
                Remember(stored);
                if (partner)
                {
                    slot.Partner = stored.Name;
                }
                else
                {
                    slot.Name = stored.Name;
                }

                Status = Strings.Format(result.Status == PlayerCreateStatus.Created ? "NewGame.PlayerCreated" : "NewGame.PlayerExisting", stored.Name);
                break;
            case PlayerCreateStatus.Conflict:
                var names = string.Join(", ", (result.Conflicts ?? []).Select(p => p.Name).Take(5));
                Status = Strings.Format("NewGame.PlayerConflict", typed, names);
                break;
            case PlayerCreateStatus.NoAnswer:
                Status = Strings.Get("NewGame.PlayerNoAnswer");
                break;
            default:
                Status = Strings.Format("NewGame.PlayerCreateFailed", typed, result.Message ?? result.Code ?? string.Empty);
                break;
        }

        RefreshCreatable();
    }

    // The id from the receiver counts for the name from now on; the list is kept for the next time like one read from the receiver.
    private void Remember(PlayerEntryDto stored)
    {
        var known = ToKnownPlayer(stored);
        _directory = _directory.With([known]);
        _services.PlayerList.Save(_services.PlayerScopeKey, _services.Clock.Now, _directory.Players);
        NameSuggestions = Merge(NameSuggestions, [stored.Name]);
    }

    // --- Checking and starting ---

    /// <summary>Checks the whole form, also against the capabilities; the result is kept in <see cref="Errors"/>.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        var built = Build(errors);
        if (built is not null && _capsKnown)
        {
            errors.AddRange(CapabilityChecker.CheckSetup(_caps, built.Value.Rules, built.Value.Sides).Select(v => Strings.Format("NewGame.Error.Capability", v.Message)));
        }

        if (!_doubles && (_caps.PlayersPerSide.Min is > 1 || _caps.PlayersPerSide.Max < 1))
        {
            errors.Add(Strings.Get("NewGame.Error.PlayersPerSide"));
        }

        // A receiver may want an id for every player (players.id_required): a person without one must be created first.
        if (built is not null && _capsKnown && _caps.Players?.IdRequired == true)
        {
            errors.AddRange(built.Value.Sides
                .Where(s => !s.IsComputer)
                .SelectMany(s => s.Players)
                .Where(p => p.ExternalId is null)
                .Select(p => Strings.Format("NewGame.Error.PlayerUnknown", p.Name)));
        }

        Errors = errors;
        return errors;
    }

    /// <summary>Validates and builds the session (not started; the starter is chosen next). Returns the result, or <c>null</c> if something is wrong.</summary>
    public NewGameResult? Start()
    {
        if (Validate().Count > 0)
        {
            return null;
        }

        var errors = new List<string>();
        var (rules, sides) = Build(errors)!.Value;
        var session = MatchSession.Create(rules, sides, _changeStarter, _services.Clock, _services.Ids, _doubles && _recordThrowers);
        if (!session.IsSuccess)
        {
            Errors = [DescribeCore(session.Error!.Code, session.Error.Message)];
            return null;
        }

        var result = new NewGameResult(session.Value!, _metadata);
        RememberNames();
        Result = result;
        Started?.Invoke(this, result);
        return result;
    }

    // --- Helpers ---

    private (GameRules Rules, IReadOnlyList<Side> Sides)? Build(List<string> errors)
    {
        var count = errors.Count;

        var start = Int(_startScore);
        var legs = LegsInput.ToLegsToWin(_format, _legsToWin);
        if (start is null)
        {
            errors.Add(Strings.Get("NewGame.Error.StartScore"));
        }

        if (legs is null)
        {
            errors.Add(Strings.Get("NewGame.Error.LegsToWin"));
        }

        var maxLegs = OptionalInt(_maxLegs, errors, "NewGame.Error.MaxLegs");
        var sets = OptionalInt(_setsToWin, errors, "NewGame.Error.SetsToWin");
        var rounds = OptionalInt(_maxRounds, errors, "NewGame.Error.MaxRounds");

        GameRules? rules = null;
        if (start is { } s && legs is { } l && errors.Count == count)
        {
            var made = GameRules.Create(s, _in, _out, _bull, _format, l, maxLegs, sets, rounds);
            if (made.IsSuccess)
            {
                rules = made.Value;
            }
            else
            {
                errors.Add(DescribeCore(made.Error!.Code, made.Error.Message));
            }
        }

        var sides = new List<Side>();
        foreach (var slot in Slots)
        {
            int? handicap = null;
            if (!string.IsNullOrWhiteSpace(slot.Handicap))
            {
                handicap = Int(slot.Handicap);
                if (handicap is null || handicap == start)
                {
                    // A handicap equal to the start score is no handicap; anything else that is not a number is a mistake.
                    if (handicap is null)
                    {
                        errors.Add(Strings.Format("NewGame.Error.Handicap", slot.Index + 1));
                    }

                    handicap = null;
                }
            }

            var side = slot.IsComputer
                ? Side.Computer(slot.ComputerLevel, handicap)
                : _doubles
                    ? Side.Team(slot.Name, slot.Partner, handicap, FindId(slot.Name), FindId(slot.Partner))
                    : Side.Human(slot.Name, handicap, FindId(slot.Name));
            if (side.IsSuccess)
            {
                sides.Add(side.Value!);
            }
            else
            {
                errors.Add(Strings.Format("NewGame.Error.Player", slot.Index + 1, DescribeCore(side.Error!.Code, side.Error.Message)));
            }
        }

        if (rules is not null && sides.Count == _playerCount)
        {
            var duplicate = sides.SelectMany(s => s.Players).GroupBy(p => p).FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
            {
                errors.Add(Strings.Format("NewGame.Error.Duplicate", duplicate.Key.Name));
            }
        }

        return rules is not null && sides.Count == _playerCount && errors.Count == count ? (rules, sides) : null;
    }

    private void ApplyFixture(FixtureDto fixture)
    {
        var current = Build([]);
        var made = FixtureSetup.From(fixture, current?.Rules ?? new RuleDefaults().ToGameRules().Value);
        if (!made.IsSuccess)
        {
            Status = Strings.Format("NewGame.FixtureNotPlayable", made.Error!.Message);
            _metadata = new MatchMetadata();
            return;
        }

        var setup = made.Value!;
        var r = setup.Rules;
        In = Pick(InChoices, r.In);
        Out = Pick(OutChoices, r.Out);
        Bull = Pick(BullChoices, r.Bull);
        Format = r.Format;
        StartScore = r.StartScore.ToString(CultureInfo.InvariantCulture);
        LegsToWin = LegsInput.ToText(r.Format, r.LegsToWin);
        MaxLegs = Text(r.MaxLegs);
        SetsToWin = Text(r.SetsToWin);
        MaxRounds = Text(r.MaxRounds);
        PlayerCount = setup.Sides.Count;
        Doubles = setup.Sides.Any(s => s.IsTeam);
        for (var i = 0; i < setup.Sides.Count; i++)
        {
            _slots[i].IsComputer = false;
            _slots[i].Name = setup.Sides[i].Players[0].Name;
            _slots[i].Partner = setup.Sides[i].IsTeam ? setup.Sides[i].Players[1].Name : string.Empty;
            _slots[i].Handicap = Text(setup.Sides[i].StartScore);
        }

        // The ids of the fixture count for its names (replacing those of an earlier fixture); the list of the receiver wins.
        _fixturePlayers = new PlayerDirectory(setup.Sides.SelectMany(s => s.Players).Where(p => p.ExternalId is not null).Select(p => new KnownPlayer(p.Name, p.ExternalId)));

        _metadata = setup.Metadata;
        Status = string.Empty;
        RefreshCreatable();
        OnPropertyChanged(nameof(Slots));
        OnPropertyChanged(nameof(Metadata));
    }

    // The id of a name: the list of the receiver first, then the players of a chosen fixture; unknown names have none.
    private string? FindId(string name) => _directory.FindExternalId(name) ?? _fixturePlayers.FindExternalId(name);

    // The id the receiver assigned (protocol 12) identifies the player; one that is not well-formed is ignored and the player stays a name.
    private static KnownPlayer ToKnownPlayer(PlayerEntryDto entry) =>
        new(entry.Name, PlayerRef.IsValidExternalId(entry.Id) ? entry.Id : null);

    private void RememberNames()
    {
        var names = _services.Settings.RecentNameList;
        foreach (var slot in Slots.Where(s => !s.IsComputer))
        {
            foreach (var name in _doubles ? new[] { slot.Name, slot.Partner } : [slot.Name])
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names = SettingsStore.WithRecentName(names, name);
                }
            }
        }

        // Saving the names is a convenience: a failure does not stop the game.
        _services.UpdateSettings(_services.Settings with { RecentNames = [.. names] });
    }

    private static IReadOnlyList<string> Merge(IEnumerable<string> recent, IEnumerable<string> fromReceiver) =>
        [.. recent.Concat(fromReceiver).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string Label(FixtureDto f)
    {
        var names = string.Join(" – ", f.Sides.OrderBy(s => s.Side).Select(s => string.Join(" / ", s.Players.Select(p => p.Name))));
        var time = f.ScheduledAt is { } at ? at.ToString("dd.MM. HH:mm", CultureInfo.CurrentCulture) + "  " : string.Empty;
        return string.IsNullOrWhiteSpace(f.Event) ? time + names : $"{time}{names} ({f.Event})";
    }

    private static string DescribeCore(string code, string message) => code switch
    {
        "setup.duplicate_player" => Strings.Get("NewGame.Error.DuplicateGeneric"),
        "side.team_same_player" => Strings.Get("NewGame.Error.TeamSame"),
        _ => message,
    };

    private static IEnumerable<Choice<InRule>> InFor(IReadOnlyList<string> allowed)
    {
        if (allowed.Contains(OdmpRules.Straight))
        {
            yield return new Choice<InRule>(InRule.Straight, Strings.Get("Rule.Straight"));
        }

        if (allowed.Contains(OdmpRules.Double))
        {
            yield return new Choice<InRule>(InRule.Double, Strings.Get("Rule.Double"));
        }

        if (allowed.Contains(OdmpRules.Master))
        {
            yield return new Choice<InRule>(InRule.Master, Strings.Get("Rule.Master"));
        }
    }

    private static IEnumerable<Choice<OutRule>> OutFor(IReadOnlyList<string> allowed)
    {
        if (allowed.Contains(OdmpRules.Straight))
        {
            yield return new Choice<OutRule>(OutRule.Straight, Strings.Get("Rule.Straight"));
        }

        if (allowed.Contains(OdmpRules.Double))
        {
            yield return new Choice<OutRule>(OutRule.Double, Strings.Get("Rule.Double"));
        }

        if (allowed.Contains(OdmpRules.Master))
        {
            yield return new Choice<OutRule>(OutRule.Master, Strings.Get("Rule.Master"));
        }
    }

    private static IEnumerable<Choice<BullRule>> BullFor(IReadOnlyList<string> allowed)
    {
        if (allowed.Contains(OdmpRules.Bull25And50))
        {
            yield return new Choice<BullRule>(BullRule.TwentyFiveFifty, Strings.Get("Rule.Bull25"));
        }

        if (allowed.Contains(OdmpRules.Bull50And50))
        {
            yield return new Choice<BullRule>(BullRule.FiftyFifty, Strings.Get("Rule.Bull50"));
        }
    }

    private static T Pick<T>(IReadOnlyList<Choice<T>> choices, T wanted) =>
        choices.Any(c => EqualityComparer<T>.Default.Equals(c.Value, wanted)) || choices.Count == 0 ? wanted : choices[0].Value;

    private static string Text(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static int? Int(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int? OptionalInt(string text, List<string> errors, string key)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var n = Int(text);
        if (n is null)
        {
            errors.Add(Strings.Get(key));
        }

        return n;
    }
}
