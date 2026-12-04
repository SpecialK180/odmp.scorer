using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Statistics;

/// <summary>
/// Numbers the players of a match in one list: the players of the first side, then those of the second, and so on. The per-player
/// statistics are in this order.
/// </summary>
public static class PlayerIndex
{
    /// <summary>The number of players of all sides.</summary>
    public static int Count(IReadOnlyList<Side> sides)
    {
        ArgumentNullException.ThrowIfNull(sides);
        return sides.Sum(s => s.Players.Count);
    }

    /// <summary>The number of the first player of <paramref name="side"/> in the list.</summary>
    public static int FirstOf(IReadOnlyList<Side> sides, int side)
    {
        ArgumentNullException.ThrowIfNull(sides);
        return sides.Take(side).Sum(s => s.Players.Count);
    }

    /// <summary>The number of the player who threw <paramref name="visit"/>, or <c>null</c> if the visit records no (known) player.</summary>
    public static int? Of(IReadOnlyList<Side> sides, Visit visit)
    {
        ArgumentNullException.ThrowIfNull(sides);
        ArgumentNullException.ThrowIfNull(visit);
        if (visit.Player is null || visit.SideIndex < 0 || visit.SideIndex >= sides.Count)
        {
            return null;
        }

        var players = sides[visit.SideIndex].Players;
        for (var i = 0; i < players.Count; i++)
        {
            if (players[i].Equals(visit.Player))
            {
                return FirstOf(sides, visit.SideIndex) + i;
            }
        }

        return null;
    }
}
