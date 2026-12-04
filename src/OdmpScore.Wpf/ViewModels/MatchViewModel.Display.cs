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

    private IReadOnlyList<ScoreRow> _completedRows = [];
    private ScoreRow _pendingRow = new(1, [], []);

    // Splits the table into the finished rounds and the round being played (see PendingRow).
    private void UpdatePending(MatchSnapshot snapshot)
    {
        var sides = snapshot.Sides.Count;
        IReadOnlyList<ScoreRow> shown = [.. Rows];
        var currentIndex = snapshot.Legs.Count - 1;
        var showsCurrent = snapshot.CurrentLeg is not null && (_cursor?.Leg ?? currentIndex) == currentIndex;
        var current = snapshot.CurrentLeg is not null && !showsCurrent ? ScoreTable.BuildRows(snapshot.Legs[currentIndex], sides, currentIndex) : shown;
        if (snapshot.CurrentLeg is not null && current.Count > 0 && current[^1].Items!.Any(c => !c.HasVisit))
        {
            PendingRow = current[^1];
            CompletedRows = showsCurrent ? [.. shown.Take(shown.Count - 1)] : shown;
            return;
        }

        var empty = Enumerable.Range(0, sides).Select(side => new ScoreCell(string.Empty, Math.Max(currentIndex, 0), current.Count, side, false, false)).ToList();
        PendingRow = new ScoreRow(current.Count + 1, [.. empty.Select(c => c.Text)], empty);
        CompletedRows = shown;
    }

    private void Refresh()
    {
        var snapshot = Session.Snapshot;
        var checkoutLegs = CheckoutLegCount(snapshot);
        if (checkoutLegs > _checkoutLegs && snapshot.Phase is MatchPhase.Running or MatchPhase.Finished)
        {
            // A leg has just been won (the last one of the match too): say so before the next one is played or the summary is shown.
            _legShotText = MatchTexts.LegShotText(snapshot);
            _com.Hold = true;
            OnPropertyChanged(nameof(HasLegShot));
        }
        else if (checkoutLegs < _checkoutLegs || snapshot.Phase is not (MatchPhase.Running or MatchPhase.Finished))
        {
            _legShotText = null;
            _com.Hold = false;
            OnPropertyChanged(nameof(HasLegShot));
        }

        _checkoutLegs = checkoutLegs;
        var scores = ScoreTable.RemainingScores(snapshot);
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
            var shown = _cursor?.Leg ?? snapshot.Legs.Count - 1;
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
