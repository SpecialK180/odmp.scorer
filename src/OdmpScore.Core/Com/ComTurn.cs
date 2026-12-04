using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Com;

/// <summary>The result of a finished visit of the computer opponent.</summary>
/// <param name="Score">The visit total: 0 for a bust; for a checkout the remaining score at the start of the visit.</param>
/// <param name="IsBust">The visit went below zero, left 1 or reached 0 without finishing the way the out rule needs.</param>
/// <param name="IsCheckout">The visit finished the leg.</param>
/// <param name="DartsThrown">3, except for the checkout: the number of the finishing dart (also 3 for a bust).</param>
/// <param name="Darts">The darts actually thrown (fewer than 3 after a bust or a checkout).</param>
public sealed record ComTurnResult(int Score, bool IsBust, bool IsCheckout, int DartsThrown, IReadOnlyList<Dart> Darts);

/// <summary>
/// One visit of the computer opponent, dart by dart, so that a UI can show each dart after its own pause.
/// For every dart it picks a target (<see cref="IAimPlanner"/>), throws it with <see cref="DartThrower"/> at the scatter of its
/// level, and applies the rules: darts score nothing before the <c>in</c> rule is met; a
/// visit that goes below 0, leaves 1 (unless the out is straight) or reaches 0 without a dart the out rule accepts
/// is a bust and ends at once; a finishing dart ends the leg. No timer and no I/O: the caller drives it.
/// </summary>
public sealed class ComTurn
{
    private readonly GameRules _rules;
    private readonly IAimPlanner _planner;
    private readonly int _level;
    private readonly int _remainingAtStart;
    private readonly double _sigma;
    private readonly List<Dart> _darts = [];
    private int _current;
    private bool _isIn;

    /// <param name="rules">The rules of the match (in, out, bull).</param>
    /// <param name="planner">Chooses the target of every dart.</param>
    /// <param name="level">1–12 (the scatter of the throws, <see cref="ComLevels.SigmaMm"/>).</param>
    /// <param name="remaining">The remaining score of the side before the visit.</param>
    /// <param name="isIn">Whether the side already scores (always with a straight in; otherwise once it has scored in the leg).</param>
    /// <param name="sigmaMm">The scatter of the throws in millimetres; by default that of the level (another one serves calibration and tests).</param>
    public ComTurn(GameRules rules, IAimPlanner planner, int level, int remaining, bool isIn, double? sigmaMm = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentOutOfRangeException.ThrowIfLessThan(level, ComLevels.MinLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, ComLevels.MaxLevel);
        ArgumentOutOfRangeException.ThrowIfLessThan(remaining, 1);

        _rules = rules;
        _planner = planner;
        _level = level;
        _remainingAtStart = remaining;
        _current = remaining;
        _isIn = isIn || rules.In == InRule.Straight;
        _sigma = sigmaMm ?? ComLevels.SigmaMm(level);
    }

    /// <summary>The darts thrown so far.</summary>
    public IReadOnlyList<Dart> Darts => _darts;

    public bool IsComplete => Result is not null;

    /// <summary>The result once the visit is over, otherwise <c>null</c>.</summary>
    public ComTurnResult? Result { get; private set; }

    /// <summary>Throws the next dart of the visit and returns it. The visit may be over afterwards (see <see cref="Result"/>).</summary>
    public Dart ThrowNextDart(IRandom random)
    {
        if (IsComplete)
        {
            throw new InvalidOperationException("The visit is over.");
        }

        var target = _isIn ? _planner.ChooseTarget(_rules, _level, _current, 3 - _darts.Count) : InTarget();
        var dart = DartThrower.Throw(target, _sigma, random);
        _darts.Add(dart);

        var value = 0;
        if (!_isIn && MeetsIn(dart))
        {
            _isIn = true;
        }

        if (_isIn)
        {
            value = dart.Value(_rules.Bull);
        }

        var left = _current - value;
        if (left == 0 && MeetsOut(dart))
        {
            Result = new ComTurnResult(_remainingAtStart, false, true, _darts.Count, _darts.ToArray());
        }
        else if (left <= 0 || (left == 1 && _rules.Out != OutRule.Straight))
        {
            Result = new ComTurnResult(0, true, false, 3, _darts.ToArray());
        }
        else
        {
            _current = left;
            if (_darts.Count == 3)
            {
                Result = new ComTurnResult(_remainingAtStart - _current, false, false, 3, _darts.ToArray());
            }
        }

        return dart;
    }

    // ASSUMPTION (no question number): before the in rule is met the opponent aims at D20 (double in) or T20 (master in).
    private Dart InTarget() => _rules.In == InRule.Double ? Dart.Double(20) : Dart.Treble(20);

    private bool MeetsIn(Dart dart) => _rules.In switch
    {
        InRule.Double => dart.IsDouble(_rules.Bull),
        InRule.Master => dart.IsDouble(_rules.Bull) || dart.IsTreble,
        _ => true,
    };

    private bool MeetsOut(Dart dart) => OutCheck.Accepts(_rules.Out, _rules.Bull, dart);
}
