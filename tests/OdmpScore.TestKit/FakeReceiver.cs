using System.Text;
using System.Text.Json;
using OdmpScore.Core;
using OdmpScore.Core.Domain;
using OdmpScore.Odmp;

namespace OdmpScore.TestKit;

/// <summary>A message the receiver has applied; <paramref name="Match"/> is the message itself (<c>null</c> for a deletion).</summary>
public sealed record AppliedMessage(string Account, string Type, string MatchId, long Revision, Envelope<MatchDto>? Match = null);

/// <summary>What the receiver holds of a match (also after withdrawal, the revision stays).</summary>
public sealed record StoredMatch(string MatchId, long Revision, bool Withdrawn, string? LastType, Envelope<MatchDto>? Latest);

/// <summary>
/// An in-memory receiver of ODMP messages that implements protocol section 9 and the HTTPS answers of section 13
/// without a network: revisions (also after withdrawal), the order of checks of rule 11, consistency, fixtures,
/// capabilities, token restrictions, a rate limit and faults to inject. Test infrastructure: the sender's tests run
/// against it, and <c>tools/FakeReceiverHost</c> offers it over HTTP.
/// </summary>
public sealed class FakeReceiver
{
    private const string Json = "application/json; charset=utf-8";
    private const long MaxInteger = 9007199254740991;

    private static readonly HashSet<string> SenderTypes =
        [OdmpTypes.MatchUpdated, OdmpTypes.MatchCompleted, OdmpTypes.MatchCorrected, OdmpTypes.MatchDeleted, OdmpTypes.PlayerCreate];

    private readonly object _gate = new();
    private readonly IClock _clock;
    private readonly Dictionary<string, (string Account, TokenRestriction? Restriction)> _tokens = [];
    private readonly Dictionary<(string Account, string MatchId), MatchState> _matches = [];
    private readonly Dictionary<(string Account, string FixtureId), string> _fixtureHolders = [];
    private readonly HashSet<string> _knownFixtures = [];
    private readonly Dictionary<string, FixtureDto> _fixtureDetails = [];
    private readonly Dictionary<string, List<PlayerEntryDto>> _players = [];
    private readonly Dictionary<string, Queue<DateTimeOffset>> _requestTimes = [];
    private readonly List<(Fault Fault, int Remaining, Func<ReceiverRequest, bool>? When)> _faults = [];
    private readonly List<AppliedMessage> _applied = [];

    public FakeReceiver(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        Capabilities = DefaultCapabilities();
    }

    /// <summary>The capabilities the receiver serves and enforces.</summary>
    public CapabilitiesDto Capabilities { get; set; }

    /// <summary>How many entries a page of <c>players</c> or <c>fixtures</c> holds.</summary>
    public int ResourcePageSize { get; set; } = 50;

    /// <summary>Whether <c>from</c> and <c>to</c> narrow the fixtures (a receiver without them lists everything).</summary>
    public bool HonoursDateFilter { get; set; } = true;

    /// <summary>
    /// Whether a match with a player <c>id</c> the account does not list is answered <c>unknown_player</c> (and, with <c>players.id_required</c>,
    /// a player without <c>id</c>). Off by default so that test vectors with ids need no register.
    /// </summary>
    public bool RequireKnownPlayers { get; set; }

    /// <summary>The rate limit per token, or <c>null</c> for none.</summary>
    public RateLimit? RateLimit { get; set; }

    /// <summary>The messages applied so far, in order.</summary>
    public IReadOnlyList<AppliedMessage> Applied
    {
        get
        {
            lock (_gate)
            {
                return [.. _applied];
            }
        }
    }

