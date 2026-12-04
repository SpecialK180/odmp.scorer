using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>
/// One player of the table of player statistics. The <c>…Text</c> members are what the cells show (formatted in the language of the program);
/// the numbers beside them are what a click on a column head sorts by.
/// </summary>
public sealed record PlayerStatRow(
    string Name,
    int Matches,
    int Wins,
    int Draws,
    int Losses,
    double WinPercent,
    string WinPercentText,
    int LegsWon,
    string LegsText,
    double LegPercent,
    string LegPercentText,
    double Average,
    string AverageText,
    double First9,
    string First9Text,
    int Tons,
    int Tons140,
    int Tons180,
    int HighVisit,
    string HighVisitText,
    int Checkouts,
    int HighFinish,
    string HighFinishText,
    int BestLeg,
    string BestLegText,
    DateTime Last,
    string LastText,
    double KeepPercent,
    string KeepPercentText,
    double BreakPercent,
    string BreakPercentText,
    int WorstLeg,
    string WorstLegText,
    double DartsPerLeg,
    string DartsPerLegText,
    DateTime Period,
    string PeriodText,
    string NameKey = "",
    DateOnly? PeriodDay = null);

/// <summary>
/// The window "Spieler-Statistik": the figures of every player over the finished matches of the history (<see cref="PlayerCareerCalculator"/>),
/// for all matches or the last 30 days or 12 months. With a shared statistics folder (<see cref="SharedHistory"/>) the matches of the other
/// boards count too, and the table can be limited to one board. It only reads; nothing here changes a file.
/// </summary>
public sealed class PlayerStatsViewModel : ObservableObject
{
    private readonly HistoryStore _history;
    private readonly IClock _clock;
    private readonly SharedHistory? _shared;
    private readonly string _localBoard;
    private readonly HistoryReadCache _cache;
    private int _refreshVersion;
    private bool _isLoading;
    private string _sharedProblem = string.Empty;
    private List<(DateTimeOffset EndedAt, string Board, MatchSnapshot Snapshot, HistoryStore Store)> _matches = [];
    private IReadOnlyList<Choice<string>> _boardChoices = [];
    private IReadOnlyList<string> _playerNames = [];
    private string _board = string.Empty;
    private bool _sharedUnreachable;
    private IReadOnlyList<PlayerStatRow> _rows = [];
    private int _days;
    private PlayerGrouping _grouping;
    private PlayerMatchKind _kind;
    private string _playerFilter = string.Empty;
    private string _opponentFilter = string.Empty;
    private DateTime? _from;
    private DateTime? _to;
    private string _startScoreText = string.Empty;
    private string _summary = string.Empty;

