namespace OdmpScore.Core.Com;

/// <summary>
/// A dartboard of the official size: the order of the numbers around the board, their neighbours, and the geometry in
/// millimetres (origin in the centre, x to the right, y upwards) that decides where a thrown dart counts.
/// </summary>
public static class Dartboard
{
    /// <summary>The radius of the bull (inner bull), in millimetres.</summary>
    public const double BullRadius = 6.35;

    /// <summary>The radius of the outer bull ring, in millimetres.</summary>
    public const double OuterBullRadius = 15.9;

    /// <summary>The treble ring lies between these two radii (millimetres).</summary>
    public const double TrebleInner = 99.0;

    public const double TrebleOuter = 107.0;

    /// <summary>The double ring lies between these two radii (millimetres); outside of <see cref="DoubleOuter"/> a dart scores nothing.</summary>
    public const double DoubleInner = 162.0;

    public const double DoubleOuter = 170.0;

    private const double SegmentDegrees = 18.0;
    private const double TrebleAim = (TrebleInner + TrebleOuter) / 2;
    private const double DoubleAim = (DoubleInner + DoubleOuter) / 2;

    // The wide single field between the bull and the treble ring is not what players aim at, the one outside the treble is.
    private const double SingleAim = (TrebleOuter + DoubleInner) / 2;

    private const double OuterBullAim = (BullRadius + OuterBullRadius) / 2;

    private static readonly int[] Order = [20, 1, 18, 4, 13, 6, 10, 15, 2, 17, 3, 19, 7, 16, 8, 11, 14, 9, 12, 5];

    /// <summary>The numbers clockwise from the top.</summary>
    public static IReadOnlyList<int> Numbers { get; } = Array.AsReadOnly(Order);

    /// <summary>The numbers left and right of <paramref name="number"/>; the ring closes (20 lies between 5 and 1).</summary>
    public static (int Left, int Right) Neighbours(int number)
    {
        var index = Array.IndexOf(Order, number);
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(number), "Not a number of the board (1-20).");
        }

        return (Order[(index + Order.Length - 1) % Order.Length], Order[(index + 1) % Order.Length]);
    }

    /// <summary>What a dart that lands at (<paramref name="x"/>, <paramref name="y"/>) millimetres from the centre counts as.</summary>
    public static Dart SegmentAt(double x, double y)
    {
        var radius = Math.Sqrt((x * x) + (y * y));
        if (radius < BullRadius)
        {
            return Dart.Bull;
        }

        if (radius < OuterBullRadius)
        {
            return Dart.OuterBull;
        }

        if (radius >= DoubleOuter)
        {
            return Dart.Miss;
        }

        // Degrees clockwise from the top; the field of the 20 reaches 9 degrees to both sides.
        var degrees = Math.Atan2(x, y) * 180.0 / Math.PI;
        var shifted = (degrees + (SegmentDegrees / 2)) % 360.0;
        if (shifted < 0)
        {
            shifted += 360.0;
        }

        var number = Order[(int)(shifted / SegmentDegrees) % Order.Length];
        if (radius >= DoubleInner)
        {
            return Dart.Double(number);
        }

        return radius >= TrebleInner && radius < TrebleOuter ? Dart.Treble(number) : Dart.Single(number);
    }

    /// <summary>The point a player aims at for <paramref name="target"/>: the middle of its field (the bull and the outer bull aside, see below).</summary>
    public static (double X, double Y) AimPoint(Dart target)
    {
        if (target == Dart.Bull)
        {
            return (0, 0);
        }

        if (target == Dart.OuterBull)
        {
            return (0, OuterBullAim);
        }

        var index = Array.IndexOf(Order, target.Number);
        if (index < 0)
        {
            throw new ArgumentException("A dart outside the board is not a target.", nameof(target));
        }

        var radius = target.Ring switch
        {
            Ring.Treble => TrebleAim,
            Ring.Double => DoubleAim,
            _ => SingleAim,
        };
        var angle = index * SegmentDegrees * Math.PI / 180.0;
        return (radius * Math.Sin(angle), radius * Math.Cos(angle));
    }
}
