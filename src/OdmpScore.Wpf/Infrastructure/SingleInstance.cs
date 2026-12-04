namespace OdmpScore.Wpf.Infrastructure;

/// <summary>
/// Keeps the program to one running copy per Windows user: two copies would share <c>session.json</c>, the outbox and the revision counters.
/// The first copy holds a named mutex; a second one wakes the first (which brings its window forward) and ends.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _wake;
    private readonly RegisteredWaitHandle _registration;

    private SingleInstance(Mutex mutex, EventWaitHandle wake, Action onWake)
    {
        _mutex = mutex;
        _wake = wake;
        _registration = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => onWake(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// Becomes the one running copy, or returns <c>null</c> after waking the copy that already runs. Waits a moment first, so a copy
    /// that is just ending (restart after an update) does not count.
    /// </summary>
    /// <param name="name">Tells programs apart (tests pass a name of their own).</param>
    /// <param name="onWake">Called on a pool thread when another copy was started.</param>
    /// <param name="wait">How long to wait for a copy that is ending.</param>
    public static SingleInstance? TryAcquire(string name, Action onWake, TimeSpan? wait = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(onWake);

        // "Local\": per Windows session, like the profile folder the data lives in.
        var mutex = new Mutex(false, $@"Local\{name}.instance");
        var wake = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.wake");
        bool owned;
        try
        {
            owned = mutex.WaitOne(wait ?? TimeSpan.FromSeconds(3));
        }
        catch (AbandonedMutexException)
        {
            // The previous copy ended without letting go (crash): the mutex is ours now.
            owned = true;
        }

        if (owned)
        {
            return new SingleInstance(mutex, wake, onWake);
        }

        wake.Set();
        wake.Dispose();
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        _registration.Unregister(null);
        _wake.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
