namespace OdmpScore.Core.Domain;

/// <summary>What happens when a sum that three darts cannot score (163, 166, 169, …) is entered.</summary>
public enum ImpossibleScorePolicy
{
    /// <summary>Accept the visit and report a warning (default).</summary>
    Warn,

    /// <summary>Reject the visit.</summary>
    Block,
}

/// <summary>Which visit totals can be scored with at most three darts.</summary>
public static class VisitScores
{
    private static readonly bool[] Achievable = BuildAchievable();

    /// <summary>
    /// Whether <paramref name="score"/> is a possible total of up to three darts. Independent of the bull
    /// rule: the sums that need the outer bull do not reach the unreachable range at the top.
    /// </summary>
    public static bool IsAchievable(int score) => score >= 0 && score < Achievable.Length && Achievable[score];

    private static bool[] BuildAchievable()
    {
        var values = new List<int> { 0, 25, 50 };
        for (var n = 1; n <= 20; n++)
        {
            values.Add(n);
            values.Add(2 * n);
            values.Add(3 * n);
        }

        var result = new bool[Visit.MaxScore + 1];
        foreach (var a in values)
        {
            foreach (var b in values)
            {
                foreach (var c in values)
                {
                    var sum = a + b + c;
                    if (sum <= Visit.MaxScore)
                    {
                        result[sum] = true;
                    }
                }
            }
        }

        return result;
    }
}
