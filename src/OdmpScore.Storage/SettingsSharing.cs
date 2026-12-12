using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OdmpScore.Core.Domain;

namespace OdmpScore.Storage;

/// <summary>
/// The part of the settings that one board can hand to the others over the home network: the rules, the input options and the display
/// (colour scheme, own colours, text size, zones), the language and the shortcuts. Everything that belongs to one computer stays out:
/// address and token of the receiver, device name, time zone, folders, updates, recent names, full screen and the debug line.
/// </summary>
public sealed record SharedSettings(
    RuleDefaults Rules,
    ImpossibleScorePolicy ImpossibleScores,
    int ComputerThrowPauseMs,
    bool CsvAutoSave,
    DisplaySettings Display,
    string? Language,
    IReadOnlyList<ShortcutBinding> Shortcuts);

/// <summary>What became of a message read from the network.</summary>
public enum SharingOutcome
{
    /// <summary>The message is genuine and its settings can be used.</summary>
    Ok,

    /// <summary>Not a message of this program (or damaged or too large).</summary>
    Malformed,

    /// <summary>Signed with another passphrase.</summary>
    WrongSignature,

    /// <summary>Sent too long ago (or from the future); a recorded message is not played back later.</summary>
    Expired,

    /// <summary>Sent by this very program (the broadcast comes back to the sender).</summary>
    OwnMessage,
}

/// <summary>A message read from the network.</summary>
/// <param name="Settings">The settings, with <see cref="SharingOutcome.Ok"/>.</param>
/// <param name="Sender">The device name of the sender.</param>
/// <param name="Origin">Identifies the running program of the sender.</param>
/// <param name="SentAtMs">When it was sent, in Unix milliseconds (a later message of the same origin has a higher number).</param>
public sealed record SharedMessage(SharingOutcome Outcome, SharedSettings? Settings, string Sender, Guid Origin, long SentAtMs);

/// <summary>
/// Makes and reads the messages by which a board sends its settings to the others: one JSON text, signed with a passphrase the boards
/// share (HMAC-SHA256), so only a board that knows it is believed. The passphrase is never sent.
/// </summary>
public static class SettingsSharing
{
    /// <summary>The largest message that is read, in bytes.</summary>
    public const int MaxMessageBytes = 32 * 1024;

    /// <summary>How far a message's time may be from the clock of the receiver.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    /// <summary>The shortest passphrase that is accepted.</summary>
    public const int MinPassphraseLength = 4;

    private const int Version = 1;
    private const string Marker = "odmp-scorer-settings";

    private static readonly JsonSerializerOptions Compact = new(StorageJson.Options) { WriteIndented = false };

    /// <summary>What is shared of these settings.</summary>
    public static SharedSettings From(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new SharedSettings(
            settings.RuleDefaults,
            settings.ImpossibleScores,
            settings.ComputerThrowPauseMs,
            settings.CsvOptions.AutoSave,
            settings.DisplayOptions,
            settings.Language,
            settings.ShortcutList);
    }

