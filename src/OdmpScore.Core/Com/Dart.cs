using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Com;

/// <summary>The part of a number's field a dart lands in.</summary>
public enum Ring
{
    Single,
    Double,
    Treble,
}

/// <summary>
/// One dart on the board: a number 1–20 with a ring, the outer bull (<c>25</c>), the bull, or outside the board
/// (the default value). What a dart is worth depends on the bull rule of the match.
/// </summary>
public readonly record struct Dart
{
    private const int BullNumber = 25;

    private Dart(int number, Ring ring)
    {
        Number = number;
        Ring = ring;
    }

    /// <summary>0 outside the board, 1–20, or 25 for the bull area (outer bull and bull).</summary>
    public int Number { get; }

    public Ring Ring { get; }

    /// <summary>A dart that scores nothing (outside the board).</summary>
    public static Dart Miss => default;

    /// <summary>The outer bull: <c>25</c> in ODMP.</summary>
    public static Dart OuterBull => new(BullNumber, Ring.Single);

    public static Dart Bull => new(BullNumber, Ring.Double);

    /// <summary>Whether this is the bull or the outer bull.</summary>
    public bool IsBullArea => Number == BullNumber;

    public bool IsTreble => Number is >= 1 and <= 20 && Ring == Ring.Treble;

    /// <summary>The ODMP sector name: <c>S20</c>, <c>D20</c>, <c>T20</c>, <c>25</c>, <c>Bull</c> or <c>None</c>.</summary>
    public string Sector
    {
        get
        {
            if (Number == 0)
            {
                return "None";
            }

            if (IsBullArea)
            {
                return Ring == Ring.Double ? "Bull" : "25";
            }

            var prefix = Ring switch
            {
                Ring.Double => 'D',
                Ring.Treble => 'T',
                _ => 'S',
            };
            return $"{prefix}{Number}";
        }
    }

    private int Multiplier => Ring switch
    {
        Ring.Double => 2,
        Ring.Treble => 3,
        _ => 1,
    };

    public static Dart Single(int number) => new(CheckNumber(number), Ring.Single);

    public static Dart Double(int number) => new(CheckNumber(number), Ring.Double);

    public static Dart Treble(int number) => new(CheckNumber(number), Ring.Treble);

    /// <summary>The score of the dart: the number times the ring; <c>25_50</c>: outer bull 25, bull 50; <c>50_50</c>: both 50.</summary>
    public int Value(BullRule bull)
    {
        CheckBull(bull);
        if (Number == 0)
        {
            return 0;
        }

        if (IsBullArea)
        {
            return Ring == Ring.Double || bull == BullRule.FiftyFifty ? 50 : 25;
        }

        return Number * Multiplier;
    }

    /// <summary>A dart that can finish a leg with a double out: D1–D20, the bull, and under <c>50_50</c> the outer bull.</summary>
    public bool IsDouble(BullRule bull)
    {
        CheckBull(bull);
        if (Number == 0)
        {
            return false;
        }

        return Ring == Ring.Double || (IsBullArea && bull == BullRule.FiftyFifty);
    }

    private static int CheckNumber(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, 20);
        return number;
    }

    private static void CheckBull(BullRule bull)
    {
        if (!Enum.IsDefined(bull))
        {
            throw new ArgumentOutOfRangeException(nameof(bull));
        }
    }
}
