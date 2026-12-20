using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OdmpScore.Core;
using OdmpScore.Core.Csv;
using OdmpScore.Core.Domain;
using OdmpScore.Core.Input;
using OdmpScore.Odmp;
using OdmpScore.Storage;
using OdmpScore.Sync;
using OdmpScore.Wpf.Resources;

namespace OdmpScore.Wpf.ViewModels;

/// <summary>The texts of the match screen made from the state of the match and from what the domain refused.</summary>
internal static class MatchTexts
{
    internal static string DescribeParse(ScoreParseError error) => error.Code switch
    {
        ScoreParseErrorCode.Empty => Strings.Get("Hint.Empty"),
        ScoreParseErrorCode.InvalidSector => Strings.Format("Hint.InvalidSector", error.Fragment),
        ScoreParseErrorCode.TooManyTerms => Strings.Get("Hint.TooManyTerms"),
        ScoreParseErrorCode.TooHigh => Strings.Get("Hint.TooHigh"),
        _ => Strings.Format("Hint.InvalidSyntax", error.Fragment),
    };

    internal static string Describe(DomainError? error) => error?.Code switch
    {
        "entry.exceeds_remaining" => Strings.Get("Hint.ExceedsRemaining"),
        "entry.leaves_one" => Strings.Get("Hint.LeavesOne"),
        "entry.not_finishable" => Strings.Get("Hint.NotFinishable"),
        "entry.impossible_score" => Strings.Get("Hint.ImpossibleScore"),
        "entry.score_range" => Strings.Get("Hint.TooHigh"),
        "entry.round_limit_reached" => Strings.Get("Hint.RoundLimit"),
        "match.starter_locked" => Strings.Get("Hint.StarterLocked"),
        "match.throwers_pending" => Strings.Get("Hint.ThrowersPending"),
        "match.not_started" => Strings.Get("Hint.NotRunning"),
        "match.finished" => Strings.Get("Hint.NotRunning"),
        null => string.Empty,
        _ => error.Message,
    };
    // Looks at the leg that has just been won: "Game Shot 3 Darts - Name - 15 Darts" (finishing darts, side, darts of the side in the leg).
    internal static string LegShotText(MatchSnapshot snapshot)
    {
        var leg = snapshot.Legs.Last(l => l.EndedBy == LegEnd.Checkout);
        var side = leg.WinnerSide!.Value;
        var last = leg.Visits[^1];
        var total = leg.Visits.Where(v => v.SideIndex == side).Sum(v => v.DartsThrown);
        string Darts(int n) => Strings.Format(n == 1 ? "Decision.Dart" : "Decision.Darts", n);
        return Strings.Format("Decision.LegShot", Darts(last.DartsThrown), snapshot.Sides[side].Name, Darts(total));
    }

    // Under "On throw": which player of the team throws next; only when the match records the throwers and they are chosen.
    internal static string ThrowerText(MatchSnapshot snapshot, int side) =>
        snapshot.RecordThrowers && !snapshot.ThrowersPending && snapshot.SideToThrow == side && snapshot.Sides[side].IsTeam && snapshot.CurrentLeg?.ThrowerToThrow is { } thrower
            ? Strings.Format("Match.Thrower", thrower.Name)
            : string.Empty;

    // With three players the statistics are two small lines under the remaining score: "Avg: 45,2 · F9: 60,1" and "Best Leg 15 · High Out 120".
    internal static List<(string Line1, string Line2)> MiniLines(MatchSnapshot snapshot)
    {
        if (snapshot.Sides.Count != 3)
        {
            return [.. snapshot.Sides.Select(_ => (string.Empty, string.Empty))];
        }

        var panels = StatisticsCatalog.Build(snapshot.Legs, snapshot.Sides, MatchViewModel.MinimalStatisticKeys);
        // By key, as the panel orders its lines like the catalog, not like the keys.
        return [.. panels.Select(p =>
        {
            string Value(string key) => p.Lines.First(l => l.Key == key).Value;
            return (
                Strings.Format("Match.MiniLine1", Value("average"), Value("first_9")),
                Strings.Format("Match.MiniLine2", Value("best_leg"), Value("high_finish")));
        })];
    }
}
