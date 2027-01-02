using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Confluxor.Core.Workflows;

/// <summary>Checks consume immutable bytes with no process, file, network or billing effects.</summary>
public interface IPureSourceBuildVerifier : IGeneratedBuildVerifier
{
    // A bounded, reviewer-disclosable description of the same trusted policy that produces PolicyDigest.
    JsonObject DescribeChecks();
}

public sealed record SourceReviewFinding(string Severity, string Path, string Finding, string RequestedChange);

public sealed record SourceProposalReview(string Disposition, IReadOnlyList<SourceReviewFinding> Findings)
{
    private const int MaximumFindings = 8;
    // A qualified personal reviewer is told 1,000 characters. A model cannot count exactly, so a somewhat longer text
    // is still read; the response as a whole keeps its sealed byte limit.
    private const int MaximumTextCharacters = 8192;
    public const string LimitsContract = " List at most 8 findings, the most severe first. Each finding and each requestedChange " +
        "is nonempty plain text of at most 1000 characters. A review outside these rules " +
        "may be discarded, which ends the run.";

    private const string SeverityRule = " The severity of the findings decides. An error is a defect that must be " +
        "corrected: an unmet requirement or acceptance criterion of the task, incorrect or unsafe behavior, or a regression. " +
        "Use warning or info only for a finding that leaves the task fulfilled. {0} Its " +
        "findings are listed for the person who approves the draft. Report every finding. Never lower a severity to let a candidate pass, and never raise one to " +
        "send it back.";
    /// <summary>States the rule that applies to exactly this round.</summary>
    public static string SeverityContract(bool acceptsOpenErrors) => SeverityRule.Replace("{0}", acceptsOpenErrors
        ? "In this round a candidate whose checks passed is accepted even with an error, which a person then decides about."
        : "A candidate with an error goes back to its author. A candidate without one is accepted when its checks passed.");
    private const int MaximumRiskCharacters = 4000;

    /// <summary>The number of reported findings beyond the most severe ones that <see cref="Findings"/> keeps.</summary>
    public int Omitted { get; init; }

    /// <summary>The decision of a run in which only errors block. An explicit rejection keeps its meaning.</summary>
    public SourceProposalReview AcceptWithoutErrors() =>
        Disposition == "revise" && Findings.All(f => f.Severity != "error") ? this with { Disposition = "accept" } : this;

    /// <summary>The decision of a round that lists open errors instead of returning them. A rejection keeps its meaning.</summary>
    public SourceProposalReview AcceptWithOpenErrors() => Disposition == "revise" ? this with { Disposition = "accept" } : this;

