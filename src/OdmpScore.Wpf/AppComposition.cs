using System.Net.Http;
using OdmpScore.Core;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Infrastructure;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf;

/// <summary>What became of "Send match from CSV": whether the match was queued, the sentence to show, and the id of the match.</summary>
public sealed record CsvSendResult(bool Queued, string Message, Guid? MatchId);

/// <summary>
/// Everything the program is built from, made once at start. The view models get what they need from here by constructor.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly SettingsHolder _settings;
    private PlayerCreator? _playerCreator;

    internal AppServices(
        StoragePaths paths,
        SettingsStore settingsStore,
        SettingsLoad settingsLoad,
        SettingsHolder settings,
        ITokenStore tokens,
        TokenLoad tokenLoad,
        TokenHolder tokenHolder,
        ConnectionManager connection,
        IClock clock,
        IIdGenerator ids,
        IRandom random,
        FileCapabilitiesStore capabilitiesStore,
        DefaultsLoad defaultsLoad,
        CapabilitiesProvider capabilities,
        FileOutboxStore outboxStore,
        Outbox outbox,
        SyncOrchestrator sync,
        SessionStore sessions,
        HistoryStore history,
        CsvFileStore csv,
        PlayerListStore playerList,
        SharedHistory shared,
        string machineName,
        IPauseScheduler scheduler)
    {
        Scheduler = scheduler;
        Paths = paths;
        SettingsStore = settingsStore;
        SettingsLoad = settingsLoad;
        _settings = settings;
        Tokens = tokens;
        TokenLoad = tokenLoad;
        TokenHolder = tokenHolder;
        Connection = connection;
        Clock = clock;
        Ids = ids;
        Random = random;
        CapabilitiesStore = capabilitiesStore;
        DefaultsLoad = defaultsLoad;
        Capabilities = capabilities;
        OutboxStore = outboxStore;
        Outbox = outbox;
        Sync = sync;
        Sessions = sessions;
        History = history;
        Csv = csv;
        PlayerList = playerList;
        Shared = shared;
        MachineName = machineName;
    }

    public StoragePaths Paths { get; }

    /// <summary>
    /// Where the disk writes of a running match and the messages for the receiver are done behind the game; <c>null</c> (the default,
    /// and in the tests) does them before an input is answered. <see cref="UseBackgroundWrites"/> turns it on.
    /// </summary>
    public BackgroundWriter? Writer { get; private set; }

    /// <summary>Makes the writes of a running match and the queueing for the receiver wait no more for the disk (see <see cref="Writer"/>).</summary>
    public void UseBackgroundWrites()
    {
        Writer = BackgroundWriter.Shared;
        Sync.Writer = Writer;
    }

    public SettingsStore SettingsStore { get; }

    /// <summary>What the settings file was like at start (problems to show to the operator).</summary>
    public SettingsLoad SettingsLoad { get; }

    /// <summary>The settings in use now.</summary>
    public AppSettings Settings => _settings.Current;

    public ITokenStore Tokens { get; }

    /// <summary>What the token file was like at start.</summary>
    public TokenLoad TokenLoad { get; }

    public TokenHolder TokenHolder { get; }

    public ConnectionManager Connection { get; }

    public IClock Clock { get; }

    public IIdGenerator Ids { get; }

    public IRandom Random { get; }

    public FileCapabilitiesStore CapabilitiesStore { get; }

    /// <summary>What the file of default capabilities was like at start (a problem to show, if any).</summary>
    public DefaultsLoad DefaultsLoad { get; }

    public CapabilitiesProvider Capabilities { get; }

    public FileOutboxStore OutboxStore { get; }

    public Outbox Outbox { get; }

    public SyncOrchestrator Sync { get; }

    public SessionStore Sessions { get; }

    public HistoryStore History { get; }

    public CsvFileStore Csv { get; }

    /// <summary>The player list last loaded from the receiver (<c>players.json</c>).</summary>
    public PlayerListStore PlayerList { get; }

    /// <summary>The scope of the player list for the current base URL and token; a list saved under another key is not used.</summary>
    public string PlayerScopeKey => PlayerListStore.ScopeKey(Settings.BaseUrl, TokenHolder.Token);

    /// <summary>The shared statistics folder: this board's copy of its matches and the matches of the other boards.</summary>
    public SharedHistory Shared { get; }

    public string MachineName { get; }

    /// <summary>Runs the pauses between the darts of the computer opponent.</summary>
    public IPauseScheduler Scheduler { get; }

    /// <summary>Chooses the targets of the computer opponent (its tables are built when first needed).</summary>
    public OdmpScore.Core.Com.IAimPlanner AimPlanner { get; } = new OdmpScore.Core.Com.AimPlanner();

    /// <summary>
    /// "Send match from CSV": reads the file and queues the match it holds for the receiver, with the match id saved in
    /// the file (a revision after the ones already sent). Returns the sentence for the operator.
    /// </summary>
    public CsvSendResult SendCsv(string path)
    {
        var read = CsvFileStore.Read(path);
        if (!read.IsSuccess)
        {
            var reason = read.Error.Code switch
            {
                "csv.io" => Strings.Get("Csv.Send.Io"),
                "csv.too_large" => Strings.Get("Csv.Send.TooLarge"),
                _ => Strings.Format("Csv.Send.Invalid", read.Error.Message),
            };
            return new CsvSendResult(false, Strings.Format("Csv.Send.Failed", reason), null);
        }

        var imported = read.Value;
        Sync.Resend(imported);
        var names = string.Join(" – ", imported.Snapshot.Sides.Select(s => s.Name));
        return new CsvSendResult(true, Strings.Format("Csv.Send.Queued", names), imported.Snapshot.MatchId);
    }

    /// <summary>Creates players at the receiver (<c>player.create</c>), if it offers that.</summary>
    public PlayerCreator PlayerCreator => _playerCreator ??= new PlayerCreator(Connection, Capabilities, Clock, () => new SourceInfo(Version, Device));

    /// <summary>The device name to send: the one in the settings, else one made of the machine name.</summary>
    public string Device => _settings.Current.EffectiveDevice(MachineName);

    /// <summary>The version of the program, as sent in <c>source.version</c>.</summary>
    public static string Version => typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Saves new settings and applies them (address, clock zone); returns the result of the save.</summary>
    public SaveResult UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = SettingsStore.Save(settings);
        if (saved.IsSaved)
        {
            _settings.Current = SettingsSanitizer.Sanitize(settings).Settings;
            ApplyConnection();

            // A folder that was just set (or a new device name) gets this board's matches at once.
            _ = Task.Run(() => Shared.PublishAll(History));
        }

        return saved;
    }

    /// <summary>Replaces the token: saved protected, used at once, and the sending resumes if it was stopped for the token.</summary>
    public SaveResult UpdateToken(string token)
    {
        var saved = Tokens.Save(token);
        if (saved.IsSaved)
        {
            TokenHolder.Token = token;
            Sync.Policy.TokenReplaced();
        }

        return saved;
    }

    /// <summary>
    /// Throws a match away: if anything of it was sent (or is on its way) a <c>match.deleted</c> is queued, otherwise nothing is sent; the
    /// match leaves the history, and its session file goes if <paramref name="deleteSessionFile"/> is set. The CSV backup stays.
    /// Returns whether a deletion was queued.
    /// </summary>
    public bool DiscardMatch(Guid matchId, bool deleteSessionFile)
    {
        var id = matchId.ToString("D");
        var needsDeletion = Sync.StateOf(matchId)?.AnythingSent == true || Outbox.Items.Any(i => i.MatchId == id && i.Revision is not null);
        Sync.Withdraw(matchId);
        if (deleteSessionFile)
        {
            Sessions.Delete();
        }

        History.Remove(matchId);
        return needsDeletion;
    }

    /// <summary>Tries an address and token that are typed but not saved yet.</summary>
    public Task<ConnectionTestResult> TestConnectionAsync(string? baseUrl, string? token, CancellationToken cancellationToken = default) =>
        Connection.TestAsync(baseUrl, token, AllowInsecureLocalhost, cancellationToken);

    /// <summary>Applies the address of the settings to the connection.</summary>
    public ConnectionStatus ApplyConnection()
    {
        var applied = Connection.Apply(_settings.Current.BaseUrl, AllowInsecureLocalhost);
        Capabilities.Invalidate();
        return applied;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Sync.Dispose();
        Outbox.Dispose();
        Capabilities.Dispose();
    }

    // Plain http to localhost is a developer's tool: only in debug builds.
    internal static bool AllowInsecureLocalhost =>
