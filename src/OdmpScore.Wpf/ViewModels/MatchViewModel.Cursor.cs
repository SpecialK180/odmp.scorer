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

/// <summary>The edit cursor in the score table: moving it, selecting and clicking cells, correcting an earlier visit.</summary>
public sealed partial class MatchViewModel
{
    /// <summary>The leg the table shows: the leg of the edit cursor, otherwise the running one.</summary>
    public int ShownLegNumber => Session.Snapshot.Legs.Count == 0 ? 0 : Session.Snapshot.Legs[_cursor?.Leg ?? Session.Snapshot.Legs.Count - 1].Number;

    /// <summary>Whether a cell of the table is selected (Ctrl+arrows or a click).</summary>
    public bool HasCursor => _cursor is not null;

    /// <summary>Whether the selected cell is open for a new score (Enter on it).</summary>
    public bool IsEditingCell => _editing;

    /// <summary>
    /// Moves the edit cursor over the cells that hold a visit, through all legs: up and down by rounds (at the end of a leg into the next
    /// or the previous one), left and right by sides. Without a cursor it starts at the last visit. Returns whether it moved.
    /// </summary>
    public bool MoveCursor(int roundDelta, int sideDelta)
    {
        var snapshot = Session.Snapshot;
        if (snapshot.Legs.Count == 0 || _editing)
        {
            return false;
        }

        (int Leg, int Round, int Side)? target = null;
        if (_cursor is not { } c)
        {
            for (var leg = snapshot.Legs.Count - 1; leg >= 0 && target is null; leg--)
            {
                var last = snapshot.Legs[leg].Visits.Count - 1;
                if (last >= 0)
                {
                    var visit = snapshot.Legs[leg].Visits[last];
                    target = (leg, snapshot.Legs[leg].Visits.Take(last).Count(v => v.SideIndex == visit.SideIndex), visit.SideIndex);
                }
            }
        }
        else if (sideDelta != 0)
        {
            var side = c.Side + sideDelta;
            target = ScoreTable.VisitIndex(snapshot, c.Leg, c.Round, side) >= 0 ? (c.Leg, c.Round, side) : null;
        }
        else
        {
            var round = c.Round + roundDelta;
            if (ScoreTable.VisitIndex(snapshot, c.Leg, round, c.Side) >= 0)
            {
                target = (c.Leg, round, c.Side);
            }
            else if (roundDelta < 0 && c.Leg > 0)
            {
                target = ScoreTable.LastCellOfLeg(snapshot, c.Leg - 1, c.Side);
            }
            else if (roundDelta > 0 && c.Leg + 1 < snapshot.Legs.Count)
            {
                target = ScoreTable.FirstCellOfLeg(snapshot, c.Leg + 1, c.Side);
            }
        }

        if (target is null)
        {
            return false;
        }

        _cursor = target;
        _showSummary = false;
        InputText = string.Empty;
        Say(string.Empty, false);
        Refresh();
        return true;
    }

    /// <summary>Selects the cell of a round and side in the shown leg (a click); only cells with a visit can be selected.</summary>
    public bool SelectCell(int leg, int round, int side)
    {
        if (_editing || ScoreTable.VisitIndex(Session.Snapshot, leg, round, side) < 0)
        {
            return false;
        }

        _cursor = (leg, round, side);
        _showSummary = false;
        InputText = string.Empty;
        Say(string.Empty, false);
        Refresh();
        return true;
    }

    /// <summary>Opens the selected cell for a new score; the input line holds the old one.</summary>
    public bool BeginEdit()
    {
        if (_cursor is not { } c || _editing)
        {
            return false;
        }

        var snapshot = Session.Snapshot;
        var index = ScoreTable.VisitIndex(snapshot, c.Leg, c.Round, c.Side);
        if (index < 0)
        {
            return false;
        }

        _editing = true;
        InputText = snapshot.Legs[c.Leg].Visits[index].Score.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Say(string.Empty, false);
        Refresh();
        return true;
    }

    /// <summary>Takes the typed score into the selected cell. A change the rules do not allow stays open with the reason.</summary>
    private bool CommitEdit()
    {
        var c = _cursor!.Value;
        var index = ScoreTable.VisitIndex(Session.Snapshot, c.Leg, c.Round, c.Side);
        var parsed = ScoreExpression.Parse(_inputText);
        if (!parsed.IsSuccess)
        {
            Say(MatchTexts.DescribeParse(parsed.Error!), false);
            return false;
        }

        var result = Session.EditVisit(c.Leg, index, parsed.Value!.Total, null, _services.Settings.ImpossibleScores);
        if (result.Status == EntryStatus.Rejected && result.Rejection?.Code == "edit.reaches_zero" && CanReplaceLastVisit(c.Leg, index))
        {
            // The corrected score finishes the leg: it is entered like a normal visit, so the number of darts is asked.
            var entered = ReplaceLastVisit(c.Leg, index, () => Session.EnterScore(parsed.Value!.Total, _services.Settings.ImpossibleScores), null);
            if (entered is null)
            {
                return false;
            }

            _editing = false;
            _cursor = null;
            InputText = string.Empty;
            Say(string.Empty, false);
            PendingCheckout = entered.CheckoutDartCounts;
            Refresh();
            return true;
        }

        if (result.Status == EntryStatus.Rejected)
        {
            Say(MatchTexts.Describe(result.Rejection), false);
            return false;
        }

        _editing = false;
        _cursor = null;
        InputText = string.Empty;
        Say(result.Warning is null ? string.Empty : MatchTexts.Describe(result.Warning), result.Warning is not null);
        Refresh();
        return true;
    }

