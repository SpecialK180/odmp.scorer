using System.Text.Json.Nodes;

namespace OdmpScore.Odmp.Tests;

public class CapabilitiesDtoTests
{
    // The capabilities document of protocol section 11.
    private const string Example = """
        {
          "protocol": ["odmp/1"],
          "message_types": ["match.updated", "match.completed", "match.corrected", "match.deleted"],
          "detail_levels": ["result", "visits", "throws"],
          "sides": { "min": 2, "max": 3 },
          "players_per_side": { "min": 1, "max": 2 },
          "rules": {
            "start_scores": [301, 501], "in": ["straight", "double", "master"],
            "out": ["straight", "double", "master"], "bull": ["25_50", "50_50"],
            "sets": true, "max_legs": true, "max_rounds": true, "handicap": false
          },
          "limits": { "max_message_bytes": 1048576, "max_age_days": 365 },
          "resources": ["players", "fixtures"]
        }
        """;

    [Fact]
    public void The_example_of_the_protocol_reads_and_writes_back_unchanged()
    {
        var read = OdmpJson.Read<CapabilitiesDto>(Example);

        Assert.True(read.IsSuccess, $"Error: {read.Error}");
        var caps = read.Value;
        Assert.Equal<string>(["odmp/1"], caps.Protocol);
        Assert.Equal<string>(["match.updated", "match.completed", "match.corrected", "match.deleted"], caps.MessageTypes);
        Assert.Equal<string>(["result", "visits", "throws"], caps.DetailLevels);
        Assert.Equal(2, caps.Sides.Min);
        Assert.Equal(3, caps.Sides.Max);
        Assert.Equal(1, caps.PlayersPerSide.Min);
        Assert.Equal(2, caps.PlayersPerSide.Max);
        Assert.Equal<int>([301, 501], caps.Rules.StartScores!);
        Assert.False(caps.Rules.Handicap);
        Assert.True(caps.Rules.Sets);
        Assert.Equal(1048576, caps.Limits.MaxMessageBytes);
        Assert.Equal(365, caps.Limits.MaxAgeDays);
        Assert.Equal<string>(["players", "fixtures"], caps.Resources!);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Example), JsonNode.Parse(OdmpJson.Serialize(caps))));
    }

    [Fact]
    public void The_players_member_and_player_create_of_protocol_1_0_rc6_are_read()
    {
        var text = Example
            .Replace("\"match.deleted\"]", "\"match.deleted\", \"player.create\"]", StringComparison.Ordinal)
            .Replace("\"resources\"", "\"players\": { \"id_required\": true }, \"resources\"", StringComparison.Ordinal);

        var read = OdmpJson.Read<CapabilitiesDto>(text);

        Assert.True(read.IsSuccess, $"Error: {read.Error}");
        Assert.Contains(OdmpTypes.PlayerCreate, read.Value!.MessageTypes);
        Assert.True(read.Value.Players!.IdRequired);
        Assert.Null(OdmpJson.Read<CapabilitiesDto>(Example).Value!.Players);
    }

    [Fact]
    public void Start_scores_and_the_age_limit_can_be_null_meaning_no_restriction()
    {
        var text = Example.Replace("[301, 501]", "null", StringComparison.Ordinal).Replace("365", "null", StringComparison.Ordinal);

        var read = OdmpJson.Read<CapabilitiesDto>(text);

        Assert.True(read.IsSuccess, $"Error: {read.Error}");
        Assert.Null(read.Value.Rules.StartScores);
        Assert.Null(read.Value.Limits.MaxAgeDays);
        var written = JsonNode.Parse(OdmpJson.Serialize(read.Value))!;
        Assert.True(written["rules"]!.AsObject().ContainsKey("start_scores"));
        Assert.Null(written["rules"]!["start_scores"]);
        Assert.True(written["limits"]!.AsObject().ContainsKey("max_age_days"));
    }

    [Fact]
    public void The_minimum_of_a_range_is_optional_and_resources_may_be_missing()
    {
        var node = JsonNode.Parse(Example)!;
        node["sides"]!.AsObject().Remove("min");
        node.AsObject().Remove("resources");

        var read = OdmpJson.Read<CapabilitiesDto>(node.ToJsonString());

        Assert.True(read.IsSuccess, $"Error: {read.Error}");
        Assert.Null(read.Value.Sides.Min);
        Assert.Null(read.Value.Resources);
        var written = JsonNode.Parse(OdmpJson.Serialize(read.Value))!;
        Assert.False(written["sides"]!.AsObject().ContainsKey("min"));
        Assert.False(written.AsObject().ContainsKey("resources"));
    }

    [Fact]
    public void A_missing_required_member_is_refused()
    {
        foreach (var member in new[] { "protocol", "message_types", "detail_levels", "sides", "players_per_side", "rules", "limits" })
        {
            var node = JsonNode.Parse(Example)!;
            node.AsObject().Remove(member);

            Assert.False(OdmpJson.Read<CapabilitiesDto>(node.ToJsonString()).IsSuccess, member);
        }

        var noMax = JsonNode.Parse(Example)!;
        noMax["sides"]!.AsObject().Remove("max");
        Assert.False(OdmpJson.Read<CapabilitiesDto>(noMax.ToJsonString()).IsSuccess);
    }

    [Fact]
    public void Unknown_members_are_ignored()
    {
        var node = JsonNode.Parse(Example)!;
        node["future"] = 1;
        node["rules"]!["new_rule"] = true;

        Assert.True(OdmpJson.Read<CapabilitiesDto>(node.ToJsonString()).IsSuccess);
    }

    [Theory]
    [InlineData("6f1d2c9a-3b7e-4a4c-9e21-7d0b8f3a6c55")]
    [InlineData("6f1d2c9a-3b7e-5a4c-be21-7d0b8f3a6c55")]
    public void The_helpers_recognise_valid_match_ids(string id)
    {
        Assert.True(OdmpValidator.IsMatchId(id));
    }

    [Theory]
    [InlineData(1L, true)]
    [InlineData(9007199254740991L, true)]
    [InlineData(0L, false)]
    [InlineData(-4L, false)]
    [InlineData(9007199254740992L, false)]
    public void The_helpers_recognise_valid_revisions(long revision, bool expected)
    {
        Assert.Equal(expected, OdmpValidator.IsRevision(revision));
        Assert.False(OdmpValidator.IsMatchId(null));
        Assert.False(OdmpValidator.IsMatchId("match-12"));
        Assert.False(OdmpValidator.IsMatchId("6F1D2C9A-3B7E-4A4C-9E21-7D0B8F3A6C55"));
    }
}
