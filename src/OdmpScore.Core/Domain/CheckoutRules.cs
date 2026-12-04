namespace OdmpScore.Core.Domain;

/// <summary>
/// Which dart counts can finish a leg from a given score. A finish "with k darts"
/// means the finishing dart is the k-th of the visit; the darts before it may score anything that does not
/// bust, including 0 (a miss). So the possible counts are <c>{k..3}</c> for the smallest k, or empty if the
/// score cannot be finished (bogey numbers such as 169).
/// </summary>
public static class CheckoutRules
{
    private const int MaxScore = 180;
    private const int MaxDarts = 3;

    // Possible dart counts per (out, bull) as a bit mask (bit k = k darts), indexed by score 0..180.
    private static readonly byte[][][] Tables = BuildTables();

    /// <summary>The dart counts (1–3, ascending) with which <paramref name="score"/> can be finished.</summary>
    public static IReadOnlyList<int> PossibleCheckoutDartCounts(int score, OutRule outRule, BullRule bull)
    {
        if (!Enum.IsDefined(outRule))
        {
            throw new ArgumentOutOfRangeException(nameof(outRule));
        }

        if (!Enum.IsDefined(bull))
        {
            throw new ArgumentOutOfRangeException(nameof(bull));
        }

        if (score is < 1 or > MaxScore)
        {
            return [];
        }

        var mask = Tables[(int)outRule][(int)bull][score];
        var counts = new List<int>(MaxDarts);
        for (var darts = 1; darts <= MaxDarts; darts++)
        {
            if ((mask & (1 << darts)) != 0)
            {
                counts.Add(darts);
            }
        }

        return counts;
    }

    private static byte[][][] BuildTables()
    {
        var outRules = Enum.GetValues<OutRule>();
        var bullRules = Enum.GetValues<BullRule>();
        var tables = new byte[outRules.Length][][];
        foreach (var outRule in outRules)
        {
            tables[(int)outRule] = new byte[bullRules.Length][];
            foreach (var bull in bullRules)
            {
                tables[(int)outRule][(int)bull] = BuildTable(outRule, bull);
            }
        }

        return tables;
    }

    private static byte[] BuildTable(OutRule outRule, BullRule bull)
    {
        var darts = DartValues(bull);

        // After a non-finishing dart the remaining score must still be playable: at least 1 for a straight
        // out, at least 2 otherwise (1 cannot be finished with a double or treble, so it is a bust).
        var minLeft = outRule == OutRule.Straight ? 1 : 2;

        var finishing = new bool[MaxScore + 1];
        foreach (var (value, isDouble, isTreble) in darts)
        {
            var finishes = outRule switch
            {
                OutRule.Straight => value > 0,
                OutRule.Double => isDouble,
                _ => isDouble || isTreble,
            };
            if (finishes)
            {
                finishing[value] = true;
            }
        }

        // can[k][r]: the remaining score r can be finished exactly with the k-th dart.
        var can = new bool[MaxDarts + 1][];
        can[1] = finishing;
        for (var k = 2; k <= MaxDarts; k++)
        {
            can[k] = new bool[MaxScore + 1];
            for (var r = minLeft; r <= MaxScore; r++)
            {
                foreach (var (value, _, _) in darts)
                {
                    var left = r - value;
                    if (left >= minLeft && can[k - 1][left])
                    {
                        can[k][r] = true;
                        break;
                    }
                }
            }
        }

        var table = new byte[MaxScore + 1];
        for (var r = 1; r <= MaxScore; r++)
        {
            for (var k = 1; k <= MaxDarts; k++)
            {
                if (can[k][r])
                {
                    table[r] |= (byte)(1 << k);
                }
            }
        }

        return table;
    }

    /// <summary>All dart results as (value, is a double, is a treble), including a miss (0).</summary>
    private static List<(int Value, bool IsDouble, bool IsTreble)> DartValues(BullRule bull)
    {
        var darts = new List<(int, bool, bool)> { (0, false, false) };
        for (var n = 1; n <= 20; n++)
        {
            darts.Add((n, false, false));
            darts.Add((2 * n, true, false));
            darts.Add((3 * n, false, true));
        }

        darts.Add((50, true, false));
        darts.Add(bull == BullRule.TwentyFiveFifty ? (25, false, false) : (50, true, false));
        return darts;
    }
}
