using OdmpScore.Core.Domain;
using OdmpScore.Core.Statistics;

namespace OdmpScore.Core.Tests;

/// <summary>The figures of a player over several finished matches.</summary>
public sealed class PlayerCareerCalculatorTests
{
    private readonly FakeClock _clock = new();
    private readonly SequenceIds _ids = new();

    private MatchSnapshot Quick(string first, string second, int start = 101, int gapDays = 1)
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: start).Value!,
            [Side.Human(first).Value!, Side.Human(second).Value!],
            true,
            _clock,
            _ids).Value!;
        session.Start(0);
        if (start == 501)
        {
            session.EnterScore(180);
            session.EnterScore(0);
            session.EnterScore(180);
            session.EnterScore(0);
            session.CheckoutRemaining(3);
        }
        else
        {
            session.EnterScore(60);
            session.EnterScore(45);
            session.CheckoutRemaining(2);
        }

        var snapshot = session.Snapshot;
        _clock.Advance(TimeSpan.FromDays(gapDays));
        return snapshot;
    }

    private static PlayerCareer Find(IReadOnlyList<PlayerCareer> all, string name) => all.Single(c => c.Name == name);

    [Fact]
    public void A_won_match_counts_for_both_players_with_their_visits()
    {
        var all = PlayerCareerCalculator.Compute([Quick("Erika", "Max")]);

        var erika = Find(all, "Erika");
        Assert.Equal((1, 1, 0, 0), (erika.Matches, erika.Wins, erika.Draws, erika.Losses));
        Assert.Equal((1, 1), (erika.LegsWon, erika.LegsPlayed));
        Assert.Equal(5, erika.Darts);
        Assert.Equal(101 * 3.0 / 5, erika.ThreeDartAverage);
        Assert.Equal(60, erika.HighVisit);
        Assert.Equal(1, erika.Checkouts);
        Assert.Equal(41, erika.HighFinish);
        var max = Find(all, "Max");
        Assert.Equal((1, 0, 1), (max.Matches, max.Wins, max.Losses));
        Assert.Equal((0, 1), (max.LegsWon, max.LegsPlayed));
        Assert.Equal(45.0, max.ThreeDartAverage);
        Assert.Equal(0, max.Checkouts);
        Assert.Null(max.HighFinish);
    }

    [Fact]
    public void Tons_high_finish_and_best_leg_are_counted_for_a_501_match()
    {
        var erika = Find(PlayerCareerCalculator.Compute([Quick("Erika", "Max", 501)]), "Erika");

        Assert.Equal((3, 3, 2), (erika.Tons, erika.Tons140, erika.Tons180));
        Assert.Equal(180, erika.HighVisit);
        Assert.Equal(141, erika.HighFinish);
        Assert.Equal(9, erika.BestLegDarts);
        Assert.Equal(501 * 3.0 / 9, erika.First9Average);
    }

    [Fact]
    public void A_best_leg_is_only_taken_from_501_legs()
    {
        Assert.Null(Find(PlayerCareerCalculator.Compute([Quick("Erika", "Max", 101)]), "Erika").BestLegDarts);
    }

    [Fact]
    public void The_same_player_in_several_matches_is_one_entry_named_as_in_the_latest_match()
    {
        var all = PlayerCareerCalculator.Compute([Quick("Jane Doe", "Max"), Quick("jane  DOE", "Max")]);

        Assert.Equal(2, all.Count);
        var erika = Find(all, "jane  DOE".Trim());
        Assert.Equal(2, erika.Matches);
        Assert.Equal(10, erika.Darts);
        Assert.Equal(2, erika.Checkouts);
    }

    [Fact]
    public void A_player_with_and_without_an_id_is_still_one_player()
    {
        MatchSnapshot Match(string name, string? id)
        {
            var session = MatchSession.Create(
                GameRules.FromFirstTo(1, startScore: 101).Value!,
                [Side.Human(name, externalId: id).Value!, Side.Human("Max").Value!],
                true,
                _clock,
                _ids).Value!;
            session.Start(0);
            session.EnterScore(60);
            session.EnterScore(45);
            session.CheckoutRemaining(2);
            return session.Snapshot;
        }

        var all = PlayerCareerCalculator.Compute([Match("Erika", "p-1"), Match("erika", null), Match("Erika", "p-2")]);

        var erika = Assert.Single(all, c => c.Name.Equals("erika", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, erika.Matches);
    }

    [Fact]
    public void Computer_sides_and_unfinished_matches_are_left_out()
    {
        var withComputer = Quick("Erika", "Max") with { Sides = [Side.Human("Erika").Value!, Side.Computer(5).Value!] };
        var running = MatchSession.Create(GameRules.FromFirstTo(1, startScore: 101).Value!, [Side.Human("Anna").Value!, Side.Human("Bert").Value!], true, _clock, _ids).Value!;
        running.Start(0);
        running.EnterScore(60);

        var all = PlayerCareerCalculator.Compute([withComputer, running.Snapshot]);

        Assert.Equal(["Erika"], all.Select(c => c.Name).ToArray());
        Assert.Equal(1, all[0].Matches);
    }

    [Fact]
    public void The_player_with_the_most_matches_comes_first()
    {
        var all = PlayerCareerCalculator.Compute([Quick("Zora", "Max"), Quick("Anna", "Max")]);

        Assert.Equal("Max", all[0].Name);
        Assert.Equal(["Anna", "Zora"], all.Skip(1).Select(c => c.Name).ToArray());
    }

    [Fact]
    public void No_matches_give_no_players()
    {
        Assert.Empty(PlayerCareerCalculator.Compute([]));
    }

    [Fact]
    public void Keep_and_break_follow_who_threw_first()
    {
        var all = PlayerCareerCalculator.Compute([Quick("Erika", "Max")]);

        var erika = Find(all, "Erika");
        Assert.Equal((1, 1, 0, 0), (erika.KeepLegs, erika.KeepWon, erika.BreakLegs, erika.BreakWon));
        Assert.Equal(100.0, erika.KeepPercent);
        Assert.Null(erika.BreakPercent);
        var max = Find(all, "Max");
        Assert.Equal((0, 0, 1, 0), (max.KeepLegs, max.KeepWon, max.BreakLegs, max.BreakWon));
        Assert.Equal(0.0, max.BreakPercent);
    }

    [Fact]
    public void Worst_leg_and_darts_per_won_leg_come_from_won_501_legs()
    {
        var erika = Find(PlayerCareerCalculator.Compute([Quick("Erika", "Max", 501), Quick("Erika", "Max", 501)]), "Erika");

        Assert.Equal(9, erika.WorstLegDarts);
        Assert.Equal(9.0, erika.DartsPerWonLeg);
        Assert.Null(Find(PlayerCareerCalculator.Compute([Quick("Erika", "Max", 101)]), "Erika").DartsPerWonLeg);
    }

    [Theory]
    [InlineData(null, "Erika", true)]
    [InlineData("", "Erika", true)]
    [InlineData("erika", "Erika", true)]
    [InlineData("Max, Erika", "Erika", true)]
    [InlineData("Er*", "Erika", true)]
    [InlineData("*ka", "Erika", true)]
    [InlineData("Eri", "Erika", false)]
    [InlineData("Max", "Erika", false)]
    [InlineData("A.B", "AxB", false)]
    public void A_name_pattern_is_a_name_a_comma_list_or_a_wildcard(string? pattern, string name, bool expected) =>
        Assert.Equal(expected, PlayerStatsFilter.IsMatch(pattern, name));

    [Fact]
    public void The_opponent_filter_keeps_only_matches_against_that_opponent()
    {
        var matches = new[] { Quick("Erika", "Max"), Quick("Erika", "Moritz"), Quick("Erika", "Moritz") };

        var all = PlayerCareerCalculator.Compute(matches, new PlayerStatsFilter(Opponent: "Moritz"), PlayerGrouping.None);

        Assert.Equal(2, Find(all, "Erika").Matches);
        Assert.Equal(["Erika"], all.Select(c => c.Name));
    }

    [Fact]
    public void The_player_filter_limits_the_rows()
    {
        var all = PlayerCareerCalculator.Compute([Quick("Erika", "Max")], new PlayerStatsFilter(Player: "Max"), PlayerGrouping.None);

        Assert.Equal("Max", Assert.Single(all).Name);
    }

    [Fact]
    public void The_date_range_is_inclusive_and_the_start_score_exact()
    {
        var first = Quick("Erika", "Max");
        var second = Quick("Erika", "Max", 501);
        var firstDay = PlayerCareerCalculator.Compute([first])[0].LastPlayed;
        var day = DateOnly.FromDateTime(firstDay.DateTime);

        Assert.Equal(1, Find(PlayerCareerCalculator.Compute([first, second], new PlayerStatsFilter(To: day), PlayerGrouping.None), "Erika").Matches);
        Assert.Equal(1, Find(PlayerCareerCalculator.Compute([first, second], new PlayerStatsFilter(From: day.AddDays(1)), PlayerGrouping.None), "Erika").Matches);
        Assert.Equal(1, Find(PlayerCareerCalculator.Compute([first, second], new PlayerStatsFilter(StartScore: 501), PlayerGrouping.None), "Erika").Matches);
        Assert.Empty(PlayerCareerCalculator.Compute([first, second], new PlayerStatsFilter(StartScore: 301), PlayerGrouping.None));
    }

    [Fact]
    public void Grouping_makes_one_row_per_player_and_period()
    {
        // 12 Nov 2026, then +1 day, then +40 days (December 2026), then +400 days (2028).
        var matches = new[] { Quick("Erika", "Max", gapDays: 1), Quick("Erika", "Max", gapDays: 40), Quick("Erika", "Max", gapDays: 400), Quick("Erika", "Max") };

        IReadOnlyList<PlayerCareer> Erika(PlayerGrouping grouping) =>
            [.. PlayerCareerCalculator.Compute(matches, PlayerStatsFilter.None, grouping).Where(c => c.Name == "Erika")];

        Assert.Equal(4, Assert.Single(Erika(PlayerGrouping.None)).Matches);
        Assert.Null(Erika(PlayerGrouping.None)[0].Period);
        Assert.Equal([new DateOnly(2026, 1, 1), new DateOnly(2028, 1, 1)], Erika(PlayerGrouping.Year).Select(c => c.Period));
        Assert.Equal([3, 1], Erika(PlayerGrouping.Year).Select(c => c.Matches));
        Assert.Equal(3, Erika(PlayerGrouping.Month).Count);
        Assert.Equal(4, Erika(PlayerGrouping.Day).Count);
        Assert.Equal(new DateOnly(2026, 11, 1), Erika(PlayerGrouping.Month).Select(c => c.Period).Min());
    }

    [Fact]
    public void The_matches_of_a_row_are_listed_newest_first_with_their_own_figures()
    {
        var matches = new[] { Quick("Erika", "Max"), Quick("Max", "Erika"), Quick("Erika", "Moritz") };
        var erika = Find(PlayerCareerCalculator.Compute(matches), "Erika");

        var list = PlayerCareerCalculator.MatchesOf(matches, PlayerStatsFilter.None, PlayerGrouping.None, erika.NameKey, null);

        Assert.Equal(3, list.Count);
        Assert.Equal(["Moritz", "Max", "Max"], list.Select(m => m.Opponents.Single()));
        Assert.Equal([PlayerMatchResult.Won, PlayerMatchResult.Lost, PlayerMatchResult.Won], list.Select(m => m.Result));
        Assert.Equal((1, 0), (list[0].OwnLegs, list[0].OpponentLegs.Single()));
        Assert.Equal((0, 1), (list[1].OwnLegs, list[1].OpponentLegs.Single()));
        Assert.All(list, m => Assert.Equal(1, m.Figures.Matches));
        Assert.Equal(erika.Matches, list.Sum(m => m.Figures.Matches));
    }

    [Fact]
    public void The_matches_of_a_grouped_row_are_those_of_its_period_and_the_filter()
    {
        var matches = new[] { Quick("Erika", "Max", gapDays: 40), Quick("Erika", "Max"), Quick("Erika", "Moritz") };
        var rows = PlayerCareerCalculator.Compute(matches, PlayerStatsFilter.None, PlayerGrouping.Month).Where(c => c.Name == "Erika").ToList();
        var november = rows.Single(c => c.Period == new DateOnly(2026, 11, 1));

        Assert.Equal(1, november.Matches);
        Assert.Single(PlayerCareerCalculator.MatchesOf(matches, PlayerStatsFilter.None, PlayerGrouping.Month, november.NameKey, november.Period));
        Assert.Equal(3, PlayerCareerCalculator.MatchesOf(matches, PlayerStatsFilter.None, PlayerGrouping.None, november.NameKey, null).Count);
        Assert.Single(PlayerCareerCalculator.MatchesOf(matches, new PlayerStatsFilter(Opponent: "Moritz"), PlayerGrouping.None, november.NameKey, null));
    }

    // A doubles match with recorded throwers is not needed here: the kind only looks at the sides.
    private MatchSnapshot Doubles()
    {
        var session = MatchSession.Create(
            GameRules.FromFirstTo(1, startScore: 101).Value!,
            [Side.Team("Erika", "Anna").Value!, Side.Team("Max", "Moritz").Value!],
            false,
            _clock,
            _ids).Value!;
        session.Start(0);
        session.EnterScore(60);
        session.EnterScore(45);
        session.CheckoutRemaining(2);
        return session.Snapshot;
    }

    [Fact]
    public void The_kind_filter_separates_singles_from_doubles()
    {
        var matches = new[] { Quick("Erika", "Max"), Doubles() };

        var all = PlayerCareerCalculator.Compute(matches);
        var singles = PlayerCareerCalculator.Compute(matches, new PlayerStatsFilter(Kind: PlayerMatchKind.Singles), PlayerGrouping.None);
        var doubles = PlayerCareerCalculator.Compute(matches, new PlayerStatsFilter(Kind: PlayerMatchKind.Doubles), PlayerGrouping.None);

        Assert.Equal(2, Find(all, "Erika").Matches);
        Assert.Equal(1, Find(singles, "Erika").Matches);
        Assert.DoesNotContain(singles, c => c.Name == "Anna");
        Assert.Equal(["Anna", "Erika", "Max", "Moritz"], doubles.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, Find(doubles, "Erika").Matches);
    }
}
