using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Input;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>
/// The match that is being played: the input line with the calculator, the score table of the running leg with one column
/// per player, the remaining scores and the hints. It also keeps the match connected to the rest: every change is queued for the receiver
/// (<see cref="SyncOrchestrator"/>), written to <c>session.json</c> / the history and, at the end of a leg, to the CSV file.
/// </summary>
public sealed partial class MatchViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly MatchMetadata _metadata;
    private readonly SessionRecorder _recorder;
    private readonly CsvAutoSaver _csv;
    private string _inputText = string.Empty;
    private string _hint = string.Empty;
    private bool _hintIsWarning;
    private IReadOnlyList<int>? _pendingCheckout;
    private IReadOnlyList<string> _remaining = [];
    private IReadOnlyList<RemainingCell> _remainingCells = [];
    private IReadOnlyList<StatisticsPanel> _panels = [];
    private IReadOnlyList<string> _statisticKeys;
    private bool _disposed;
    private bool _endRequested;
    private Decision? _decision;
    private (int Leg, int Round, int Side)? _cursor;
    private readonly ComDriver _com;
    private bool _abortAsked;
    private bool _editing;
    private bool _showSummary;
    private bool _wasFinished;
    private MatchSummary? _summary;
    private string? _legShotText;
    private int _checkoutLegs;

    public MatchViewModel(AppServices services, MatchSession session, MatchMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        _services = services;
        _statisticKeys = services.Settings.DisplayOptions.StatisticKeys ?? StatisticsCatalog.Defaults;
        Session = session;
        _metadata = metadata ?? new MatchMetadata();

        SubmitCommand = new RelayCommand(() => Submit(), () => CanEnterScores);
        UndoCommand = new RelayCommand(() => Undo());
        EscapeCommand = new RelayCommand(() => Escape());
        RedoCommand = new RelayCommand(() => Redo());
        ToggleSummaryCommand = new RelayCommand(() => ToggleSummary(), () => IsFinished);
        BustCommand = new RelayCommand(() => Bust(), () => CanEnterScores);
        StartCommand = new RelayCommand<int>(side => Start(side));
        ConfirmCheckoutCommand = new RelayCommand<int>(darts => ConfirmCheckout(darts));
        CancelCheckoutCommand = new RelayCommand(CancelCheckout);
        ChooseCommand = new RelayCommand<int>(number => Choose(number), number => CanChoose(number));
        RequestEndMatchCommand = new RelayCommand(() => RequestEndMatch(), () => Phase == MatchPhase.Running);

        _recorder = new SessionRecorder(services.Sessions, session, () => _metadata, services.History, () => services.Settings.HistoryLimit, services.Writer);
        _csv = new CsvAutoSaver(
            services.Csv,
            session,
            () => new CsvMatchInfo(
                _metadata.Event,
                _metadata.MatchNumber,
                _metadata.FixtureId,
                _metadata.Ranked,
                services.Outbox.Revisions.TryGetValue(session.Snapshot.MatchId.ToString("D"), out var revision) ? revision : null,
                session.ChangeStarterAtNewSet,
                session.RecordThrowers),
            () => services.Settings.CsvOptions);
        _com = new ComDriver(session, services.AimPlanner, services.Random, services.Scheduler, () => services.Settings.ComputerThrowPauseMs, OnComChanged);
        SaveCsvCommand = new RelayCommand(() => SaveCsv(), () => Phase != MatchPhase.Setup);
        RequestAbortComputerCommand = new RelayCommand(() => RequestAbortComputer(), () => _com.IsComputerToThrow && !_com.IsPaused);
        ResumeComputerCommand = new RelayCommand(() => ResumeComputer(), () => _com.IsComputerToThrow && _com.IsPaused);
        services.Sync.Attach(session, _metadata);
        session.MatchChanged += OnChanged;
        _checkoutLegs = CheckoutLegCount(session.Snapshot);
        Refresh();
    }

    /// <summary>The match itself.</summary>
    public MatchSession Session { get; }

    public MatchMetadata Metadata => _metadata;

    public ObservableCollection<ScoreRow> Rows { get; } = [];

    /// <summary>The rows above the line being played: <see cref="Rows"/> without the unfinished last round of the running leg.</summary>
    public IReadOnlyList<ScoreRow> CompletedRows => _completedRows;

    /// <summary>
    /// The round being played: the unfinished last round of the running leg (the visits already in it, the cell to throw empty), or an
    /// empty round when every side has thrown. The input sits in its cell, so a visit is typed where it will stand.
    /// </summary>
    public ScoreRow PendingRow
    {
        get => _pendingRow;
        private set => SetProperty(ref _pendingRow, value);
    }

    /// <summary>The score every side starts the leg with (the first line of the table).</summary>
    public IReadOnlyList<string> StartScores =>
        [.. Session.Snapshot.Sides.Select(side => (side.StartScore ?? Session.Snapshot.Rules.StartScore).ToString(System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>The grid column of the input cell: under the scored column of the side that throws next.</summary>
    public int InputColumn => TableColumns.InputColumn(SideToThrow);

    /// <summary>The darts thrown when the side to throw has entered its next visit (3, 6, 9, ...).</summary>
    public string InputDarts
    {
        get
        {
            var snapshot = Session.Snapshot;
            var thrown = snapshot.CurrentLeg is { } leg && SideToThrow is { } side ? leg.Visits.Count(v => v.SideIndex == side) : 0;
            return ((thrown + 1) * 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public string StartThird => StartScores.Count > 2 ? StartScores[2] : string.Empty;

    public System.Windows.GridLength SecondDartsWidth => TableColumns.SecondDarts(Session.Snapshot.Sides.Count);

    public System.Windows.GridLength ThirdScoredWidth => TableColumns.ThirdScored(Session.Snapshot.Sides.Count);

    public System.Windows.GridLength ThirdToGoWidth => TableColumns.ThirdToGo(Session.Snapshot.Sides.Count);

    public IReadOnlyList<string> PlayerNames => [.. Session.Snapshot.Sides.Select(s => s.Name)];

    /// <summary>The remaining score of every side, as text.</summary>
    public IReadOnlyList<string> Remaining
    {
        get => _remaining;
        private set => SetProperty(ref _remaining, value);
    }

    /// <summary>The remaining scores with the mark for the side that throws next (the row under the header).</summary>
    public IReadOnlyList<RemainingCell> RemainingCells
    {
        get => _remainingCells;
        private set => SetProperty(ref _remainingCells, value);
    }

    /// <summary>The statistics of every side over the whole match, with the figures chosen in <see cref="StatisticKeys"/>.</summary>
    public IReadOnlyList<StatisticsPanel> Panels
    {
        get => _panels;
        private set => SetProperty(ref _panels, value);
    }

    /// <summary>The figures of the two small lines under the remaining score with three players.</summary>
    public static IReadOnlyList<string> MinimalStatisticKeys { get; } = ["average", "first_9", "best_leg", "high_finish"];

    /// <summary>What the header shows under each name with three players: the legs won (with sets: sets and the legs of the set).</summary>
    public IReadOnlyList<string> SideScoreTexts
    {
        get
        {
            var result = Session.Snapshot.Result;
            var legsOfSet = result.SetScores is { Count: > 0 } sets ? sets[^1] : null;
            return [.. Enumerable.Range(0, result.Legs.Count).Select(side => result.Sets is { } won
                ? Strings.Format("Match.SideSetsLegs", won[side], legsOfSet?[side] ?? 0)
                : Strings.Format("Match.SideLegs", result.Legs[side]))];
        }
    }

    /// <summary>The summary of a finished match, or <c>null</c> while it runs.</summary>
    public MatchSummary? Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Whether the summary is shown instead of the score table: when the match has ended, until the operator asks for the table.</summary>
    public bool IsSummaryVisible => IsFinished && _showSummary && !HasLegShot;

    public bool IsTableVisible => !IsSummaryVisible;

    /// <summary>The way back to the summary; on the summary itself there is no button (the menu still toggles).</summary>
    public bool IsSummaryToggleVisible => IsFinished && !HasLegShot && !IsSummaryVisible;

    /// <summary>Switches between the summary and the score table of a finished match.</summary>
    public IRelayCommand ToggleSummaryCommand { get; }

    /// <summary>Switches between the summary and the score table; only a finished match has a summary.</summary>
    public bool ToggleSummary()
    {
        if (!IsFinished || HasLegShot)
        {
            return false;
        }

        _showSummary = !_showSummary;
        Refresh();
        return true;
    }

    /// <summary>Shows a leg of the finished match in the score table (a click on its row in the summary).</summary>
    public bool ShowLeg(int legIndex)
    {
        var snapshot = Session.Snapshot;
        if (legIndex < 0 || legIndex >= snapshot.Legs.Count || snapshot.Legs[legIndex].Visits.Count == 0)
        {
            return false;
        }

        var side = snapshot.Legs[legIndex].Visits[0].SideIndex;
        _cursor = null;
        _editing = false;
        _showSummary = false;
        return SelectCell(legIndex, 0, side) || RefreshAndTrue();
    }

    private bool RefreshAndTrue()
    {
        Refresh();
        return true;
    }

    /// <summary>The figures the panels show (keys of <see cref="StatisticsCatalog"/>).</summary>
    public IReadOnlyList<string> StatisticKeys
    {
        get => _statisticKeys;
        set
        {
            if (SetProperty(ref _statisticKeys, value))
            {
                RebuildPanels();
            }
        }
    }

    /// <summary>The side that throws next, or <c>null</c> (no leg running, waiting for a decision, over).</summary>
    public int? SideToThrow => Session.Snapshot.SideToThrow;

    public MatchPhase Phase => Session.Snapshot.Phase;

    public bool IsAwaitingStarter => Phase == MatchPhase.Setup;

    public bool IsFinished => Phase == MatchPhase.Finished;

    public bool IsAwaitingRoundLimitDecision => Session.Snapshot.IsAwaitingRoundLimitDecision;

    /// <summary>The buttons to choose who throws first.</summary>
    public IReadOnlyList<StarterChoice> StarterChoices => [.. Session.Snapshot.Sides.Select((s, i) => new StarterChoice(i, s.Name))];

    /// <summary>The number of the leg shown (the running one, or the last).</summary>
    public int LegNumber => Session.Snapshot.Legs.Count > 0 ? Session.Snapshot.Legs[ShowsEndedLeg(Session.Snapshot) ? ^2 : ^1].Number : 0;

    /// <summary>The score of the match for the header (<c>1 : 1</c>): the sets if the match is played in sets, else the legs.</summary>
    public string ScoreText
    {
        get
        {
            var result = Session.Snapshot.Result;
            return string.Join(" : ", result.Sets ?? result.Legs);
        }
    }

    /// <summary>With sets: the legs won in the set that is being played (<c>Legs 2 : 1</c>), under the sets in the header; empty without sets.</summary>
    public string SetLegsText =>
        Session.Snapshot.Result.SetScores is { Count: > 0 } sets ? Strings.Format("Match.LegsInSet", string.Join(" : ", sets[^1])) : string.Empty;

    /// <summary>The line under the score in the header: the leg, the start score with the out rule, and the format (<c>Leg 3 · 501 Double Out · Best of 5</c>).</summary>
    public string InfoText
    {
        get
        {
            var rules = Session.Snapshot.Rules;
            var parts = new List<string>();
            if (LegNumber > 0)
            {
                parts.Add(Strings.Format("Match.Leg", LegNumber));
            }

            var outName = Strings.Get(rules.Out switch
            {
                OutRule.Straight => "Rule.Straight",
                OutRule.Master => "Rule.Master",
                _ => "Rule.Double",
            });
            parts.Add(string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{rules.StartScore} {outName} Out"));

            var target = rules.SetsToWin ?? rules.LegsToWin;
            var unit = rules.SetsToWin is null ? string.Empty : " Sets";
            parts.Add(rules.Format == MatchFormat.BestOf
                ? string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{Strings.Get("Rule.BestOf")} {(2 * target) - 1}{unit}")
                : string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{Strings.Get("Rule.FirstTo")} {target}{unit}"));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>What is typed: a number or a sum of darts such as <c>T20+D10+5</c>.</summary>
    public string InputText
    {
        get => _inputText;
        set
        {
            if (SetProperty(ref _inputText, value) && _hint.Length > 0)
            {
                // Typing goes on after a hint: the hint stays until the next try.
                OnPropertyChanged(nameof(Hint));
            }
        }
    }

    /// <summary>The line under the input: why a try was refused, or a warning; empty if all is well.</summary>
    public string Hint
    {
        get => _hint;
        private set => SetProperty(ref _hint, value);
    }

    public bool HintIsWarning
    {
        get => _hintIsWarning;
        private set => SetProperty(ref _hintIsWarning, value);
    }

    /// <summary>The numbers of darts that could have finished the leg; set while the dart count is asked.</summary>
    public IReadOnlyList<int>? PendingCheckout
    {
        get => _pendingCheckout;
        private set
        {
            if (SetProperty(ref _pendingCheckout, value))
            {
                OnPropertyChanged(nameof(HasPendingCheckout));
                UpdateDecision();
                NotifyCommands();
            }
        }
    }

    public bool HasPendingCheckout => _pendingCheckout is not null;

    /// <summary>Whether a visit can be entered now: the match runs, nothing is waiting for a decision.</summary>
    public bool CanEnterScores => Phase == MatchPhase.Running && !IsAwaitingRoundLimitDecision && !HasPendingCheckout && !HasLegShot && !Session.ThrowersPending && !_com.BlocksInput;

    /// <summary>Whether the "Game Shot" notice at the end of a leg waits for OK (next leg) or Cancel (take the finish back).</summary>
    public bool HasLegShot => _legShotText is not null;

    /// <summary>
    /// Shows the "Game Shot" notice as a message box (set by the application): gets the text and a callback that is told whether the operator
    /// pressed OK (next leg) or Cancel (take the finish back). Without it the notice is a question in the panel of the decisions.
    /// </summary>
    public Action<string, Action<bool>>? PromptLegShot { get; set; }

    /// <summary>Whether the question panel shows the open decision (not the "Game Shot" notice, when a message box asks it).</summary>
    public bool IsDecisionVisible => _decision is not null && !(_decision.Kind == DecisionKind.LegShot && PromptLegShot is not null);

    private static int CheckoutLegCount(MatchSnapshot snapshot) => snapshot.Legs.Count(l => l.EndedBy == LegEnd.Checkout);

    /// <summary>The darts the computer has thrown in the visit that is under way, as sector names.</summary>
    public IReadOnlyList<string> ComputerDarts => [.. _com.Darts];

    /// <summary>The darts as one line (<c>T20 · 19 · D8</c>), empty when the computer is not throwing.</summary>
    public string ComputerDartsText => string.Join(" · ", _com.Darts);

    /// <summary>Whether the computer is to throw (and not stopped).</summary>
    public bool IsComputerThrowing => _com.BlocksInput;

    /// <summary>Whether the computer was stopped and waits for the visit to be entered or for "weiterwerfen".</summary>
    public bool IsComputerStopped => _com.IsComputerToThrow && _com.IsPaused;

    /// <summary>Writes the CSV file of the match now (Match, Save CSV now; also a shortcut), whatever the auto-save setting says.</summary>
    public IRelayCommand SaveCsvCommand { get; }

    /// <summary>Saves the CSV file now and says where it went, or why it did not work. Returns whether it was written.</summary>
    public bool SaveCsv()
    {
        if (Phase == MatchPhase.Setup)
        {
            Say(Strings.Get("Hint.NotRunning"), false);
            return false;
        }

        var result = _csv.SaveNow();
        if (result.IsSaved)
        {
            Say(Strings.Format("Hint.CsvSaved", _services.Csv.PathFor(Session.Snapshot)), false);
            return true;
        }

        Say(Strings.Format("Hint.CsvFailed", result.Detail ?? result.Status.ToString()), true);
        return false;
    }

    public IRelayCommand RequestAbortComputerCommand { get; }

    public IRelayCommand ResumeComputerCommand { get; }

    /// <summary>Asks whether the computer should stop; it waits meanwhile. The answers are "anhalten" and "weiterwerfen".</summary>
    public bool RequestAbortComputer()
    {
        if (!_com.IsComputerToThrow || _com.IsPaused)
        {
            return false;
        }

        _com.Pause();
        _abortAsked = true;
        UpdateDecision();
        return true;
    }

    /// <summary>Lets the computer throw again after it was stopped.</summary>
    public bool ResumeComputer()
    {
        if (!_com.IsComputerToThrow || !_com.IsPaused)
        {
            return false;
        }

        _abortAsked = false;
        _com.Resume();
        UpdateDecision();
        return true;
    }

    private void OnComChanged()
    {
        OnPropertyChanged(nameof(ComputerDarts));
        OnPropertyChanged(nameof(ComputerDartsText));
        OnPropertyChanged(nameof(IsComputerThrowing));
        OnPropertyChanged(nameof(IsComputerStopped));
        NotifyCommands();
        SaveCsvCommand.NotifyCanExecuteChanged();
        RequestAbortComputerCommand.NotifyCanExecuteChanged();
        ResumeComputerCommand.NotifyCanExecuteChanged();
    }

    public IRelayCommand SubmitCommand { get; }

    public IRelayCommand UndoCommand { get; }

    /// <summary>Brings back the step that was taken back (Ctrl+Y).</summary>
    public IRelayCommand RedoCommand { get; }

    public IRelayCommand BustCommand { get; }

    public IRelayCommand<int> StartCommand { get; }

    public IRelayCommand<int> ConfirmCheckoutCommand { get; }

    public IRelayCommand CancelCheckoutCommand { get; }

    /// <summary>Answers the question that is open by the number of the answer (1, 2, 3, …): the keys 1 to 4.</summary>
    public IRelayCommand<int> ChooseCommand { get; }

    /// <summary>Opens the question how the match ended (Match, End match).</summary>
    public IRelayCommand RequestEndMatchCommand { get; }

    // --- Commands ---

    /// <summary>Chooses who throws first and begins the match.</summary>
    public bool Start(int side)
    {
        var result = Session.Start(side);
        if (result.Status != EntryStatus.Accepted)
        {
            Say(MatchTexts.Describe(result.Rejection), false);
            return false;
        }

        Say(string.Empty, false);
        return true;
    }

    /// <summary>Reads the input as a visit and enters it (Enter). A refused input stays in the line with a hint.</summary>
    public bool Submit()
    {
        if (HasLegShot)
        {
            // Enter confirms the notice at the end of a leg.
            return AcceptLegShot();
        }

        if (_cursor is not null)
        {
            if (_editing)
            {
                return CommitEdit();
            }

            if (string.IsNullOrWhiteSpace(_inputText))
            {
                return BeginEdit();
            }

            _cursor = null;
            Refresh();
        }

        if (!CanEnterScores)
        {
            Say(Strings.Get(HasPendingCheckout ? "Hint.PendingCheckout" : IsAwaitingRoundLimitDecision ? "Hint.RoundLimit" : Session.ThrowersPending ? "Hint.ThrowersPending" : "Hint.NotRunning"), false);
            return false;
        }

        int scored;
        var typed = _inputText.Trim();
        if (_leftScoreMode && typed.Length is >= 1 and <= 4 && typed.All(char.IsAsciiDigit))
        {
            // The rest that is left can be higher than a visit (up to the start score), so it is not read as a visit.
            scored = int.Parse(typed, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            var parsed = ScoreExpression.Parse(_inputText);
            if (!parsed.IsSuccess)
            {
                Say(MatchTexts.DescribeParse(parsed.Error!), false);
                return false;
            }

            scored = parsed.Value!.Total;
        }

        if (_leftScoreMode)
        {
            scored = LeftBefore() - scored;
            if (scored is < 0 or > 180)
            {
                // The mode and the typed rest are dropped, otherwise every later entry or shortcut is read as a rest again and refused.
                _leftScoreMode = false;
                InputText = string.Empty;
                Say(Strings.Get(scored < 0 ? "Hint.ExceedsRemaining" : "Hint.TooHigh"), false);
                return false;
            }
        }

        var policy = _services.Settings.ImpossibleScores;
        var result = Session.EnterScore(scored, policy);
        switch (result.Status)
        {
            case EntryStatus.Rejected:
                Say(MatchTexts.Describe(result.Rejection), false);
                return false;
            case EntryStatus.CheckoutCandidate:
                _leftScoreMode = false;
                InputText = string.Empty;
                Say(string.Empty, false);
                PendingCheckout = result.CheckoutDartCounts;
                return true;
            default:
                _leftScoreMode = false;
                InputText = string.Empty;
                Say(result.Warning is null ? string.Empty : MatchTexts.Describe(result.Warning), result.Warning is not null);
                return true;
        }
    }

    private bool _leftScoreMode;

    private int LeftBefore() =>
        Session.Snapshot.CurrentLeg is { } leg && SideToThrow is { } side ? leg.Remaining[side] : 0;

    /// <summary>
    /// "Left Score": a number already typed is taken as the score that is left, and the score thrown is worked out from it. With nothing typed
    /// the key switches a mode on: the next number typed is the score that is left (switched off again by the key or the entry).
    /// </summary>
    public bool ToggleLeftScore()
    {
        if (!CanEnterScores)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_inputText) && !_editing)
        {
            _leftScoreMode = true;
            var entered = Submit();
            _leftScoreMode = false;
            return entered;
        }

        _leftScoreMode = !_leftScoreMode;
        Say(_leftScoreMode ? Strings.Get("Hint.LeftScoreOn") : string.Empty, false);
        return true;
    }

    /// <summary>Enters a fixed score as a visit (a key bound to a score).</summary>
    public bool EnterValue(int score)
    {
        // A key bound to a score is a visit, never a rest.
        _leftScoreMode = false;
        InputText = score.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Submit();
    }

    /// <summary>"Rest in N darts": takes the remaining score of the side to throw as a checkout with that many darts.</summary>
    public bool CheckoutRemaining(int darts)
    {
        _leftScoreMode = false;
        if (_cursor is not null)
        {
            // A selected cell is corrected, like a typed score: the key counts for the thrower of that cell, not for the one to throw.
            return CheckoutInCell(darts);
        }

        if (!CanEnterScores)
        {
            Say(Strings.Get(HasPendingCheckout ? "Hint.PendingCheckout" : IsAwaitingRoundLimitDecision ? "Hint.RoundLimit" : Session.ThrowersPending ? "Hint.ThrowersPending" : "Hint.NotRunning"), false);
            return false;
        }

        var result = Session.CheckoutRemaining(darts);
        if (result.Status != EntryStatus.Accepted)
        {
            Say(Strings.Format("Hint.RestInDarts", darts), false);
            return false;
        }

        InputText = string.Empty;
        Say(string.Empty, false);
        return true;
    }

    /// <summary>
    /// "Previous leg": takes visits back until the running leg is empty, or, if it already is, until the leg before it is running again.
    /// Returns whether anything was taken back.
    /// </summary>
    public bool UndoLeg()
    {
        CancelCheckout();
        _endRequested = false;
        var snapshot = Session.Snapshot;
        var legs = snapshot.Legs.Count;
        var startedEmpty = snapshot.Legs.Count > 0 && snapshot.Legs[^1].Visits.Count == 0;
        var any = false;
        for (var i = 0; i < 1000; i++)
        {
            if (Session.Undo().Status != EntryStatus.Accepted)
            {
                break;
            }

            any = true;
            var now = Session.Snapshot;
            if (startedEmpty ? now.Legs.Count < legs : now.Legs.Count > 0 && now.Legs[^1].Visits.Count == 0 && now.Legs.Count == legs)
            {
                break;
            }
        }

        InputText = string.Empty;
        Say(any ? string.Empty : Strings.Get("Hint.NothingToUndo"), false);
        UpdateDecision();
        return any;
    }

    /// <summary>The bust key: a visit without points.</summary>
    public bool Bust()
    {
        if (!CanEnterScores)
        {
            Say(Strings.Get(Session.ThrowersPending ? "Hint.ThrowersPending" : "Hint.NotRunning"), false);
            return false;
        }

        var result = Session.EnterBust();
        InputText = string.Empty;
        Say(result.Status == EntryStatus.Accepted ? string.Empty : MatchTexts.Describe(result.Rejection), false);
        return result.Status == EntryStatus.Accepted;
    }

    /// <summary>Esc: closes what is open (a question, the open cell, the cursor) but never takes a visit back.</summary>
    public bool Escape()
    {
        if (HasLegShot)
        {
            return false;
        }

        if (_abortAsked)
        {
            return ResumeComputer();
        }

        if (LeaveCursor())
        {
            return true;
        }

        if (_endRequested)
        {
            _endRequested = false;
            UpdateDecision();
            return true;
        }

        if (HasPendingCheckout)
        {
            CancelCheckout();
            Say(string.Empty, false);
            return true;
        }

        return false;
    }

    /// <summary>Esc: see <see cref="Escape"/>.</summary>
    public IRelayCommand EscapeCommand { get; }

    /// <summary>Takes the last step back.</summary>
    public bool Undo()
    {
        if (HasLegShot)
        {
            return CancelLegShot();
        }

        if (_abortAsked)
        {
            // Esc closes the question: the computer goes on.
            return ResumeComputer();
        }

        if (LeaveCursor())
        {
            return true;
        }

        if (_endRequested)
        {
            _endRequested = false;
            UpdateDecision();
            return true;
        }

        if (HasPendingCheckout)
        {
            // Esc while the dart count is asked drops the question; the visits before it stay.
            CancelCheckout();
            Say(string.Empty, false);
            return true;
        }

        var result = Session.Undo();
        if (result.Status != EntryStatus.Accepted)
        {
            Say(Strings.Get("Hint.NothingToUndo"), false);
            return false;
        }

        InputText = string.Empty;
        Say(string.Empty, false);
        return true;
    }

    /// <summary>Brings back the step that Undo took back (Ctrl+Y). Says so if there is nothing to bring back.</summary>
    public bool Redo()
    {
        CancelCheckout();
        _endRequested = false;
        _editing = false;
        var result = Session.Redo();
        if (result.Status != EntryStatus.Accepted)
        {
            UpdateDecision();
            Say(Strings.Get("Hint.NothingToRedo"), false);
            return false;
        }

        InputText = string.Empty;
        Say(string.Empty, false);
        return true;
    }

    /// <summary>Answers the question how many darts the finish took.</summary>
    public bool ConfirmCheckout(int darts)
    {
        if (_pendingCheckout is null || !_pendingCheckout.Contains(darts))
        {
            Say(Strings.Get("Hint.CheckoutDarts"), false);
            return false;
        }

        var result = Session.ConfirmCheckout(darts);
        PendingCheckout = null;
        Say(result.Status == EntryStatus.Accepted ? string.Empty : MatchTexts.Describe(result.Rejection), false);
        return result.Status == EntryStatus.Accepted;
    }

    /// <summary>Drops the question about the darts; nothing was entered.</summary>
    public void CancelCheckout()
    {
        Session.CancelCheckout();
        PendingCheckout = null;
    }

    /// <summary>
    /// Throws the match away (the caller has asked the operator): it is let go of, a <c>match.deleted</c> goes out if anything was sent, the
    /// session file and the history entry are removed. Returns whether a deletion was queued.
    /// </summary>
    public bool Discard()
    {
        var id = Session.Snapshot.MatchId;
        Dispose();
        return _services.DiscardMatch(id, deleteSessionFile: true);
    }

    /// <summary>Stops following the match: nothing is queued or saved for it any more (the files stay).</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _com.Dispose();
        Session.MatchChanged -= OnChanged;
        _services.Sync.Detach(Session.Snapshot.MatchId);
        _recorder.Dispose();
        _csv.Dispose();
    }

    private bool Report(SessionResult result)
    {
        Say(result.Status == EntryStatus.Accepted ? string.Empty : MatchTexts.Describe(result.Rejection), false);
        return result.Status == EntryStatus.Accepted;
    }

    private void Say(string text, bool warning)
    {
        Hint = text;
        HintIsWarning = warning && text.Length > 0;
    }
}
