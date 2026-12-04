using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OdmpScore.Odmp.Tests;

public partial class GoldenExamplesTests
{
    // Members the DTOs do not know and therefore drop on purpose (protocol section 5: unknown members are ignored).
    private static readonly string[] IgnoredPaths = ["payload.game.next_starter"];

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,6})?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex TimestampPattern();

    public static IEnumerable<object[]> Examples() => ExampleFiles.ValidAndAccepted();

    // Rewrites every timestamp in the canonical form of the writer (Z for an offset of zero), drops the
    // test-vector bookkeeping members (_expect) and the members that are ignored on purpose.
    private static JsonNode? Canonical(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (name, value) in obj)
                {
                    var childPath = path.Length == 0 ? name : path + "." + name;
                    if ((path.Length == 0 && name.StartsWith('_')) || IgnoredPaths.Contains(childPath, StringComparer.Ordinal))
                    {
                        continue;
                    }

                    copy[name] = Canonical(value, childPath);
                }

                return copy;
            case JsonArray array:
                return new JsonArray(array.Select(item => Canonical(item, path)).ToArray());
            case JsonValue value when value.TryGetValue<string>(out var text) && TimestampPattern().IsMatch(text):
                var time = JsonSerializer.Deserialize<DateTimeOffset>(value.ToJsonString(), OdmpJson.Options);
                return JsonNode.Parse(JsonSerializer.Serialize(time, OdmpJson.Options));
            default:
                return node?.DeepClone();
        }
    }

    private static string RoundTrip(string json)
    {
        var type = JsonNode.Parse(json)!["type"]!.GetValue<string>();
        if (type == "match.deleted")
        {
            var deletion = OdmpJson.Read<Envelope<DeletionDto>>(json);
            Assert.True(deletion.IsSuccess, $"Error: {deletion.Error}");
            return OdmpJson.Serialize(deletion.Value);
        }

        var match = OdmpJson.Read<Envelope<MatchDto>>(json);
        Assert.True(match.IsSuccess, $"Error: {match.Error}");
        return OdmpJson.Serialize(match.Value);
    }

    [ExampleFact]
    public void The_test_vectors_are_there()
    {
        Assert.True(ExampleFiles.Valid().Count() >= 20);
        Assert.True(ExampleFiles.Accepted().Count() >= 10);
    }

    [ExampleTheory]
    [MemberData(nameof(Examples))]
    public void A_test_vector_survives_reading_and_writing_unchanged(string file)
    {
        var original = ExampleFiles.Read(file);

        var written = RoundTrip(original);

        var expected = Canonical(JsonNode.Parse(original), string.Empty);
        var actual = Canonical(JsonNode.Parse(written), string.Empty);
        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            $"{file}\nexpected: {expected?.ToJsonString()}\nwritten:  {actual?.ToJsonString()}");
    }

    [ExampleTheory]
    [MemberData(nameof(Examples))]
    public void A_written_test_vector_reads_back_and_writes_the_same_text(string file)
    {
        var once = RoundTrip(ExampleFiles.Read(file));

        var twice = RoundTrip(once);

        Assert.Equal(once, twice);
    }

    // The vectors the format reader itself must refuse (the others are for the validator and the receiver rules).
    [ExampleTheory]
    [InlineData("invalid/missing-client.json")]
    [InlineData("invalid/ranked-not-boolean.json")]
    [InlineData("invalid/revision-as-float.json")]
    [InlineData("invalid/sent-at-without-zone.json")]
    public void A_vector_with_a_format_fault_is_refused_by_the_reader(string file)
    {
        var result = OdmpJson.Read<Envelope<MatchDto>>(ExampleFiles.Read(file));

        Assert.False(result.IsSuccess, $"{file} should be rejected");
        Assert.Equal("json.invalid", result.Error.Code);
    }

    // Vectors that are well formed as JSON and DTOs; whether they are valid is for the validator.
    [ExampleTheory]
    [InlineData("invalid/revision-zero.json")]
    [InlineData("invalid/revision-above-2-53.json")]
    [InlineData("invalid/bad-match-id.json")]
    [InlineData("invalid/unknown-type.json")]
    [InlineData("invalid/unknown-in-rule.json")]
    [InlineData("invalid/unknown-detail-level.json")]
    [InlineData("invalid/protocol-version.json")]
    [InlineData("invalid/winner-in-draw.json")]
    public void A_vector_with_a_content_fault_is_still_read_so_that_the_validator_can_judge_it(string file)
    {
        var result = OdmpJson.Read<Envelope<MatchDto>>(ExampleFiles.Read(file));

        Assert.True(result.IsSuccess, $"{file}: {result.Error}");
    }
}
