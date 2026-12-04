namespace OdmpScore.Core.Com;

/// <summary>
/// The throw model of the computer opponent: a dart aimed at a segment lands at the aim point plus a random
/// offset with a normal distribution in both directions (the same standard deviation, <c>sigma</c>, in millimetres). Where it
/// lands on the real board (<see cref="Dartboard.SegmentAt"/>) decides what it counts as, so near misses go to the neighbouring
/// fields, a treble missed to the inside or outside becomes a single, and a double missed outwards scores nothing. A weaker
/// opponent is one with a larger sigma. Two random values are drawn for every dart, in a fixed order, so a seeded
/// <see cref="IRandom"/> reproduces a game.
/// </summary>
public static class DartThrower
{
    /// <summary>Throws one dart at <paramref name="target"/> (a segment of a number, the outer bull or the bull).</summary>
    /// <param name="sigmaMm">The standard deviation of the landing point, in millimetres; 0 hits the aim point every time.</param>
    public static Dart Throw(Dart target, double sigmaMm, IRandom random)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sigmaMm);
        ArgumentNullException.ThrowIfNull(random);

        var (aimX, aimY) = Dartboard.AimPoint(target);

        // Box-Muller in polar form: the distance is Rayleigh distributed, the direction uniform. A first value of 0 means no offset.
        var distance = sigmaMm * Math.Sqrt(-2.0 * Math.Log(1.0 - random.NextDouble()));
        var direction = 2.0 * Math.PI * random.NextDouble();
        return Dartboard.SegmentAt(aimX + (distance * Math.Cos(direction)), aimY + (distance * Math.Sin(direction)));
    }
}
