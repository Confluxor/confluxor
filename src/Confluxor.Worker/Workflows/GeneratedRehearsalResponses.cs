using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>The configured offline transport handles the supported deterministic task directives.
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
        if (stage.ValueKind == JsonValueKind.String && stage.GetString() == "review-v2")
        {
            response = SourceCandidateReview.Rehearse(root);
            return true;
        }
        if (stage.ValueKind == JsonValueKind.String && stage.GetString() == "author-v2")
        {
            response = RehearseSourceEdit(root);
            return true;
        }
        if (stage.ValueKind == JsonValueKind.String && stage.GetString() == "author-v3")
        {
            using var strict = JsonDocument.Parse(prompt, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 8 });
            response = RehearseWorkspaceEdits(strict.RootElement);
            return true;
        }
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
    // A deterministic fixture for an ordinary programming issue. No verifier assertion
    // or expected digest is available to this transport. Real recipients use the same protocol.
    private static string RehearseSourceEdit(JsonElement request)
    {
        var task = request.GetProperty("task");
        using var ticket = JsonDocument.Parse(task.GetProperty("description").GetString()!,
            new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 3 });
        var directive = ticket.RootElement;
        var path = directive.GetProperty("path").GetString();
        var function = directive.GetProperty("function").GetString();
        if (directive.EnumerateObject().Count() != 3 || directive.GetProperty("operation").GetString() != "include-lower-bound" ||
            function is not { Length: > 0 and <= 64 } || !char.IsAsciiLetter(function[0]) ||
            function.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw new JsonException();
        var file = task.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("path").GetString() == path);
        var grant = request.GetProperty("writable").EnumerateArray().Single(f => f.GetProperty("path").GetString() == path);
        var oldFunction = $"def {function}(value, lower, upper):\n    return lower < value < upper\n";
        var text = file.GetProperty("text").GetString();
        if (text is null || text.IndexOf(oldFunction, StringComparison.Ordinal) < 0 ||
            text.IndexOf(oldFunction, StringComparison.Ordinal) != text.LastIndexOf(oldFunction, StringComparison.Ordinal))
            throw new JsonException();
        var replacement = text.Replace(oldFunction, oldFunction.Replace("lower <", "lower <=", StringComparison.Ordinal),
            StringComparison.Ordinal);
        return new JsonObject
        {
            ["version"] = 2, ["baseRevision"] = request.GetProperty("baseRevision").GetString(),
            ["policy"] = request.GetProperty("policy").GetString(),
            ["edits"] = new JsonArray(new JsonObject { ["path"] = path, ["beforeSha256"] = grant.GetProperty("beforeSha256").GetString(),
                ["utf8"] = replacement })
        }.ToJsonString();
    }

    private static string RehearseWorkspaceEdits(JsonElement request)
    {
        var description = request.GetProperty("task").GetProperty("description").GetString();
        if (description is not { Length: > 0 and <= 8192 } || Encoding.UTF8.GetByteCount(description) > 8192)
            throw new JsonException();
        using var ticket = JsonDocument.Parse(description,
            new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
        if (!Exact(ticket.RootElement, "operations")) throw new JsonException();
        var operations = ticket.RootElement.GetProperty("operations");
        var writable = request.GetProperty("writable");
        if (operations.GetArrayLength() is 0 or > 32 || writable.GetArrayLength() is 0 or > 32)
            throw new JsonException();

        var grants = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var grant in writable.EnumerateArray())
        {
            if (!Exact(grant, "path", "beforeSha256") || grant.GetProperty("path").GetString() is not { } path ||
                !GeneratedBuildPolicy.IsWorkspacePath(path))
                throw new JsonException();
            var before = grant.GetProperty("beforeSha256").GetString();
            if (before is not null && (before.Length != 64 || !before.All(char.IsAsciiHexDigitUpper)) || !grants.TryAdd(path, before))
                throw new JsonException();
        }

        var edits = new JsonArray();
        foreach (var operation in operations.EnumerateArray())
        {
            var rename = Exact(operation, "path", "renameTo");
            if (!rename && !Exact(operation, "path", "utf8")) throw new JsonException();
            if (operation.GetProperty("path").GetString() is not { } path || !grants.Remove(path, out var before))
                throw new JsonException();
            var edit = new JsonObject { ["path"] = path, ["beforeSha256"] = before };
            if (rename)
            {
                var destination = operation.GetProperty("renameTo").GetString();
                if (before is null || destination is null || !grants.Remove(destination, out var existing) || existing is not null)
                    throw new JsonException();
                edit["renameTo"] = destination;
            }
            else
            {
                var utf8 = operation.GetProperty("utf8").GetString();
                if (utf8 is null ? before is null : utf8.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                    throw new JsonException();
                edit["utf8"] = utf8;
            }
            edits.Add(edit);
        }
        return new JsonObject
        {
            ["version"] = 3, ["baseRevision"] = request.GetProperty("baseRevision").GetString(),
            ["policy"] = request.GetProperty("policy").GetString(), ["edits"] = edits
        }.ToJsonString();

        static bool Exact(JsonElement obj, params string[] keys) =>
            obj.ValueKind == JsonValueKind.Object && obj.EnumerateObject().Count() == keys.Length &&
            keys.All(key => obj.TryGetProperty(key, out _));
    }

}