    /// <param name="shared">The shared statistics folder; <c>null</c> or not set: only the history of this board.</param>
    /// <param name="localBoard">The name of this board (its folder in the shared folder).</param>
    /// <param name="cache">Remembers matches already read (kept by the application across windows); <c>null</c>: one of its own.</param>
    /// <param name="loadNow">Reads the history in the constructor; <c>false</c> leaves that to <see cref="RefreshAsync"/>.</param>
    public PlayerStatsViewModel(HistoryStore history, IClock clock, SharedHistory? shared = null, string localBoard = "", HistoryReadCache? cache = null, bool loadNow = true)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(clock);
        _history = history;
        _clock = clock;
        _shared = shared;
        _cache = cache ?? new HistoryReadCache();
        _localBoard = SharedHistory.FolderName(localBoard);
        PeriodChoices =
        [
            new(0, Strings.Get("PlayerStats.Period.All")),
            new(30, Strings.Get("PlayerStats.Period.Days30")),
            new(365, Strings.Get("PlayerStats.Period.Days365")),
        ];
        GroupingChoices =
        [
            new(PlayerGrouping.None, Strings.Get("PlayerStats.Group.None")),
            new(PlayerGrouping.Year, Strings.Get("PlayerStats.Group.Year")),
            new(PlayerGrouping.Month, Strings.Get("PlayerStats.Group.Month")),
            new(PlayerGrouping.Day, Strings.Get("PlayerStats.Group.Day")),
        ];
        KindChoices =
        [
            new(PlayerMatchKind.All, Strings.Get("PlayerStats.Kind.All")),
            new(PlayerMatchKind.Singles, Strings.Get("PlayerStats.Kind.Singles")),
            new(PlayerMatchKind.Doubles, Strings.Get("PlayerStats.Kind.Doubles")),
        ];
        if (loadNow)
        {
            Refresh();
        }
    }

    /// <summary>The kinds of match that can be chosen: all, singles, doubles.</summary>
    public IReadOnlyList<Choice<PlayerMatchKind>> KindChoices { get; }

    /// <summary>Which matches count (all, singles or doubles).</summary>
    public PlayerMatchKind Kind
    {
        get => _kind;
        set
        {
            if (SetProperty(ref _kind, value))
            {
                Recompute();
            }
        }
    }

    /// <summary>The periods that can be chosen; the value is the number of days back (0 = all).</summary>
    public IReadOnlyList<Choice<int>> PeriodChoices { get; }

    /// <summary>The number of days back that count (0 = all matches).</summary>
    public int Days
    {
        get => _days;
        set
        {
            if (SetProperty(ref _days, value))
            {
                Recompute();
            }
        }
    }

    /// <summary>How the matches of a player are summed up (all together, per year, month or day).</summary>
    public IReadOnlyList<Choice<PlayerGrouping>> GroupingChoices { get; }

    /// <summary>The chosen grouping; with one other than "none" the table gets a period column.</summary>
    public PlayerGrouping Grouping
    {
        get => _grouping;
        set
        {
            if (SetProperty(ref _grouping, value))
            {
                OnPropertyChanged(nameof(IsGrouped));
                Recompute();
            }
        }
    }

    /// <summary>Whether the rows are split by period.</summary>
    public bool IsGrouped => _grouping != PlayerGrouping.None;

    /// <summary>Only these players (a name, a comma list or a name with <c>*</c>).</summary>
    public string PlayerFilter
    {
        get => _playerFilter;
        set
        {
            if (SetProperty(ref _playerFilter, value ?? string.Empty))
            {
                Recompute();
            }
        }
    }

    /// <summary>Only matches against these opponents (a name, a comma list or a name with <c>*</c>).</summary>
    public string OpponentFilter
    {
        get => _opponentFilter;
        set
        {
            if (SetProperty(ref _opponentFilter, value ?? string.Empty))
            {
                Recompute();
            }
        }
    }

    /// <summary>First day that counts, or <c>null</c>.</summary>
    public DateTime? From
    {
        get => _from;
        set
        {
            if (SetProperty(ref _from, value))
            {
                Recompute();
            }
        }
    }

    /// <summary>Last day that counts, or <c>null</c>.</summary>
    public DateTime? To
    {
        get => _to;
        set
        {
            if (SetProperty(ref _to, value))
            {
                Recompute();
            }
        }
    }

    /// <summary>Only matches with this start score; empty or not a number: all.</summary>
    public string StartScoreText
    {
        get => _startScoreText;
        set
        {
            if (SetProperty(ref _startScoreText, value ?? string.Empty))
            {
                Recompute();
            }
        }
    }

    /// <summary>
    /// The names of all human players in the history, to pick from in the player and opponent filter (one per player, in the spelling of the latest match, sorted).
    /// The boxes stay editable, so a comma list or a <c>*</c> pattern can still be typed.
    /// </summary>
    public IReadOnlyList<string> PlayerNames
    {
        get => _playerNames;
        private set => SetProperty(ref _playerNames, value);
    }

    /// <summary>The boards that can be chosen: all of them (empty value) and every board that has matches. Only more than one with a shared folder.</summary>
    public IReadOnlyList<Choice<string>> BoardChoices
    {
        get => _boardChoices;
        private set
        {
            if (SetProperty(ref _boardChoices, value))
            {
                OnPropertyChanged(nameof(HasBoardChoice));
            }
        }
    }

    /// <summary>Whether there is more than one board to choose from.</summary>
    public bool HasBoardChoice => _boardChoices.Count > 2;

    /// <summary>The board that counts (empty = all boards).</summary>
    public string Board
    {
        get => _board;
        set
        {
            if (SetProperty(ref _board, value ?? string.Empty))
            {
                Recompute();
            }
        }
    }

    /// <summary>Whether the shared folder is set but cannot be reached (only the matches of this board show).</summary>
    public bool SharedUnreachable
    {
        get => _sharedUnreachable;
        private set => SetProperty(ref _sharedUnreachable, value);
    }

    /// <summary>What went wrong when this board's matches were copied to the shared folder, or empty.</summary>
    public string SharedProblem
    {
        get => _sharedProblem;
        private set
        {
            if (SetProperty(ref _sharedProblem, value))
            {
                OnPropertyChanged(nameof(HasSharedProblem));
            }
        }
    }

    /// <summary>Whether <see cref="SharedProblem"/> has something to say.</summary>
    public bool HasSharedProblem => _sharedProblem.Length > 0;

    /// <summary>Whether the history is being read in the background.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>The players, the one with the most matches first.</summary>
    public IReadOnlyList<PlayerStatRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Whether there is no player to show for the chosen period.</summary>
    public bool IsEmpty => _rows.Count == 0;

    /// <summary>How many players from how many matches the table shows.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Reads the history again (a match may have ended meanwhile), here and now.</summary>
    public void Refresh()
    {
        _refreshVersion++;
        Apply(Gather());
    }

    /// <summary>
    /// Reads the history again on a background thread, so a slow shared folder does not hold up the window, then shows it. A newer call
    /// wins over one still running.
    /// </summary>
    public async Task RefreshAsync()
    {
        var version = ++_refreshVersion;
        IsLoading = true;
        try
        {
            var gathered = await Task.Run(Gather).ConfigureAwait(true);
            if (version == _refreshVersion)
            {
                Apply(gathered);
            }
        }
        finally
        {
            if (version == _refreshVersion)
            {
                IsLoading = false;
            }
        }
    }

    private sealed record Gathered(List<(DateTimeOffset EndedAt, string Board, MatchSnapshot Snapshot, HistoryStore Store)> Matches, bool Reachable, string Problem);

    // Only reads files; safe on any thread.
    private Gathered Gather()
    {
        var matches = new List<(DateTimeOffset EndedAt, string Board, MatchSnapshot Snapshot, HistoryStore Store)>();
        var seen = new HashSet<Guid>();
        Collect(_history, _localBoard, seen, matches);

        var reachable = true;
        var problem = string.Empty;
        if (_shared is { IsConfigured: true })
        {
            foreach (var board in _shared.Boards(out reachable))
            {
                // This board's own copy is the local history; a match that is in both is counted once.
                Collect(board.History, board.Name, seen, matches);
            }

            problem = _shared.NameTaken
                ? Strings.Format("PlayerStats.SharedNameTaken", _localBoard)
                : _shared.LastError is { } error ? Strings.Format("PlayerStats.SharedWriteFailed", error) : string.Empty;
        }

        return new Gathered(matches, reachable, problem);
    }

    private void Apply(Gathered gathered)
    {
        _matches = gathered.Matches;
        SharedUnreachable = !gathered.Reachable;
        SharedProblem = gathered.Problem;
        PlayerNames = [.. _matches
            .OrderBy(m => m.EndedAt)
            .SelectMany(m => m.Snapshot.Sides.Where(side => !side.IsComputer).SelectMany(side => side.Players))
            .GroupBy(player => player.NameKey)
            .Select(group => group.Last().Name)
            .Order(StringComparer.CurrentCultureIgnoreCase)];
        var names = _matches.Select(m => m.Board).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        BoardChoices = [new(string.Empty, Strings.Get("PlayerStats.Board.All")), .. names.Select(n => new Choice<string>(n, n))];
        if (_board.Length > 0 && !names.Contains(_board, StringComparer.OrdinalIgnoreCase))
        {
            _board = string.Empty;
            OnPropertyChanged(nameof(Board));
        }

        Recompute();
    }

    private void Collect(HistoryStore store, string board, HashSet<Guid> seen, List<(DateTimeOffset EndedAt, string Board, MatchSnapshot Snapshot, HistoryStore Store)> matches)
    {
        foreach (var match in store.Snapshots(_clock, _cache))
        {
            if (seen.Add(match.Entry.MatchId))
            {
                matches.Add((match.Entry.EndedAt, board, match.Snapshot, store));
            }
        }
    }

    // The matches the period and board choice let through.
    private List<(DateTimeOffset EndedAt, string Board, MatchSnapshot Snapshot, HistoryStore Store)> Chosen()
    {
        var from = _days > 0 ? _clock.Now.AddDays(-_days) : (DateTimeOffset?)null;
        return [.. _matches.Where(m => (from is null || m.EndedAt >= from) && (_board.Length == 0 || string.Equals(m.Board, _board, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The matches one row of the table is made of, with their figures (the window opened by a double click on the row).</summary>
    public PlayerMatchesViewModel DrillDown(PlayerStatRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var chosen = Chosen();
        var boards = chosen.ToDictionary(m => m.Snapshot.MatchId, m => m.Board);
        var stores = chosen.ToDictionary(m => m.Snapshot.MatchId, m => m.Store);
        var matches = PlayerCareerCalculator.MatchesOf(chosen.Select(m => m.Snapshot), CurrentFilter(), _grouping, row.NameKey, row.PeriodDay);
        var title = IsGrouped ? $"{row.Name} · {row.PeriodText}" : row.Name;
        return new PlayerMatchesViewModel(
            title,
            matches,
            id => boards.GetValueOrDefault(id, string.Empty),
            showBoard: HasBoardChoice,
            openMatch: id => stores.TryGetValue(id, out var store) ? new HistoryViewModel(store, _clock, id) : null);
    }

    private void Recompute()
    {
        var snapshots = Chosen().Select(m => m.Snapshot).ToList();
        var careers = PlayerCareerCalculator.Compute(snapshots, CurrentFilter(), _grouping);
        Rows = [.. careers.Select(c => Row(c, _grouping))];
        Summary = Strings.Format("PlayerStats.Summary", careers.Count, snapshots.Count);
    }

    private static string PeriodText(DateOnly period, PlayerGrouping grouping, CultureInfo culture) => grouping switch
    {
        PlayerGrouping.Year => period.ToString("yyyy", culture),
        PlayerGrouping.Month => period.ToString("MMMM yyyy", culture),
        _ => period.ToString("d", culture),
    };

    private PlayerStatsFilter CurrentFilter() => new(
        Kind: _kind,
        Player: _playerFilter,
        Opponent: _opponentFilter,
        From: _from is { } from ? DateOnly.FromDateTime(from) : null,
        To: _to is { } to ? DateOnly.FromDateTime(to) : null,
        StartScore: int.TryParse(_startScoreText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var start) && start > 0 ? start : null);

    /// <summary>
    /// The table as CSV for a spreadsheet: a head line, then one line per row with every column, separated by semicolons and formatted
    /// as the cells show it (the period column only when the rows are grouped).
    /// </summary>
    public string BuildCsv()
    {
        var columns = new List<(string Head, Func<PlayerStatRow, string> Cell)>
        {
            (Strings.Get("PlayerStats.Col.Player"), r => r.Name),
        };
        if (IsGrouped)
        {
            columns.Add((Strings.Get("PlayerStats.Col.Period"), r => r.PeriodText));
        }

        columns.AddRange(
        [
            (Strings.Get("PlayerStats.Col.Matches"), r => r.Matches.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.Wins"), r => r.Wins.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.Draws"), r => r.Draws.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.Losses"), r => r.Losses.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.WinPercent"), r => r.WinPercentText),
            (Strings.Get("PlayerStats.Col.Legs"), r => r.LegsText),
            (Strings.Get("PlayerStats.Col.LegPercent"), r => r.LegPercentText),
            (Strings.Get("PlayerStats.Col.KeepPercent"), r => r.KeepPercentText),
            (Strings.Get("PlayerStats.Col.BreakPercent"), r => r.BreakPercentText),
            (Strings.Get("PlayerStats.Col.Average"), r => r.AverageText),
            (Strings.Get("PlayerStats.Col.First9"), r => r.First9Text),
            (Strings.Get("PlayerStats.Col.Tons"), r => r.Tons.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.Tons140"), r => r.Tons140.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.Tons180"), r => r.Tons180.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.HighVisit"), r => r.HighVisitText),
            (Strings.Get("PlayerStats.Col.Checkouts"), r => r.Checkouts.ToString(CultureInfo.CurrentCulture)),
            (Strings.Get("PlayerStats.Col.HighFinish"), r => r.HighFinishText),
            (Strings.Get("PlayerStats.Col.BestLeg"), r => r.BestLegText),
            (Strings.Get("PlayerStats.Col.WorstLeg"), r => r.WorstLegText),
            (Strings.Get("PlayerStats.Col.DartsPerLeg"), r => r.DartsPerLegText),
            (Strings.Get("PlayerStats.Col.Last"), r => r.LastText),
        ]);

        var text = new System.Text.StringBuilder();
        text.AppendLine(string.Join(';', columns.Select(c => Quote(c.Head))));
        foreach (var row in _rows)
        {
            text.AppendLine(string.Join(';', columns.Select(c => Quote(c.Cell(row)))));
        }

        return text.ToString();
    }

    // A cell with a separator, quote or line break is put in quotes; a leading =, +, - or @ is defused so that a spreadsheet does not read a name as a formula.
    private static string Quote(string cell)
    {
        if (cell.Length > 0 && cell[0] is '=' or '+' or '@' || (cell.Length > 1 && cell[0] == '-' && !char.IsDigit(cell[1])))
        {
            cell = "'" + cell;
        }

        return cell.AsSpan().IndexOfAny(";\"\r\n") >= 0 ? "\"" + cell.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : cell;
    }

    private static PlayerStatRow Row(PlayerCareer c, PlayerGrouping grouping)
    {
        const string none = "–";
        var culture = CultureInfo.CurrentCulture;
        string Number(double? value, string format = "0.0") => value is { } v ? v.ToString(format, culture) : none;
        string Whole(int? value) => value is { } v ? v.ToString(culture) : none;

        return new PlayerStatRow(
            c.Name,
            c.Matches,
            c.Wins,
            c.Draws,
            c.Losses,
            c.WinPercent ?? 0,
            Number(c.WinPercent, "0"),
            c.LegsWon,
            $"{c.LegsWon} : {c.LegsPlayed - c.LegsWon}",
            c.LegPercent ?? 0,
            Number(c.LegPercent, "0"),
            c.ThreeDartAverage ?? 0,
            Number(c.ThreeDartAverage, "0.00"),
            c.First9Average ?? 0,
            Number(c.First9Average, "0.00"),
            c.Tons,
            c.Tons140,
            c.Tons180,
            c.HighVisit ?? 0,
            Whole(c.HighVisit),
            c.Checkouts,
            c.HighFinish ?? 0,
            Whole(c.HighFinish),
            c.BestLegDarts ?? int.MaxValue,
            Whole(c.BestLegDarts),
            c.LastPlayed.LocalDateTime,
            c.LastPlayed.ToLocalTime().ToString("d", culture),
            c.KeepPercent ?? 0,
            Number(c.KeepPercent, "0"),
            c.BreakPercent ?? 0,
            Number(c.BreakPercent, "0"),
            c.WorstLegDarts ?? 0,
            Whole(c.WorstLegDarts),
            c.DartsPerWonLeg ?? 0,
            Number(c.DartsPerWonLeg, "0.0"),
            c.Period is { } period ? period.ToDateTime(TimeOnly.MinValue) : DateTime.MinValue,
            c.Period is { } p ? PeriodText(p, grouping, culture) : none,
            c.NameKey,
            c.Period);
    }
}
