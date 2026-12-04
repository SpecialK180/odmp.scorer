using System.Text.Json;

namespace OdmpScore.Odmp.Tests;

public class Rfc3339Tests
{
    private static string Write(DateTimeOffset value) => JsonSerializer.Serialize(value, OdmpJson.Options);

    private static DateTimeOffset Read(string json) => JsonSerializer.Deserialize<DateTimeOffset>(json, OdmpJson.Options);

    // --- Writing ---

    [Fact]
    public void A_time_is_written_with_its_offset()
    {
        Assert.Equal("\"2026-11-12T22:12:40+01:00\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.FromHours(1))));
        Assert.Equal("\"2026-11-12T22:12:40-05:00\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.FromHours(-5))));
        Assert.Equal("\"2026-11-12T22:12:40+05:30\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, new TimeSpan(5, 30, 0))));
    }

    [Fact]
    public void An_offset_of_zero_is_written_as_z()
    {
        Assert.Equal("\"2026-11-12T19:45:00Z\"", Write(new DateTimeOffset(2026, 11, 12, 19, 45, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Fractions_of_a_second_are_written_without_trailing_zeros()
    {
        Assert.Equal("\"2026-11-12T22:12:40.123+01:00\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, 123, TimeSpan.FromHours(1))));
        Assert.Equal("\"2026-11-12T22:12:40.5Z\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, 500, TimeSpan.Zero)));
        Assert.Equal("\"2026-11-12T22:12:40.000123Z\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.Zero).AddTicks(1230)));
    }

    [Fact]
    public void Ticks_below_a_microsecond_are_cut_off()
    {
        Assert.Equal("\"2026-11-12T22:12:40.000123Z\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.Zero).AddTicks(1239)));
        Assert.Equal("\"2026-11-12T22:12:40Z\"", Write(new DateTimeOffset(2026, 11, 12, 22, 12, 40, TimeSpan.Zero).AddTicks(9)));
    }

    // --- Reading ---

    [Theory]
    [InlineData("\"2026-11-12T22:12:40+01:00\"", 2026, 11, 12, 22, 12, 40, 60)]
    [InlineData("\"2026-11-12T19:45:00Z\"", 2026, 11, 12, 19, 45, 0, 0)]
    [InlineData("\"2026-11-12T19:45:00-00:00\"", 2026, 11, 12, 19, 45, 0, 0)]
    [InlineData("\"2026-11-12T19:45:00+00:00\"", 2026, 11, 12, 19, 45, 0, 0)]
    [InlineData("\"2026-11-12T14:45:00-05:00\"", 2026, 11, 12, 14, 45, 0, -300)]
    [InlineData("\"2026-11-12T14:45:00+05:30\"", 2026, 11, 12, 14, 45, 0, 330)]
    public void A_time_with_a_zone_is_read(string json, int year, int month, int day, int hour, int minute, int second, int offsetMinutes)
    {
        var value = Read(json);

        Assert.Equal(new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.FromMinutes(offsetMinutes)), value);
        Assert.Equal(TimeSpan.FromMinutes(offsetMinutes), value.Offset);
    }

    [Theory]
    [InlineData("\"2026-11-12T22:12:40.1Z\"", 100)]
    [InlineData("\"2026-11-12T22:12:40.123Z\"", 123)]
    [InlineData("\"2026-11-12T22:12:40.123456Z\"", 123)]
    public void Fractions_of_one_to_six_digits_are_read(string json, int milliseconds)
    {
        var value = Read(json);

        Assert.Equal(milliseconds, value.Millisecond);
    }

    [Fact]
    public void Six_fraction_digits_keep_the_microseconds()
    {
        var value = Read("\"2026-11-12T22:12:40.123456Z\"");

        Assert.Equal(123, value.Millisecond);
        Assert.Equal(456, value.Microsecond);
    }

    [Theory]
    [InlineData("\"2026-11-12T22:12:40\"")]              // no zone
    [InlineData("\"2026-11-12 22:12:40+01:00\"")]        // space instead of T
    [InlineData("\"2026-11-12T22:12:40+0100\"")]         // offset without colon
    [InlineData("\"2026-11-12T22:12:40+01\"")]
    [InlineData("\"2026-11-12T22:12:40.1234567Z\"")]     // seven fraction digits
    [InlineData("\"2026-11-12T22:12:40.Z\"")]            // empty fraction
    [InlineData("\"2026-11-12T22:12Z\"")]                // no seconds
    [InlineData("\"2026-11-12T22:12:40z\"")]             // lower case z
    [InlineData("\"2026-11-12t22:12:40Z\"")]             // lower case t
    [InlineData("\"2026-11-12\"")]
    [InlineData("\"2026-13-12T22:12:40Z\"")]             // month 13
    [InlineData("\"2026-02-30T22:12:40Z\"")]             // no 30 February
    [InlineData("\"2026-11-12T24:00:00Z\"")]             // hour 24
    [InlineData("\"2026-11-12T23:59:60Z\"")]             // leap second
    [InlineData("\" 2026-11-12T22:12:40Z\"")]            // leading space
    [InlineData("\"2026-11-12T22:12:40Z \"")]            // trailing space
    [InlineData("\"\"")]
    [InlineData("1731445960")]                           // a number
    [InlineData("null")]
    [InlineData("true")]
    public void A_time_that_is_not_rfc_3339_with_a_zone_is_rejected(string json)
    {
        Assert.ThrowsAny<JsonException>(() => Read(json));
    }

    [Fact]
    public void A_time_survives_a_round_trip_with_its_offset()
    {
        foreach (var text in new[] { "2026-11-12T22:12:40+01:00", "2026-11-12T19:45:00Z", "2026-01-01T00:00:00.25-08:00" })
        {
            Assert.Equal($"\"{text}\"", Write(Read($"\"{text}\"")));
        }
    }
}
