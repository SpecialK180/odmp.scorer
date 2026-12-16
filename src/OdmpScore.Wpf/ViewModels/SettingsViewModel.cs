using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>An entry of a list of choices in the settings: the value and its text.</summary>
public sealed record Choice<T>(T Value, string Label);

/// <summary>
/// The settings dialog: address, token (never shown), device, time zone, rule defaults, impossible sums, pause of the
/// computer, number of saved games, CSV, and the connection test. Fields are text while they are edited; <see cref="Validate"/> says
/// what is wrong and <see cref="Save"/> only saves what is valid. The shortcuts have their own page (<see cref="ShortcutsViewModel"/>).
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly AsyncRelayCommand _testCommand;
    private string _baseUrl;
    private string _device;
    private string _timeZoneId;
    private string _token = string.Empty;
    private string _startScore;
    private InRule _in;
    private OutRule _out;
    private BullRule _bull;
    private MatchFormat _format;
    private string _legsToWin;
    private string _maxLegs;
    private string _setsToWin;
    private string _maxRounds;
    private bool _changeStarter;
    private ImpossibleScorePolicy _impossible;
    private string _pause;
    private string _historyLimit;
    private string _sharedStatsDirectory;
    private bool _csvAutoSave;
    private bool _autoUpdate;
    private string _csvDirectory;
    private string _language;
    private string _updateUrl;
    private string _updateChannel;
    private string _status = string.Empty;
    private bool _isTesting;
    private string _logoMessage;
    private bool _syncReceive;
    private string _syncPassphrase;
    private bool _isSending;
    private readonly AsyncRelayCommand _sendCommand;
    private IReadOnlyDictionary<string, string> _errors = new Dictionary<string, string>();

    public SettingsViewModel(AppServices services, Action? close = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        if (close is not null)
        {
            Closing += (_, _) => close();
        }


        var s = services.Settings;
        var rules = s.RuleDefaults;
        _baseUrl = s.BaseUrl ?? string.Empty;
        _device = s.Device ?? string.Empty;
        _timeZoneId = s.TimeZoneId ?? string.Empty;
        _startScore = Text(rules.StartScore);
        _in = rules.In;
        _out = rules.Out;
        _bull = rules.Bull;
        _format = rules.Format;
        _legsToWin = LegsInput.ToText(rules.Format, rules.LegsToWin);
        _maxLegs = Text(rules.MaxLegs);
        _setsToWin = Text(rules.SetsToWin);
        _maxRounds = Text(rules.MaxRounds);
        _changeStarter = rules.ChangeStarterAtNewSet;
        _impossible = s.ImpossibleScores;
        _pause = Text(s.ComputerThrowPauseMs);
        _historyLimit = Text(s.HistoryLimit);
        _csvAutoSave = s.CsvOptions.AutoSave;
        _autoUpdate = s.AutoUpdate;
        _csvDirectory = s.CsvOptions.Directory ?? string.Empty;
        _sharedStatsDirectory = s.SharedStatsDirectory ?? string.Empty;
        _language = s.Language ?? string.Empty;
        _updateUrl = AppSettings.ResolveUpdateUrl(s.UpdateUrl);
        _updateChannel = s.UpdateChannel ?? string.Empty;
        _syncReceive = s.SyncReceive;
        _syncPassphrase = s.SyncPassphrase ?? string.Empty;
        _sendCommand = new AsyncRelayCommand(SendToNetworkAsync, () => !_isSending);
        LanguageChoices = [new(string.Empty, Strings.Get("Settings.Language.Auto")), .. Strings.Available.Select(l => new Choice<string>(l.Code, l.Name))];
        LanguageHint = Strings.Format("Settings.Language.Hint", services.Paths.LanguageDirectory);
        LogoHint = Strings.Get("Settings.Logo.Hint");
        _logoMessage = LogoState();
        ChooseLogoCommand = new RelayCommand(ChooseLogo);
        ResetLogoCommand = new RelayCommand(ResetLogo, () => LogoLoader.HasOwn(_services.Paths.LogoDirectory));

        Shortcuts = new ShortcutsViewModel(s.ShortcutList);
        SaveCommand = new RelayCommand(() => Save());
        CancelCommand = new RelayCommand(() => Closing?.Invoke(this, EventArgs.Empty));
        _testCommand = new AsyncRelayCommand(TestConnectionAsync, () => !_isTesting);
    }

    /// <summary>The page with the shortcuts.</summary>
    public ShortcutsViewModel Shortcuts { get; }

    // --- Lists ---

    public IReadOnlyList<Choice<InRule>> InChoices { get; } =
        [new(InRule.Straight, Strings.Get("Rule.Straight")), new(InRule.Double, Strings.Get("Rule.Double")), new(InRule.Master, Strings.Get("Rule.Master"))];

    public IReadOnlyList<Choice<OutRule>> OutChoices { get; } =
        [new(OutRule.Straight, Strings.Get("Rule.Straight")), new(OutRule.Double, Strings.Get("Rule.Double")), new(OutRule.Master, Strings.Get("Rule.Master"))];

    public IReadOnlyList<Choice<BullRule>> BullChoices { get; } =
        [new(BullRule.TwentyFiveFifty, Strings.Get("Rule.Bull25")), new(BullRule.FiftyFifty, Strings.Get("Rule.Bull50"))];

    public IReadOnlyList<Choice<MatchFormat>> FormatChoices { get; } =
        [new(MatchFormat.BestOf, Strings.Get("Rule.BestOf")), new(MatchFormat.FirstTo, Strings.Get("Rule.FirstTo"))];

    public IReadOnlyList<Choice<ImpossibleScorePolicy>> ImpossibleChoices { get; } =
        [new(ImpossibleScorePolicy.Warn, Strings.Get("Impossible.Warn")), new(ImpossibleScorePolicy.Block, Strings.Get("Impossible.Block"))];

    /// <summary>The ids of the time zones of this computer, for the list.</summary>
    public IReadOnlyList<string> TimeZones { get; } = [.. TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id)];

    // --- Fields ---

    public string BaseUrl
    {
        get => _baseUrl;
        set => Set(ref _baseUrl, value);
    }

    public string Device
    {
        get => _device;
        set => Set(ref _device, value);
    }

    /// <summary>The device name that is sent when the field is empty (made of the machine name).</summary>
    public string DefaultDevice => SettingsSanitizer.DeviceFromMachine(_services.MachineName);

    public string TimeZoneId
    {
        get => _timeZoneId;
        set => Set(ref _timeZoneId, value);
    }

    /// <summary>A new token typed by the operator; empty keeps the saved one. Never filled from the saved token.</summary>
    public string Token
    {
        get => _token;
        set
        {
            if (SetProperty(ref _token, value))
            {
                OnPropertyChanged(nameof(TokenInfo));
            }
        }
    }

    public bool HasSavedToken => !string.IsNullOrEmpty(_services.TokenHolder.Token);

    /// <summary>Whether a token is saved, or one is about to be (the token itself is never shown).</summary>
    public string TokenInfo => !string.IsNullOrEmpty(_token) ? Strings.Get("Settings.TokenNew") : HasSavedToken ? Strings.Get("Settings.TokenSaved") : Strings.Get("Settings.TokenNone");

    public string StartScore
    {
        get => _startScore;
        set => Set(ref _startScore, value);
    }

    public InRule In
    {
        get => _in;
        set => Set(ref _in, value);
    }

    public OutRule Out
    {
        get => _out;
        set => Set(ref _out, value);
    }

    public BullRule Bull
    {
        get => _bull;
        set => Set(ref _bull, value);
    }

    public MatchFormat Format
    {
        get => _format;
        set
        {
            var old = _format;
            if (Set(ref _format, value))
            {
                // The same legs to win stay: Best of 5 becomes First to 3.
                LegsToWin = LegsInput.Convert(_legsToWin, old, value);
            }
        }
    }

    public string LegsToWin
    {
        get => _legsToWin;
        set => Set(ref _legsToWin, value);
    }

    public string MaxLegs
    {
        get => _maxLegs;
        set => Set(ref _maxLegs, value);
    }

    public string SetsToWin
    {
        get => _setsToWin;
        set => Set(ref _setsToWin, value);
    }

    public string MaxRounds
    {
        get => _maxRounds;
        set => Set(ref _maxRounds, value);
    }

    public bool ChangeStarterAtNewSet
    {
        get => _changeStarter;
        set => Set(ref _changeStarter, value);
    }

    public ImpossibleScorePolicy ImpossibleScores
    {
        get => _impossible;
        set => Set(ref _impossible, value);
    }

    public string ComputerPause
    {
        get => _pause;
        set => Set(ref _pause, value);
    }

    public string HistoryLimit
    {
        get => _historyLimit;
        set => Set(ref _historyLimit, value);
    }

    public bool CsvAutoSave
    {
        get => _csvAutoSave;
        set => Set(ref _csvAutoSave, value);
    }

    /// <summary>Whether the program looks for updates and installs them (applies after the next start).</summary>
    public bool AutoUpdate
    {
        get => _autoUpdate;
        set => Set(ref _autoUpdate, value);
    }

    public string CsvDirectory
    {
        get => _csvDirectory;
        set => Set(ref _csvDirectory, value);
    }

    /// <summary>The folder the boards share their matches in for the player statistics (empty: not used).</summary>
    public string SharedStatsDirectory
    {
        get => _sharedStatsDirectory;
        set => Set(ref _sharedStatsDirectory, value);
    }

    /// <summary>The languages that can be chosen: "like Windows" (empty code) and every language file found.</summary>
    public IReadOnlyList<Choice<string>> LanguageChoices { get; }

    /// <summary>Says that a language applies after the next start and where more language files go.</summary>
    public string LanguageHint { get; }

    /// <summary>The best size of a logo and the limits of the file.</summary>
    public string LogoHint { get; }

    /// <summary>Which logo is in use, or why the chosen picture was not taken.</summary>
    public string LogoMessage
    {
        get => _logoMessage;
        private set => SetProperty(ref _logoMessage, value);
    }

    /// <summary>Asks the operator for a picture file (set by the window); <c>null</c> when nothing was chosen.</summary>
    public Func<string?>? PickLogoFile { get; set; }

    /// <summary>Called after the logo was replaced or removed, so the main window shows the new one at once.</summary>
    public Action? LogoChanged { get; set; }

    public IRelayCommand ChooseLogoCommand { get; }

    public IRelayCommand ResetLogoCommand { get; }

    /// <summary>The code of the language (empty: like Windows).</summary>
    public string Language
    {
        get => _language;
        set
        {
            Set(ref _language, value ?? string.Empty);
            OnPropertyChanged(nameof(LanguageChanged));
        }
    }

    /// <summary>Whether another language is chosen than the one saved; it applies after the next start.</summary>
    public bool LanguageChanged => !string.Equals(_language.Trim(), _services.Settings.Language ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the program looks for updates: an https address (GitHub repository or feed) or a full folder path; empty means the default, the GitHub releases.</summary>
    public string UpdateUrl
    {
        get => _updateUrl;
        set => Set(ref _updateUrl, value);
    }

    /// <summary>The release channel of this board (empty: the standard channel).</summary>
    public string UpdateChannel
    {
        get => _updateChannel;
        set => Set(ref _updateChannel, value);
    }

    /// <summary>Whether settings that other boards send over the home network are taken over.</summary>
    public bool SyncReceive
    {
        get => _syncReceive;
        set => Set(ref _syncReceive, value);
    }

    /// <summary>The passphrase the boards of the home network share (signs the messages; never sent).</summary>
    public string SyncPassphrase
    {
        get => _syncPassphrase;
        set => Set(ref _syncPassphrase, value ?? string.Empty);
    }

    /// <summary>Sends settings to the network (set by the program): the settings, the passphrase; returns how many networks it went to.</summary>
    public Func<SharedSettings, string, Task<int>>? SendToNetwork { get; set; }

    /// <summary>"Einstellungen ans Heimnetzwerk senden": sends what is typed here, plus the colours in use.</summary>
    public IAsyncRelayCommand SendToNetworkCommand => _sendCommand;

    /// <summary>Whether this program was installed by the setup; only such an installation looks for updates.</summary>
    public bool IsInstalled { get; init; } = Updates.InstallLocation.IsInstalled();

    /// <summary>Whether something that applies only after the next start was changed and saved (language, updates).</summary>
    public bool RestartNeeded { get; private set; }

    // --- State ---

    /// <summary>What is wrong, by field name (<c>BaseUrl</c>, <c>StartScore</c>, …), with the text.</summary>
    public IReadOnlyDictionary<string, string> Errors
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

    /// <summary>The line under the form: the result of saving or of the connection test.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool IsTesting
    {
        get => _isTesting;
        private set
        {
            if (SetProperty(ref _isTesting, value))
            {
                _testCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Raised when the dialog should close (saved or cancelled).</summary>
    public event EventHandler? Closing;

    /// <summary>Set when the dialog was closed by saving.</summary>
    public bool Saved { get; private set; }

    public IRelayCommand SaveCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IAsyncRelayCommand TestConnectionCommand => _testCommand;

    // --- Validation and saving ---

    /// <summary>Checks every field; the result is also kept in <see cref="Errors"/>.</summary>
    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (!string.IsNullOrWhiteSpace(_baseUrl) && !ReceiverEndpoint.Create(_baseUrl, null, AppServices.AllowInsecureLocalhost).IsSuccess)
        {
            errors[nameof(BaseUrl)] = Strings.Get("Settings.Error.Url");
        }

        if (!string.IsNullOrWhiteSpace(_device) && SettingsSanitizer.CleanDevice(_device) != _device.Trim())
        {
            errors[nameof(Device)] = Strings.Get("Settings.Error.Device");
        }

        if (!string.IsNullOrWhiteSpace(_timeZoneId) && !TimeZones.Contains(_timeZoneId.Trim()))
        {
            errors[nameof(TimeZoneId)] = Strings.Get("Settings.Error.TimeZone");
        }

        if (!string.IsNullOrEmpty(_token) && TokenRules.Problem(_token) is not null)
        {
            errors[nameof(Token)] = Strings.Get("Settings.Error.Token");
        }

        var start = Number(_startScore, nameof(StartScore), errors);
        var legs = Number(_legsToWin, nameof(LegsToWin), errors) is null ? null : LegsInput.ToLegsToWin(_format, _legsToWin);
        if (legs is null && !errors.ContainsKey(nameof(LegsToWin)))
        {
            errors[nameof(LegsToWin)] = Strings.Get("Settings.Error.BestOfOdd");
        }
        var maxLegs = Optional(_maxLegs, nameof(MaxLegs), errors);
        var sets = Optional(_setsToWin, nameof(SetsToWin), errors);
        var rounds = Optional(_maxRounds, nameof(MaxRounds), errors);
        if (start is { } sc && legs is { } lw && !errors.ContainsKey(nameof(MaxLegs)) && !errors.ContainsKey(nameof(SetsToWin)) && !errors.ContainsKey(nameof(MaxRounds)))
        {
            var rules = GameRules.Create(sc, _in, _out, _bull, _format, lw, maxLegs, sets, rounds);
            if (!rules.IsSuccess)
            {
                errors[rules.Error.Code switch
                {
                    "game.start_score" => nameof(StartScore),
                    "game.legs_to_win" => nameof(LegsToWin),
                    "game.max_legs" => nameof(MaxLegs),
                    "game.sets_to_win" => nameof(SetsToWin),
                    "game.max_rounds" => nameof(MaxRounds),
                    _ => "Rules",
                }] = Strings.Get("Settings.Error.Rules");
            }
        }

        var pause = Number(_pause, nameof(ComputerPause), errors);
        if (pause is { } p && p is < 0 or > AppSettings.MaxThrowPauseMs)
        {
            errors[nameof(ComputerPause)] = Strings.Format("Settings.Error.Pause", AppSettings.MaxThrowPauseMs);
        }

        var history = Number(_historyLimit, nameof(HistoryLimit), errors);
        if (history is < 0)
        {
            errors[nameof(HistoryLimit)] = Strings.Get("Settings.Error.History");
        }

        if (!string.IsNullOrWhiteSpace(_csvDirectory) && (_csvDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !IsPathUsable(_csvDirectory.Trim())))
        {
            errors[nameof(CsvDirectory)] = Strings.Get("Settings.Error.CsvDirectory");
        }

        if (!string.IsNullOrWhiteSpace(_sharedStatsDirectory) && (_sharedStatsDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(_sharedStatsDirectory.Trim())))
        {
            errors[nameof(SharedStatsDirectory)] = Strings.Get("Settings.Error.SharedStatsDirectory");
        }

        if (!string.IsNullOrWhiteSpace(_updateUrl) && !SettingsSanitizer.IsUpdateSource(_updateUrl.Trim()))
        {
            errors[nameof(UpdateUrl)] = Strings.Get("Settings.Error.UpdateUrl");
        }

        if (!string.IsNullOrWhiteSpace(_updateChannel) && !SettingsSanitizer.IsUpdateChannel(_updateChannel.Trim()))
        {
            errors[nameof(UpdateChannel)] = Strings.Get("Settings.Error.UpdateChannel");
        }

        if (!string.IsNullOrWhiteSpace(_syncPassphrase) && !SettingsSharing.IsUsablePassphrase(_syncPassphrase))
        {
            errors[nameof(SyncPassphrase)] = Strings.Format("Settings.Error.Passphrase", SettingsSharing.MinPassphraseLength);
        }

        if (!Shortcuts.Validate())
        {
            errors[nameof(Shortcuts)] = Strings.Get("Settings.Tab.Shortcuts");
        }

        Errors = errors;
        return errors;
    }

    /// <summary>Validates, then saves the settings and a new token; closes the dialog on success. Returns whether everything was saved.</summary>
    public bool Save()
    {
        if (Validate().Count > 0)
        {
            Status = Strings.Get("Settings.Status.Invalid");
            return false;
        }

        var before = _services.Settings;
        var saved = _services.UpdateSettings(ToSettings());
        if (!saved.IsSaved)
        {
            Status = saved.Status == SaveStatus.BlockedByNewerVersion ? Strings.Get("Settings.Status.NewerFile") : Strings.Format("Settings.Status.SaveFailed", saved.Detail ?? string.Empty);
            return false;
        }

        if (!string.IsNullOrEmpty(_token))
        {
            var tokenSaved = _services.UpdateToken(_token);
            if (!tokenSaved.IsSaved)
            {
                Status = Strings.Get("Settings.Status.TokenFailed");
                return false;
            }

            Token = string.Empty;
            OnPropertyChanged(nameof(HasSavedToken));
        }

        var after = _services.Settings;
        RestartNeeded = !string.Equals(before.Language, after.Language, StringComparison.Ordinal)
            || before.AutoUpdate != after.AutoUpdate
            || !string.Equals(before.UpdateUrl, after.UpdateUrl, StringComparison.Ordinal)
            || !string.Equals(before.UpdateChannel, after.UpdateChannel, StringComparison.Ordinal);
        Saved = true;
        Status = Strings.Get("Settings.Status.Saved");
        Closing?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The settings as typed (call after <see cref="Validate"/>).</summary>
    public AppSettings ToSettings()
    {
        var current = _services.Settings;
        return current with
        {
            BaseUrl = string.IsNullOrWhiteSpace(_baseUrl) ? null : _baseUrl.Trim(),
            Device = string.IsNullOrWhiteSpace(_device) ? null : _device.Trim(),
            TimeZoneId = string.IsNullOrWhiteSpace(_timeZoneId) ? null : _timeZoneId.Trim(),
            Rules = new RuleDefaults(
                Parse(_startScore) ?? 501,
                _in,
                _out,
                _bull,
                _format,
                LegsInput.ToLegsToWin(_format, _legsToWin) ?? 2,
                Parse(_maxLegs),
                Parse(_setsToWin),
                Parse(_maxRounds),
                _changeStarter),
            ImpossibleScores = _impossible,
            ComputerThrowPauseMs = Parse(_pause) ?? AppSettings.DefaultThrowPauseMs,
            HistoryLimit = Parse(_historyLimit) ?? 0,
            Csv = new CsvSettings(_csvAutoSave, string.IsNullOrWhiteSpace(_csvDirectory) ? null : _csvDirectory.Trim()),
            SharedStatsDirectory = string.IsNullOrWhiteSpace(_sharedStatsDirectory) ? null : _sharedStatsDirectory.Trim(),
            Shortcuts = Shortcuts.ToBindings(),
            ShortcutsRevision = AppSettings.CurrentShortcutsRevision,
            Language = string.IsNullOrWhiteSpace(_language) ? null : _language.Trim(),
            AutoUpdate = _autoUpdate,
            UpdateUrl = AppSettings.ResolveUpdateUrl(_updateUrl) is var url && url != AppSettings.DefaultUpdateUrl ? url : null,
            UpdateChannel = string.IsNullOrWhiteSpace(_updateChannel) ? null : _updateChannel.Trim(),
            SyncReceive = _syncReceive,
            SyncPassphrase = string.IsNullOrWhiteSpace(_syncPassphrase) ? null : _syncPassphrase.Trim(),
        };
    }

    /// <summary>Sends the values of this dialog (not yet saved) and the colours in use to the other boards.</summary>
    public async Task SendToNetworkAsync()
    {
        if (SendToNetwork is null)
        {
            Status = Strings.Get("Settings.Net.Unavailable");
            return;
        }

        if (!SettingsSharing.IsUsablePassphrase(_syncPassphrase))
        {
            Status = Strings.Format("Settings.Net.NeedPassphrase", SettingsSharing.MinPassphraseLength);
            return;
        }

        if (Validate().Count > 0)
        {
            Status = Strings.Get("Settings.Status.Invalid");
            return;
        }

        _isSending = true;
        _sendCommand.NotifyCanExecuteChanged();
        try
        {
            var sent = await SendToNetwork(SettingsSharing.From(ToSettings()), _syncPassphrase.Trim()).ConfigureAwait(true);
            Status = sent > 0 ? Strings.Format("Settings.Net.Sent", sent) : Strings.Get("Settings.Net.NothingSent");
        }
        finally
        {
            _isSending = false;
            _sendCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>"Verbindung testen": reads the capabilities with the address and token as typed (the saved token if none is typed).</summary>
    public async Task TestConnectionAsync()
    {
        IsTesting = true;
        Status = Strings.Get("Settings.Test.Running");
        try
        {
            var token = string.IsNullOrEmpty(_token) ? _services.TokenHolder.Token : _token;
            var result = await _services.TestConnectionAsync(_baseUrl.Trim(), token).ConfigureAwait(true);
            Status = Describe(result);
        }
        finally
        {
            IsTesting = false;
        }
    }

    /// <summary>The sentence for a test result.</summary>
    public static string Describe(ConnectionTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            ConnectionOutcome.Ok => Strings.Format("Settings.Test.Ok", string.Join(", ", result.Capabilities!.Protocol), result.Capabilities.DetailLevels.Count),
            ConnectionOutcome.NoAddress => Strings.Get("Settings.Test.NoAddress"),
            ConnectionOutcome.InvalidAddress => Strings.Get("Settings.Test.InvalidAddress"),
            ConnectionOutcome.NoToken => Strings.Get("Settings.Test.NoToken"),
            ConnectionOutcome.Unreachable => Strings.Get("Settings.Test.Unreachable"),
            ConnectionOutcome.Unauthorized => Strings.Get("Settings.Test.Unauthorized"),
            ConnectionOutcome.NotAReceiver => Strings.Get("Settings.Test.NotAReceiver"),
            ConnectionOutcome.UnsupportedProtocol => Strings.Format("Settings.Test.UnsupportedProtocol", result.Detail ?? string.Empty),
            _ => result.Outcome.ToString(),
        };
    }

    // --- Logo ---

    // A logo is a file, not a setting: it is replaced at once and Cancel does not undo it.
    private void ChooseLogo()
    {
        if (PickLogoFile?.Invoke() is not { } file)
        {
            return;
        }

        var problem = LogoLoader.Import(file, _services.Paths.LogoDirectory);
        if (problem == LogoProblem.None)
        {
            LogoChanged?.Invoke();
            LogoMessage = Strings.Get("Settings.Logo.Replaced");
            ResetLogoCommand.NotifyCanExecuteChanged();
            return;
        }

        LogoMessage = Strings.Get(problem switch
        {
            LogoProblem.TooLarge => "Settings.Logo.TooLarge",
            LogoProblem.TooManyPixels => "Settings.Logo.TooManyPixels",
            LogoProblem.CannotCopy => "Settings.Logo.CannotCopy",
            _ => "Settings.Logo.NotAnImage",
        });
    }

    private void ResetLogo()
    {
        if (!LogoLoader.Remove(_services.Paths.LogoDirectory))
        {
            LogoMessage = Strings.Get("Settings.Logo.CannotCopy");
            return;
        }

        LogoChanged?.Invoke();
        LogoMessage = LogoState();
        ResetLogoCommand.NotifyCanExecuteChanged();
    }

    private string LogoState() => Strings.Get(LogoLoader.HasOwn(_services.Paths.LogoDirectory) ? "Settings.Logo.Own" : "Settings.Logo.BuiltIn");

    // --- Helpers ---

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name))
        {
            return false;
        }

        if (_errors.ContainsKey(name!))
        {
            Errors = _errors.Where(e => e.Key != name).ToDictionary(e => e.Key, e => e.Value);
        }

        return true;
    }

    private static string Text(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static int? Parse(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int? Number(string text, string field, Dictionary<string, string> errors)
    {
        var n = Parse(text);
        if (n is null)
        {
            errors[field] = Strings.Get("Settings.Error.Number");
        }

        return n;
    }

    private static int? Optional(string text, string field, Dictionary<string, string> errors) =>
        string.IsNullOrWhiteSpace(text) ? null : Number(text, field, errors);

    private static bool IsPathUsable(string path)
    {
        try
        {
            _ = Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
