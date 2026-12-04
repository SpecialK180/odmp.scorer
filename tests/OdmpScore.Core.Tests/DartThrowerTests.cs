using OdmpScore.Core.Com;

namespace OdmpScore.Core.Tests;

public class DartThrowerTests
{
    private const double Sigma = 10.0;

    private static readonly double[] Scatters = [5.0, 10.0, 20.0];

    // The 20, its neighbours 1 and 5, theirs 18 and 12, and a dart outside the board.
    private static readonly int[] NumbersNearTheTwenty = [20, 1, 5, 18, 12, 0];

    private static Dart Throw(Dart target, double dx, double dy, double sigma = Sigma) =>
        DartThrower.Throw(target, sigma, new ScriptedRandom(Throws.Offset(dx, dy, sigma)));

    private static Dart[] AllTargets() =>
    [
        .. Enumerable.Range(1, 20).Select(Dart.Single),
        .. Enumerable.Range(1, 20).Select(Dart.Double),
        .. Enumerable.Range(1, 20).Select(Dart.Treble),
        Dart.OuterBull,
        Dart.Bull,
    ];

    // --- The board ---

    [Fact]
    public void The_board_has_the_real_order_of_the_numbers()
    {
        Assert.Equal<int>([20, 1, 18, 4, 13, 6, 10, 15, 2, 17, 3, 19, 7, 16, 8, 11, 14, 9, 12, 5], Dartboard.Numbers);
        Assert.Equal((5, 1), Dartboard.Neighbours(20));
        Assert.Equal((7, 8), Dartboard.Neighbours(16));
        Assert.Throws<ArgumentOutOfRangeException>(() => Dartboard.Neighbours(21));
    }

    [Theory]
    [InlineData(0, 0, "Bull")]
    [InlineData(0, 10, "25")]
    [InlineData(0, 103, "T20")]
    [InlineData(0, 134, "S20")]
    [InlineData(0, 60, "S20")]
    [InlineData(0, 166, "D20")]
    [InlineData(0, 175, "None")]
    [InlineData(41.4, 127.4, "S1")]
    [InlineData(-41.4, 127.4, "S5")]
    [InlineData(0, -134, "S3")]
    [InlineData(134, 0, "S6")]
    [InlineData(-134, 0, "S11")]
    [InlineData(0, -166, "D3")]
    [InlineData(100, 0, "T6")]
    public void A_point_of_the_board_counts_as_the_field_it_lies_in(double x, double y, string sector)
    {
        Assert.Equal(sector, Dartboard.SegmentAt(x, y).Sector);
    }

    [Fact]
    public void Every_target_lies_in_its_own_aim_point()
    {
        foreach (var target in AllTargets())
        {
            var (x, y) = Dartboard.AimPoint(target);

            Assert.Equal(target, Dartboard.SegmentAt(x, y));
        }
    }

    [Fact]
    public void A_dart_outside_the_board_has_no_aim_point()
    {
        Assert.Throws<ArgumentException>(() => Dartboard.AimPoint(Dart.Miss));
    }

    // --- The levels ---

    [Fact]
    public void There_are_twelve_levels_and_a_higher_one_scatters_less_and_averages_more()
    {
        Assert.Equal(1, ComLevels.MinLevel);
        Assert.Equal(12, ComLevels.MaxLevel);

        for (var level = ComLevels.MinLevel; level < ComLevels.MaxLevel; level++)
        {
            Assert.True(ComLevels.SigmaMm(level + 1) < ComLevels.SigmaMm(level), $"scatter {level}");
            Assert.True(ComLevels.TargetAverage(level + 1) > ComLevels.TargetAverage(level), $"average {level}");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void Levels_outside_one_to_twelve_are_rejected(int level)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ComLevels.SigmaMm(level));
        Assert.Throws<ArgumentOutOfRangeException>(() => ComLevels.TargetAverage(level));
    }

    // --- A scripted throw: exact outcomes ---

    [Fact]
    public void Without_an_offset_a_dart_lands_on_its_target()
    {
        foreach (var target in AllTargets())
        {
            Assert.Equal(target, DartThrower.Throw(target, Sigma, Throws.Perfect(1)));
        }
    }

    [Fact]
    public void A_treble_missed_along_the_ray_becomes_a_single_and_across_it_the_treble_of_the_neighbour()
    {
        Assert.Equal(Dart.Single(20), Throw(Dart.Treble(20), 0, 10));  // outside the treble ring
        Assert.Equal(Dart.Single(20), Throw(Dart.Treble(20), 0, -10)); // inside the treble ring
        Assert.Equal(Dart.Treble(1), Throw(Dart.Treble(20), 25, 0));
        Assert.Equal(Dart.Treble(5), Throw(Dart.Treble(20), -25, 0));
    }

