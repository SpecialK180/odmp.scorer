using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>What the footer says about the sending.</summary>
public enum SyncState
{
    /// <summary>No address is set: the game works, nothing is sent.</summary>
    NotConfigured,

    /// <summary>Everything that was queued has been delivered.</summary>
    Online,

    /// <summary>Messages wait for their turn.</summary>
    Pending,

    /// <summary>The last attempt got no answer; it is tried again.</summary>
    Offline,

    /// <summary>Sending is stopped until the token (or the setup) is fixed.</summary>
    Stopped,
}

/// <summary>One entry of the list of hints for the operator: when, which code, the receiver's own words (plain text), and what is to be done.</summary>
public sealed record NoticeItem(DateTimeOffset At, string Code, string? MatchId, string Text, string Message, bool NeedsFixtureDecision, bool IsError);

/// <summary>
/// The footer and the list of hints: online or offline, how many messages wait, when the last one went through, and the
/// hints of <see cref="RejectPolicy"/> and of the program's own checks with code and message. Texts of the receiver are shown as plain text.
/// The decisions about a fixture that was refused are made here.
/// </summary>
public sealed class SyncStatusViewModel : ObservableObject, IDisposable
{
    private const int MaxNotices = 100;

    private readonly AppServices _services;
    private readonly System.Windows.Threading.DispatcherSynchronizationContext? _context;
    private SyncState _state = SyncState.NotConfigured;
    private string _text = string.Empty;
    private int _pending;
    private DateTimeOffset? _lastSuccess;
    private bool _lastAttemptFailed;
    private string? _stopCode;

    public SyncStatusViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        // Events come from the sending thread: with a window's dispatcher they are handed over to it, otherwise (tests) they run at once.
        _context = SynchronizationContext.Current as System.Windows.Threading.DispatcherSynchronizationContext;

        services.Outbox.Progress += OnProgress;
        services.Sync.Policy.NoticeRaised += OnNotice;
        services.Sync.Diagnostic += OnDiagnostic;

        foreach (var notice in StartupNotices(services))
        {
            Notices.Add(notice);
        }

