using OdmpScore.Core.Domain;

namespace OdmpScore.Core.Tests;

public class PlayerAndSideTests
{
    private static PlayerRef Player(string name)
    {
        var result = PlayerRef.Create(name);
        Assert.True(result.IsSuccess, $"'{name}' should be valid, error: {result.Error}");
        return result.Value;
    }

    [Fact]
    public void Name_is_kept_trimmed()
    {
        Assert.Equal("John Smith", Player("  John Smith ").Name);
    }

    [Theory]
    [InlineData("John Smith", " john  smith ")]
    [InlineData("John Smith", "JOHN SMITH")]
    [InlineData("John Smith", "John Smith")]
    [InlineData("José", "José")]
    [InlineData("Ärger", "ärger")]
    [InlineData("Straße", "STRASSE")]
    [InlineData("Σίσυφος", "ΣΊΣΥΦΟΣ")]
    public void Identity_ignores_normalisation_whitespace_and_case(string first, string second)
    {
        var a = Player(first);
        var b = Player(second);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Theory]
    [InlineData("John Smith", "John Smithson")]
    [InlineData("John Smith", "JohnSmith")]
    [InlineData("Max", "Moritz")]
    public void Different_names_are_different_players(string first, string second)
    {
        Assert.NotEqual(Player(first), Player(second));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("  ")]
    public void Empty_or_whitespace_only_names_are_rejected(string? name)
    {
        Assert.Equal("player.name_empty", PlayerRef.Create(name).Error?.Code);
    }

    [Theory]
    [InlineData("John\tSmith")]
    [InlineData("John\nSmith")]
    [InlineData("Max\u0000Smith")]
    [InlineData("Max\u001FSmith")]
    [InlineData("Max\u007FSmith")]
    [InlineData("\tMax")]
    public void Control_characters_are_rejected(string name)
    {
        Assert.Equal("player.name_control_character", PlayerRef.Create(name).Error?.Code);
    }

    [Fact]
    public void Unpaired_surrogates_are_rejected()
    {
        // Built at run time: xUnit would replace lone surrogates in theory data by U+FFFD.
        string[] lone =
        [
            "Max" + '\uD800' + "Smith",
            "Max" + '\uDC00' + "Smith",
            "Max" + '\uD800',
            "Max" + '\uDC00' + '\uD800',
        ];

        foreach (var name in lone)
        {
            Assert.Equal("player.name_invalid_unicode", PlayerRef.Create(name).Error?.Code);
        }
    }

    [Fact]
    public void Length_counts_code_points_not_utf16_units()
    {
        var eighty = string.Concat(Enumerable.Repeat("\U0001F3AF", 80));
        var eightyOne = eighty + "\U0001F3AF";

        Assert.Equal(160, eighty.Length);
        Assert.True(PlayerRef.Create(eighty).IsSuccess);
        Assert.Equal("player.name_too_long", PlayerRef.Create(eightyOne).Error?.Code);
        Assert.True(PlayerRef.Create(new string('a', 80)).IsSuccess);
        Assert.Equal("player.name_too_long", PlayerRef.Create(new string('a', 81)).Error?.Code);
    }

    [Fact]
    public void PlayerRef_with_external_id_is_identified_by_the_id()
    {
        var max = PlayerRef.Create("Max", "p1").Value!;

        Assert.Equal("p1", max.ExternalId);
        Assert.Equal(max, PlayerRef.Create("Maximilian", "p1").Value);
        Assert.Equal(max.GetHashCode(), PlayerRef.Create("Maximilian", "p1").Value!.GetHashCode());
        Assert.NotEqual(max, PlayerRef.Create("Max", "p2").Value);
        Assert.NotEqual(max, PlayerRef.Create("Max").Value);
    }

