namespace OdmpScore.Core;

/// <summary>The current time with the offset of the venue (RFC 3339 with offset in ODMP). The only source of time.</summary>
public interface IClock
{
    DateTimeOffset Now { get; }
}

/// <summary>Creates identifiers (UUID version 4 for matches). The only source of ids.</summary>
public interface IIdGenerator
{
    Guid NewId();
}

/// <summary>A seedable source of randomness (the computer opponent's throws). The only source of randomness.</summary>
public interface IRandom
{
    /// <summary>A number from 0 (inclusive) to 1 (exclusive).</summary>
    double NextDouble();

    /// <summary>A whole number from 0 (inclusive) to <paramref name="maxExclusive"/> (exclusive).</summary>
    int NextInt(int maxExclusive);
}