        ResendWithoutFixtureCommand = new RelayCommand<NoticeItem>(n => ResendWithoutFixture(n), n => n is { NeedsFixtureDecision: true });
        StopSyncingCommand = new RelayCommand<NoticeItem>(n => StopSyncing(n), n => n is { NeedsFixtureDecision: true });
        ClearNoticesCommand = new RelayCommand(() =>
        {
            Notices.Clear();
            OnPropertyChanged(nameof(NoticeCount));
        });
        Refresh();
    }

    public SyncState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    /// <summary>The line for the footer.</summary>
    public string StatusText
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    /// <summary>How many messages are waiting.</summary>
    public int PendingCount
    {
        get => _pending;
        private set => SetProperty(ref _pending, value);
    }

    /// <summary>When the last message was acknowledged (or the capabilities were last read), if ever in this run.</summary>
    public DateTimeOffset? LastSuccess
    {
        get => _lastSuccess;
        private set => SetProperty(ref _lastSuccess, value);
    }

    /// <summary>The hints, newest last. Shown in the footer's list; at most 100.</summary>
    public ObservableCollection<NoticeItem> Notices { get; } = [];

    public int NoticeCount => Notices.Count;

    public bool HasErrors => Notices.Any(n => n.IsError);

    public IRelayCommand<NoticeItem> ResendWithoutFixtureCommand { get; }

    public IRelayCommand<NoticeItem> StopSyncingCommand { get; }

    public IRelayCommand ClearNoticesCommand { get; }

    /// <summary>Works out the state again (after a tick, a new setting, a new token).</summary>
    public void Refresh()
    {
        var items = _services.Outbox.Items;
        PendingCount = items.Count;
        var policy = _services.Sync.Policy;

        if (!_services.Connection.IsConfigured)
        {
            State = SyncState.NotConfigured;
            StatusText = PendingCount > 0
                ? Strings.Format("Sync.NotConfiguredPending", PendingCount)
                : Strings.Get("Footer.NotConfigured");
        }
        else if (policy.IsStopped)
        {
            State = SyncState.Stopped;
            StatusText = _stopCode is "unauthorized" or "forbidden" ? Strings.Get("Sync.StoppedToken") : Strings.Get("Sync.StoppedSetup");
        }
        else if (_lastAttemptFailed && PendingCount > 0)
        {
            State = SyncState.Offline;
            StatusText = Strings.Format("Sync.Offline", PendingCount);
        }
        else if (PendingCount > 0)
        {
            State = SyncState.Pending;
            StatusText = Strings.Format(PendingCount == 1 ? "Sync.PendingOne" : "Sync.Pending", PendingCount);
        }
        else
        {
            State = SyncState.Online;
            StatusText = LastSuccess is { } at
                ? Strings.Format("Sync.Online", at.ToString("HH:mm:ss", CultureInfo.CurrentCulture))
                : Strings.Get("Sync.OnlineNone");
        }

        foreach (var command in new[] { ResendWithoutFixtureCommand, StopSyncingCommand })
        {
            command.NotifyCanExecuteChanged();
        }
    }

    // --- Fixture decisions ---

    /// <summary>The operator's decision: send the match without the refused fixture.</summary>
    public bool ResendWithoutFixture(NoticeItem? notice) => Decide(notice, (id) => _services.Sync.ResendWithoutFixture(id));

    /// <summary>The operator's decision: play the match under another fixture.</summary>
    public bool ResendWithFixture(NoticeItem? notice, string fixtureId) => Decide(notice, (id) => _services.Sync.ResendWithFixture(id, fixtureId));

    /// <summary>The operator's decision: give the message up and stop following the match.</summary>
    public bool StopSyncing(NoticeItem? notice) => Decide(notice, (id) => _services.Sync.StopSyncing(id));

    private bool Decide(NoticeItem? notice, Func<Guid, bool> action)
    {
        if (notice is not { NeedsFixtureDecision: true, MatchId: { } id } || !Guid.TryParse(id, out var matchId))
        {
            return false;
        }

        var done = action(matchId);
        if (done)
        {
            Notices.Remove(notice);
            OnPropertyChanged(nameof(NoticeCount));
            OnPropertyChanged(nameof(HasErrors));
        }

        Refresh();
        return done;
    }

    /// <summary>Stops listening (the program is closing).</summary>
    public void Dispose()
    {
        _services.Outbox.Progress -= OnProgress;
        _services.Sync.Policy.NoticeRaised -= OnNotice;
        _services.Sync.Diagnostic -= OnDiagnostic;
    }

    // --- Events from the sending thread ---

    private void OnProgress(object? sender, OutboxEventArgs e) => Post(() =>
    {
        switch (e.Kind)
        {
            case OutboxEventKind.Delivered:
                _lastAttemptFailed = false;
                LastSuccess = _services.Clock.Now;
                break;
            case OutboxEventKind.Retrying:
                _lastAttemptFailed = true;
                break;
        }

        Refresh();
    });

    private void OnNotice(object? sender, OperatorNoticeEventArgs e) => Post(() =>
    {
        var notice = e.Notice;
        if (notice.Action == NoticeAction.Stopped)
        {
            _stopCode = notice.Code;
        }

        Add(new NoticeItem(
            notice.At,
            notice.Code,
            notice.MatchId,
            Title(notice.Code) + (notice.Action == NoticeAction.WaitingForOperator ? " – " + Strings.Get("Notice.Decide") : string.Empty),
            notice.Message,
            notice.Action == NoticeAction.WaitingForOperator && notice.Code is OdmpErrorCodes.UnknownFixture or OdmpErrorCodes.FixtureTaken,
            notice.Action is NoticeAction.Stopped or NoticeAction.Discarded));
        Refresh();
    });

    private void OnDiagnostic(object? sender, SyncDiagnosticEventArgs e) => Post(() =>
    {
        var d = e.Diagnostic;
        Add(new NoticeItem(d.At, d.Kind.ToString(), d.MatchId, Strings.Get("Notice.Diagnostic"), string.Join("; ", d.Details.Prepend(d.Message)), false, true));
    });

    private void Add(NoticeItem item)
    {
        Notices.Add(item);
        if (Notices.Count > MaxNotices)
        {
            Notices.RemoveAt(0);
        }

        OnPropertyChanged(nameof(NoticeCount));
        OnPropertyChanged(nameof(HasErrors));
    }

    // Events come from the sending thread: the lists belong to the window's thread.
    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    private static string Title(string code) => code switch
    {
        OdmpErrorCodes.Unauthorized => Strings.Get("Notice.Unauthorized"),
        OdmpErrorCodes.Forbidden => Strings.Get("Notice.Forbidden"),
        OdmpErrorCodes.UnsupportedVersion or OdmpErrorCodes.UnsupportedCapability or OdmpErrorCodes.UnsupportedRules => Strings.Get("Notice.Unsupported"),
        OdmpErrorCodes.TooLarge => Strings.Get("Notice.TooLarge"),
        OdmpErrorCodes.InvalidMessage or OdmpErrorCodes.InconsistentResult => Strings.Get("Notice.Invalid"),
        OdmpErrorCodes.TooOld => Strings.Get("Notice.TooOld"),
        OdmpErrorCodes.UnknownFixture => Strings.Get("Notice.UnknownFixture"),
        OdmpErrorCodes.FixtureTaken => Strings.Get("Notice.FixtureTaken"),
        "setup_fault" => Strings.Get("Notice.SetupFault"),
        "revision_exhausted" => Strings.Get("Notice.RevisionExhausted"),
        _ => Strings.Format("Notice.Other", code),
    };

    /// <summary>Hints about files that could not be used when the program started.</summary>
    public static IReadOnlyList<NoticeItem> StartupNotices(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var now = services.Clock.Now;
        var list = new List<NoticeItem>();

        void Problem(string code, string text, string detail) => list.Add(new NoticeItem(now, code, null, text, detail, false, true));

        if (services.SettingsLoad.Status is StoreStatus.Corrupt)
        {
            Problem("settings.corrupt", Strings.Get("Notice.SettingsCorrupt"), services.SettingsLoad.Detail ?? string.Empty);
        }
        else if (services.SettingsLoad.Status is StoreStatus.NewerVersion or StoreStatus.MigrationFailed)
        {
            Problem("settings.newer", Strings.Get("Notice.SettingsNewer"), services.SettingsLoad.Detail ?? string.Empty);
        }

        foreach (var p in services.SettingsLoad.Problems)
        {
            Problem("settings." + p.Field, Strings.Get("Notice.SettingsProblem"), p.Message);
        }

        if (services.TokenLoad.Status == TokenStatus.Unreadable)
        {
            Problem("token.unreadable", Strings.Get("Notice.TokenUnreadable"), string.Empty);
        }

        if (services.DefaultsLoad.Problem is { } defaults)
        {
            Problem("capabilities.defaults", Strings.Get("Notice.DefaultsProblem"), defaults);
        }

        foreach (var p in services.OutboxStore.Problems)
        {
            Problem("outbox.file", Strings.Get("Notice.OutboxFile"), p);
        }

        return list;
    }
}

