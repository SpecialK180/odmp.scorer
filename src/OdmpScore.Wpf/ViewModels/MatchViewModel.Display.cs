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

/// <summary>Showing the match: table rows, remaining scores, statistics panels and the state of the commands, rebuilt after every change.</summary>
public sealed partial class MatchViewModel
{
    // --- Showing the match ---

    private void OnChanged(object? sender, MatchChangedEventArgs e) => Refresh();

    private readonly ObservableCollection<ScoreRow> _completedRows = [];
    private ScoreRow _pendingRow = new(1, [], []);

    // Splits the table into the finished rounds and the round being played (see PendingRow).
    private void UpdatePending(MatchSnapshot snapshot)
    {
        var sides = snapshot.Sides.Count;
        IReadOnlyList<ScoreRow> shown = [.. Rows];
        var currentIndex = snapshot.Legs.Count - 1;
        var showsCurrent = snapshot.CurrentLeg is not null && ShownLegIndex(snapshot) == currentIndex;
        var current = snapshot.CurrentLeg is not null && !showsCurrent ? ScoreTable.BuildRows(snapshot.Legs[currentIndex], sides, currentIndex) : shown;
        if (snapshot.CurrentLeg is not null && current.Count > 0 && current[^1].Items!.Any(c => !c.HasVisit))
        {
            PendingRow = current[^1];
            SyncCompleted(showsCurrent ? [.. shown.Take(shown.Count - 1)] : shown);
            UpdatePlaceholders(snapshot, PendingRow.Round, sides);
            return;
        }

        var empty = Enumerable.Range(0, sides).Select(side => new ScoreCell(string.Empty, Math.Max(currentIndex, 0), current.Count, side, false, false)).ToList();
        PendingRow = new ScoreRow(current.Count + 1, [.. empty.Select(c => c.Text)], empty);
        SyncCompleted(shown);
        UpdatePlaceholders(snapshot, PendingRow.Round, sides);
    }

    // Only the rows that changed are replaced, so the table does not build every row again after each visit (that made the input hang).
    private void SyncCompleted(IReadOnlyList<ScoreRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (i >= _completedRows.Count)
            {
                _completedRows.Add(rows[i]);
            }
            else if (!SameRow(_completedRows[i], rows[i]))
            {
                _completedRows[i] = rows[i];
            }
        }

