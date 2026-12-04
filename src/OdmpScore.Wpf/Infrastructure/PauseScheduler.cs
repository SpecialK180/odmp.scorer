using System.Windows.Threading;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>Runs an action once after a pause (the pause between the darts of the computer opponent). Tests use a fake they step by hand.</summary>
public interface IPauseScheduler
{
    /// <summary>Runs <paramref name="action"/> after <paramref name="delay"/>; disposing the result cancels it.</summary>
    IDisposable Schedule(TimeSpan delay, Action action);
}

/// <summary>The scheduler of the program: a timer of the UI thread.</summary>
public sealed class DispatcherPauseScheduler : IPauseScheduler
{
    public IDisposable Schedule(TimeSpan delay, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var timer = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        timer.Start();
        return new Handle(timer);
    }

    private sealed class Handle(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
