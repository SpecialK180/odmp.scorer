namespace OdmpScore.Core;

/// <summary>
/// Runs work one piece after the other on a thread of the pool, in the order it was posted. The game uses it for what must not make an
/// input wait: writing files to disk (with the flush that makes them survive a power cut) and queueing messages for the receiver.
/// </summary>
public sealed class BackgroundWriter
{
    /// <summary>The writer the application uses; the program waits for it with <see cref="Flush"/> before it ends.</summary>
    public static BackgroundWriter Shared { get; } = new();

    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;

    /// <summary>Queues a piece of work. A fault in it is swallowed: the game goes on, the work has to report its own problems.</summary>
    public void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_gate)
        {
            _tail = _tail.ContinueWith(
                _ =>
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // Nothing to do here: see the summary.
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    /// <summary>Waits until everything posted so far is done; <c>false</c> if that took longer than <paramref name="timeout"/>.</summary>
    public bool Flush(TimeSpan timeout)
    {
        Task tail;
        lock (_gate)
        {
            tail = _tail;
        }

        return tail.Wait(timeout);
    }
}