        while (_completedRows.Count > rows.Count)
        {
            _completedRows.RemoveAt(_completedRows.Count - 1);
        }
    }

    private static bool SameRow(ScoreRow a, ScoreRow b) =>
        a.Round == b.Round && a.Cells.Count == b.Cells.Count && (a.Items ?? []).SequenceEqual(b.Items ?? []);

    /// <summary>How many rounds the table is drawn with before more are added: it is always filled down to a multiple of this.</summary>
    public const int PlaceholderChunk = 30;

    /// <summary>The empty rows below the round being played; they fill the table down to the round limit, or in steps of <see cref="PlaceholderChunk"/> without one.</summary>
    public ObservableCollection<ScoreRow> PlaceholderRows { get; } = [];

    // Keeps the empty rows after the pending round: only rows at the ends are added or removed.
    private void UpdatePlaceholders(MatchSnapshot snapshot, int pendingRound, int sides)
    {
        var first = pendingRound + 1;
        var target = ((pendingRound + (PlaceholderChunk / 3)) / PlaceholderChunk + 1) * PlaceholderChunk;
        if (snapshot.Rules.MaxRounds is { } limit)
        {
            target = Math.Min(target, limit);
        }

        var empty = Enumerable.Repeat(string.Empty, sides).ToList();
        while (PlaceholderRows.Count > 0 && (PlaceholderRows[^1].Round > target || PlaceholderRows[0].Round < first || PlaceholderRows[0].Cells.Count != sides))
        {
            if (PlaceholderRows[0].Round < first || PlaceholderRows[0].Cells.Count != sides)
            {
                PlaceholderRows.RemoveAt(0);
            }
            else
            {
                PlaceholderRows.RemoveAt(PlaceholderRows.Count - 1);
            }
        }

        while (PlaceholderRows.Count > 0 && PlaceholderRows[0].Round > first)
        {
            PlaceholderRows.Insert(0, new ScoreRow(PlaceholderRows[0].Round - 1, empty));
        }

        var next = PlaceholderRows.Count == 0 ? first : PlaceholderRows[^1].Round + 1;
        for (; next <= target; next++)
        {
            PlaceholderRows.Add(new ScoreRow(next, empty));
        }
    }

    // While the notice at the end of a leg is open the table still shows the leg that was just won, not the empty next one.
    private bool ShowsEndedLeg(MatchSnapshot snapshot) => _legShotText is not null && snapshot.CurrentLeg is not null && snapshot.Legs.Count >= 2;

    private int ShownLegIndex(MatchSnapshot snapshot) => _cursor?.Leg ?? (ShowsEndedLeg(snapshot) ? snapshot.Legs.Count - 2 : snapshot.Legs.Count - 1);

    private void Refresh()
    {
        var snapshot = Session.Snapshot;
        var checkoutLegs = CheckoutLegCount(snapshot);
        if (checkoutLegs > _checkoutLegs && snapshot.Phase is MatchPhase.Running or MatchPhase.Finished)
        {
            // A leg has just been won (the last one of the match too): say so before the next one is played or the summary is shown.
            var text = MatchTexts.LegShotText(snapshot);
            _legShotText = text;
            _com.Hold = true;
            OnPropertyChanged(nameof(HasLegShot));
            PromptLegShot?.Invoke(text, ok =>
            {
                // The answer of the message box counts only while this very notice is still open.
                if (ReferenceEquals(_legShotText, text))
                {
                    _ = ok ? AcceptLegShot() : CancelLegShot();
                }
            });
        }
        else if (checkoutLegs < _checkoutLegs || snapshot.Phase is not (MatchPhase.Running or MatchPhase.Finished))
        {
            _legShotText = null;
            _com.Hold = false;
            OnPropertyChanged(nameof(HasLegShot));
        }

        _checkoutLegs = checkoutLegs;
        var scores = ShowsEndedLeg(snapshot)
            ? [.. snapshot.Sides.Select((side, i) => snapshot.Legs[^2].Visits.LastOrDefault(v => v.SideIndex == i)?.Remaining ?? side.StartScore ?? snapshot.Rules.StartScore)]
            : ScoreTable.RemainingScores(snapshot);
        Remaining = [.. scores.Select(r => r.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        var mini = MatchTexts.MiniLines(snapshot);
        var starter = snapshot.Phase == MatchPhase.Running && snapshot.Legs.Count > 0 ? snapshot.Legs[^1].StarterSide : -1;
        RemainingCells = [.. Remaining.Select((text, side) => new RemainingCell(
            text,
            snapshot.SideToThrow == side,
            snapshot.Phase == MatchPhase.Running ? CheckoutPaths.SuggestText(scores[side], snapshot.Rules.Out, snapshot.Rules.Bull) : string.Empty,
            mini[side].Line1,
            mini[side].Line2,
            mini[side].Line1.Length > 0 && side == starter,
            MatchTexts.ThrowerText(snapshot, side)))];
        RebuildPanels();

        if (_cursor is { } c && ScoreTable.VisitIndex(snapshot, c.Leg, c.Round, c.Side) < 0)
        {
            _cursor = null;
            _editing = false;
        }

        Rows.Clear();
        if (snapshot.Legs.Count > 0)
        {
            var shown = ShownLegIndex(snapshot);
            foreach (var row in ScoreTable.BuildRows(snapshot.Legs[shown], snapshot.Sides.Count, shown, _cursor, _editing))
            {
                Rows.Add(row);
            }
        }

        UpdatePending(snapshot);
        var finished = snapshot.Phase == MatchPhase.Finished;
        if (finished && !_wasFinished)
        {
            // The match has just ended: show its summary first.
            _showSummary = true;
        }
        else if (!finished)
        {
            _showSummary = false;
        }

        _wasFinished = finished;
        Summary = finished ? MatchSummaryBuilder.Build(snapshot) : null;
        OnPropertyChanged(nameof(IsSummaryVisible));
        OnPropertyChanged(nameof(IsTableVisible));
        OnPropertyChanged(nameof(IsSummaryToggleVisible));
        OnPropertyChanged(nameof(SideScoreTexts));
        ToggleSummaryCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SideToThrow));
        OnPropertyChanged(nameof(InputColumn));
        OnPropertyChanged(nameof(InputDarts));
        OnPropertyChanged(nameof(StartScores));
        OnPropertyChanged(nameof(Phase));
        OnPropertyChanged(nameof(IsAwaitingStarter));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(IsAwaitingRoundLimitDecision));
        OnPropertyChanged(nameof(LegNumber));
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(SetLegsText));
        OnPropertyChanged(nameof(InfoText));
        OnPropertyChanged(nameof(IsEditingCell));
        OnPropertyChanged(nameof(HasCursor));
        OnPropertyChanged(nameof(ShownLegNumber));
        OnPropertyChanged(nameof(PlayerNames));
        OnPropertyChanged(nameof(StarterChoices));
        _com.Update();
        UpdateDecision();
        NotifyCommands();
        OnComChanged();
    }

    private void RebuildPanels()
    {
        var snapshot = Session.Snapshot;
        var starter = snapshot.Phase == MatchPhase.Running && snapshot.Legs.Count > 0 ? snapshot.Legs[^1].StarterSide : -1;
        IReadOnlyList<StatisticsPanel> Marked(IReadOnlyList<StatisticsPanel> panels) => [.. panels.Select((p, side) => p with { IsStarter = side == starter })];

        // During the match a team shows the figures of the team; the figures per player are part of the summary of the finished match.
        Panels = Marked(StatisticsCatalog.Build(snapshot.Legs, snapshot.Sides, _statisticKeys, snapshot.Result.Sets));
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanEnterScores));
        RequestEndMatchCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        BustCommand.NotifyCanExecuteChanged();
    }
}
