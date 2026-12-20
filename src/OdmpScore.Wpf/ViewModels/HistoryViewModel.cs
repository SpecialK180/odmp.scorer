using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Storage;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>One finished match in the list of the history: when, who, the legs won and who won.</summary>
public sealed record HistoryMatchRow(Guid MatchId, string Date, string Players, string Score, string Winner);

/// <summary>
/// What one side did in a leg, one cell per side: the darts it used and, small below, the finish (winner) or what was left (the other).
/// <see cref="IsWinner"/> marks the side that won the leg, <see cref="IsStarter"/> the one that began it.
/// </summary>
public sealed record HistoryLegCell(string Darts, string Detail, bool IsWinner, bool IsStarter);

/// <summary>One leg of the open match: as <see cref="SummaryLegRow"/>, plus a cell for every side (in the order of the sides).</summary>
public sealed record HistoryLegRow(int LegIndex, string Title, string Starter, string Winner, string Darts, string Finish, IReadOnlyList<HistoryLegCell> Cells);

/// <summary>What one side did in one round of a leg: the score, what was left, the darts used so far and who threw (doubles, if recorded).</summary>
public sealed record HistoryVisitCell(string Score, string ToGo, string Darts, string Thrower, bool IsHigh);

/// <summary>A round of a leg: the visit of every side, in the order of the sides (an empty cell where a side did not throw).</summary>
public sealed record HistoryVisitRow(int Round, IReadOnlyList<HistoryVisitCell> Cells);

/// <summary>
/// The window of the game history: the finished matches kept in <c>history\</c> (<see cref="HistoryStore"/>). The one chosen shows on one page
/// its statistics, below them its legs (winner, darts, finish) and every visit of the leg chosen. It only reads; nothing here changes a file.
/// </summary>
public sealed class HistoryViewModel : ObservableObject
{
    private static readonly string[] NoNames = [];

    private readonly HistoryStore _history;
    private readonly IClock _clock;
    private readonly Guid? _onlyMatch;
    private IReadOnlyList<HistoryMatchRow> _matches = [];
    private HistoryMatchRow? _selectedMatch;
    private string _listProblem = string.Empty;
    private string _detailProblem = string.Empty;
    private MatchSnapshot? _snapshot;
    private string _headline = string.Empty;
    private IReadOnlyList<string> _names = NoNames;
    private string _dartsHeader = string.Empty;
    private IReadOnlyList<SummaryStatRow> _stats = [];
    private IReadOnlyList<string> _playerNames = NoNames;
    private IReadOnlyList<SummaryStatRow> _playerStats = [];
    private IReadOnlyList<HistoryLegRow> _legs = [];
    private HistoryLegRow? _selectedLeg;
    private string _legInfo = string.Empty;
    private IReadOnlyList<HistoryVisitRow> _visitRows = [];

    /// <param name="onlyMatch">Shows just this match (opened from the player statistics) and no list of matches; <c>null</c>: the whole history.</param>
    public HistoryViewModel(HistoryStore history, IClock clock, Guid? onlyMatch = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(clock);
        _history = history;
        _clock = clock;
        _onlyMatch = onlyMatch;
        RefreshCommand = new RelayCommand(Refresh);
        Refresh();
    }