    /// <summary>
    /// The settings with the shared values laid over them. What is local to the computer (full screen, debug line, folders, …) stays
    /// as it was. The result is not yet checked; saving it does that (<see cref="SettingsSanitizer"/>).
    /// </summary>
    public static AppSettings Apply(AppSettings current, SharedSettings shared)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(shared);
        var local = current.DisplayOptions;
        return current with
        {
            Rules = shared.Rules,
            ImpossibleScores = shared.ImpossibleScores,
            ComputerThrowPauseMs = shared.ComputerThrowPauseMs,
            Csv = current.CsvOptions with { AutoSave = shared.CsvAutoSave },
            Display = shared.Display with { Fullscreen = local.Fullscreen, ShowDebugStatus = local.ShowDebugStatus },
            Language = shared.Language,
            Shortcuts = shared.Shortcuts,
            ShortcutsRevision = AppSettings.CurrentShortcutsRevision,
        };
    }

    /// <summary>Whether a passphrase can be used.</summary>
    public static bool IsUsablePassphrase(string? passphrase) =>
        !string.IsNullOrWhiteSpace(passphrase) && passphrase.Trim().Length >= MinPassphraseLength;

    /// <summary>Builds the message (UTF-8 JSON) for the network.</summary>
    /// <param name="origin">Identifies this running program, so it can ignore its own message.</param>
    public static byte[] Pack(SharedSettings settings, string passphrase, Guid origin, string sender, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!IsUsablePassphrase(passphrase))
        {
            throw new ArgumentException("The passphrase is too short.", nameof(passphrase));
        }

        var body = JsonSerializer.Serialize(settings, Compact);
        var sentAt = now.ToUnixTimeMilliseconds();
        var envelope = new Envelope(Marker, Version, origin.ToString("D"), sender ?? string.Empty, sentAt, body, Sign(passphrase, origin.ToString("D"), sender ?? string.Empty, sentAt, body));
        return JsonSerializer.SerializeToUtf8Bytes(envelope, Compact);
    }

    /// <summary>Reads a message from the network; never throws, whatever the bytes are.</summary>
    /// <param name="ownOrigin">The origin of this program; a message with it is <see cref="SharingOutcome.OwnMessage"/>.</param>
    public static SharedMessage Unpack(ReadOnlySpan<byte> data, string passphrase, Guid ownOrigin, DateTimeOffset now)
    {
        var bad = new SharedMessage(SharingOutcome.Malformed, null, string.Empty, Guid.Empty, 0);
        if (data.Length is 0 or > MaxMessageBytes || !IsUsablePassphrase(passphrase))
        {
            return bad;
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(data, Compact);
            if (envelope is null || envelope.App != Marker || envelope.V != Version || envelope.Body is null || envelope.Mac is null
                || !Guid.TryParseExact(envelope.Origin, "D", out var origin))
            {
                return bad;
            }

            var sender = envelope.Sender ?? string.Empty;
            var expected = Sign(passphrase, envelope.Origin, sender, envelope.SentAt, envelope.Body);
            if (!MacsEqual(expected, envelope.Mac))
            {
                return new SharedMessage(SharingOutcome.WrongSignature, null, sender, origin, envelope.SentAt);
            }

            if (origin == ownOrigin)
            {
                return new SharedMessage(SharingOutcome.OwnMessage, null, sender, origin, envelope.SentAt);
            }

            var age = now - DateTimeOffset.FromUnixTimeMilliseconds(envelope.SentAt);
            if (age > MaxAge || age < -MaxAge)
            {
                return new SharedMessage(SharingOutcome.Expired, null, sender, origin, envelope.SentAt);
            }

            var settings = JsonSerializer.Deserialize<SharedSettings>(envelope.Body, Compact);
            if (settings is null || settings.Rules is null || settings.Display is null || !settings.Rules.ToGameRules().IsSuccess
                || !IsUsableLanguage(settings.Language) || !AreUsableShortcuts(settings.Shortcuts))
            {
                return new SharedMessage(SharingOutcome.Malformed, null, sender, origin, envelope.SentAt);
            }

            return new SharedMessage(SharingOutcome.Ok, settings, SettingsSanitizer.CleanDevice(sender), origin, envelope.SentAt);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or InvalidOperationException)
        {
            return bad;
        }
    }

    // A language code is a short tag such as "de" or "pt-br"; it names a file, so nothing else is accepted.
    private static bool IsUsableLanguage(string? code) =>
        code is null || code.Length is > 0 and <= 12 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static bool AreUsableShortcuts(IReadOnlyList<ShortcutBinding>? bindings) =>
        bindings is { Count: <= 200 } && bindings.All(b => b is not null && ShortcutRules.Problem(b) is null);

    private static string Sign(string passphrase, string origin, string sender, long sentAt, string body)
    {
        var text = $"{Marker}\n{Version}\n{origin}\n{sender}\n{sentAt}\n{body}";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(passphrase.Trim()), Encoding.UTF8.GetBytes(text));
        return Convert.ToBase64String(hash);
    }

    private static bool MacsEqual(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private sealed record Envelope(string App, int V, string Origin, string Sender, long SentAt, string Body, string Mac);
}