    /// <summary>A permissive receiver: all types and detail levels, 2–3 sides, 1–2 players per side, any start score, no age limit.</summary>
    public static CapabilitiesDto DefaultCapabilities() => new(
        [OdmpProtocol.V1],
        [OdmpTypes.MatchUpdated, OdmpTypes.MatchCompleted, OdmpTypes.MatchCorrected, OdmpTypes.MatchDeleted, OdmpTypes.PlayerCreate],
        [OdmpDetailLevels.Result, OdmpDetailLevels.Visits, OdmpDetailLevels.Throws],
        new CountRangeDto(3, 2),
        new CountRangeDto(2, 1),
        new RuleCapabilitiesDto(
            null,
            [OdmpRules.Straight, OdmpRules.Double, OdmpRules.Master],
            [OdmpRules.Straight, OdmpRules.Double, OdmpRules.Master],
            [OdmpRules.Bull25And50, OdmpRules.Bull50And50],
            true,
            true,
            true,
            true),
        new LimitsDto(1048576, null),
        ["players", "fixtures"]);

    /// <summary>Lets a token authorise requests for an account (optionally restricted).</summary>
    public void AddToken(string token, string account = "default", TokenRestriction? restriction = null)
    {
        lock (_gate)
        {
            _tokens[token] = (account, restriction);
        }
    }

    /// <summary>The token is answered with <c>unauthorized</c> from now on.</summary>
    public void Revoke(string token)
    {
        lock (_gate)
        {
            _tokens.Remove(token);
        }
    }

    /// <summary>
    /// Makes a fixture known. As soon as one is known, a message with another <c>fixture_id</c> is answered
    /// <c>unknown_fixture</c>; without any, every id is accepted (and still held by one match at a time).
    /// </summary>
    public void AddFixture(string fixtureId)
    {
        lock (_gate)
        {
            _knownFixtures.Add(fixtureId);
        }
    }

    /// <summary>Makes a fixture known and lists it in <c>GET /v1/fixtures</c> while no match that is not withdrawn holds it.</summary>
    public void AddFixture(FixtureDto fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        lock (_gate)
        {
            _knownFixtures.Add(fixture.FixtureId);
            _fixtureDetails[fixture.FixtureId] = fixture;
        }
    }