    /// <summary>The open findings of an accepted review, each on one bounded line.</summary>
    public ImmutableArray<string> OutstandingRisks()
    {
        var risks = Findings.OrderBy(f => f.Severity switch { "error" => 0, "warning" => 1, _ => 2 }).Select(f => Line($"{f.Severity}: {f.Path}: {f.Finding} Requested change: {f.RequestedChange}"));
        return Omitted == 0 ? [.. risks]
            : [.. risks, $"{Omitted} further finding(s) of the same or a lower severity are in the stored review."];

        static string Line(string text)
        {
            var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length <= MaximumRiskCharacters) return line;
            var end = MaximumRiskCharacters - 1;
            return line[..(char.IsHighSurrogate(line[end - 1]) ? end - 1 : end)] + "…";
        }
    }

    /// <summary>The engine's revision request for a candidate it must not approve. It always carries an error finding.</summary>
    public SourceProposalReview WithholdApproval(string path) => new("revise", [.. Findings.Take(7),
        new("error", path, "The candidate cannot be approved in this round.", "Restate the change that was not applied.")]);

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

    public static JsonObject WorkspaceRequest(GeneratedBuildPolicy policy, string diff, JsonArray writable, JsonArray edits,
        bool structured, bool statesLimits = false, bool statesSeverity = false, bool acceptsOpenErrors = false)
    {
        var request = new JsonObject { ["stage"] = "review-v3", ["policy"] = policy.Digest(),
            ["baseRevision"] = policy.Baseline.BaseRevisions.Single().Value, ["diff"] = diff,
            ["writable"] = writable.DeepClone(), ["edits"] = edits };
        if (structured)
        {
            request["structuredReview"] = true;
            request["responseContract"] = "Return only one JSON object with version (number 3), policy and diff copied " +
                "from this request, disposition (accept, revise or reject), and findings. Each finding has severity " +
                $"(info, warning or error), {(statesLimits ? "a path copied from writable" : "a changed path")}, finding and requestedChange strings. " +
                "A revise or reject decision requires a finding. An error requires revise or reject." +
                (statesLimits ? LimitsContract : "") + (statesSeverity ? SeverityContract(acceptsOpenErrors) : "");
        }
        return request;
    }

    public static SourceProposalReview? Parse(string response, string policy, ReviewedBuild evidence) =>
        Parse(response, policy, evidence.Candidate.DiffDigest, evidence.Candidate.ChangedFiles, evidence.ReportDigest);

    public static SourceProposalReview? ParseWorkspace(string response, string policy, string diff,
        IReadOnlyCollection<string> changedPaths) => Parse(response, policy, diff, changedPaths, null);

    public static SourceProposalReview? ParseWorkspace(string response, GeneratedBuildPolicy policy, string diff,
        IReadOnlyCollection<string> changedPaths) => policy.EffectiveSubscriptionInputLimits is null
            ? Parse(response, policy.Digest(), diff, changedPaths, null)
            : Parse(response, policy.Digest(), diff, [.. changedPaths, .. policy.WritablePaths, .. policy.Baseline.BaseFiles.Keys], null, policy.MaximumResponseBytes, detailed: true);

    private static SourceProposalReview? Parse(string response, string policy, string diff,
        IReadOnlyCollection<string> changedPaths, string? report, int maximumBytes = 16384, bool detailed = false)
    {
        if (Encoding.UTF8.GetByteCount(response) > maximumBytes ||
            !ModelJsonResponse.TryNormalize(response, out var normalized)) return null;
        try
        {
            using var doc = JsonDocument.Parse(normalized, new() { MaxDepth = 4, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            var expected = report is null
                ? new[] { "version", "policy", "diff", "disposition", "findings" }
                : new[] { "version", "policy", "diff", "report", "disposition", "findings" };
            if (!GeneratedBuildPolicy.Exact(root, expected) ||
                !root.GetProperty("version").TryGetInt32(out var version) || version != (report is null ? 3 : 2) ||
                root.GetProperty("policy").GetString() != policy ||
                root.GetProperty("diff").GetString() != diff ||
                (report is not null && root.GetProperty("report").GetString() != report)) return null;
            var disposition = root.GetProperty("disposition").GetString();
            var entries = root.GetProperty("findings");
            if (disposition is not ("accept" or "revise" or "reject") || !detailed && entries.GetArrayLength() > MaximumFindings) return null;
            var findings = new List<SourceReviewFinding>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (!GeneratedBuildPolicy.Exact(entry, "severity", "path", "finding", "requestedChange") ||
                    entry.GetProperty("severity").GetString() is not ("info" or "warning" or "error") ||
                    entry.GetProperty("path").GetString() is not { } path || !changedPaths.Contains(path, StringComparer.Ordinal) ||
                    Text(entry, "finding") is not { } finding || Text(entry, "requestedChange") is not { } change)
                    return null;
                findings.Add(new(entry.GetProperty("severity").GetString()!, path, finding, change));
            }
            // The decision keeps the most severe findings; the next author still receives the complete stored response.
            var omitted = Math.Max(0, findings.Count - MaximumFindings);
            if (omitted > 0)
                findings = [.. findings.OrderBy(f => f.Severity switch { "error" => 0, "warning" => 1, _ => 2 }).Take(MaximumFindings)];
            // An acceptance that reports an error is never an approval. A detailed review continues as a revision request.
            if (detailed && disposition == "accept" && findings.Any(f => f.Severity == "error")) disposition = "revise";
            if (disposition == "accept" ? findings.Any(f => f.Severity == "error") : findings.Count == 0)
                return null;
            return new(disposition, findings) { Omitted = omitted };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return null; }

        string? Text(JsonElement obj, string key) => obj.GetProperty(key).GetString() is { Length: > 0 } s &&
            s.Length <= (detailed ? MaximumTextCharacters : 512) && !string.IsNullOrWhiteSpace(s) &&
            !s.Any(c => char.IsControl(c) && !(detailed && c is ('\r' or '\n' or '\t'))) ? s : null;
    }
}