    /// <summary>
    /// "Rest in N darts" on the selected cell. The checkout visit of a finished leg gets the new dart count. The last visit of the running
    /// leg is taken back and entered again as the checkout of its thrower (the visit can then not have been a checkout before).
    /// Any other cell cannot become a checkout: the leg would end earlier.
    /// </summary>
    private bool CheckoutInCell(int darts)
    {
        var c = _cursor!.Value;
        var snapshot = Session.Snapshot;
        var index = ScoreTable.VisitIndex(snapshot, c.Leg, c.Round, c.Side);
        if (index < 0)
        {
            return false;
        }

        var leg = snapshot.Legs[c.Leg];
        var visit = leg.Visits[index];
        var isLast = index == leg.Visits.Count - 1;
        var isRunningLeg = c.Leg == snapshot.Legs.Count - 1 && snapshot.CurrentLeg is not null;
        var isCheckout = leg.EndedBy == LegEnd.Checkout && isLast;

        bool done;
        if (isCheckout)
        {
            var edited = Session.EditVisit(c.Leg, index, visit.Score, darts, _services.Settings.ImpossibleScores);
            done = edited.Status != EntryStatus.Rejected;
            if (!done)
            {
                Say(MatchTexts.Describe(edited.Rejection), false);
            }
        }
        else if (isRunningLeg && isLast && !HasPendingCheckout && !IsAwaitingRoundLimitDecision && !Session.ThrowersPending)
        {
            done = ReplaceLastVisitWithCheckout(c.Leg, index, darts);
        }
        else
        {
            Say(Strings.Format("Hint.RestInDarts", darts), false);
            return false;
        }

        if (!done)
        {
            return false;
        }

        _editing = false;
        _cursor = null;
        InputText = string.Empty;
        Say(string.Empty, false);
        Refresh();
        return true;
    }

    private bool CanReplaceLastVisit(int legIndex, int visitIndex)
    {
        var snapshot = Session.Snapshot;
        return snapshot.CurrentLeg is not null
            && legIndex == snapshot.Legs.Count - 1
            && visitIndex == snapshot.Legs[legIndex].Visits.Count - 1
            && !HasPendingCheckout
            && !IsAwaitingRoundLimitDecision
            && !Session.ThrowersPending;
    }

    private bool ReplaceLastVisitWithCheckout(int legIndex, int visitIndex, int darts) =>
        ReplaceLastVisit(legIndex, visitIndex, () => Session.CheckoutRemaining(darts), Strings.Format("Hint.RestInDarts", darts)) is not null;

    // Takes the last visit back and enters another one for its thrower; if that is refused, the visit is brought back.
    private SessionResult? ReplaceLastVisit(int legIndex, int visitIndex, Func<SessionResult> enter, string? hint)
    {
        var visitsBefore = Session.Snapshot.Legs[legIndex].Visits.Count;
        if (Session.Undo().Status != EntryStatus.Accepted)
        {
            return null;
        }

        var after = Session.Snapshot;
        if (after.Legs.Count != legIndex + 1 || after.Legs[legIndex].Visits.Count != visitsBefore - 1 || visitsBefore - 1 != visitIndex)
        {
            // The last step was not this visit (an edit): leave everything as it was.
            Session.Redo();
            Say(hint ?? string.Empty, false);
            return null;
        }

        var result = enter();
        if (result.Status == EntryStatus.Rejected)
        {
            Session.Redo();
            Say(hint ?? MatchTexts.Describe(result.Rejection), false);
            return null;
        }

        return result;
    }

    /// <summary>Esc: closes the open cell, then the cursor. Returns whether there was something to close.</summary>
    private bool LeaveCursor()
    {
        if (_cursor is null)
        {
            return false;
        }

        if (_editing)
        {
            _editing = false;
            InputText = string.Empty;
        }
        else
        {
            _cursor = null;
        }

        Say(string.Empty, false);
        Refresh();
        return true;
    }

    /// <summary>
    /// A click on a cell of the table. Before the first dart it chooses the starter (the side of the column). A cell with a visit is opened for a new score
    /// by a single click.
    /// </summary>
    public bool ClickCell(int leg, int round, int side)
    {
        if (Phase == MatchPhase.Setup)
        {
            return Start(side);
        }

        if (Session.CanChangeStarter && ScoreTable.VisitIndex(Session.Snapshot, leg, round, side) < 0)
        {
            // Before the first dart another cell of the first round can still take the throw.
            var changed = Session.ChangeStarter(side);
            Say(changed.Status == EntryStatus.Accepted ? string.Empty : MatchTexts.Describe(changed.Rejection), false);
            return changed.Status == EntryStatus.Accepted;
        }

        if (_cursor is { } c && c == (leg, round, side))
        {
            return _editing || BeginEdit();
        }

        if (_editing)
        {
            _editing = false;
            InputText = string.Empty;
        }

        // One click on a cell with a visit opens it for a new score; the other cells are not touched.
        return SelectCell(leg, round, side) && BeginEdit();
    }
}
