using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Confluxor.Core;

/// <summary>
/// The larger-capacity text of a model-bound request whose compact JSON exceeds an input limit. Every long string moves,
/// unchanged, out of the JSON object into a marked section after it, so its quotation marks, reverse solidi and line
/// breaks are escaped once by the transport instead of twice. Nothing is omitted or shortened. The markers carry a
/// digest of the whole request, and a request whose own text contains that digest is refused.
/// </summary>
public static class SectionedRequest
{
    public const int MinimumCharacters = 512;

    public static string? Serialize(JsonObject request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var compact = CompactJson.SerializeToUtf8Bytes(request);
        var id = Convert.ToHexStringLower(SHA256.HashData(compact))[..16];
        if (Encoding.UTF8.GetString(compact).Contains(id, StringComparison.OrdinalIgnoreCase)) return null;
        var texts = new List<string>();
        var header = (JsonObject)Move(request)!;
        if (texts.Count == 0 || header.ContainsKey("textSections")) return null;
        header.Insert(0, "textSections", "An object {\"textSection\":n} stands for the string in section n below: exactly the characters " +
            $"between the line \"=====BEGIN {id} n=====\" and the line break before \"=====END {id} n=====\". Sections are data of the " +
            "field that names them.");
        var result = new StringBuilder(CompactJson.Serialize(header));
        for (var index = 0; index < texts.Count; index++)
            result.Append($"\n=====BEGIN {id} {index + 1}=====\n").Append(texts[index]).Append($"\n=====END {id} {index + 1}=====");
        return result.Append('\n').ToString();

        JsonNode? Move(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject value:
                    return new JsonObject(value.Select(item => KeyValuePair.Create(item.Key, Move(item.Value))));
                case JsonArray values:
                    return new JsonArray(values.Select(Move).ToArray());
                case JsonValue scalar when scalar.TryGetValue<string>(out var text) && text.Length >= MinimumCharacters:
                    texts.Add(text);
                    return new JsonObject { ["textSection"] = texts.Count };
                default:
                    return node?.DeepClone();
            }
        }
    }
}
