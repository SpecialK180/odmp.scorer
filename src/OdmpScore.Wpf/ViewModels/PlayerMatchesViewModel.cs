using System.Globalization;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>
/// One match of a player in the drill-down. The <c>…Text</c> members are what the cells show; the numbers beside them are what a click on a
/// column head sorts by.
/// </summary>
public sealed record PlayerMatchRow(
    DateTime Played,
    string PlayedText,
    string Board,
    string Opponent,
    int StartScore,
    string Result,
    string LegsText,
    int OwnLegs,
    double Average,
    string AverageText,
    double First9,
    string First9Text,
    int Tons,
    int Tons140,
    int Tons180,
    int HighVisit,
    string HighVisitText,
    int HighFinish,
    string HighFinishText,
    Guid MatchId = default);

/// <summary>
/// The window "Spiele von …": the matches a row of the player statistics is made of, newest first, with the figures of the player in each match.
/// It only shows; nothing here changes a file.
/// </summary>
public sealed class PlayerMatchesViewModel
{
    private readonly Func<Guid, HistoryViewModel?>? _openMatch;

    public PlayerMatchesViewModel(string title, IReadOnlyList<PlayerMatch> matches, Func<Guid, string> boardOf, bool showBoard, Func<Guid, HistoryViewModel?>? openMatch = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(boardOf);
        _openMatch = openMatch;
        Title = Strings.Format("PlayerMatches.Title", title);
        ShowBoard = showBoard;
        Rows = [.. matches.Select(m => Row(m, boardOf(m.Match.MatchId)))];
        Summary = Strings.Format("PlayerMatches.Summary", Rows.Count);
    }

    /// <summary>The title of the window (the player and, when grouped, the period).</summary>
    public string Title { get; }

    /// <summary>Whether the board column shows (only when matches of several boards are in the statistics).</summary>
    public bool ShowBoard { get; }

    /// <summary>The matches, newest first.</summary>
    public IReadOnlyList<PlayerMatchRow> Rows { get; }

    /// <summary>How many matches the table shows.</summary>
    public string Summary { get; }

    /// <summary>
    /// The page of one match of the table: its statistics and legs, and the visits of a leg (the view of the game history, for this one match).
    /// <c>null</c> if the match cannot be found any more.
    /// </summary>
    public HistoryViewModel? OpenMatch(PlayerMatchRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _openMatch?.Invoke(row.MatchId);
    }

    private static PlayerMatchRow Row(PlayerMatch m, string board)
    {
        const string none = "–";
        var culture = CultureInfo.CurrentCulture;
        var f = m.Figures;
        string Number(double? value, string format) => value is { } v ? v.ToString(format, culture) : none;
        string Whole(int? value) => value is { } v ? v.ToString(culture) : none;

        var result = Strings.Get(m.Result switch
        {
            PlayerMatchResult.Won => "PlayerMatches.Result.Won",
            PlayerMatchResult.Drawn => "PlayerMatches.Result.Drawn",
            _ => "PlayerMatches.Result.Lost",
        });
        var legs = string.Join(" : ", new[] { m.OwnLegs }.Concat(m.OpponentLegs).Select(l => l.ToString(culture)));

        return new PlayerMatchRow(
            m.Played.LocalDateTime,
            m.Played.ToLocalTime().ToString("g", culture),
            board,
            string.Join(" / ", m.Opponents),
            m.Match.Rules.StartScore,
            result,
            legs,
            m.OwnLegs,
            f.ThreeDartAverage ?? 0,
            Number(f.ThreeDartAverage, "0.00"),
            f.First9Average ?? 0,
            Number(f.First9Average, "0.00"),
            f.Tons,
            f.Tons140,
            f.Tons180,
            f.HighVisit ?? 0,
            Whole(f.HighVisit),
            f.HighFinish ?? 0,
            Whole(f.HighFinish),
            m.Match.MatchId);
    }
}
