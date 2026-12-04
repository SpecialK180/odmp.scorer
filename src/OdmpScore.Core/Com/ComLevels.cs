namespace OdmpScore.Core.Com;

/// <summary>
/// The twelve strength levels of the computer opponent. A level is the standard deviation of the landing point of a
/// dart (<see cref="DartThrower"/>); the opponent aims the same way at every level (<see cref="AimPlanner"/>), only the scatter
/// differs. Each level is calibrated to a leg average: the points per three darts over a whole 501 leg with double out, busts
/// and missed doubles included.
/// </summary>
public static class ComLevels
{
    public const int MinLevel = 1;
    public const int MaxLevel = 12;

    // Millimetres, level 1..12; found by bisection against TargetAverages (see ComCalibrationTests for the check).
    private static readonly double[] Sigmas = [37.3, 26.1, 19.9, 16.0, 13.3, 11.1, 9.3, 7.8, 6.5, 5.4, 4.5, 3.9];

    // Leg average (points per three darts) of a lone opponent, level 1..12.
    private static readonly int[] TargetAverages = [20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130];

    /// <summary>The standard deviation of the landing point of a dart at this level, in millimetres.</summary>
    public static double SigmaMm(int level)
    {
        CheckLevel(level);
        return Sigmas[level - MinLevel];
    }

    /// <summary>The leg average (points per three darts, 501 with double out) the level is calibrated for.</summary>
    public static int TargetAverage(int level)
    {
        CheckLevel(level);
        return TargetAverages[level - MinLevel];
    }

    private static void CheckLevel(int level)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(level, MinLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, MaxLevel);
    }
}
