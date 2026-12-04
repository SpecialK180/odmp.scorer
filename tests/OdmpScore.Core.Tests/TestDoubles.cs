using OdmpScore.Core.Com;
using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class FakeClock : IClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1));

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Hands out predictable ids: 00000000-0000-4000-8000-000000000001, …002, …</summary>
internal sealed class SequenceIds : IIdGenerator
{
    private int _next;

    public Guid NewId()
    {
        _next++;
        return new Guid($"00000000-0000-4000-8000-{_next:D12}");
    }
}

/// <summary>A random source that replays the values a test scripts; fails if the code asks for more than scripted.</summary>
internal sealed class ScriptedRandom : IRandom
{
    private readonly Queue<double> _doubles;
    private readonly Queue<int> _ints;

    public ScriptedRandom(double[] doubles, int[]? ints = null)
    {
        _doubles = new Queue<double>(doubles);
        _ints = new Queue<int>(ints ?? []);
    }

    public bool IsExhausted => _doubles.Count == 0 && _ints.Count == 0;

    public double NextDouble() =>
        _doubles.TryDequeue(out var value) ? value : throw new InvalidOperationException("The script has no more doubles.");

    public int NextInt(int maxExclusive)
    {
        var value = _ints.TryDequeue(out var scripted) ? scripted : throw new InvalidOperationException("The script has no more ints.");
        Assert.InRange(value, 0, maxExclusive - 1);
        return value;
    }
}

/// <summary>An aim planner the test scripts: the target for a remaining score, the treble 20 for every other.</summary>
internal sealed class ScriptedAim : IAimPlanner
{
    private readonly Dictionary<int, Dart> _byRemaining;

    public ScriptedAim(params (int Remaining, Dart Target)[] targets) =>
        _byRemaining = targets.ToDictionary(t => t.Remaining, t => t.Target);

    public Dart ChooseTarget(GameRules rules, int level, int remaining, int dartsLeft) =>
        _byRemaining.TryGetValue(remaining, out var target) ? target : Dart.Treble(20);
}

/// <summary>Random values for exact throws: every dart uses two, the first fixes the distance from the aim point, the second the direction.</summary>
internal static class Throws
{
    /// <summary>Every dart lands on its aim point.</summary>
    public static ScriptedRandom Perfect(int darts = 3) => new(new double[darts * 2]);

    /// <summary>The two values that make a dart land <paramref name="dx"/> and <paramref name="dy"/> millimetres from its aim point at the scatter <paramref name="sigmaMm"/>.</summary>
    public static double[] Offset(double dx, double dy, double sigmaMm)
    {
        var distance = Math.Sqrt((dx * dx) + (dy * dy)) / sigmaMm;
        var direction = Math.Atan2(dy, dx) / (2.0 * Math.PI);
        return [1.0 - Math.Exp(-distance * distance / 2.0), direction < 0 ? direction + 1.0 : direction];
    }
}