    /// <summary>Adds a player to <c>GET /v1/players</c> of an account; <paramref name="id"/> is the identifier the receiver assigned.</summary>
    public void AddPlayer(string account, string name, string? id = null, string? externalId = null, string? client = null)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(account, out var list))
            {
                _players[account] = list = [];
            }

            list.Add(new PlayerEntryDto(name, externalId, client, id));
        }
    }

    /// <summary>Removes the players of an account whose name is the same player as <paramref name="name"/> (by the protocol identity of names); returns how many.</summary>
    public int RemovePlayer(string account, string name)
    {
        var wanted = PlayerRef.Create(name);
        lock (_gate)
        {
            return wanted.IsSuccess && _players.TryGetValue(account, out var list)
                ? list.RemoveAll(p =>
                {
                    var own = PlayerRef.Create(p.Name);
                    return own.IsSuccess && own.Value.Equals(wanted.Value);
                })
                : 0;
        }
    }

    /// <summary>The fault is shown for the next <paramref name="times"/> requests (that match <paramref name="when"/>), in order of injection.</summary>
    public void Inject(Fault fault, int times = 1, Func<ReceiverRequest, bool>? when = null)
    {
        ArgumentNullException.ThrowIfNull(fault);
        ArgumentOutOfRangeException.ThrowIfLessThan(times, 1);
        lock (_gate)
        {
            _faults.Add((fault, times, when));
        }
    }

    /// <summary>What the receiver holds of a match of an account, or <c>null</c> if it never heard of it.</summary>
    public StoredMatch? Find(string account, string matchId)
    {
        lock (_gate)
        {
            return _matches.TryGetValue((account, matchId), out var state)
                ? new StoredMatch(matchId, state.Revision, state.Withdrawn, state.LastType, state.Latest)
                : null;
        }
    }

    /// <summary>Handles a request and answers it (or not, if a fault says so).</summary>
    public ReceiverResponse Handle(ReceiverRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            var fault = TakeFault(request);
            switch (fault?.Kind)
            {
                case Fault.FaultKind.LoseRequest:
                    return ReceiverResponse.NoAnswer;
                case Fault.FaultKind.ServerError:
                    return new ReceiverResponse(fault.Status, null);
                case Fault.FaultKind.Respond:
                    return new ReceiverResponse(fault.Status, fault.Body);
            }

            var response = Process(request);
            return fault?.Kind switch
            {
                Fault.FaultKind.LoseResponse => ReceiverResponse.NoAnswer,
                Fault.FaultKind.Delay => response with { Delay = fault.DelayTime },
                _ => response,
            };
        }
    }

    private Fault? TakeFault(ReceiverRequest request)
    {
        for (var i = 0; i < _faults.Count; i++)
        {
            var (fault, remaining, when) = _faults[i];
            if (when is not null && !when(request))
            {
                continue;
            }

            if (remaining <= 1)
            {
                _faults.RemoveAt(i);
            }
            else
            {
                _faults[i] = (fault, remaining - 1, when);
            }

            return fault;
        }

        return null;
    }

    // --- Routing (protocol section 13) ---

    private ReceiverResponse Process(ReceiverRequest request)
    {
        var path = request.Path.Split('?')[0];
        var method = request.Method.ToUpperInvariant();

        return (path, method) switch
        {
            ("/v1/messages", "POST") => Authenticated(request, (account, restriction) => ProcessMessage(request, account, restriction)),
            ("/v1/capabilities", "GET") => Authenticated(request, (_, _) => new ReceiverResponse(200, OdmpJson.Serialize(Capabilities))),
            ("/v1/players", "GET") => Authenticated(request, (account, _) => Resource("players", request, account)),
            ("/v1/fixtures", "GET") => Authenticated(request, (account, _) => Resource("fixtures", request, account)),
            ("/v1/messages", _) or ("/v1/capabilities", _) or ("/v1/players", _) or ("/v1/fixtures", _) => new ReceiverResponse(405, null),
            _ => new ReceiverResponse(404, null),
        };
    }

    // --- Resources (section 12) ---

    private ReceiverResponse Resource(string name, ReceiverRequest request, string account)
    {
        // An unoffered resource gets 404.
        if (Capabilities.Resources?.Contains(name) != true)
        {
            return new ReceiverResponse(404, null);
        }

        var query = ParseQuery(request.Path);
        var page = query.TryGetValue("page", out var p) && int.TryParse(p, out var n) && n >= 1 ? n : 1;
        var size = Math.Max(1, ResourcePageSize);

        if (name == "players")
        {
            var all = _players.GetValueOrDefault(account) ?? [];
            var items = all.Skip((page - 1) * size).Take(size).ToList();
            var next = page * size < all.Count ? $"/v1/players?page={page + 1}" : null;
            return new ReceiverResponse(200, OdmpJson.Serialize(new PlayersPageDto(items, next)));
        }

        var free = _fixtureDetails.Values
            .Where(f => !_fixtureHolders.ContainsKey((account, f.FixtureId)))
            .Where(f => !HonoursDateFilter || InRange(f, query))
            .ToList();
        var fixtures = free.Skip((page - 1) * size).Take(size).ToList();
        var rest = string.Concat(query.Where(q => q.Key is "from" or "to").Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}&"));
        var nextPage = page * size < free.Count ? $"/v1/fixtures?{rest}page={page + 1}" : null;
        return new ReceiverResponse(200, OdmpJson.Serialize(new FixturesPageDto(fixtures, nextPage)));
    }

    private static Dictionary<string, string> ParseQuery(string path)
    {
        var result = new Dictionary<string, string>();
        var q = path.IndexOf('?', StringComparison.Ordinal);
        if (q < 0)
        {
            return result;
        }

        foreach (var pair in path[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            result[Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq])] = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..]);
        }

        return result;
    }

    // A date covers the whole local day of scheduled_at; a timestamp is compared as a moment. Fixtures without a time are always listed.
    private static bool InRange(FixtureDto fixture, Dictionary<string, string> query)
    {
        if (fixture.ScheduledAt is not { } at)
        {
            return true;
        }

        return (!query.TryGetValue("from", out var from) || FixtureTimes.NotBefore(at, from))
            && (!query.TryGetValue("to", out var to) || FixtureTimes.NotAfter(at, to));
    }

    // --- Step 1: token and rate limit ---

    private ReceiverResponse Authenticated(ReceiverRequest request, Func<string, TokenRestriction?, ReceiverResponse> next)
    {
        var token = ParseBearer(request.Authorization);
        if (token is null || !_tokens.TryGetValue(token, out var entry))
        {
            return Reject(OdmpErrorCodes.Unauthorized, "The token is missing, invalid or revoked.");
        }

        if (RateLimit is { } limit)
        {
            var now = _clock.Now;
            if (!_requestTimes.TryGetValue(token, out var times))
            {
                times = new Queue<DateTimeOffset>();
                _requestTimes[token] = times;
            }

            while (times.Count > 0 && now - times.Peek() >= limit.Window)
            {
                times.Dequeue();
            }

            if (times.Count >= limit.Requests)
            {
                var wait = (int)Math.Max(1, Math.Ceiling((times.Peek() + limit.Window - now).TotalSeconds));
                return Reject(OdmpErrorCodes.RateLimited, "Too many requests.", wait);
            }

            times.Enqueue(now);
        }

        return next(entry.Account, entry.Restriction);
    }

    private static string? ParseBearer(string? header)
    {
        if (header is null)
        {
            return null;
        }

        var space = header.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0 || !header[..space].Equals("Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = header[(space + 1)..].Trim();
        return token.Length == 0 ? null : token;
    }

    // --- Receiving a message (protocol section 9, rule 11) ---

    private ReceiverResponse ProcessMessage(ReceiverRequest request, string account, TokenRestriction? restriction)
    {
        // Step 2: size.
        if (request.Body.Length > Capabilities.Limits.MaxMessageBytes)
        {
            return Reject(OdmpErrorCodes.TooLarge, $"The message is larger than {Capabilities.Limits.MaxMessageBytes} bytes.");
        }

        // Step 3: JSON (section 5, I-JSON).
        JsonDocument document;
        try
        {
            if (JsonDuplicateMembers.Find(request.Body, maxDepth: 32) is { } duplicate)
            {
                return Reject(OdmpErrorCodes.InvalidMessage, $"The message is not I-JSON: the member '{duplicate}' appears twice.");
            }

            document = JsonDocument.Parse(request.Body, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException exception)
        {
            return Reject(OdmpErrorCodes.InvalidMessage, "The message is not I-JSON: " + exception.Message);
        }

        using (document)
        {
            var root = document.RootElement;
            if (!IsIJson(root, out var problem))
            {
                return Reject(OdmpErrorCodes.InvalidMessage, problem);
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return Reject(OdmpErrorCodes.InvalidMessage, "The message is not a JSON object.");
            }

            // Step 4: protocol.
            if (!TryString(root, "protocol", out var protocol))
            {
                return Reject(OdmpErrorCodes.InvalidMessage, "protocol: a string is required.");
            }

            if (protocol != OdmpProtocol.V1)
            {
                return Reject(OdmpErrorCodes.UnsupportedVersion, $"The protocol '{protocol}' is not supported.");
            }

            // Step 5: type, identifiers, token restriction.
            if (!TryString(root, "type", out var type))
            {
                return Reject(OdmpErrorCodes.InvalidMessage, "type: a string is required.");
            }

            if (!SenderTypes.Contains(type) || !Capabilities.MessageTypes.Contains(type))
            {
                return Reject(OdmpErrorCodes.UnsupportedCapability, $"The message type '{type}' is not supported.");
            }

            if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
            {
                return Reject(OdmpErrorCodes.InvalidMessage, "payload: an object is required.");
            }

            if (type == OdmpTypes.PlayerCreate)
            {
                return Forbidden(restriction, type, root) is { } notAllowed
                    ? Reject(OdmpErrorCodes.Forbidden, notAllowed)
                    : ProcessPlayerCreate(Encoding.UTF8.GetString(request.Body), account);
            }

            if (!TryString(payload, "match_id", out var matchId) || !OdmpValidator.IsMatchId(matchId))
            {
                return Reject(OdmpErrorCodes.InvalidMessage, "payload.match_id: a lowercase UUID (version 1 to 8) is required.");
            }

            if (!payload.TryGetProperty("revision", out var revisionElement)
                || revisionElement.ValueKind != JsonValueKind.Number
                || !revisionElement.TryGetInt64(out var revision)
                || !OdmpValidator.IsRevision(revision))
            {
                return Reject(OdmpErrorCodes.InvalidMessage, "payload.revision: an integer from 1 to 2^53-1 is required.");
            }

            if (Forbidden(restriction, type, root) is { } forbidden)
            {
                return Reject(OdmpErrorCodes.Forbidden, forbidden);
            }

            // Step 6: revision (rule 1).
            var key = (account, matchId);
            if (_matches.TryGetValue(key, out var existing) && existing.Revision >= revision)
            {
                return Ack(stale: true, existing.Revision);
            }

            return type == OdmpTypes.MatchDeleted
                ? ProcessDeletion(Encoding.UTF8.GetString(request.Body), key, revision)
                : ProcessMatch(Encoding.UTF8.GetString(request.Body), key, revision);
        }
    }

    // --- Creating a player (protocol section 12) ---

    private ReceiverResponse ProcessPlayerCreate(string text, string account)
    {
        var read = OdmpJson.Read<Envelope<PlayerCreateDto>>(text);
        if (!read.IsSuccess)
        {
            return Reject(OdmpErrorCodes.InvalidMessage, read.Error.Message);
        }

        var message = read.Value;

        // Step 5: name and external_id.
        if (OdmpValidator.ValidateFormat(message).First is { } issue)
        {
            return Reject(issue.Code, $"{issue.Path}: {issue.Message}");
        }

        if (!_players.TryGetValue(account, out var list))
        {
            _players[account] = list = [];
        }

        var client = message.Source.Client;
        var payload = message.Payload;

        // Idempotent: the same client and external_id answer with the player that exists, whatever the name now is.
        var existing = list.FirstOrDefault(p => p.Client == client && p.ExternalId == payload.ExternalId);
        if (existing is not null)
        {
            return PlayerAck(created: false, existing);
        }

        // Step 9: names are not merged.
        var wanted = PlayerRef.Create(payload.Name).Value!;
        var same = list.Where(p => PlayerRef.Create(p.Name) is { IsSuccess: true } own && own.Value.Equals(wanted)).ToList();
        if (same.Count > 0)
        {
            return Reject(OdmpErrorCodes.PlayerConflict, $"payload.name: the name '{payload.Name}' belongs to another player.", players: same);
        }

        var created = new PlayerEntryDto(wanted.Name, payload.ExternalId, client, $"p-{1001 + list.Count}");
        list.Add(created);
        return PlayerAck(created: true, created);
    }

    private ReceiverResponse PlayerAck(bool created, PlayerEntryDto player) =>
        new(200, OdmpJson.Serialize(new Envelope<PlayerAckDto>(OdmpProtocol.V1, OdmpTypes.PlayerAck, _clock.Now, ReceiverSource, new PlayerAckDto(created, player))), ContentType: Json);

    private static string? Forbidden(TokenRestriction? restriction, string type, JsonElement root)
    {
        if (restriction is null)
        {
            return null;
        }

        if (restriction.ReadOnly)
        {
            return "The token may only read.";
        }

        if (restriction.AllowedTypes is not null && !restriction.AllowedTypes.Contains(type))
        {
            return $"The token may not send '{type}'.";
        }

        if (restriction.Device is not null)
        {
            string? device = null;
            if (root.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object)
            {
                TryString(source, "device", out device);
            }

            if (device != restriction.Device)
            {
                return $"The token is tied to the device '{restriction.Device}'.";
            }
        }

        return null;
    }

    private ReceiverResponse ProcessDeletion(string text, (string Account, string MatchId) key, long revision)
    {
        var read = OdmpJson.Read<Envelope<DeletionDto>>(text);
        if (!read.IsSuccess)
        {
            return Reject(OdmpErrorCodes.InvalidMessage, read.Error.Message);
        }

        // Step 7: format.
        if (OdmpValidator.ValidateFormat(read.Value).First is { } issue)
        {
            return Reject(issue.Code, $"{issue.Path}: {issue.Message}");
        }

        // Step 10: withdraw; for an unknown match only the revision is recorded (rule 6).
        var state = _matches.TryGetValue(key, out var existing) ? existing : new MatchState();
        ReleaseFixture(key.Account, key.MatchId, state);
        state.Revision = revision;
        state.Withdrawn = true;
        state.LastType = OdmpTypes.MatchDeleted;
        state.Latest = null;
        _matches[key] = state;
        _applied.Add(new AppliedMessage(key.Account, OdmpTypes.MatchDeleted, key.MatchId, revision));
        return Ack(stale: false, revision);
    }

    private ReceiverResponse ProcessMatch(string text, (string Account, string MatchId) key, long revision)
    {
        var read = OdmpJson.Read<Envelope<MatchDto>>(text);
        if (!read.IsSuccess)
        {
            return Reject(OdmpErrorCodes.InvalidMessage, read.Error.Message);
        }

        var message = read.Value;

        // Step 7: format, capabilities, age; the first of invalid_message, unsupported_capability, unsupported_rules, too_old.
        var issues = new List<ValidationIssue>(OdmpValidator.ValidateFormat(message).Issues);
        issues.AddRange(CapabilityIssues(message.Payload));
        if (TooOld(message.Payload) is { } tooOld)
        {
            issues.Add(tooOld);
        }

        if (issues.OrderBy(Rank).FirstOrDefault() is { } issue)
        {
            return Reject(issue.Code, $"{issue.Path}: {issue.Message}");
        }

        // Step 8: consistency (rule 7).
        if (OdmpValidator.ValidateConsistency(message).First is { } inconsistent)
        {
            return Reject(inconsistent.Code, $"{inconsistent.Path}: {inconsistent.Message}");
        }

        // Step 9: players, then fixtures (rule 8).
        if (RequireKnownPlayers && UnknownPlayer(message.Payload, key.Account) is { } unknown)
        {
            return Reject(OdmpErrorCodes.UnknownPlayer, unknown);
        }

        var fixture = message.Payload.FixtureId;
        if (fixture is not null)
        {
            if (_knownFixtures.Count > 0 && !_knownFixtures.Contains(fixture))
            {
                return Reject(OdmpErrorCodes.UnknownFixture, $"payload.fixture_id: the fixture '{fixture}' is not known.");
            }

            if (_fixtureHolders.TryGetValue((key.Account, fixture), out var holder) && holder != key.MatchId)
            {
                return Reject(OdmpErrorCodes.FixtureTaken, $"payload.fixture_id: the fixture '{fixture}' is held by another match.");
            }
        }

        // Step 10: apply.
        var state = _matches.TryGetValue(key, out var existing) ? existing : new MatchState();
        ReleaseFixture(key.Account, key.MatchId, state);
        if (fixture is not null)
        {
            _fixtureHolders[(key.Account, fixture)] = key.MatchId;
            state.FixtureId = fixture;
        }

        state.Revision = revision;
        state.Withdrawn = false;
        state.LastType = message.Type;
        state.Latest = message;
        _matches[key] = state;
        _applied.Add(new AppliedMessage(key.Account, message.Type, key.MatchId, revision, message));
        return Ack(stale: false, revision);
    }

    private string? UnknownPlayer(MatchDto match, string account)
    {
        var known = _players.GetValueOrDefault(account) ?? [];
        var idRequired = Capabilities.Players?.IdRequired == true;
        for (var i = 0; i < match.Sides.Count; i++)
        {
            for (var j = 0; j < match.Sides[i].Players.Count; j++)
            {
                var player = match.Sides[i].Players[j];
                if (player.Id is null ? idRequired : !known.Any(p => p.Id == player.Id))
                {
                    return $"payload.sides[{i}].players[{j}].id: the player is not known.";
                }
            }
        }

        return null;
    }

    private void ReleaseFixture(string account, string matchId, MatchState state)
    {
        if (state.FixtureId is { } held && _fixtureHolders.TryGetValue((account, held), out var holder) && holder == matchId)
        {
            _fixtureHolders.Remove((account, held));
        }

        state.FixtureId = null;
    }

    // --- Capabilities and age ---

    private IEnumerable<ValidationIssue> CapabilityIssues(MatchDto match)
    {
        var caps = Capabilities;
        var rules = caps.Rules;

        if (!caps.DetailLevels.Contains(match.DetailLevel))
        {
            yield return new ValidationIssue(OdmpErrorCodes.UnsupportedCapability, "payload.detail_level", $"The detail level '{match.DetailLevel}' is not accepted.");
        }

        var game = match.Game;
        if (!rules.In.Contains(game.In))
        {
            yield return Rule("payload.game.in", $"The value '{game.In}' is not accepted.");
        }

        if (!rules.Out.Contains(game.Out))
        {
            yield return Rule("payload.game.out", $"The value '{game.Out}' is not accepted.");
        }

        if (!rules.Bull.Contains(game.Bull))
        {
            yield return Rule("payload.game.bull", $"The value '{game.Bull}' is not accepted.");
        }

        if (!StartScoreAccepted(game.StartScore))
        {
            yield return Rule("payload.game.start_score", $"The start score {game.StartScore} is not accepted.");
        }

        if (game.SetsToWin is not null && !rules.Sets)
        {
            yield return Rule("payload.game.sets_to_win", "Sets are not accepted.");
        }

        if (game.MaxLegs is not null && !rules.MaxLegs)
        {
            yield return Rule("payload.game.max_legs", "A leg limit is not accepted.");
        }

        if (game.MaxRounds is not null && !rules.MaxRounds)
        {
            yield return Rule("payload.game.max_rounds", "A round limit is not accepted.");
        }

        if (match.Sides.Count < (caps.Sides.Min ?? 1) || match.Sides.Count > caps.Sides.Max)
        {
            yield return Rule("payload.sides", $"{match.Sides.Count} sides are not accepted.");
        }

        for (var i = 0; i < match.Sides.Count; i++)
        {
            var side = match.Sides[i];
            if (side.Players.Count < (caps.PlayersPerSide.Min ?? 1) || side.Players.Count > caps.PlayersPerSide.Max)
            {
                yield return Rule($"payload.sides[{i}].players", $"{side.Players.Count} players per side are not accepted.");
            }

            if (side.StartScore is { } handicap && (!rules.Handicap || !StartScoreAccepted(handicap)))
            {
                yield return Rule($"payload.sides[{i}].start_score", "A handicap start score is not accepted.");
            }
        }
    }

    private bool StartScoreAccepted(int score) =>
        Capabilities.Rules.StartScores is { } listed ? listed.Contains(score) : score is >= 2 and <= 9999;

    private static ValidationIssue Rule(string path, string message) => new(OdmpErrorCodes.UnsupportedRules, path, message);

    private ValidationIssue? TooOld(MatchDto match) =>
        Capabilities.Limits.MaxAgeDays is { } days && match.PlayedAt < _clock.Now - TimeSpan.FromDays(days)
            ? new ValidationIssue(OdmpErrorCodes.TooOld, "payload.played_at", $"The match is older than {days} days.")
            : null;

    // The order of rule 11, step 7: invalid_message, unsupported_capability, unsupported_rules, too_old.
    private static int Rank(ValidationIssue issue) => issue.Code switch
    {
        OdmpErrorCodes.InvalidMessage => 0,
        OdmpErrorCodes.UnsupportedCapability => 1,
        OdmpErrorCodes.UnsupportedRules => 2,
        OdmpErrorCodes.TooOld => 3,
        _ => 4,
    };

    // --- I-JSON ---

    // Integers lie within +-(2^53 - 1) and strings hold no unpaired surrogates (protocol section 5).
    private static bool IsIJson(JsonElement element, out string problem)
    {
        problem = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (!NameIsWellFormed(property, out problem) || !IsIJson(property.Value, out problem))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (!IsIJson(item, out problem))
                    {
                        return false;
                    }
                }

                return true;
            case JsonValueKind.Number:
                var raw = element.GetRawText();
                if (raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0 && (!element.TryGetInt64(out var value) || Math.Abs(value) > MaxInteger))
                {
                    problem = $"The integer {raw} is outside +-(2^53-1).";
                    return false;
                }

                return true;
            case JsonValueKind.String:
                try
                {
                    _ = element.GetString();
                    return true;
                }
                catch (InvalidOperationException)
                {
                    problem = "A string holds an unpaired surrogate.";
                    return false;
                }

            default:
                return true;
        }
    }

    private static bool NameIsWellFormed(JsonProperty property, out string problem)
    {
        problem = string.Empty;
        try
        {
            _ = property.Name;
            return true;
        }
        catch (InvalidOperationException)
        {
            problem = "A member name holds an unpaired surrogate.";
            return false;
        }
    }

    private static bool TryString(JsonElement parent, string name, out string value)
    {
        value = string.Empty;
        if (parent.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? string.Empty;
            return true;
        }

        return false;
    }

    // --- Answers ---

    private ReceiverResponse Ack(bool stale, long revision) =>
        new(200, OdmpJson.Serialize(new Envelope<AckDto>(OdmpProtocol.V1, OdmpTypes.Ack, _clock.Now, ReceiverSource, new AckDto(stale, revision))));

    private ReceiverResponse Reject(string code, string message, int? retryAfter = null, IReadOnlyList<PlayerEntryDto>? players = null)
    {
        var body = OdmpJson.Serialize(new Envelope<RejectDto>(
            OdmpProtocol.V1,
            OdmpTypes.Reject,
            _clock.Now,
            ReceiverSource,
            new RejectDto(code, message, retryAfter, players)));
        var status = code switch
        {
            OdmpErrorCodes.Unauthorized => 401,
            OdmpErrorCodes.Forbidden => 403,
            OdmpErrorCodes.TooLarge => 413,
            OdmpErrorCodes.RateLimited => 429,
            _ => 200,
        };
        return new ReceiverResponse(status, body, retryAfter, ContentType: Json);
    }

    private static SourceDto ReceiverSource { get; } = new("fake-receiver", "1.0");

    private sealed class MatchState
    {
        public long Revision { get; set; }

        public bool Withdrawn { get; set; }

        public string? LastType { get; set; }

        public Envelope<MatchDto>? Latest { get; set; }

        public string? FixtureId { get; set; }
    }
}

/// <summary>The comparison of a fixture's time with a <c>from</c> or <c>to</c> value (a date or a timestamp, inclusive), as in section 12.</summary>
public static class FixtureTimes
{
    public static bool NotBefore(DateTimeOffset at, string from) =>
        DateOnly.TryParseExact(from, "yyyy-MM-dd", out var day)
            ? DateOnly.FromDateTime(at.DateTime) >= day
            : !DateTimeOffset.TryParse(from, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var moment) || at >= moment;

    public static bool NotAfter(DateTimeOffset at, string to) =>
        DateOnly.TryParseExact(to, "yyyy-MM-dd", out var day)
            ? DateOnly.FromDateTime(at.DateTime) <= day
            : !DateTimeOffset.TryParse(to, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var moment) || at <= moment;
}
