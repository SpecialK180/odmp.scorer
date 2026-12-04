using System.Text.Json;

namespace OdmpScore.Core;

/// <summary>
/// Finds a member name that appears twice in one JSON object (I-JSON), in every object of the document, members the program does not
/// know included, without building a DOM; strict readers run this check first. (.NET 10's <c>AllowDuplicateProperties</c> would do it
/// while deserialising, with other error texts.)
/// </summary>
public static class JsonDuplicateMembers
{
    /// <summary>The first repeated member name, or <c>null</c> if there is none. Malformed JSON throws <see cref="JsonException"/>.</summary>
    public static string? Find(ReadOnlySpan<byte> utf8Json, int maxDepth = 64)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = maxDepth });
        var objects = new Stack<HashSet<string>>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    objects.Push(new HashSet<string>(StringComparer.Ordinal));
                    break;
                case JsonTokenType.EndObject:
                    objects.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    var name = reader.GetString()!;
                    if (!objects.Peek().Add(name))
                    {
                        return name;
                    }

                    break;
                default:
                    break;
            }
        }

        return null;
    }
}
