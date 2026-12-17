using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>The configured offline transport handles the supported deterministic task directives.
/// Uses only the task and its pinned readable files. Check policy and expected values are not inputs.</summary>
internal static class GeneratedRehearsalResponses
{
    internal static bool TryRespond(string prompt, out string response) =>
        TryRespond(prompt, out response, out _);

    internal static bool TryRespond(string prompt, out string response, out bool partitionedAuthor)
    {
        try { return Respond(prompt, out response, out partitionedAuthor); }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new JsonException("Invalid offline engineering request.");
        }
    }

    private static bool Respond(string prompt, out string response, out bool partitionedAuthor)
    {
        response = "";
        partitionedAuthor = false;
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
        if (stage.ValueKind == JsonValueKind.String && stage.GetString() is ("author-v3" or "review-v3"))
        {
            using var strict = JsonDocument.Parse(prompt, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 8 });
            var author = stage.GetString() == "author-v3";
            partitionedAuthor = author && strict.RootElement.TryGetProperty("allWritable", out _);
            response = author ? RehearseWorkspaceEdits(strict.RootElement).ToJsonString()
                : ReviewWorkspaceEdits(strict.RootElement);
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

    private static JsonObject RehearseWorkspaceEdits(JsonElement request)
    {
        using var ticket = ReadWorkspaceDirective(request);
        // The stock GitHub fixture uses this exact directive for both proposal formats.
        if (!request.TryGetProperty("allWritable", out _) && Exact(ticket.RootElement, "operation", "path", "function"))
        {
            var proposal = JsonNode.Parse(RehearseSourceEdit(request))!.AsObject();
            proposal["version"] = 3;
            return proposal;
        }
        if (!Exact(ticket.RootElement, "operations")) throw new JsonException();
        var operations = ticket.RootElement.GetProperty("operations");
        var writable = request.TryGetProperty("allWritable", out var allWritable) ? allWritable : request.GetProperty("writable");
        var partition = allWritable.ValueKind == JsonValueKind.Undefined ? null :
            request.GetProperty("writable").EnumerateArray()
                .Select(grant => grant.GetProperty("path").GetString()).ToHashSet(StringComparer.Ordinal);
        if (operations.GetArrayLength() is 0 or > 32 || writable.GetArrayLength() is 0 or > 32)
            throw new JsonException();

        var grants = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var grant in writable.EnumerateArray())
        {
            var excerpt = Exact(grant, "path", "beforeSha256", "byteOffset", "byteLength");
            if ((!excerpt && !Exact(grant, "path", "beforeSha256")) || grant.GetProperty("path").GetString() is not { } path ||
                !GeneratedBuildPolicy.IsRemoteWorkspacePath(path))
                throw new JsonException();
            var before = grant.GetProperty("beforeSha256").GetString();
            if (excerpt && (before is null || grant.GetProperty("byteOffset").GetInt32() < 0 ||
                grant.GetProperty("byteLength").GetInt32() is <= 0 or > 8192)) throw new JsonException();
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
            var ownsPath = partition?.Contains(path) ?? true;
            if (rename)
            {
                var destination = operation.GetProperty("renameTo").GetString();
                if (before is null || destination is null || !grants.Remove(destination, out var existing) || existing is not null)
                    throw new JsonException();
                if (partition is not null && partition.Contains(destination) != ownsPath) throw new JsonException();
                edit["renameTo"] = destination;
            }
            else
            {
                var utf8 = operation.GetProperty("utf8").GetString();
                if (utf8 is null ? before is null : utf8.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                    throw new JsonException();
                edit["utf8"] = utf8;
            }
            if (ownsPath) edits.Add(edit);
        }
        if (edits.Count == 0) throw new JsonException();
        return new JsonObject
        {
            ["version"] = 3, ["baseRevision"] = request.GetProperty("baseRevision").GetString(),
            ["policy"] = request.GetProperty("policy").GetString(), ["edits"] = edits
        };

    }

    private static JsonDocument ReadWorkspaceDirective(JsonElement request)
    {
        var description = request.GetProperty("task").GetProperty("description").GetString();
        if (description is not { Length: > 0 and <= 8192 } || Encoding.UTF8.GetByteCount(description) > 8192)
            throw new JsonException();
        return JsonDocument.Parse(description, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
    }

    private static bool Exact(JsonElement obj, params string[] keys) =>
        obj.ValueKind == JsonValueKind.Object && obj.EnumerateObject().Count() == keys.Length &&
        keys.All(key => obj.TryGetProperty(key, out _));

    private static string ReviewWorkspaceEdits(JsonElement request)
    {
        using var ticket = ReadWorkspaceDirective(request);
        var proposed = request.GetProperty("edits");
        if (Exact(ticket.RootElement, "operation", "path", "function"))
            return Decision(SourceCandidateReview.AcceptsRangeEdit(ticket.RootElement, proposed));

        var expected = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var edit in RehearseWorkspaceEdits(request)["edits"]!.AsArray())
        {
            var path = edit!["path"]!.GetValue<string>();
            if (edit["renameTo"] is { } destination)
            {
                var before = request.GetProperty("task").GetProperty("files").EnumerateArray()
                    .Single(file => file.GetProperty("path").GetString() == path);
                expected.Add(destination.GetValue<string>(), before.GetProperty("text").GetString());
            }
            expected.Add(path, edit["utf8"]?.GetValue<string>());
        }

        var accepted = true;
        foreach (var edit in proposed.EnumerateArray())
        {
            var path = edit.GetProperty("path").GetString();
            if (path is null || !expected.Remove(path, out var bytes) || bytes != edit.GetProperty("utf8").GetString())
                accepted = false;
        }
        return Decision(accepted && expected.Count == 0);

        string Decision(bool verdict)
        {
            var result = new JsonObject { ["policy"] = request.GetProperty("policy").GetString(),
                ["diff"] = request.GetProperty("diff").GetString() };
            if (!request.TryGetProperty("structuredReview", out var structured) || structured.ValueKind != JsonValueKind.True)
            {
                result["accepted"] = verdict;
                return result.ToJsonString();
            }

            var findings = new JsonArray();
            if (!verdict)
                findings.Add(new JsonObject { ["severity"] = "error", ["path"] = proposed[0].GetProperty("path").GetString(),
                    ["finding"] = "The proposed edits do not implement the complete fixture directive.",
                    ["requestedChange"] = "Compare the changed files with the complete requested changes and correct the proposal." });
            result["version"] = 3;
            result["disposition"] = verdict ? "accept" : "revise";
            result["findings"] = findings;
            return result.ToJsonString();
        }
    }

}
