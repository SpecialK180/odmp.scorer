using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using OdmpScore.Core;

namespace OdmpScore.Odmp;

/// <summary>
/// Reads and writes ODMP messages as JSON (protocol section 5, I-JSON): snake_case member names, UTF-8 without byte
/// order mark, no duplicate member names, integers without fraction or exponent, times as RFC 3339 with a zone.
/// Reading is strict about the shape (missing required members, wrong types, a null where none is allowed) and
/// ignores unknown members; whether the values are valid is for the validator.
/// </summary>
public static class OdmpJson
{
    /// <summary>The serializer options of the protocol; shared and read-only.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Writes a message or data type as JSON text.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Writes a message or data type as UTF-8 bytes without byte order mark.</summary>
    public static byte[] SerializeToUtf8Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    /// <summary>Reads JSON text; a fault is a <c>json.invalid</c> error with the position in the message.</summary>
    public static Result<T> Read<T>(string json)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        return Run(() =>
        {
            if (StrictUtf8.TryGetBytes(json, out var utf8))
            {
                CheckDuplicates(utf8);
            }

            return JsonSerializer.Deserialize<T>(json, Options);
        });
    }

    /// <summary>Reads UTF-8 bytes (a byte order mark is a fault).</summary>
    public static Result<T> Read<T>(ReadOnlySpan<byte> utf8Json)
        where T : class
    {
        try
        {
            CheckDuplicates(utf8Json);
            return Wrap(JsonSerializer.Deserialize<T>(utf8Json, Options));
        }
        catch (JsonException exception)
        {
            return Result<T>.Fail("json.invalid", exception.Message);
        }
    }

    /// <summary>Reads the raw payload of an <c>Envelope&lt;JsonElement&gt;</c> as the type of its message.</summary>
    public static Result<T> ReadPayload<T>(JsonElement payload)
        where T : class =>
        Run(() => payload.Deserialize<T>(Options));

    // Duplicate member names are refused before deserialising, with a text that names the member (see JsonDuplicateMembers).
    private static void CheckDuplicates(ReadOnlySpan<byte> utf8Json)
    {
        if (JsonDuplicateMembers.Find(utf8Json) is { } name)
        {
            throw new JsonException($"The member '{name}' appears twice in one object.");
        }
    }

    private static Result<T> Run<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return Wrap(read());
        }
        catch (JsonException exception)
        {
            return Result<T>.Fail("json.invalid", exception.Message);
        }
    }

    private static Result<T> Wrap<T>(T? value)
        where T : class =>
        value is null ? Result<T>.Fail("json.invalid", "The JSON value is null.") : Result<T>.Success(value);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,

            // Messages are data, not HTML: do not escape '+', '<', non-ASCII letters and the like.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new Rfc3339Converter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

// Text with an unpaired surrogate has no UTF-8 form; the serializer reports that as a fault of its own.
internal static class StrictUtf8
{
    private static readonly UTF8Encoding Encoding = new(false, true);

    public static bool TryGetBytes(string text, out byte[] bytes)
    {
        try
        {
            bytes = Encoding.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }
}
