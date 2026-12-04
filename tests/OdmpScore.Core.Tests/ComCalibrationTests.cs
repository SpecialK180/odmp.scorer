using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class ComCalibrationTests
{
    private const int Legs = 3000;

    // The leg average of a lone opponent: points per three darts over a 501 leg with double out, busts included (a bust costs its three darts).
    private static double LegAverage(int level, int seed)
    {
        var rules = GameRules.FromBestOf(1, startScore: 501).Value!;
        var planner = new AimPlanner();
        var random = new SeededRandom(seed);
        long darts = 0;
        for (var leg = 0; leg < Legs; leg++)
        {
            var remaining = 501;
            for (var visits = 0; remaining > 0; visits++)
            {
                Assert.True(visits < 5000, $"Level {level} does not finish a leg.");
                var turn = new ComTurn(rules, planner, level, remaining, isIn: true);
                while (!turn.IsComplete)
                {
                    turn.ThrowNextDart(random);
                }

                var result = turn.Result!;
                darts += result.DartsThrown;
                if (result.IsCheckout)
                {
                    remaining = 0;
                }
                else if (!result.IsBust)
                {
                    remaining -= result.Score;
                }
            }
        }

        return 501.0 * 3 * Legs / darts;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void A_level_reaches_the_leg_average_it_is_calibrated_for(int level)
    {
        var target = ComLevels.TargetAverage(level);

        var average = LegAverage(level, seed: 90000 + level);

        Assert.InRange(average, target * 0.95, target * 1.05);
    }

    [Fact]
    public void The_targets_are_twenty_to_one_hundred_and_thirty_in_steps_of_ten()
    {
        Assert.Equal<int>([20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130], Enumerable.Range(1, 12).Select(ComLevels.TargetAverage).ToArray());
    }
}
