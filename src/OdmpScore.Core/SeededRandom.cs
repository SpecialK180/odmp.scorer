using System.Diagnostics.CodeAnalysis;

namespace OdmpScore.Core;

/// <summary>An <see cref="IRandom"/> with a fixed seed: the same seed gives the same sequence (tests, simulations).</summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Game simulation, not security relevant.")]
public sealed class SeededRandom(int seed) : IRandom
{
    private readonly Random _random = new(seed);

    public double NextDouble() => _random.NextDouble();

    public int NextInt(int maxExclusive) => _random.Next(maxExclusive);
}
