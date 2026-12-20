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

/// <summary>The questions the match asks the operator: starter, throwers of the teams, finishing darts, round limit, end of match, and the "Game Shot" notice.</summary>
public sealed partial class MatchViewModel
{
    // Takes the notice away (and lets the computer go on); the match goes on with the next leg.
    private bool AcceptLegShot()
    {
        _legShotText = null;
        _com.Hold = false;
        OnPropertyChanged(nameof(HasLegShot));
        Refresh();
        return true;
    }

    // Cancel: the finishing visit is taken back, the leg runs again.
    private bool CancelLegShot()
    {
        _legShotText = null;
        _com.Hold = false;
        var result = Session.Undo();
        OnPropertyChanged(nameof(HasLegShot));
        Refresh();
        return result.Status == EntryStatus.Accepted;
    }

    /// <summary>The question that is open now, or <c>null</c>. Starter, dart count and round-limit winner follow from the state of the match.</summary>
    public Decision? Decision
    {
        get => _decision;
        private set
        {
            if (SetProperty(ref _decision, value))
            {
                OnPropertyChanged(nameof(HasDecision));
                OnPropertyChanged(nameof(IsDecisionVisible));
                ChooseCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasDecision => _decision is not null;

    /// <summary>Asks how the match ended: won by a side, a draw or abandoned. Esc or choosing again closes the question.</summary>
    public bool RequestEndMatch()
    {
        if (Phase != MatchPhase.Running || HasPendingCheckout || HasLegShot)
        {
            Say(Strings.Get("Hint.NotRunning"), false);
            return false;
        }

        _endRequested = true;
        UpdateDecision();
        return true;
    }

    /// <summary>Answers the open question with the answer of that number. A disabled or missing answer does nothing and says why.</summary>
    public bool Choose(int number)
    {
        var option = _decision?.Options.FirstOrDefault(o => o.Number == number);
        if (_decision is null || option is null)
        {
            return false;
        }

        if (!option.IsEnabled)
        {
            Say(Strings.Get("Hint.CheckoutDarts"), false);
            return false;
        }

        var sides = Session.Snapshot.Sides.Count;
        switch (_decision.Kind)
        {
            case DecisionKind.Starter:
                return Start(number - 1);
            case DecisionKind.Throwers:
                return PickThrower(number - 1);
            case DecisionKind.CheckoutDarts:
                return ConfirmCheckout(number);
            case DecisionKind.LegShot:
                return number == 1 ? AcceptLegShot() : CancelLegShot();
            case DecisionKind.RoundLimitWinner:
                var winner = number <= sides ? number - 1 : (int?)null;
                return Report(Session.ResolveRoundLimit(winner));
            case DecisionKind.AbortComputer:
                _abortAsked = false;
                if (number == 2)
                {
                    _com.Resume();
                }

                UpdateDecision();
                return true;
            default:
                _endRequested = false;
                var outcome = number <= sides ? MatchOutcome.Won(number - 1) : number == sides + 1 ? MatchOutcome.Drawn : MatchOutcome.Abandoned;
                var done = number <= sides + 2 && Report(Session.EndMatch(outcome));
                UpdateDecision();
                return done;
        }
    }

    // The teams, in order of the sides, whose first thrower the operator has to name at the start of a leg.
    private IReadOnlyList<int> TeamSides => [.. Session.Snapshot.Sides.Select((s, i) => (s, i)).Where(t => t.s.IsTeam).Select(t => t.i)];

    /// <summary>
    /// Answers the question who throws first for the next team: the player of that team with this index. After the last team the choice
    /// goes to the match and the leg can be played; the players of a team then alternate.
    /// </summary>
    public bool PickThrower(int playerIndex)
    {
        var teams = TeamSides;
        if (!Session.ThrowersPending || _throwerPicks.Count >= teams.Count)
        {
            return false;
        }

        var side = Session.Snapshot.Sides[teams[_throwerPicks.Count]];
        if (playerIndex < 0 || playerIndex >= side.Players.Count)
        {
            return false;
        }

        _throwerPicks.Add(playerIndex);
        if (_throwerPicks.Count < teams.Count)
        {
            UpdateDecision();
            return true;
        }

        var sides = Session.Snapshot.Sides;
        var starts = new List<int>();
        var next = 0;
        for (var i = 0; i < sides.Count; i++)
        {
            starts.Add(sides[i].IsTeam ? _throwerPicks[next++] : 0);
        }

        _throwerPicks.Clear();
        return Report(Session.ChooseThrowers(starts));
    }

    private readonly List<int> _throwerPicks = [];

    private void UpdateDecision()
    {
        var snapshot = Session.Snapshot;
        var names = snapshot.Sides.Select(s => s.Name).ToList();
        if (snapshot.Phase != MatchPhase.Running)
        {
            _endRequested = false;
        }

        if (snapshot.Phase == MatchPhase.Setup)
        {
            Decision = new Decision(DecisionKind.Starter, Strings.Get("Decision.Starter"), [.. names.Select((n, i) => new DecisionOption(i + 1, n, true))]);
        }
        else if (_legShotText is not null)
        {
            Decision = new Decision(
                DecisionKind.LegShot,
                _legShotText,
                [new DecisionOption(1, Strings.Get(snapshot.Phase == MatchPhase.Finished ? "Decision.LegShotOkEnd" : "Decision.LegShotOk"), true), new DecisionOption(2, Strings.Get("Decision.LegShotBack"), true)]);
        }
        else if (HasPendingCheckout)
        {
            Decision = new Decision(
                DecisionKind.CheckoutDarts,
                Strings.Get("Decision.Checkout"),
                [.. Enumerable.Range(1, 3).Select(n => new DecisionOption(n, Strings.Format(n == 1 ? "Decision.Dart" : "Decision.Darts", n), _pendingCheckout!.Contains(n)))]);
        }
        else if (snapshot.IsAwaitingRoundLimitDecision)
        {
            Decision = new Decision(
                DecisionKind.RoundLimitWinner,
                Strings.Get("Decision.RoundLimit"),
                [.. names.Select((n, i) => new DecisionOption(i + 1, n, true)), new DecisionOption(names.Count + 1, Strings.Get("Decision.NoWinner"), true)]);
        }
        else if (_abortAsked && _com.IsComputerToThrow)
        {
            Decision = new Decision(
                DecisionKind.AbortComputer,
                Strings.Get("Decision.AbortComputer"),
                [new DecisionOption(1, Strings.Get("Decision.ComputerStop"), true), new DecisionOption(2, Strings.Get("Decision.ComputerGo"), true)]);
        }
        else if (_endRequested)
        {
            Decision = new Decision(
                DecisionKind.EndMatch,
                Strings.Get("Decision.EndMatch"),
                [
                    .. names.Select((n, i) => new DecisionOption(i + 1, Strings.Format("Decision.WonBy", n), true)),
                    new DecisionOption(names.Count + 1, Strings.Get("Decision.Drawn"), true),
                    new DecisionOption(names.Count + 2, Strings.Get("Decision.Abandoned"), true),
                ]);
        }
        else if (snapshot.ThrowersPending)
        {
            var teams = TeamSides;
            var side = snapshot.Sides[teams[Math.Min(_throwerPicks.Count, teams.Count - 1)]];
            Decision = new Decision(
                DecisionKind.Throwers,
                Strings.Format("Decision.Throwers", side.Name),
                [.. side.Players.Select((p, i) => new DecisionOption(i + 1, p.Name, true))]);
        }
        else
        {
            Decision = null;
        }

        if (!snapshot.ThrowersPending)
        {
            _throwerPicks.Clear();
        }
    }

    private bool CanChoose(int number) => _decision?.Options.Any(o => o.Number == number) == true;
}