    /// <summary>The finished matches, newest first.</summary>
    public IReadOnlyList<HistoryMatchRow> Matches
    {
        get => _matches;
        private set
        {
            if (SetProperty(ref _matches, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Whether the list of matches shows (not when the window was opened for one match).</summary>
    public bool ShowList => _onlyMatch is null;

    /// <summary>Whether there is no finished match to show.</summary>
    public bool IsEmpty => _matches.Count == 0;

    /// <summary>The match chosen in the list; its legs are shown. <c>null</c> shows nothing.</summary>
    public HistoryMatchRow? SelectedMatch
    {
        get => _selectedMatch;
        set
        {
            if (SetProperty(ref _selectedMatch, value))
            {
                LoadMatch(value);
            }
        }
    }

    /// <summary>Why something is not shown (files that could not be read, a match that could not be rebuilt); empty if all is fine.</summary>
    public string Problem => _detailProblem.Length > 0 ? _detailProblem : _listProblem;

    public bool HasProblem => Problem.Length > 0;

    /// <summary>Whether a match is open (its legs are shown).</summary>
    public bool HasDetail => _snapshot is not null;

    /// <summary>The result of the open match (<c>Gewonnen von … · 2 : 1</c>).</summary>
    public string Headline
    {
        get => _headline;
        private set => SetProperty(ref _headline, value);
    }

    /// <summary>The names of the sides of the open match, the heads of the columns of a leg.</summary>
    public IReadOnlyList<string> Names
    {
        get => _names;
        private set => SetProperty(ref _names, value);
    }

    /// <summary>The head of the column of darts (<c>Darts (A / B)</c>).</summary>
    public string DartsHeader
    {
        get => _dartsHeader;
        private set => SetProperty(ref _dartsHeader, value);
    }

    /// <summary>The figures of the open match, one value per side (the same rows as the summary after a match).</summary>
    public IReadOnlyList<SummaryStatRow> Stats
    {
        get => _stats;
        private set => SetProperty(ref _stats, value);
    }

    /// <summary>The names of the players of the open match whose figures are shown per player (doubles with recorded throwers); else empty.</summary>
    public IReadOnlyList<string> PlayerNames
    {
        get => _playerNames;
        private set => SetProperty(ref _playerNames, value);
    }

    /// <summary>The figures per player of the open match.</summary>
    public IReadOnlyList<SummaryStatRow> PlayerStats
    {
        get => _playerStats;
        private set => SetProperty(ref _playerStats, value);
    }

    /// <summary>Whether there are figures per player to show.</summary>
    public bool HasPlayerStats => _playerNames.Count > 0;

    /// <summary>The legs of the open match: who began, who won, the darts, the finish.</summary>
    public IReadOnlyList<HistoryLegRow> Legs
    {
        get => _legs;
        private set => SetProperty(ref _legs, value);
    }

    /// <summary>The leg whose visits are shown.</summary>
    public HistoryLegRow? SelectedLeg
    {
        get => _selectedLeg;
        set
        {
            if (SetProperty(ref _selectedLeg, value))
            {
                ShowLeg(value);
            }
        }
    }

    /// <summary>The title of the leg shown with who began and who won (<c>Leg 2 · Started: A · Winner: B</c>).</summary>
    public string LegInfo
    {
        get => _legInfo;
        private set => SetProperty(ref _legInfo, value);
    }

    /// <summary>Every round of the leg shown.</summary>
    public IReadOnlyList<HistoryVisitRow> VisitRows
    {
        get => _visitRows;
        private set => SetProperty(ref _visitRows, value);
    }

    /// <summary>Reads the history again (a match may have ended meanwhile); the match chosen stays chosen if it is still there.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Reads the list of matches again.</summary>
    public void Refresh()
    {
        var keep = _selectedMatch?.MatchId;
        var rows = _history.List().Where(e => _onlyMatch is null || e.MatchId == _onlyMatch).Select(Row).ToList();
        var skipped = _history.Problems.Count;
        _listProblem = skipped > 0 ? Strings.Format("History.Skipped", skipped) : string.Empty;
        Matches = rows;
        _selectedMatch = rows.FirstOrDefault(r => r.MatchId == keep) ?? rows.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedMatch));
        LoadMatch(_selectedMatch);
    }

    private void LoadMatch(HistoryMatchRow? row)
    {
        _detailProblem = string.Empty;
        _snapshot = null;
        if (row is not null)
        {
            var load = _history.Load(row.MatchId, _clock);
            if (load.Match is { } restored)
            {
                _snapshot = restored.Session.Snapshot;
            }
            else
            {
                _detailProblem = Strings.Format("History.Unreadable", load.Detail ?? load.Status.ToString());
            }
        }

        if (_snapshot is { } snapshot)
        {
            var summary = MatchSummaryBuilder.Build(snapshot);
            Headline = summary.Headline;
            Names = summary.Names;
            DartsHeader = summary.DartsHeader;
            Stats = summary.Stats;
            PlayerNames = summary.PlayerNames ?? NoNames;
            PlayerStats = summary.PlayerStats ?? [];
            Legs = [.. summary.Legs.Select(leg => LegRow(leg, snapshot.Legs[leg.LegIndex]))];
        }
        else
        {
            Headline = string.Empty;
            Names = NoNames;
            DartsHeader = string.Empty;
            Stats = [];
            PlayerNames = NoNames;
            PlayerStats = [];
            Legs = [];
        }

        OnPropertyChanged(nameof(HasPlayerStats));

        _selectedLeg = _legs.Count > 0 ? _legs[0] : null;
        OnPropertyChanged(nameof(SelectedLeg));
        ShowLeg(_selectedLeg);
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
    }

    private void ShowLeg(HistoryLegRow? row)
    {
        if (_snapshot is null || row is null || row.LegIndex >= _snapshot.Legs.Count)
        {
            LegInfo = string.Empty;
            VisitRows = [];
            return;
        }

        LegInfo = $"{row.Title} · {Strings.Get("Match.Starter")}: {row.Starter} · {Strings.Get("Summary.Winner")}: {row.Winner} · {Strings.Get("Summary.Finish")}: {row.Finish}";
        VisitRows = BuildVisitRows(_snapshot.Legs[row.LegIndex], _snapshot.Sides.Count, Names);
    }

    private HistoryLegRow LegRow(SummaryLegRow row, Leg leg)
    {
        var cells = Enumerable.Range(0, Names.Count).Select(side =>
        {
            var visits = leg.Visits.Where(v => v.SideIndex == side).ToList();
            var isWinner = leg.WinnerSide == side;
            var detail = isWinner
                ? (leg.EndedBy == LegEnd.Checkout ? Strings.Format("History.FinishOf", row.Finish) : row.Finish)
                : visits.Count > 0 ? Strings.Format("History.Rest", visits[^1].Remaining) : string.Empty;
            return new HistoryLegCell(
                visits.Sum(v => v.DartsThrown).ToString(CultureInfo.InvariantCulture),
                detail,
                isWinner,
                leg.StarterSide == side);
        }).ToList();
        return new HistoryLegRow(row.LegIndex, row.Title, row.Starter, row.Winner, row.Darts, row.Finish, cells);
    }

    /// <summary>The visits of a leg as rows: row n holds the n-th visit of every side, with the darts the side had used by then (and who threw, where that differs from the name of the side).</summary>
    public static IReadOnlyList<HistoryVisitRow> BuildVisitRows(Leg leg, int sideCount, IReadOnlyList<string>? sideNames = null)
    {
        ArgumentNullException.ThrowIfNull(leg);
        var perSide = Enumerable.Range(0, sideCount).Select(side => leg.Visits.Where(v => v.SideIndex == side).ToList()).ToList();
        var rounds = perSide.Count == 0 ? 0 : perSide.Max(v => v.Count);
        var empty = new HistoryVisitCell(string.Empty, string.Empty, string.Empty, string.Empty, false);
        return [.. Enumerable.Range(0, rounds).Select(round => new HistoryVisitRow(
            round + 1,
            [.. perSide.Select((visits, side) => round < visits.Count ? Cell(visits, round, sideNames is not null && side < sideNames.Count ? sideNames[side] : null) : empty)]))];
    }

    private static HistoryVisitCell Cell(List<Visit> visits, int round, string? sideName)
    {
        var visit = visits[round];
        var darts = visits.Take(round + 1).Sum(v => v.DartsThrown);
        // The thrower only tells something when it is not just the name of the side (doubles); a single player is the column head already.
        return new HistoryVisitCell(
            ScoreTable.CellText(visit),
            visit.Remaining.ToString(CultureInfo.InvariantCulture),
            darts.ToString(CultureInfo.InvariantCulture),
            visit.Player is { } player && player.Name != sideName ? player.Name : string.Empty,
            !visit.Bust && visit.Score >= 100);
    }

    private static HistoryMatchRow Row(HistoryEntry entry)
    {
        var winner = entry.Outcome switch
        {
            "won" => string.Empty,
            "drawn" => Strings.Get("Decision.Drawn"),
            _ => Strings.Get("Decision.Abandoned"),
        };
        return new HistoryMatchRow(
            entry.MatchId,
            entry.EndedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture),
            string.Join(" – ", entry.Sides),
            string.Join(" : ", entry.Legs),
            winner);
    }
}
