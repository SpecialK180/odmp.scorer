using System.Collections.Concurrent;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Com;

/// <summary>Chooses what the computer opponent aims at for its next dart.</summary>
public interface IAimPlanner
{
    /// <param name="rules">The rules of the match (out rule and bull rule decide what finishes a leg).</param>
    /// <param name="level">The strength level, 1 to 12.</param>
    /// <param name="remaining">The remaining score before this dart.</param>
    /// <param name="dartsLeft">The darts left in this visit including this one, 1 to 3.</param>
    Dart ChooseTarget(GameRules rules, int level, int remaining, int dartsLeft);
}

/// <summary>
/// The aim of the computer opponent, calculated rather than looked up: for a remaining score of 180 or less it takes the
/// target that gives the best chance to finish within the darts of the visit, with a share of the chance to finish in the next
/// visit from the score it leaves. The chances come from the scatter of the level (<see cref="ComLevels.SigmaMm"/>) on the real
/// board, so a weak opponent aims at what suits his scatter, not at a fixed chart. Above 180 the target is the treble 20. The tables
/// are built once per level, out rule and bull rule, the first time they are needed.
/// </summary>
public sealed class AimPlanner : IAimPlanner
{
    private readonly ConcurrentDictionary<(int Level, OutRule Out, BullRule Bull), Lazy<AimPlan>> _plans = new();
    private readonly Func<int, double> _sigmaOf;

    /// <param name="sigmaMm">The scatter of a level in millimetres; by default that of <see cref="ComLevels"/> (another one serves calibration and tests).</param>
    public AimPlanner(Func<int, double>? sigmaMm = null) => _sigmaOf = sigmaMm ?? ComLevels.SigmaMm;

    /// <inheritdoc/>
    public Dart ChooseTarget(GameRules rules, int level, int remaining, int dartsLeft)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfLessThan(remaining, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dartsLeft, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dartsLeft, AimPlan.VisitDarts);

        if (remaining > AimPlan.MaxRemaining)
        {
            return Dart.Treble(20);
        }

        return PlanFor(rules, level).Aim(remaining, dartsLeft) ?? Dart.Treble(20);
    }

    /// <summary>The best chance (0 to 1) of an opponent of this level to finish from <paramref name="remaining"/> with <paramref name="dartsLeft"/> darts.</summary>
    public double FinishChance(GameRules rules, int level, int remaining, int dartsLeft)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfLessThan(remaining, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dartsLeft, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dartsLeft, AimPlan.VisitDarts);

        return remaining > AimPlan.MaxRemaining ? 0.0 : PlanFor(rules, level).FinishChance(remaining, dartsLeft);
    }

    private AimPlan PlanFor(GameRules rules, int level) =>
        _plans.GetOrAdd(
            (level, rules.Out, rules.Bull),
            key => new Lazy<AimPlan>(() => AimPlan.Build(_sigmaOf(key.Level), key.Out, key.Bull))).Value;
}

/// <summary>Whether a dart finishes a leg under an out rule (when it brings the remaining score to exactly 0).</summary>
internal static class OutCheck
{
    public static bool Accepts(OutRule rule, BullRule bull, Dart dart) => rule switch
    {
        OutRule.Double => dart.IsDouble(bull),
        OutRule.Master => dart.IsDouble(bull) || dart.IsTreble,
        _ => dart.Number != 0,
    };
}

/// <summary>
/// The tables behind <see cref="AimPlanner"/> for one scatter, out rule and bull rule: for every remaining score up to
/// <see cref="MaxRemaining"/> and every number of darts left the best aim, found by working backwards from the last dart.
/// </summary>
internal sealed class AimPlan
{
    public const int VisitDarts = 3;
    public const int MaxRemaining = 180;

    // How much a chance to finish in the next visit counts against one in this visit.
    private const double NextVisitWeight = 0.35;

    private const double Negligible = 1e-12;

    // Every dart that can be a target or a result, in a fixed order; the last outcome is a dart that scores nothing.
    private static readonly Dart[] Segments = BuildSegments();
    private static readonly int MissOutcome = Segments.Length;
    private static readonly Dictionary<Dart, int> SegmentIndex = Segments.Select((dart, i) => (dart, i)).ToDictionary(p => p.dart, p => p.i);
    private static readonly Lazy<short[]> Grid = new(BuildGrid);

    private const int GridCells = 340; // one millimetre each, covering the board from -170 to +170 in both directions

    private readonly Dart?[,] _best;
    private readonly double[,] _finish;

    private AimPlan(Dart?[,] best, double[,] finish)
    {
        _best = best;
        _finish = finish;
    }

    public Dart? Aim(int remaining, int dartsLeft) => _best[dartsLeft, remaining];

    public double FinishChance(int remaining, int dartsLeft) => _finish[dartsLeft, remaining];

