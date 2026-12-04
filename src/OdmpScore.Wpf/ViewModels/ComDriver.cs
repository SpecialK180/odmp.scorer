using OdmpScore.Core;
using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;
using OdmpScore.Wpf.Infrastructure;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>
/// Lets the computer opponent throw in the UI: when it is the computer's turn it throws one dart per pause
/// (<paramref name="pauseMs"/>), shows each dart, and after the last one records the visit like an entered one. Any other change of
/// the match (undo, an edit) drops a visit that is being thrown. <see cref="Pause"/> stops it until <see cref="Resume"/>.
/// </summary>
public sealed class ComDriver(MatchSession session, IAimPlanner planner, IRandom random, IPauseScheduler scheduler, Func<int> pauseMs, Action changed) : IDisposable
{
    private readonly List<string> _darts = [];
    private ComTurn? _turn;
    private IDisposable? _timer;
    private (int Legs, int Visits, int? Side) _key;
    private bool _paused;
    private bool _disposed;

    /// <summary>The darts of the visit that is being thrown, as sector names (<c>T20</c>, <c>None</c>, …).</summary>
    public IReadOnlyList<string> Darts => _darts;

    /// <summary>Whether a visit is being thrown now.</summary>
    public bool IsThrowing => _turn is not null;

    /// <summary>Whether the computer was stopped by hand and waits for <see cref="Resume"/> (or for the visit to be entered by hand).</summary>
    public bool IsPaused => _paused;

    /// <summary>Whether a computer opponent is to throw next.</summary>
    public bool IsComputerToThrow => ComputerToThrow(session.Snapshot);

    /// <summary>Whether the computer is to throw and not stopped: entering a score by hand is not possible then.</summary>
    public bool BlocksInput => IsComputerToThrow && !_paused;

    /// <summary>While set, the computer does not begin a visit (the operator still has to confirm the end of a leg).</summary>
    public bool Hold { get; set; }

    /// <summary>To be called after every change of the match: drops a visit that no longer fits, and starts the next one if it is the computer's turn.</summary>
    public void Update()
    {
        if (_disposed)
        {
            return;
        }

        var snapshot = session.Snapshot;
        if (_turn is not null && KeyOf(snapshot) != _key)
        {
            Cancel();
        }

        if (!ComputerToThrow(snapshot))
        {
            _paused = false;
            return;
        }

        if (_turn is null && !_paused && !Hold)
        {
            var begun = session.BeginComTurn(planner);
            if (!begun.IsSuccess)
            {
                return;
            }

            _turn = begun.Value;
            _key = KeyOf(snapshot);
            _darts.Clear();
            Wait(Next);
            changed();
        }
    }

    /// <summary>Stops the computer: a visit being thrown is dropped and nothing is thrown until <see cref="Resume"/>.</summary>
    public void Pause()
    {
        Cancel();
        _paused = true;
        changed();
    }

    /// <summary>Lets the computer go on after <see cref="Pause"/>.</summary>
    public void Resume()
    {
        _paused = false;
        Update();
        changed();
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }

    private void Next()
    {
        _timer = null;
        if (_turn is null)
        {
            return;
        }

        var dart = _turn.ThrowNextDart(random);
        _darts.Add(dart.Sector);
        if (_turn.IsComplete)
        {
            // The last dart stays visible for one pause before the visit is recorded.
            Wait(Finish);
        }
        else
        {
            Wait(Next);
        }

        changed();
    }

    private void Finish()
    {
        _timer = null;
        var result = _turn?.Result;
        _turn = null;
        if (result is null)
        {
            return;
        }

        session.ApplyComTurn(result);
        _darts.Clear();
        Update();
        changed();
    }

    private void Wait(Action action) => _timer = scheduler.Schedule(TimeSpan.FromMilliseconds(Math.Max(0, pauseMs())), action);

    private void Cancel()
    {
        _timer?.Dispose();
        _timer = null;
        _turn = null;
        _darts.Clear();
    }

    private static bool ComputerToThrow(MatchSnapshot snapshot) =>
        snapshot.Phase == MatchPhase.Running && snapshot.SideToThrow is { } side && snapshot.Sides[side].IsComputer;

    private static (int, int, int?) KeyOf(MatchSnapshot snapshot) =>
        (snapshot.Legs.Count, snapshot.Legs.Count == 0 ? 0 : snapshot.Legs[^1].Visits.Count, snapshot.SideToThrow);
}