#if DEBUG
        true;
#else
        false;
#endif
}

/// <summary>The settings in use; read by the clock, the device name and the CSV store, replaced when the operator saves.</summary>
internal sealed class SettingsHolder(AppSettings initial)
{
    private volatile AppSettings _current = initial;

    public AppSettings Current
    {
        get => _current;
        set => _current = value;
    }
}

/// <summary>The composition root.</summary>
public static class AppComposition
{
    /// <summary>Builds the program's parts from the files in <paramref name="paths"/>.</summary>
    /// <param name="handler">The HTTP handler (tests pass a fake); by default one with certificate checks on, TLS 1.2 or later and no redirects.</param>
    public static AppServices Create(StoragePaths paths, HttpMessageHandler? handler = null, string? machineName = null, IPauseScheduler? scheduler = null, IRandom? random = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        System.IO.Directory.CreateDirectory(paths.Root);
        machineName ??= Environment.MachineName;

        var settingsStore = new SettingsStore(paths);
        var settingsLoad = settingsStore.Load();
        var holder = new SettingsHolder(settingsLoad.Settings);

        var tokens = new ProtectedFileTokenStore(paths.Token, new DpapiDataProtector());
        var tokenLoad = tokens.Load();
        var tokenHolder = new TokenHolder(tokenLoad.Token);

        var clock = new SystemClock(() => holder.Current.TimeZoneId);
        var client = new HttpClient(handler ?? DefaultHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        var connection = new ConnectionManager(client, clock, tokenHolder);

        CapabilitiesDefaultsFile.EnsureCopied(paths);
        var defaults = CapabilitiesDefaultsFile.Load(paths);
        var capabilitiesStore = new FileCapabilitiesStore(paths);
        var capabilities = new CapabilitiesProvider(clock, connection, capabilitiesStore, defaults.Json);

        var outboxStore = new FileOutboxStore(paths);
        var outbox = new Outbox(clock, new SystemRandom(), connection, outboxStore);

        string Device() => holder.Current.EffectiveDevice(machineName);
        var sync = new SyncOrchestrator(
            clock,
            outbox,
            capabilities,
            new FileMatchSyncStore(paths),
            () => new SourceInfo(AppServices.Version, Device()));

        var history = new HistoryStore(paths);
        var shared = new SharedHistory(() => holder.Current.SharedStatsDirectory, Device, BoardId.LoadOrCreate(paths.BoardId));

        // Every match filed or taken out of the history is copied to the shared folder in the background; a slow or missing
        // share never delays the game.
        history.Changed += (_, change) => _ = Task.Run(() => shared.Apply(change, history));
        _ = Task.Run(() => shared.PublishAll(history));

        var services = new AppServices(
            paths,
            settingsStore,
            settingsLoad,
            holder,
            tokens,
            tokenLoad,
            tokenHolder,
            connection,
            clock,
            new GuidIdGenerator(),
            random ?? new SystemRandom(),
            capabilitiesStore,
            defaults,
            capabilities,
            outboxStore,
            outbox,
            sync,
            new SessionStore(paths),
            history,
            new CsvFileStore(paths, () => holder.Current.CsvOptions),
            new PlayerListStore(paths),
            shared,
            machineName,
            scheduler ?? new DispatcherPauseScheduler());
        services.ApplyConnection();
        return services;
    }

    private static SocketsHttpHandler DefaultHandler() => new()
    {
        AllowAutoRedirect = false,
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions
        {
            EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        },
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    };
}
