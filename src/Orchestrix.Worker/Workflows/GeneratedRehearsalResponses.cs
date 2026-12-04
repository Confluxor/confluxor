using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrix.Worker.Workflows;

/// <summary>The configured offline transport handles a ticket describing one JSON string-property edit.
/// Uses only the task and its pinned readable files. Check policy and expected values are not inputs.</summary>
internal static class GeneratedRehearsalResponses
{
    internal static bool TryRespond(string prompt, out string response)
    {
        try { return Respond(prompt, out response); }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new JsonException("Invalid offline engineering request.");
        }
    }

    private static bool Respond(string prompt, out string response)
    {
        response = "";
        using var document = JsonDocument.Parse(prompt);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("stage", out var stage))
            return false;
        if (stage.ValueKind != JsonValueKind.String || stage.GetString() is not ("author-v1" or "review-v1") ||
            !root.TryGetProperty("policy", out var policy) || !root.TryGetProperty("task", out var task) ||
            !task.TryGetProperty("description", out var description) || description.GetString() is not { Length: > 0 and <= 2048 } ticket)
            throw new JsonException();
        using var instruction = JsonDocument.Parse(ticket);
        var directive = instruction.RootElement;
        if (directive.ValueKind != JsonValueKind.Object || directive.EnumerateObject().Count() != 3 ||
            !Text(directive, "path", out var path) || !Text(directive, "property", out var property) ||
            !Text(directive, "value", out var value)) throw new JsonException();
        var files = task.GetProperty("files").EnumerateArray().Where(f => f.GetProperty("path").GetString() == path).ToArray();
        if (files.Length != 1 || files[0].GetProperty("text").GetString() is not { } originalText ||
            JsonNode.Parse(originalText, documentOptions: new() { AllowDuplicateProperties = false }) is not JsonObject original ||
            original[property] is not JsonValue old || !old.TryGetValue<string>(out _)) throw new JsonException();
        if (stage.GetString() == "author-v1")
        {
            var grants = root.GetProperty("writable").EnumerateArray().Where(g => g.GetProperty("path").GetString() == path).ToArray();
            if (grants.Length != 1) throw new JsonException();
            original[property] = value;
            var edit = new JsonObject { ["path"] = path, ["beforeSha256"] = grants[0].GetProperty("beforeSha256").GetString(),
                ["utf8"] = original.ToJsonString() + "\n" };
            response = new JsonObject { ["policy"] = policy.GetString(), ["edits"] = new JsonArray(edit) }.ToJsonString();
        }
        else
        {
            // Independent comparison of proposed tree to original and ticket; no author rationale, identity or verdict.
            var edits = root.GetProperty("edits").EnumerateArray().ToArray();
            var ok = edits.Length == 1 && edits[0].GetProperty("path").GetString() == path &&
                JsonNode.Parse(edits[0].GetProperty("utf8").GetString()!, documentOptions: new() { AllowDuplicateProperties = false }) is JsonObject after &&
                after.Count == original.Count && after[property] is JsonValue actual && actual.TryGetValue<string>(out var updated) && updated == value &&
                original.All(p => p.Key == property || (after.ContainsKey(p.Key) && JsonNode.DeepEquals(after[p.Key], p.Value)));
            response = new JsonObject { ["policy"] = policy.GetString(), ["diff"] = root.GetProperty("diff").GetString(), ["accepted"] = ok }.ToJsonString();
        }
        return true;

        static bool Text(JsonElement e, string key, out string value)
        {
            value = "";
            if (!e.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String ||
                field.GetString() is not { Length: > 0 and <= 240 } text || text.Any(char.IsControl)) return false;
            value = text;
            return true;
        }
    }
}
