using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Storage;
using OdmpScore.Wpf.Layout;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>
/// The main window: which zones are shown and how they share the width, the colour scheme, the size of the text, the names in the
/// header. No window types in here, so it is tested without a window. The
/// content of the zones (score table, statistics, dialogs) comes with the view models of the following tasks.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly Action<DisplaySettings>? _onDisplayChanged;
    private ZoneVisibility _zones;
    private string[] _players;
    private ThemeChoice _theme;
    private IReadOnlyDictionary<string, string>? _customColors;
    private ThemeChoice _customBase;
    private FontSizeStep _fontSize;
    private bool _fullscreen;
    private bool _menuRevealed;
    private IReadOnlyList<string>? _statisticKeys;
    private string _statusText = Strings.Get("Footer.Ready");
    private LayoutPlan _layout;
    private MatchViewModel? _match;
    private SyncStatusViewModel? _sync;
    private bool _showNotices;
    private ImageSource? _logo;
    private bool _showCheckoutPaths;
    private bool _showDebugStatus;
    private IReadOnlyList<string> _remainingTexts;
    private IReadOnlyList<RemainingCell> _remainingCells;
    private IReadOnlyList<StatisticsPanel> _panels;
    private double _windowHeight = ReferenceHeight * 0.6;
    private IReadOnlyList<FunctionKeyCell> _functionKeys = FunctionKeyBar.From([]);

    /// <param name="display">The display settings the window starts with.</param>
    /// <param name="openNewGame">What the menu item for a new game does.</param>
    /// <param name="openSettings">What the menu item for the settings does.</param>
    /// <param name="onDisplayChanged">Called when the operator changes something that belongs to the settings (to save them).</param>
    public MainViewModel(DisplaySettings? display = null, Action<DisplaySettings>? onDisplayChanged = null, Action? openSettings = null, Action? openNewGame = null, Action? exit = null)
    {
        display ??= new DisplaySettings();
        _onDisplayChanged = onDisplayChanged;
        _theme = display.Theme;
        _customColors = display.CustomColors;
        _customBase = display.CustomBase;
        _fontSize = display.FontSize;
        _fullscreen = display.Fullscreen;
        _statisticKeys = display.StatisticKeys;
        _showCheckoutPaths = display.ShowCheckoutPaths;
        _showDebugStatus = display.ShowDebugStatus;
        _zones = new ZoneVisibility(
            Header: true,
            RemainingRow: true,
            LeftStatistics: display.ShowStatistics,
            ScoreTable: display.ShowScoreTable,
            RightStatistics: display.ShowStatistics,
            Footer: display.ShowSyncStatus);
        _players = DefaultNames(2);
        _layout = LayoutPlan.For(_players.Length, _zones);
        _remainingTexts = [.. _players.Select(_ => "–")];
        _remainingCells = [.. _remainingTexts.Select(t => new RemainingCell(t, false))];
        _panels = EmptyPanels();
        StatisticChoices = [.. StatisticsCatalog.Keys.Select(k => new StatisticChoice(k, StatisticsCatalog.LabelOf(k), (_statisticKeys ?? StatisticsCatalog.Defaults).Contains(k)))];
        foreach (var choice in StatisticChoices)
        {
            choice.PropertyChanged += OnStatisticChoiceChanged;
        }

        DiscardMatchCommand = new RelayCommand(() => DiscardMatch(), () => _match is not null);
        NewGameCommand = new RelayCommand(() => openNewGame?.Invoke(), () => openNewGame is not null);
        OpenSettingsCommand = new RelayCommand(() => openSettings?.Invoke(), () => openSettings is not null);
        ExitCommand = new RelayCommand(() => exit?.Invoke(), () => exit is not null);
        ToggleFullscreenCommand = new RelayCommand(() => Fullscreen = !Fullscreen);
        CycleFontSizeCommand = new RelayCommand(() => FontSize = (FontSizeStep)(((int)FontSize + 1) % 3));
        SetThemeCommand = new RelayCommand<ThemeChoice>(choice => Theme = choice);
        SetFontSizeCommand = new RelayCommand<FontSizeStep>(step => FontSize = step);
    }

    /// <summary>Which zones are shown.</summary>
    public ZoneVisibility Zones => _zones;

    /// <summary>The proportions of the middle row for the zones shown and the number of players.</summary>
    public LayoutPlan Layout
    {
        get => _layout;
        private set => SetProperty(ref _layout, value);
    }

    public bool ShowHeader
    {
        get => _zones.Header;
        set => SetZones(_zones with { Header = value }, nameof(ShowHeader));
    }

    public bool ShowRemainingRow
    {
        get => _zones.RemainingRow;
        set => SetZones(_zones with { RemainingRow = value }, nameof(ShowRemainingRow));
    }

    public bool ShowLeftStatistics
    {
        get => _zones.LeftStatistics;
        set => SetZones(_zones with { LeftStatistics = value }, nameof(ShowLeftStatistics));
    }

    public bool ShowScoreTable
    {
        get => _zones.ScoreTable;
        set => SetZones(_zones with { ScoreTable = value }, nameof(ShowScoreTable));
    }

    public bool ShowRightStatistics
    {
        get => _zones.RightStatistics;
        set => SetZones(_zones with { RightStatistics = value }, nameof(ShowRightStatistics));
    }

    public bool ShowFooter
    {
        get => _zones.Footer;
        set => SetZones(_zones with { Footer = value }, nameof(ShowFooter));
    }

    /// <summary>The figures that can be shown in the statistics panels, with their check marks.</summary>
    public IReadOnlyList<StatisticChoice> StatisticChoices { get; }

    /// <summary>The panels for the three places (left, right, right below): the match's, or empty ones with the names.</summary>
    public IReadOnlyList<StatisticsPanel> StatisticPanels
    {
        get => _panels;
        private set => SetProperty(ref _panels, value);
    }

    /// <summary>The remaining scores with the mark for the side to throw.</summary>
    public IReadOnlyList<RemainingCell> RemainingCells
    {
        get => _remainingCells;
        private set => SetProperty(ref _remainingCells, value);
    }

    /// <summary>Tells the view model the height of the window, so the text scales with it.</summary>
    public void UpdateWindowHeight(double windowHeight)
    {
        if (windowHeight > 0 && Math.Abs(windowHeight - _windowHeight) >= 1)
        {
            _windowHeight = windowHeight;
            NotifyScale();
        }
    }

    /// <summary>The state of the sending and the list of hints, or <c>null</c> before the program has connected them.</summary>
    public SyncStatusViewModel? Sync => _sync;

    /// <summary>Whether the list of hints is open above the footer.</summary>
    public bool ShowNotices
    {
        get => _showNotices;
        set
        {
            if (SetProperty(ref _showNotices, value))
            {
                NotifyStatusRow();
            }
        }
    }

    /// <summary>
    /// Whether the debug line with the state of the sending is shown (View menu, saved with the display settings, off by default). It is
    /// independent of the key bar; the hints button still tells about errors while the line is off.
    /// </summary>
    public bool ShowDebugStatus
    {
        get => _showDebugStatus;
        set
        {
            if (SetProperty(ref _showDebugStatus, value))
            {
                NotifyStatusRow();
                DisplayChanged();
            }
        }
    }

    /// <summary>Whether the text of the debug line is shown.</summary>
    public bool ShowStatusText => _showDebugStatus;

    /// <summary>Whether the button for the hints is shown: when there are hints, or the list is open.</summary>
    public bool ShowNoticesButton => _showNotices || (_sync?.NoticeCount ?? 0) > 0;

    /// <summary>Whether the line at the bottom (debug text, hints button) is shown at all.</summary>
    public bool ShowStatusRow => ShowStatusText || ShowNoticesButton;

    /// <summary>The text of the hints button (<c>Hinweise (2)</c>).</summary>
    public string NoticesButtonText => Strings.Format("Notice.Button", _sync?.NoticeCount ?? 0);

    private void NotifyStatusRow()
    {
        OnPropertyChanged(nameof(NoticesButtonText));
        OnPropertyChanged(nameof(ShowStatusText));
        OnPropertyChanged(nameof(ShowNoticesButton));
        OnPropertyChanged(nameof(ShowStatusRow));
    }

    /// <summary>The optional logo for the strip at the very bottom; set once at the start.</summary>
    public ImageSource? Logo
    {
        get => _logo;
        set
        {
            if (SetProperty(ref _logo, value))
            {
                OnPropertyChanged(nameof(ShowLogo));
            }
        }
    }

    /// <summary>Whether the logo strip is shown: with a logo, whatever the match.</summary>
    public bool ShowLogo => _logo is not null;

    /// <summary>Shows the state of the sending in the footer; the line follows it.</summary>
    public void SetSync(SyncStatusViewModel? sync)
    {
        if (_sync is not null)
        {
            _sync.PropertyChanged -= OnSyncChanged;
        }

        _sync = sync;
        if (sync is not null)
        {
            sync.PropertyChanged += OnSyncChanged;
            StatusText = sync.StatusText;
        }

        OnPropertyChanged(nameof(Sync));
        NotifyStatusRow();
    }

    private void OnSyncChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SyncStatusViewModel.StatusText) && _sync is not null)
        {
            StatusText = _sync.StatusText;
        }

        NotifyStatusRow();
    }

    /// <summary>The match being played, or <c>null</c>.</summary>
    public MatchViewModel? Match => _match;

    public bool HasMatch => _match is not null;

    public bool HasNoMatch => _match is null;

    /// <summary>The remaining scores for the row under the header: those of the match, or dashes.</summary>
    public IReadOnlyList<string> RemainingTexts
    {
        get => _remainingTexts;
        private set => SetProperty(ref _remainingTexts, value);
    }

    /// <summary>Shows a match (the names, the remaining scores, the input and the score table); the match before it is let go of.</summary>
    public void SetMatch(MatchViewModel? match)
    {
        if (_match is not null)
        {
            _match.PropertyChanged -= OnMatchChanged;
            if (!ReferenceEquals(_match, match))
            {
                _match.Dispose();
            }
        }

        _match = match;
        if (match is not null)
        {
            match.PropertyChanged += OnMatchChanged;
            match.PromptLegShot = PromptLegShot;
            SetPlayers(match.PlayerNames);
            RemainingTexts = match.Remaining;
            RemainingCells = match.RemainingCells;
            StatisticPanels = Pad(match.Panels);
            match.StatisticKeys = SelectedKeys();
        }
        else
        {
            SetPlayers(null);
            RemainingTexts = [.. _players.Select(_ => "–")];
            RemainingCells = [.. RemainingTexts.Select(t => new RemainingCell(t, false))];
            StatisticPanels = EmptyPanels();
        }

        DiscardMatchCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(SetLegsText));
        OnPropertyChanged(nameof(HasSetLegs));
        OnPropertyChanged(nameof(InfoText));
        OnPropertyChanged(nameof(Match));
        OnPropertyChanged(nameof(HasMatch));
        OnPropertyChanged(nameof(HasNoMatch));
        OnPropertyChanged(nameof(ShowHeaderScore));
        NotifySideScores();
        NotifyZoneFlags();
    }

    private void OnMatchChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_match is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(MatchViewModel.Remaining):
                RemainingTexts = _match.Remaining;
                break;
            case nameof(MatchViewModel.RemainingCells):
                RemainingCells = _match.RemainingCells;
                break;
            case nameof(MatchViewModel.Panels):
                StatisticPanels = Pad(_match.Panels);
                break;
            case nameof(MatchViewModel.SideScoreTexts):
                NotifySideScores();
                break;
            case nameof(MatchViewModel.ScoreText):
                OnPropertyChanged(nameof(ScoreText));
                break;
            case nameof(MatchViewModel.SetLegsText):
                OnPropertyChanged(nameof(SetLegsText));
                OnPropertyChanged(nameof(HasSetLegs));
                break;
            case nameof(MatchViewModel.InfoText):
                OnPropertyChanged(nameof(InfoText));
                break;
        }
    }

    /// <summary>With three players the statistics are small lines in the remaining-score cards, not the two side columns.</summary>
    public bool ShowLeftZone => ShowLeftStatistics && !HasThreePlayers;

    public bool ShowRightZone => ShowRightStatistics && !HasThreePlayers;

    public bool ShowMiniStats => HasThreePlayers && (ShowLeftStatistics || ShowRightStatistics);

    /// <summary>The legs won under the names in the header; only with three players.</summary>
    public bool ShowSideScores => HasMatch && HasThreePlayers;

    public string LeftScoreLine => SideScore(0);

    public string RightScoreLine => SideScore(1);

    public string ThirdScoreLine => SideScore(2);

    private string SideScore(int side) => _match is { } m && m.SideScoreTexts is { } texts && side < texts.Count ? texts[side] : string.Empty;

    private void NotifySideScores()
    {
        OnPropertyChanged(nameof(ShowSideScores));
        OnPropertyChanged(nameof(LeftScoreLine));
        OnPropertyChanged(nameof(RightScoreLine));
        OnPropertyChanged(nameof(ThirdScoreLine));
    }

    private void NotifyZoneFlags()
    {
        OnPropertyChanged(nameof(ShowLeftZone));
        OnPropertyChanged(nameof(ShowRightZone));
        OnPropertyChanged(nameof(ShowMiniStats));
    }

    /// <summary>The score of the match for the middle of the header (<c>1 : 1</c>); empty without a match.</summary>
    public string ScoreText => _match?.ScoreText ?? string.Empty;

    /// <summary>With sets: the legs of the set being played (<c>Legs 2 : 1</c>); empty without sets or a match.</summary>
    public string SetLegsText => _match?.SetLegsText ?? string.Empty;

    public bool HasSetLegs => SetLegsText.Length > 0;

    /// <summary>The line under the score in the header (leg, rules, format); empty without a match.</summary>
    public string InfoText => _match?.InfoText ?? string.Empty;

    /// <summary>Whether the remaining-score cards show the suggested way to finish (View menu, saved with the display settings).</summary>
    public bool ShowCheckoutPaths
    {
        get => _showCheckoutPaths;
        set
        {
            if (SetProperty(ref _showCheckoutPaths, value))
            {
                DisplayChanged();
            }
        }
    }

    /// <summary>The names in the header and the statistics, one per player (two or three).</summary>
    public IReadOnlyList<string> PlayerNames => _players;

    public int PlayerCount => _players.Length;

    public bool HasThreePlayers => _players.Length == 3;

    /// <summary>The names as the header places them: the first left, the last right (the second in the middle with three players).</summary>
    public string LeftName => _players[0];

    public string RightName => _players[1];

    public string ThirdName => _players.Length > 2 ? _players[2] : string.Empty;

    public ThemeChoice Theme
    {
        get => _theme;
        set
        {
            if (SetProperty(ref _theme, value))
            {
                NotifyThemeFlags();
                DisplayChanged();
            }
        }
    }

    /// <summary>The own colours (name → <c>#RRGGBB</c>), laid over <see cref="CustomBase"/> when <see cref="Theme"/> is <see cref="ThemeChoice.Custom"/>.</summary>
    public IReadOnlyDictionary<string, string>? CustomColors => _customColors;

    public ThemeChoice CustomBase => _customBase;

    /// <summary>Takes the own colours and switches to them.</summary>
    public void SetCustomColors(ThemeChoice colorBase, IReadOnlyDictionary<string, string> colors)
    {
        _customBase = colorBase;
        _customColors = colors;
        OnPropertyChanged(nameof(CustomColors));
        OnPropertyChanged(nameof(CustomBase));
        if (_theme == ThemeChoice.Custom)
        {
            NotifyThemeFlags();
            DisplayChanged();
        }
        else
        {
            Theme = ThemeChoice.Custom;
        }
    }

    /// <summary>The menu item "Own colours …": opens the editor of the own colours (set by the program).</summary>
    public Action? OpenColorEditor { get; set; }

    public IRelayCommand OpenColorEditorCommand => _openColorEditorCommand ??= new RelayCommand(() => OpenColorEditor?.Invoke());

    private IRelayCommand? _openColorEditorCommand;

    /// <summary>The menu item "About …": opens the info dialog (set by the program).</summary>
    public Action? OpenAbout { get; set; }

    public IRelayCommand OpenAboutCommand => _openAboutCommand ??= new RelayCommand(() => OpenAbout?.Invoke());

    private IRelayCommand? _openAboutCommand;

    private void NotifyThemeFlags()
    {
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(IsThemeBlueNight));
        OnPropertyChanged(nameof(IsThemeGreen));
        OnPropertyChanged(nameof(IsThemeSepia));
        OnPropertyChanged(nameof(IsThemeHighContrast));
        OnPropertyChanged(nameof(IsThemeCustom));
    }

    public bool IsThemeBlueNight => _theme == ThemeChoice.BlueNight;

    public bool IsThemeGreen => _theme == ThemeChoice.Green;

    public bool IsThemeSepia => _theme == ThemeChoice.Sepia;

    public bool IsThemeHighContrast => _theme == ThemeChoice.HighContrast;

    public bool IsThemeCustom => _theme == ThemeChoice.Custom;

    public bool IsThemeSystem => _theme == ThemeChoice.System;

    public bool IsThemeLight => _theme == ThemeChoice.Light;

    public bool IsThemeDark => _theme == ThemeChoice.Dark;

    public FontSizeStep FontSize
    {
        get => _fontSize;
        set
        {
            if (SetProperty(ref _fontSize, value))
            {
                OnPropertyChanged(nameof(FontPoints));
                NotifyScale();
                OnPropertyChanged(nameof(IsFontSmall));
                OnPropertyChanged(nameof(IsFontMedium));
                OnPropertyChanged(nameof(IsFontLarge));
                DisplayChanged();
            }
        }
    }

    public bool IsFontSmall => _fontSize == FontSizeStep.Small;

    public bool IsFontMedium => _fontSize == FontSizeStep.Medium;

    public bool IsFontLarge => _fontSize == FontSizeStep.Large;

    /// <summary>The base size of the text in points for the step chosen: small 14, medium 18, large 24 (read from a distance, as at a board).</summary>
    public double FontPoints => FontPointsFor(_fontSize);

    /// <summary>The height of the window the sizes below are measured against.</summary>
    public const double ReferenceHeight = 1200;

    /// <summary>The factor for the big figures: the window height against <see cref="ReferenceHeight"/>, times the step of the font size.</summary>
    public double Scale => Math.Clamp(_windowHeight / ReferenceHeight, 0.4, 1.8) * _fontSize switch
    {
        FontSizeStep.Small => 0.85,
        FontSizeStep.Large => 1.2,
        _ => 1.0,
    };

    public double HeaderFontSize => 62 * Scale;

    public double TableFontSize => 56 * Scale;

    public double DartsFontSize => 44 * Scale;

    public double RemainingFontSize => 190 * Scale;

    public double StatisticFontSize => 31 * Scale;

    public double StatisticHeadingFontSize => 22 * Scale;

    /// <summary>The small caption texts: the table header and the labels on the remaining-score cards.</summary>
    public double CaptionFontSize => 24 * Scale;

    /// <summary>The suggested way to finish on a remaining-score card.</summary>
    public double CheckoutFontSize => 32 * Scale;

    /// <summary>The score of the match in the middle of the header.</summary>
    public double HeaderScoreFontSize => 52 * Scale;

    /// <summary>Whether the middle of the header shows the score: with a match and two players (with three the second name sits there).</summary>
    public bool ShowHeaderScore => HasMatch && !HasThreePlayers;

    public double FunctionKeyFontSize => 18 * Scale;

    /// <summary>The cells of the bar of function keys (F1 to F12).</summary>
    public IReadOnlyList<FunctionKeyCell> FunctionKeys
    {
        get => _functionKeys;
        set => SetProperty(ref _functionKeys, value);
    }

    /// <summary>The first and the second row of six keys.</summary>
    public IReadOnlyList<FunctionKeyCell> FunctionKeysFirstRow => [.. _functionKeys.Take(6)];

    public IReadOnlyList<FunctionKeyCell> FunctionKeysSecondRow => [.. _functionKeys.Skip(6)];

    /// <summary>Takes over the bindings of the settings for the bar of function keys.</summary>
    public void ShowFunctionKeys(IEnumerable<ShortcutBinding> bindings)
    {
        FunctionKeys = FunctionKeyBar.From(bindings);
        OnPropertyChanged(nameof(FunctionKeysFirstRow));
        OnPropertyChanged(nameof(FunctionKeysSecondRow));
    }

    private void NotifyScale()
    {
        OnPropertyChanged(nameof(Scale));
        OnPropertyChanged(nameof(HeaderFontSize));
        OnPropertyChanged(nameof(TableFontSize));
        OnPropertyChanged(nameof(RemainingFontSize));
        OnPropertyChanged(nameof(DartsFontSize));
        OnPropertyChanged(nameof(StatisticFontSize));
        OnPropertyChanged(nameof(StatisticHeadingFontSize));
        OnPropertyChanged(nameof(CaptionFontSize));
        OnPropertyChanged(nameof(CheckoutFontSize));
        OnPropertyChanged(nameof(HeaderScoreFontSize));
        OnPropertyChanged(nameof(FunctionKeyFontSize));
    }

    public bool Fullscreen
    {
        get => _fullscreen;
        set
        {
            if (SetProperty(ref _fullscreen, value))
            {
                _menuRevealed = false;
                OnPropertyChanged(nameof(IsMenuVisible));
                DisplayChanged();
            }
        }
    }

    /// <summary>How close to the top edge the pointer must come to bring back the menu in full screen, in pixels.</summary>
    public const double MenuRevealZone = 6;

    /// <summary>Whether the menu is shown: always, except in full screen where it appears at the top edge and goes when the pointer leaves it.</summary>
    public bool IsMenuVisible => !_fullscreen || _menuRevealed;

    /// <summary>
    /// Shows or hides the menu in full screen from the position of the pointer (the window calls it on mouse moves): at the top edge it
    /// appears, below the menu it goes again unless a submenu is open. Outside full screen it does nothing.
    /// </summary>
    /// <param name="pointerY">The distance of the pointer from the top of the window.</param>
    /// <param name="menuHeight">The height the menu has when it is shown.</param>
    /// <param name="submenuOpen">Whether a menu is open (it stays then).</param>
    public void UpdateMenuReveal(double pointerY, double menuHeight, bool submenuOpen)
    {
        if (!_fullscreen)
        {
            return;
        }

        var reveal = _menuRevealed ? pointerY <= menuHeight || submenuOpen : pointerY <= MenuRevealZone;
        if (reveal != _menuRevealed)
        {
            _menuRevealed = reveal;
            OnPropertyChanged(nameof(IsMenuVisible));
        }
    }

    /// <summary>Closes the program (File, Exit); only possible if the application gave a way to do it.</summary>
    public IRelayCommand ExitCommand { get; }

    /// <summary>The line at the bottom (the sync status of a later task fills it).</summary>
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>Asks the operator before a match is thrown away; set by the application. Without it the match is thrown away at once.</summary>
    public Func<bool>? ConfirmDiscard { get; set; }

    /// <summary>Asks the operator for a CSV file (the file dialog); <c>null</c> if none was chosen. Set by the application.</summary>
    public Func<string?>? PickCsvFile { get; set; }

    /// <summary>Queues the match of a CSV file for sending (<see cref="AppServices.SendCsv"/>). Set by the application.</summary>
    public Func<string, CsvSendResult>? SendCsvFile { get; set; }

    /// <summary>Asks at the end of a leg or of the match (message box with OK and Cancel); see <see cref="MatchViewModel.PromptLegShot"/>. Set by the application.</summary>
    public Action<string, Action<bool>>? PromptLegShot { get; set; }

    /// <summary>Shows a sentence to the operator (a message box). Set by the application.</summary>
    public Action<string>? ShowMessage { get; set; }

    /// <summary>File, "Send match from CSV": picks a file, queues its match and says what became of it. Returns whether a match was queued.</summary>
    public bool SendCsv()
    {
        if (SendCsvFile is null || PickCsvFile?.Invoke() is not { Length: > 0 } path)
        {
            return false;
        }

        var result = SendCsvFile(path);
        if (result.Queued && _match is { } running && result.MatchId == running.Session.Snapshot.MatchId)
        {
            // The match on the screen is sent by itself; a second copy from the file would only race with it.
            ShowMessage?.Invoke(Strings.Get("Csv.Send.Running"));
            return false;
        }

        ShowMessage?.Invoke(result.Message);
        return result.Queued;
    }

    public IRelayCommand SendCsvCommand => _sendCsvCommand ??= new RelayCommand(() => SendCsv(), () => SendCsvFile is not null);

    private RelayCommand? _sendCsvCommand;

    /// <summary>Throws the match away (Match, Discard match) after the confirmation.</summary>
    public IRelayCommand DiscardMatchCommand { get; }

    /// <summary>Throws the match away if the operator confirms. Returns whether it was thrown away.</summary>
    public bool DiscardMatch()
    {
        if (_match is not { } match || ConfirmDiscard?.Invoke() == false)
        {
            return false;
        }

        match.Discard();
        SetMatch(null);
        return true;
    }

    /// <summary>Opens the dialog for a new game (File, New match).</summary>
    public IRelayCommand NewGameCommand { get; }

    /// <summary>Opens the settings dialog (File, Settings); only possible if the application gave a way to open it.</summary>
    public IRelayCommand OpenSettingsCommand { get; }

    public IRelayCommand ToggleFullscreenCommand { get; }

    public IRelayCommand CycleFontSizeCommand { get; }

    public IRelayCommand<ThemeChoice> SetThemeCommand { get; }

    public IRelayCommand<FontSizeStep> SetFontSizeCommand { get; }

    /// <summary>The size in points of a step of the text.</summary>
    public static double FontPointsFor(FontSizeStep step) => step switch
    {
        FontSizeStep.Small => 14,
        FontSizeStep.Large => 24,
        _ => 18,
    };

    /// <summary>Sets the names of the players of the match shown (two or three); without names the default ones are shown.</summary>
    public void SetPlayers(IReadOnlyList<string>? names)
    {
        var count = names is { Count: >= LayoutPlan.MinPlayers and <= LayoutPlan.MaxPlayers } ? names.Count : 2;
        _players = names is { Count: >= LayoutPlan.MinPlayers and <= LayoutPlan.MaxPlayers } ? [.. names] : DefaultNames(count);
        OnPropertyChanged(nameof(PlayerNames));
        OnPropertyChanged(nameof(PlayerCount));
        OnPropertyChanged(nameof(HasThreePlayers));
        OnPropertyChanged(nameof(LeftName));
        OnPropertyChanged(nameof(RightName));
        OnPropertyChanged(nameof(ThirdName));
        OnPropertyChanged(nameof(ShowHeaderScore));
        NotifySideScores();
        NotifyZoneFlags();
        Layout = LayoutPlan.For(_players.Length, _zones);
    }

    /// <summary>
    /// Takes over display settings that came from another board: colour scheme and own colours, text size, zones, checkout paths and
    /// the figures of the statistics. Full screen and the debug line are local and stay as they are.
    /// </summary>
    public void ApplySharedDisplay(DisplaySettings display)
    {
        ArgumentNullException.ThrowIfNull(display);
        _customBase = display.CustomBase;
        _customColors = display.CustomColors;
        OnPropertyChanged(nameof(CustomColors));
        OnPropertyChanged(nameof(CustomBase));
        Theme = display.Theme;
        FontSize = display.FontSize;
        ShowLeftStatistics = display.ShowStatistics;
        ShowRightStatistics = display.ShowStatistics;
        ShowScoreTable = display.ShowScoreTable;
        ShowFooter = display.ShowSyncStatus;
        ShowCheckoutPaths = display.ShowCheckoutPaths;
        var keys = display.StatisticKeys ?? StatisticsCatalog.Defaults;
        foreach (var choice in StatisticChoices)
        {
            choice.IsSelected = keys.Contains(choice.Key);
        }

        NotifyThemeFlags();
        DisplayChanged();
    }

    /// <summary>The display settings as they are now (what is saved).</summary>
    public DisplaySettings ToDisplaySettings() => new(
        _fontSize,
        _theme,
        _fullscreen,
        _zones.LeftStatistics || _zones.RightStatistics,
        _zones.ScoreTable,
        _zones.Footer,
        _statisticKeys,
        _showCheckoutPaths,
        _showDebugStatus,
        _customColors,
        _customBase);

    private IReadOnlyList<StatisticsPanel> EmptyPanels() => [.. Enumerable.Range(0, 3).Select(i => StatisticsPanel.Empty(i < _players.Length ? _players[i] : string.Empty))];

    // Always three places, so the window can bind to each of them.
    private static IReadOnlyList<StatisticsPanel> Pad(IReadOnlyList<StatisticsPanel> panels) =>
        [.. panels.Concat(Enumerable.Range(panels.Count, Math.Max(0, 3 - panels.Count)).Select(_ => StatisticsPanel.Empty(string.Empty)))];

    /// <summary>Opens the window in which the figures of the statistics are ticked (set by the program; without it the command does nothing).</summary>
    public Action? OpenStatistics { get; set; }

    /// <summary>The menu item "Kennzahlen": opens the window to tick the figures of the statistics.</summary>
    public IRelayCommand OpenStatisticsCommand => _openStatisticsCommand ??= new RelayCommand(() => OpenStatistics?.Invoke());

    private IRelayCommand? _openStatisticsCommand;

    /// <summary>Opens the window of the game history (set by the program; without it the command is not possible).</summary>
    public Action? OpenHistory { get; set; }

    /// <summary>The menu item "Match history": opens the window with the finished matches and their legs.</summary>
    public IRelayCommand OpenHistoryCommand => _openHistoryCommand ??= new RelayCommand(() => OpenHistory?.Invoke(), () => OpenHistory is not null);

    private IRelayCommand? _openHistoryCommand;

    /// <summary>Opens the window of the statistics of the players over the whole history (set by the program).</summary>
    public Action? OpenPlayerStats { get; set; }

    /// <summary>The menu item for the player statistics.</summary>
    public IRelayCommand OpenPlayerStatsCommand => _openPlayerStatsCommand ??= new RelayCommand(() => OpenPlayerStats?.Invoke(), () => OpenPlayerStats is not null);

    private IRelayCommand? _openPlayerStatsCommand;

    /// <summary>Writes a backup of settings and history (set by the program).</summary>
    public Action? CreateBackup { get; set; }

    /// <summary>Takes over a backup (set by the program).</summary>
    public Action? RestoreBackup { get; set; }

    /// <summary>The menu item "Sicherung erstellen".</summary>
    public IRelayCommand CreateBackupCommand => _createBackupCommand ??= new RelayCommand(() => CreateBackup?.Invoke(), () => CreateBackup is not null);

    private IRelayCommand? _createBackupCommand;

    /// <summary>The menu item "Sicherung wiederherstellen".</summary>
    public IRelayCommand RestoreBackupCommand => _restoreBackupCommand ??= new RelayCommand(() => RestoreBackup?.Invoke(), () => RestoreBackup is not null);

    private IRelayCommand? _restoreBackupCommand;

    /// <summary>Ticks all figures (<c>true</c>) or none (<c>false</c>) of the statistics at once.</summary>
    public IRelayCommand<bool> SetAllStatisticsCommand => _setAllStatisticsCommand ??= new RelayCommand<bool>(on =>
    {
        foreach (var choice in StatisticChoices)
        {
            choice.IsSelected = on;
        }
    });

    private IRelayCommand<bool>? _setAllStatisticsCommand;

    private List<string> SelectedKeys() => [.. StatisticChoices.Where(c => c.IsSelected).Select(c => c.Key)];

    private void OnStatisticChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StatisticChoice.IsSelected))
        {
            return;
        }

        _statisticKeys = SelectedKeys();
        if (_match is not null)
        {
            _match.StatisticKeys = _statisticKeys;
        }

        DisplayChanged();
    }

    private static string[] DefaultNames(int count) => [.. Enumerable.Range(1, count).Select(i => Strings.Format("Player.Default", i))];

    private void SetZones(ZoneVisibility zones, string property)
    {
        if (zones == _zones)
        {
            return;
        }

        _zones = zones;
        OnPropertyChanged(property);
        NotifyZoneFlags();
        OnPropertyChanged(nameof(Zones));
        Layout = LayoutPlan.For(_players.Length, _zones);
        DisplayChanged();
    }

    private void DisplayChanged() => _onDisplayChanged?.Invoke(ToDisplaySettings());
}