    [Fact]
    public void A_double_missed_outwards_scores_nothing_and_inwards_is_a_single()
    {
        Assert.Equal(Dart.Miss, Throw(Dart.Double(20), 0, 10));
        Assert.Equal(Dart.Single(20), Throw(Dart.Double(20), 0, -10));
        Assert.Equal(Dart.Double(1), Throw(Dart.Double(20), 30, 0));
    }

    [Fact]
    public void The_bull_is_missed_to_the_outer_bull_and_then_to_the_numbers()
    {
        Assert.Equal(Dart.OuterBull, Throw(Dart.Bull, 0, 10));
        Assert.Equal(Dart.Single(20), Throw(Dart.Bull, 0, 30));
        Assert.Equal(Dart.Single(3), Throw(Dart.Bull, 0, -30));
    }

    [Fact]
    public void A_dart_that_is_no_target_and_a_negative_scatter_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => DartThrower.Throw(Dart.Miss, Sigma, new SeededRandom(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DartThrower.Throw(Dart.Treble(20), -1, new SeededRandom(1)));
        Assert.Throws<ArgumentNullException>(() => DartThrower.Throw(Dart.Treble(20), Sigma, null!));
    }

    [Fact]
    public void A_throw_uses_two_random_values()
    {
        var random = new ScriptedRandom([0.3, 0.6]);

        DartThrower.Throw(Dart.Treble(20), Sigma, random);

        Assert.True(random.IsExhausted);
    }

    // --- Statistics with a fixed seed ---

    private static List<Dart> Throws20000(Dart target, double sigma, int seed)
    {
        var random = new SeededRandom(seed);
        return Enumerable.Range(0, 20000).Select(_ => DartThrower.Throw(target, sigma, random)).ToList();
    }

    [Fact]
    public void A_smaller_scatter_hits_more_often()
    {
        var shares = Scatters
            .Select(sigma => Throws20000(Dart.Treble(20), sigma, seed: 42).Count(d => d == Dart.Treble(20)) / 20000.0)
            .ToArray();

        Assert.True(shares[0] > shares[1] && shares[1] > shares[2], string.Join(", ", shares));
        Assert.InRange(shares[0], 0.45, 0.80);
        Assert.InRange(shares[2], 0.02, 0.15);
    }

    [Fact]
    public void Misses_at_the_treble_twenty_stay_near_it_and_the_two_sides_are_hit_equally_often()
    {
        var throws = Throws20000(Dart.Treble(20), 8.0, seed: 7);

        Assert.All(throws, d => Assert.Contains(d.Number, NumbersNearTheTwenty));
        var left = throws.Count(d => d.Number == 5);
        var right = throws.Count(d => d.Number == 1);
        Assert.True(left > 100 && right > 100);
        Assert.True(Math.Abs(left - right) < 0.15 * (left + right), $"left {left}, right {right}");
    }

    [Fact]
    public void A_missed_bull_lands_on_the_outer_bull_or_spreads_over_the_numbers()
    {
        var throws = Throws20000(Dart.Bull, 40.0, seed: 5);

        Assert.Equal(20, throws.Where(d => d.Number is >= 1 and <= 20).Select(d => d.Number).Distinct().Count());
        Assert.Contains(Dart.OuterBull, throws);
        Assert.Contains(Dart.Bull, throws);
    }

    [Fact]
    public void The_same_seed_gives_the_same_throws_and_another_seed_other_throws()
    {
        var random = new SeededRandom(123);
        var first = Enumerable.Range(0, 200).Select(_ => DartThrower.Throw(Dart.Treble(20), 15.0, random)).ToList();
        random = new SeededRandom(123);
        var again = Enumerable.Range(0, 200).Select(_ => DartThrower.Throw(Dart.Treble(20), 15.0, random)).ToList();
        random = new SeededRandom(124);
        var other = Enumerable.Range(0, 200).Select(_ => DartThrower.Throw(Dart.Treble(20), 15.0, random)).ToList();

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void The_seeded_random_stays_in_its_range()
    {
        var random = new SeededRandom(1);
        for (var i = 0; i < 1000; i++)
        {
            Assert.InRange(random.NextDouble(), 0.0, 0.999999999);
            Assert.InRange(random.NextInt(20), 0, 19);
        }
    }
}