    public static AimPlan Build(double sigma, OutRule outRule, BullRule bull)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sigma, 0.0);

        var chance = Probabilities(sigma);
        var points = Segments.Select(s => s.Value(bull)).Append(0).ToArray();
        var finishes = Segments.Select(s => OutCheck.Accepts(outRule, bull, s)).Append(false).ToArray();
        var order = AimOrder();

        // What follows a dart that scored points[outcome], given the values of the states one dart further on.
        double Follow(int outcome, int remaining, double[] next)
        {
            var left = remaining - points[outcome];
            if (left == 0 && finishes[outcome])
            {
                return 1.0;
            }

            if (left <= 0 || (left == 1 && outRule != OutRule.Straight))
            {
                return 0.0; // bust
            }

            return next[left];
        }

        (double Value, Dart? Aim) Best(int remaining, double[] next)
        {
            var bestValue = 0.0;
            Dart? bestAim = null;
            foreach (var aim in order)
            {
                var row = chance[aim];
                var value = 0.0;
                for (var outcome = 0; outcome < row.Length; outcome++)
                {
                    value += row[outcome] * Follow(outcome, remaining, next);
                }

                if (value > bestValue + Negligible)
                {
                    bestValue = value;
                    bestAim = Segments[aim];
                }
            }

            return (bestValue, bestAim);
        }

        // Pure chance to finish within d darts.
        var finish = new double[VisitDarts + 1][];
        finish[0] = new double[MaxRemaining + 1];
        for (var d = 1; d <= VisitDarts; d++)
        {
            finish[d] = new double[MaxRemaining + 1];
            for (var r = 1; r <= MaxRemaining; r++)
            {
                finish[d][r] = Best(r, finish[d - 1]).Value;
            }
        }

        // The aim itself: chance to finish in this visit, plus a share of the chance to finish in the next from the score left.
        var value0 = finish[VisitDarts].Select(f => f * NextVisitWeight).ToArray();
        var values = new double[VisitDarts + 1][];
        var best = new Dart?[VisitDarts + 1, MaxRemaining + 1];
        values[0] = value0;
        for (var d = 1; d <= VisitDarts; d++)
        {
            values[d] = new double[MaxRemaining + 1];
            for (var r = 1; r <= MaxRemaining; r++)
            {
                (values[d][r], best[d, r]) = Best(r, values[d - 1]);
            }
        }

        var finishTable = new double[VisitDarts + 1, MaxRemaining + 1];
        for (var d = 0; d <= VisitDarts; d++)
        {
            for (var r = 0; r <= MaxRemaining; r++)
            {
                finishTable[d, r] = finish[d][r];
            }
        }

        return new AimPlan(best, finishTable);
    }

    // The probability of every outcome for every aim, for a scatter of sigma millimetres: the normal density summed over the cells of
    // the board (what lies outside the board is the missing rest, a dart that scores nothing).
    private static double[][] Probabilities(double sigma)
    {
        var grid = Grid.Value;
        var twoSigmaSquared = 2.0 * sigma * sigma;
        var scale = 1.0 / (Math.PI * twoSigmaSquared);
        var weightX = new double[GridCells];
        var weightY = new double[GridCells];
        var result = new double[Segments.Length][];

        for (var aim = 0; aim < Segments.Length; aim++)
        {
            var (aimX, aimY) = Dartboard.AimPoint(Segments[aim]);
            for (var i = 0; i < GridCells; i++)
            {
                var centre = CellCentre(i);
                weightX[i] = Math.Exp(-((centre - aimX) * (centre - aimX)) / twoSigmaSquared);
                weightY[i] = Math.Exp(-((centre - aimY) * (centre - aimY)) / twoSigmaSquared);
            }

            var row = new double[Segments.Length + 1];
            for (var j = 0; j < GridCells; j++)
            {
                for (var i = 0; i < GridCells; i++)
                {
                    var segment = grid[(j * GridCells) + i];
                    if (segment >= 0)
                    {
                        row[segment] += weightX[i] * weightY[j];
                    }
                }
            }

            var inside = 0.0;
            for (var outcome = 0; outcome < Segments.Length; outcome++)
            {
                row[outcome] *= scale;
                inside += row[outcome];
            }

            row[MissOutcome] = Math.Max(0.0, 1.0 - inside);
            result[aim] = row;
        }

        return result;
    }

    private static double CellCentre(int index) => index - (GridCells / 2.0) + 0.5;

    // Which segment (index into Segments) each cell of the board belongs to; -1 for cells off the board.
    private static short[] BuildGrid()
    {
        var cells = new short[GridCells * GridCells];
        for (var j = 0; j < GridCells; j++)
        {
            for (var i = 0; i < GridCells; i++)
            {
                var dart = Dartboard.SegmentAt(CellCentre(i), CellCentre(j));
                cells[(j * GridCells) + i] = dart == Dart.Miss ? (short)-1 : (short)SegmentIndex[dart];
            }
        }

        return cells;
    }

    private static Dart[] BuildSegments()
    {
        var segments = new List<Dart>();
        for (var number = 1; number <= 20; number++)
        {
            segments.Add(Dart.Single(number));
        }

        for (var number = 1; number <= 20; number++)
        {
            segments.Add(Dart.Double(number));
        }

        for (var number = 1; number <= 20; number++)
        {
            segments.Add(Dart.Treble(number));
        }

        segments.Add(Dart.OuterBull);
        segments.Add(Dart.Bull);
        return [.. segments];
    }

    // The treble 20 first, so that it wins every tie.
    private static int[] AimOrder() =>
        [.. new[] { SegmentIndex[Dart.Treble(20)] }.Concat(Enumerable.Range(0, Segments.Length).Where(i => Segments[i] != Dart.Treble(20)))];
}
