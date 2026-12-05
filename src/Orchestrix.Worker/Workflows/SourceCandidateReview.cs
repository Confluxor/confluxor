using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrix.Worker.Workflows;

/// <summary>Independent synthetic oracle for the range-boundary acceptance fixture.</summary>
internal static class SourceCandidateReview
{
    public static string Rehearse(JsonElement input)
    {
        var task = input.GetProperty("task");
        using var ticket = JsonDocument.Parse(task.GetProperty("description").GetString()!);
        var requirement = ticket.RootElement;
        var path = requirement.GetProperty("path").GetString();
        var function = requirement.GetProperty("function").GetString();
        var edits = input.GetProperty("edits");
        var expected = $"def {function}(value, lower, upper):\n    return lower <= value < upper\n";
        var accepted = requirement.GetProperty("operation").GetString() == "include-lower-bound" &&
            edits.GetArrayLength() == 1 && edits[0].GetProperty("path").GetString() == path &&
            edits[0].GetProperty("utf8").GetString() == expected;
        var findings = new JsonArray();
        if (!accepted)
            findings.Add(new JsonObject { ["severity"] = "error", ["path"] = edits[0].GetProperty("path").GetString(),
                ["finding"] = "The candidate does not implement the requested interval.",
                ["requestedChange"] = "Include the lower bound and exclude the upper bound." });
        return new JsonObject { ["version"] = 2, ["policy"] = input.GetProperty("policy").GetString(),
            ["diff"] = input.GetProperty("diff").GetString(), ["report"] = input.GetProperty("report").GetString(),
            ["disposition"] = accepted ? "accept" : "revise", ["findings"] = findings }.ToJsonString();
    }
}
