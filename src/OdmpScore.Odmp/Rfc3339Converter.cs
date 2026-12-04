using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OdmpScore.Odmp;

/// <summary>
/// Times as RFC 3339 with an offset (protocol section 5): <c>2026-11-12T22:12:40+01:00</c>, <c>...Z</c> for an offset
/// of zero, up to six fraction digits written without trailing zeros. Reading is strict: <c>T</c> and <c>Z</c> in
/// upper case, a zone is required (<c>-00:00</c> counts as <c>Z</c>), one to six fraction digits.
/// </summary>
public sealed partial class Rfc3339Converter : JsonConverter<DateTimeOffset>
{
    [GeneratedRegex(
        @"^(?<y>[0-9]{4})-(?<mo>[0-9]{2})-(?<d>[0-9]{2})T(?<h>[0-9]{2}):(?<mi>[0-9]{2}):(?<s>[0-9]{2})(?:\.(?<f>[0-9]{1,6}))?(?<z>Z|[+-][0-9]{2}:[0-9]{2})\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("A time must be a string (RFC 3339 with a zone).");
        }

        var text = reader.GetString() ?? string.Empty;
        var match = Pattern().Match(text);
        if (!match.Success)
        {
            throw new JsonException($"'{text}' is not a time in RFC 3339 with a zone.");
        }

        try
        {
            var date = new DateTime(
                Number(match, "y"),
                Number(match, "mo"),
                Number(match, "d"),
                Number(match, "h"),
                Number(match, "mi"),
                Number(match, "s"),
                DateTimeKind.Unspecified);

            if (match.Groups["f"].Success)
            {
                date = date.AddTicks(long.Parse(match.Groups["f"].Value.PadRight(7, '0'), CultureInfo.InvariantCulture));
            }

            return new DateTimeOffset(date, Offset(match.Groups["z"].Value));
        }
        catch (ArgumentException exception)
        {
            throw new JsonException($"'{text}' is not a valid time.", exception);
        }
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        var text = value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        // Ticks are 100 ns; the protocol allows microseconds, anything finer is cut off.
        var microseconds = value.Ticks % TimeSpan.TicksPerSecond / 10;
        if (microseconds != 0)
        {
            text += "." + microseconds.ToString("D6", CultureInfo.InvariantCulture).TrimEnd('0');
        }

        if (value.Offset == TimeSpan.Zero)
        {
            text += "Z";
        }
        else
        {
            var offset = value.Offset.Duration();
            text += (value.Offset < TimeSpan.Zero ? "-" : "+")
                + offset.Hours.ToString("D2", CultureInfo.InvariantCulture)
                + ":"
                + offset.Minutes.ToString("D2", CultureInfo.InvariantCulture);
        }

        writer.WriteStringValue(text);
    }

    private static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static TimeSpan Offset(string zone)
    {
        if (zone == "Z")
        {
            return TimeSpan.Zero;
        }

        var hours = int.Parse(zone.AsSpan(1, 2), CultureInfo.InvariantCulture);
        var minutes = int.Parse(zone.AsSpan(4, 2), CultureInfo.InvariantCulture);
        if (minutes > 59)
        {
            throw new ArgumentException("Minutes of an offset are 00-59.");
        }

        var offset = new TimeSpan(hours, minutes, 0);
        return zone[0] == '-' ? -offset : offset;
    }
}
