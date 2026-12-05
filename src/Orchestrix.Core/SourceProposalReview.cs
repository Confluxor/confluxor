using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrix.Core.Workflows;

/// <summary>Checks consume immutable bytes with no process, file, network or billing effects.</summary>
public interface IPureSourceBuildVerifier : IGeneratedBuildVerifier
{
    // A bounded, reviewer-disclosable description of the same trusted policy that produces PolicyDigest.
    JsonObject DescribeChecks();
}

public sealed record SourceReviewFinding(string Severity, string Path, string Finding, string RequestedChange);

public sealed record SourceProposalReview(string Disposition, IReadOnlyList<SourceReviewFinding> Findings)
{
    internal static JsonObject Request(GeneratedBuildPolicy policy, ReviewedBuild evidence, JsonArray edits, JsonObject definition)
    {
        var checks = new JsonArray();
        foreach (var check in evidence.Candidate.Checks)
            checks.Add(new JsonObject { ["name"] = check.Name, ["outcome"] = check.Outcome.ToString() });
        return new JsonObject
        {
            ["stage"] = "review-v2", ["policy"] = policy.Digest(),
            ["baseRevision"] = policy.Baseline.BaseRevisions.Single().Value,
            ["diff"] = evidence.Candidate.DiffDigest, ["edits"] = edits,
            ["verificationPolicy"] = policy.VerificationPolicyDigest, ["checkDefinition"] = definition, ["checks"] = checks,
            ["report"] = evidence.ReportDigest,
            ["limitations"] = "Only the listed static checks ran. No candidate program was executed.",
            ["responseContract"] = "Review the proposed edits against the original task, pinned files and check evidence. " +
                "Return only a JSON object with version 2, policy, diff, report, disposition (accept, revise or reject), " +
                "and findings. Each finding has severity (info, warning, error), changed path, finding and requestedChange strings. " +
                "A revise or reject decision requires a finding. An error requires revise or reject."
        };
    }

    public static SourceProposalReview? Parse(string response, string policy, ReviewedBuild evidence)
    {
        if (Encoding.UTF8.GetByteCount(response) > 16384) return null;
        try
        {
            using var doc = JsonDocument.Parse(response, new() { MaxDepth = 4, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (!GeneratedBuildPolicy.Exact(root, "version", "policy", "diff", "report", "disposition", "findings") ||
                !root.GetProperty("version").TryGetInt32(out var version) || version != 2 ||
                root.GetProperty("policy").GetString() != policy ||
                root.GetProperty("diff").GetString() != evidence.Candidate.DiffDigest ||
                root.GetProperty("report").GetString() != evidence.ReportDigest) return null;
            var disposition = root.GetProperty("disposition").GetString();
            var entries = root.GetProperty("findings");
            if (disposition is not ("accept" or "revise" or "reject") || entries.GetArrayLength() > 8) return null;
            var findings = new List<SourceReviewFinding>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (!GeneratedBuildPolicy.Exact(entry, "severity", "path", "finding", "requestedChange") ||
                    entry.GetProperty("severity").GetString() is not ("info" or "warning" or "error") ||
                    entry.GetProperty("path").GetString() is not { } path || !evidence.Candidate.ChangedFiles.Contains(path) ||
                    Text(entry, "finding") is not { } finding || Text(entry, "requestedChange") is not { } change)
                    return null;
                findings.Add(new(entry.GetProperty("severity").GetString()!, path, finding, change));
            }
            if (disposition == "accept" ? findings.Any(f => f.Severity == "error") : findings.Count == 0)
                return null;
            return new(disposition, findings);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return null; }

        static string? Text(JsonElement obj, string key) => obj.GetProperty(key).GetString() is { Length: > 0 and <= 512 } s &&
            !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl) ? s : null;
    }
}
