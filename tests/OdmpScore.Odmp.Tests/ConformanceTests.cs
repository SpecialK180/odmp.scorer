using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace OdmpScore.Odmp.Tests;

/// <summary>
/// The conformance runner (protocol section 15): every test vector of the ODMP <c>examples</c> folder gets the
/// answer it expects: <c>valid/</c> and <c>accepted/</c> are accepted (<c>ack</c>), <c>invalid/</c> is refused with the
/// code of its <c>_expect</c> member. Without the vectors the run ends with a note instead of failing.
/// </summary>
public class ConformanceTests(ITestOutputHelper output)
{
    // The answer a receiver gives, as far as reading and checking a message goes: null is an ack.
    private static string? Answer(string json)
    {
        var type = JsonNode.Parse(json)!["type"]!.GetValue<string>();
        if (type == OdmpTypes.MatchDeleted)
        {
            var deletion = OdmpJson.Read<Envelope<DeletionDto>>(json);
            return deletion.IsSuccess ? OdmpValidator.Validate(deletion.Value).First?.Code : OdmpErrorCodes.InvalidMessage;
        }

        if (type == OdmpTypes.PlayerCreate)
        {
            var create = OdmpJson.Read<Envelope<PlayerCreateDto>>(json);
            return create.IsSuccess ? OdmpValidator.Validate(create.Value).First?.Code : OdmpErrorCodes.InvalidMessage;
        }

        var match = OdmpJson.Read<Envelope<MatchDto>>(json);
        return match.IsSuccess ? OdmpValidator.Validate(match.Value).First?.Code : OdmpErrorCodes.InvalidMessage;
    }

    private static IEnumerable<string> Files(string folder) =>
        Directory.GetFiles(Path.Combine(ExampleFiles.Root, folder), "*.json").Order(StringComparer.Ordinal);

    [ExampleFact]
    public void Every_test_vector_gets_the_answer_it_expects()
    {
        if (!ExampleFiles.Exists)
        {
            output.WriteLine("Note: the ODMP examples were not found, the conformance check is skipped.");
            return;
        }

        var wrong = new List<string>();
        var checkedVectors = 0;

        foreach (var folder in new[] { "valid", "accepted" })
        {
            foreach (var file in Files(folder))
            {
                checkedVectors++;
                var code = Answer(File.ReadAllText(file));
                if (code is not null)
                {
                    wrong.Add($"{folder}/{Path.GetFileName(file)}: expected ack, got {code}");
                }
            }
        }

        foreach (var file in Files("invalid"))
        {
            checkedVectors++;
            var text = File.ReadAllText(file);
            var expected = JsonNode.Parse(text)!["_expect"]!["code"]!.GetValue<string>();
            var code = Answer(text);
            if (code != expected)
            {
                wrong.Add($"invalid/{Path.GetFileName(file)}: expected {expected}, got {code ?? "ack"}");
            }
        }

        output.WriteLine($"{checkedVectors} test vectors checked.");
        Assert.True(checkedVectors >= 80, $"nur {checkedVectors} Testvektoren gefunden");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [ExampleFact]
    public void Every_invalid_vector_names_the_code_it_expects()
    {
        if (!ExampleFiles.Exists)
        {
            output.WriteLine("Note: the ODMP examples were not found, the check is skipped.");
            return;
        }

        foreach (var file in Files("invalid"))
        {
            var expect = JsonNode.Parse(File.ReadAllText(file))!["_expect"]!;
            var code = expect["code"]?.GetValue<string>();
            Assert.False(string.IsNullOrEmpty(code), $"{Path.GetFileName(file)}: _expect.code fehlt");
        }
    }
}