    [Fact]
    public void PlayerRef_without_id_is_still_identified_by_folded_name()
    {
        Assert.Equal(Player("John Smith"), Player(" john  smith "));
        Assert.Null(Player("John Smith").ExternalId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\tb")]
    [InlineData("a\u007Fb")]
    public void Invalid_external_id_is_dropped_but_the_player_is_created(string id)
    {
        var result = PlayerRef.Create("Max", id);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.ExternalId);
    }

    [Fact]
    public void External_id_length_is_limited_to_80_characters()
    {
        Assert.Null(PlayerRef.Create("Max", new string('a', 81)).Value!.ExternalId);
        Assert.Equal(new string('a', 80), PlayerRef.Create("Max", new string('a', 80)).Value!.ExternalId);
        Assert.Equal(80, PlayerRef.MaxExternalIdLength);

        var eightyRunes = string.Concat(Enumerable.Repeat("\U0001F3AF", 80));
        Assert.Equal(eightyRunes, PlayerRef.Create("Max", eightyRunes).Value!.ExternalId);
        Assert.Null(PlayerRef.Create("Max", eightyRunes + "\U0001F3AF").Value!.ExternalId);
    }

    [Fact]
    public void An_external_id_with_an_unpaired_surrogate_is_dropped()
    {
        // Built at run time: xUnit would replace lone surrogates in theory data by U+FFFD.
        Assert.False(PlayerRef.IsValidExternalId("a" + '\uD800'));
        Assert.False(PlayerRef.IsValidExternalId("a" + '\uDC00' + "b"));
        Assert.Null(PlayerRef.Create("Max", "a" + '\uD800').Value!.ExternalId);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("p1", true)]
    public void IsValidExternalId_checks_the_id(string? id, bool expected)
    {
        Assert.Equal(expected, PlayerRef.IsValidExternalId(id));
    }

    [Fact]
    public void Player_name_is_still_checked_before_the_id()
    {
        Assert.Equal("player.name_empty", PlayerRef.Create("  ", "p1").Error?.Code);
    }

    [Fact]
    public void Team_with_the_same_external_id_fails_with_side_team_same_player()
    {
        Assert.Equal("side.team_same_player", Side.Team("Max", "Moritz", null, "p1", "p1").Error?.Code);
        Assert.True(Side.Team("Max", "Max", null, "p1", "p2").IsSuccess);
        Assert.Equal("side.team_same_player", Side.Team("Max", "max", null, null, null).Error?.Code);
    }

    [Fact]
    public void Human_and_Team_carry_the_ids_to_their_players()
    {
        var human = Side.Human("Max", externalId: "p1").Value!;
        Assert.Equal("p1", human.Players[0].ExternalId);

        var team = Side.Team("Max", "Moritz", firstExternalId: "p1", secondExternalId: "p2").Value!;
        Assert.Equal("p1", team.Players[0].ExternalId);
        Assert.Equal("p2", team.Players[1].ExternalId);

        Assert.Null(Side.Human("Max").Value!.Players[0].ExternalId);
        Assert.Null(Side.Computer(3).Value!.Players[0].ExternalId);
    }

    [Fact]
    public void A_human_side_has_no_computer_level_and_no_handicap()
    {
        var result = Side.Human("Jane Doe");

        Assert.True(result.IsSuccess);
        Assert.Equal("Jane Doe", result.Value.Name);
        Assert.Null(result.Value.ComputerLevel);
        Assert.Null(result.Value.StartScore);
        Assert.False(result.Value.IsComputer);
    }

    [Fact]
    public void A_human_side_with_an_invalid_name_is_rejected()
    {
        Assert.Equal("player.name_empty", Side.Human("  ").Error?.Code);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(12)]
    public void A_computer_side_is_named_com_level_n(int level)
    {
        var result = Side.Computer(level);

        Assert.True(result.IsSuccess);
        Assert.Equal($"COM Level {level}", result.Value.Name);
        Assert.Equal(level, result.Value.ComputerLevel);
        Assert.True(result.Value.IsComputer);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void Computer_levels_outside_1_to_12_are_rejected(int level)
    {
        Assert.Equal("side.computer_level", Side.Computer(level).Error?.Code);
    }

    [Fact]
    public void A_side_can_carry_a_handicap_start_score()
    {
        Assert.Equal(401, Side.Human("John Smith", startScore: 401).Value?.StartScore);
        Assert.Equal(301, Side.Computer(3, startScore: 301).Value?.StartScore);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10000)]
    public void Handicap_start_scores_outside_2_to_9999_are_rejected(int startScore)
    {
        Assert.Equal("side.start_score", Side.Human("John Smith", startScore: startScore).Error?.Code);
    }
}
