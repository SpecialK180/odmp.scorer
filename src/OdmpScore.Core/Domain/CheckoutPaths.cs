namespace OdmpScore.Core.Domain;

/// <summary>
/// A suggested way to finish a score ("T20 D18"), for the display next to the remaining score. The path has as few darts as
/// possible; among those, strong set-up darts (T20, T19, 20) and the usual doubles (D20, D16, D8) win. It is a hint for the
/// operator, not a rule: <see cref="CheckoutRules"/> decides what can be finished.
/// </summary>
public static class CheckoutPaths
{
    private const int MaxScore = 180;
    private const int MaxDarts = 3;
    private const int OuterBullValue = 25;
    private const int BullValue = 50;

    private enum Ring
    {
        Single,
        Double,
        Treble,
    }

    private readonly record struct Target(string Label, int Value, Ring Ring, int SetupCost, int FinishCost);

    // Favourite doubles to finish on; everything else costs the same, a little more than the favourites.
    private static readonly int[] FavouriteDoubles = [20, 16, 8, 12, 10, 18, 4, 6, 14, 2];

    /// <summary>
    /// The darts of the suggested path in throwing order, as labels (<c>T20</c>, <c>D18</c>, <c>Bull</c>, a plain number for a single).
    /// Empty if the score cannot be finished with three darts (above 170 with a double out, bogey numbers such as 169).
    /// </summary>
    public static IReadOnlyList<string> Suggest(int score, OutRule outRule, BullRule bull)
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

        var targets = Targets(bull);

        // A set-up dart must leave a playable score: at least 1 for a straight out, at least 2 otherwise.
        var minLeft = outRule == OutRule.Straight ? 1 : 2;
        Target[]? best = null;
        var bestKey = (Darts: int.MaxValue, Cost: int.MaxValue, First: int.MaxValue);

        void Search(Target[] path, int depth, int left)
        {
            foreach (var target in targets)
            {
                if (target.Value > left)
                {
                    continue;
                }

                path[depth] = target;
                if (target.Value == left)
                {
                    if (Finishes(target, outRule))
                    {
                        Consider(path, depth + 1);
                    }
                }
                else if (depth + 1 < MaxDarts && left - target.Value >= minLeft)
                {
                    Search(path, depth + 1, left - target.Value);
                }
            }
        }

        void Consider(Target[] path, int length)
        {
            var cost = path[length - 1].FinishCost * 2;
            for (var i = 0; i < length - 1; i++)
            {
                cost += path[i].SetupCost;
            }

            var key = (length, cost, length > 1 ? path[0].SetupCost : 0);
            if (key.CompareTo(bestKey) < 0)
            {
                bestKey = key;
                best = path[..length];
            }
        }

        Search(new Target[MaxDarts], 0, score);
        return best is null ? [] : [.. best.Select(t => t.Label)];
    }

    /// <summary>The path as one line (<c>T20 D18</c>), or an empty string if there is none.</summary>
    public static string SuggestText(int score, OutRule outRule, BullRule bull) =>
        string.Join(' ', Suggest(score, outRule, bull));

    private static bool Finishes(Target target, OutRule outRule) => outRule switch
    {
        OutRule.Straight => true,
        OutRule.Double => target.Ring == Ring.Double,
        _ => target.Ring is Ring.Double or Ring.Treble,
    };

    private static List<Target> Targets(BullRule bull)
    {
        var targets = new List<Target>();
        for (var n = 1; n <= 20; n++)
        {
            var label = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var strength = (20 - n) * 2;

            // Twenty is the safe single; the other singles are all alike.
            targets.Add(new Target(label, n, Ring.Single, n == 20 ? 3 : 8, 14));
            targets.Add(new Target("D" + label, 2 * n, Ring.Double, 30 + strength, DoubleCost(n)));
            targets.Add(new Target("T" + label, 3 * n, Ring.Treble, strength, 14));
        }

        targets.Add(new Target("Bull", BullValue, Ring.Double, 30, 3));
        if (bull == BullRule.TwentyFiveFifty)
        {
            targets.Add(new Target("25", OuterBullValue, Ring.Single, 40, 14));
        }

        // Highest first, so that a tie goes to the path that starts with the bigger dart.
        return [.. targets.OrderByDescending(t => t.Value)];
    }

    private static int DoubleCost(int number)
    {
        var index = Array.IndexOf(FavouriteDoubles, number);
        return index >= 0 ? index : FavouriteDoubles.Length;
    }
}
