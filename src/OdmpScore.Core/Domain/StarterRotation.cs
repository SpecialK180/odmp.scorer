namespace OdmpScore.Core.Domain;

/// <summary>Who starts the next leg or set. Side indexes are zero-based.</summary>
public static class StarterRotation
{
    /// <summary>The starter of the next leg: the next side after the starter of the previous leg.</summary>
    public static int NextLegStarter(int sideCount, int previousStarter)
    {
        Validate(sideCount, previousStarter, nameof(previousStarter));
        return (previousStarter + 1) % sideCount;
    }

    /// <summary>
    /// The side that opens a new set, given the side that opened the previous set. With
    /// <paramref name="changeAtNewSet"/> (option "Starter changes at a new set", default on) the next side opens it,
    /// otherwise the same side again; within a set the starter rotates leg by leg.
    /// </summary>
    public static int NextSetOpener(int sideCount, int previousSetOpener, bool changeAtNewSet)
    {
        // ASSUMPTION: the option is read as rotating the opener of each set (set 1: A, set 2: B, ...) independent
        // of how many legs the previous set had.
        Validate(sideCount, previousSetOpener, nameof(previousSetOpener));
        return changeAtNewSet ? (previousSetOpener + 1) % sideCount : previousSetOpener;
    }

    private static void Validate(int sideCount, int side, string name)
    {
        if (sideCount < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(sideCount), "A match has at least two sides.");
        }

        if (side < 0 || side >= sideCount)
        {
            throw new ArgumentOutOfRangeException(name, "Not a side of the match.");
        }
    }
}