/// <summary>
/// Drives the sending: calls <see cref="SyncOrchestrator.TickAsync"/> again and again, waiting as long as the orchestrator suggests
/// (at most a minute) or until a new message is queued, so every change of the match goes out at once.
/// A failing tick is reported and does not end the loop; the game never depends on it.
/// </summary>
public sealed class SyncPump : IDisposable
{
    private readonly AppServices _services;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private TaskCompletionSource _wake = NewWake();

    /// <param name="delay">Waits (tests pass one that does not wait).</param>
    public SyncPump(AppServices services, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _delay = delay ?? Task.Delay;
        services.Sync.Queued += OnQueued;
    }

    /// <summary>Raised after every tick (with the exception if it failed).</summary>
    public event EventHandler<Exception?>? Ticked;

    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Does one tick now; returns how many messages were sent.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var sent = await _services.Sync.TickAsync(cancellationToken).ConfigureAwait(false);
            Ticked?.Invoke(this, null);
            return sent;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Ticked?.Invoke(this, ex);
            return 0;
        }
    }

    /// <summary>Starts the loop in the background.</summary>
    public void Start()
    {
        if (IsRunning)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // A new wake signal first, then the tick: whatever is queued meanwhile ends the wait below at once.
                    var wake = NewWake();
                    Volatile.Write(ref _wake, wake);
                    await RunOnceAsync(token).ConfigureAwait(false);
                    await WaitAsync(wake.Task, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });
    }

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void OnQueued(object? sender, EventArgs e) => Volatile.Read(ref _wake).TrySetResult();

    // The suggested delay, cut short when the wake signal comes.
    private async Task WaitAsync(Task wake, CancellationToken cancellationToken)
    {
        using var cut = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = _delay(_services.Sync.SuggestedDelay, cut.Token);
        await Task.WhenAny(delay, wake).ConfigureAwait(false);
        await cut.CancelAsync().ConfigureAwait(false);
        try
        {
            await delay.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The wake signal ended the wait.
        }
    }

    /// <summary>Stops the loop and waits for it.</summary>
    public async Task StopAsync()
    {
        if (_cts is null || _loop is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping is what was asked for.
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _services.Sync.Queued -= OnQueued;
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
