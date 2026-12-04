using OdmpScore.Core;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>The real clock: the time of the zone from the settings, or of the computer if none is set.</summary>
public sealed class SystemClock(Func<string?> timeZoneId) : IClock
{
    public DateTimeOffset Now
    {
        get
        {
            var id = timeZoneId();
            if (!string.IsNullOrWhiteSpace(id))
            {
                try
                {
                    return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(id));
                }
                catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
                {
                    // An unknown zone falls back to the zone of the computer (the settings report it).
                }
            }

            return DateTimeOffset.Now;
        }
    }
}

/// <summary>Version 4 ids from the system.</summary>
public sealed class GuidIdGenerator : IIdGenerator
{
    public Guid NewId() => Guid.NewGuid();
}

/// <summary>The system's random numbers (the computer opponent uses them).</summary>
public sealed class SystemRandom : IRandom
{
    public double NextDouble() => Random.Shared.NextDouble();

    public int NextInt(int maxExclusive) => Random.Shared.Next(maxExclusive);
}
