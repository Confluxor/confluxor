using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Context.LocalFiles;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

public sealed record EngineeringContextSettings(string[] DocumentPaths, string[] Recipients, int MaximumInputBytes,
    string? ApprovedKnowledgeFile = null);

/// <summary>Operator-managed cross-task reuse permission. The exact reviewed outcome and the reader's
/// current access to both tasks are verified independently on every resolution.</summary>
internal sealed record ApprovedSummary(Guid Workspace, string Repository, string BaseRevision,
    Guid SourceTask, Guid TargetTask, string TargetRevision, Guid Reader, string Recipient,
    string ApprovalDigest, string Summary, DateTimeOffset ExpiresAt);

internal sealed record ApprovedSummaries(int Version, ApprovedSummary[] Entries);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(ApprovedSummaries))]
internal partial class ApprovedSummaryJson : JsonSerializerContext;

public sealed partial class StockEngineeringCatalog
{
    private static bool ValidContextSettings(StockEngineeringSettings catalog)
    {
        if (catalog.Context is not { } context) return true;
        if (context.MaximumInputBytes is <= 0 or > PromptLimit || context.DocumentPaths is not { Length: <= 16 } ||
            context.Recipients is not { Length: > 0 and <= 32 } ||
            context.Recipients.Any(r => string.IsNullOrWhiteSpace(r) || r.Length > 256 || r.Any(char.IsControl)) ||
            context.Recipients.Distinct(StringComparer.Ordinal).Count() != context.Recipients.Length ||
            context.DocumentPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != context.DocumentPaths.Length ||
            context.DocumentPaths.Intersect(catalog.ReadPaths, StringComparer.OrdinalIgnoreCase).Any() ||
            !context.DocumentPaths.All(path => path is { Length: > 0 and <= 240 } &&
                (path == "README.md" || path.StartsWith("docs/", StringComparison.Ordinal)) &&
                Path.GetExtension(path) is ".md" or ".txt" && path.Split('/').All(Segment))) return false;
        if (context.ApprovedKnowledgeFile is not { } file) return true;
        return catalog.DraftTarget is not null && Path.IsPathFullyQualified(file) && Path.GetFullPath(file) == file &&
            !file.Any(char.IsControl) && !ContainedBy(catalog.OutputDirectory, file) && !ContainedBy(catalog.BareRepository, file);

        static bool ContainedBy(string parent, string file)
        {
            var relative = Path.GetRelativePath(parent, file);
            return !Path.IsPathFullyQualified(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
    }

    private sealed record AssembledContext(string Prompt, ExecutionContextReceipt Receipt);

    private async Task<AssembledContext?> AssembleContextAsync(EngineeringSubmissionPlan plan, StepInputAuthority authority,
        SourceIssue issue, StepInputEvaluation decisions, ImmutableArray<EngineeringSourceText> files,
        PriorDraftEvidence[] prior, string? contract, string model, string recipient, string stage, ExecutionContextBudget budget,
        Guid? parent, CancellationToken token)
    {
        using var assemblySpan = Orchestrix.Core.Observability.EngineTrace.Start(Orchestrix.Core.Observability.EngineOperation.ContextAssembly, plan.Work.Id);
        var scope = new ContextScope(authority.Scope.Workspace, settings.Repository, settings.BaseRevision, authority.Scope.Task);
        var citation = decisions.Citations[0];
        var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{authority.Scope.Workspace}/{authority.Scope.Task}/{authority.Requester:D}/{plan.Work.Id:D}")));
        var context = new EngineeringExecutionContext(1, stage, binding, authority.Scope.Revision, settings.BaseRevision,
            plan.ComputePolicyDigest(), recipient, model, plan.Action.ExecutionMode.ToString(),
            citation.Provenance.SourceId, citation.Provenance.ContentVersion, budget, []);
        if (ContextDisclosure.ContainsCredential(issue.Title) || ContextDisclosure.ContainsCredential(issue.Description) || files.Any(f => ContextDisclosure.ContainsCredential(f.Text))) return null;
        var prompt = new EngineeringPrompt(plan.Action.Mode.ToString(), issue.Title, issue.Description ?? "",
            authority.Scope.Revision, citation.Value, files, prior, contract, context);
        string text = Serialize(prompt);
        if (!budget.Fits(text)) return null;
        var references = ImmutableArray.CreateBuilder<EngineeringReference>();
        if (settings.Context is not { } options || !options.Recipients.Contains(recipient, StringComparer.Ordinal)) return Finish();

        var paths = options.DocumentPaths;
        using var retrievalSpan = Orchestrix.Core.Observability.EngineTrace.Start(Orchestrix.Core.Observability.EngineOperation.ContextRetrieval, plan.Work.Id);
        var documents = paths.Length == 0 ? [] : await ReadSourcesAsync(authority, plan.Work.Id, parent, plan.ComputePolicyDigest(), token, paths);
        // A missing or substituted configured object is a configuration error. No partial snapshot.
        if (documents.Length != paths.Length) return null;
        var byPath = documents.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        var approved = await ReadApprovedKnowledgeAsync(scope, authority, recipient, options.ApprovedKnowledgeFile, token);
        if (approved is null) return null;
        var retrieval = new LocalContext(scope, (path, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            // A pinned blob is current by identity. 'now' is the time at which Git verified that identity.
            return ValueTask.FromResult<(string, DateTimeOffset, string)?>(byPath.TryGetValue(path, out var f) && !ContextDisclosure.ContainsCredential(f.Text)
                ? (f.Text, now, f.Revision) : null);
        }, new LocalReviewCatalog(approved), clock);
        foreach (var entry in approved)
            if (await retrieval.PromoteAsync(entry.Candidate, token) != KnowledgePromotion.Applied) return null;

        var terms = new string((stage + " " + issue.Title + " " + issue.Description + " " + citation.Value)
            .Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length is >= 2 and <= 64)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(15);
        var queryText = string.Join(" ", terms);
        if (queryText.Length == 0) return Finish();
        var includedContent = files.Select(f => f.Text).ToHashSet(StringComparer.Ordinal);
        var result = await retrieval.RetrieveAsync(new(queryText, [..paths], TimeSpan.FromDays(30), 128,
            256 * 1024, 256 * 1024), token);
        // Select progressively in rank order. Do not split a cited document or silently omit a mandatory file.
        foreach (var excerpt in result.Excerpts)
        {
            if (excerpt.Truncated || !includedContent.Add(excerpt.ReferenceText)) continue;
            var p = excerpt.Provenance;
            references.Add(new(p.Origin.ToString(), p.SourceId, p.ContentVersion, excerpt.ReferenceText,
                p.Review?.VerificationReference, p.Review?.ReviewReference));
            var next = Serialize(prompt with { Context = context with { References = references.ToImmutable() } });
            if (budget.Fits(next)) text = next;
            else references.RemoveAt(references.Count - 1);
        }
        return Finish();

        AssembledContext Finish()
        {
            var sources = files.Select(f => new ContextSourceReceipt("Repository", f.Path, f.Revision))
                .Concat(references.Select(r => new ContextSourceReceipt(r.Origin, r.SourceId, r.Version,
                    r.VerificationReference, r.ReviewReference)))
                .Append(new("WorkSource", plan.Work.TaskId, authority.Scope.Revision))
                .Append(new("OwnerDecision", citation.Provenance.SourceId, citation.Provenance.ContentVersion))
                .Concat(prior.Select(r => new ContextSourceReceipt("PriorDraft", r.ApprovalDigest, r.DiffDigest, r.ReportDigest)));
            return new(text, new ExecutionContextReceipt(1, context.RepositoryRevision, context.PolicyDigest, model, recipient, stage, budget,
                sources.ToImmutableArray(), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))))
                {
                    ComparableAuthorInputSha256 = stage == "author" && settings.ParallelAuthorPaths is null && Verifier is not null
                        ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[]
                        {
                            "engineering-serial-author-v1", authority.Scope.Task, context.RepositoryRevision,
                            Verifier.PolicyDigest, string.Join("\n", settings.WritablePaths.Order(StringComparer.Ordinal)),
                            Serialize(prompt with { Context = null }), JsonSerializer.Serialize(references.ToArray())
                        }))) : null
                });
        }

        static string Serialize(EngineeringPrompt value) => JsonSerializer.Serialize(value, StockEngineeringJson.Default.EngineeringPrompt);
    }

    private async Task<List<ReviewedKnowledge>?> ReadApprovedKnowledgeAsync(ContextScope scope,
        StepInputAuthority authority, string recipient, string? file, CancellationToken token)
    {
        if (file is null) return [];
        ApprovedSummaries? approved;
        try
        {
            if (!TrustedParents(file) || new FileInfo(file) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 65536 }) return null;
            using var stream = File.OpenRead(file);
            if (stream.Length is < 1 or > 65536) return null;
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token);
            if (stream.ReadByte() != -1) return null;
            approved = JsonSerializer.Deserialize(bytes, ApprovedSummaryJson.Default.ApprovedSummaries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        if (approved is not { Version: 1, Entries.Length: <= 64 }) return null;
        var now = clock.GetUtcNow();
        return await storage.TransactAsync<List<ReviewedKnowledge>?>(tx =>
        {
            var records = new List<ReviewedKnowledge>();
            foreach (var entry in approved.Entries)
            {
                if (entry is null) return null;
                if (entry.Workspace != settings.Workspace || entry.Repository != settings.Repository ||
                    entry.BaseRevision != settings.BaseRevision || entry.TargetTask.ToString("D") != authority.Scope.Task ||
                    entry.TargetRevision != authority.Scope.Revision || entry.Recipient != recipient ||
                    entry.Reader != authority.Requester || entry.ExpiresAt <= now) continue;
                if (entry.Summary is not { Length: > 0 and <= 2048 } || ContextDisclosure.ContainsCredential(entry.Summary)) return null;
                if (tx.ResolveBacklogAuthority(entry.Workspace, entry.SourceTask, authority.Requester) is not { } source) continue;
                var receipts = tx.Snapshot.DraftIntents.Where(i => i.Digest == entry.ApprovalDigest &&
                    i.Manifest.Workspace == entry.Workspace && i.Manifest.Task == entry.SourceTask &&
                    i.Manifest.TaskRevision == source.Scope.Revision && i.Manifest.Reviewer == authority.Requester &&
                    i.Manifest.Git.RepositoryKey == entry.Repository && i.Manifest.Git.BaseCommit == entry.BaseRevision &&
                    i.Manifest.Git.RepositoryId == settings.DraftTarget!.RepositoryId &&
                    i.Manifest.Git.Repository == settings.DraftTarget.Repository &&
                    i.Manifest.Git.TargetBranch == settings.DraftTarget.TargetBranch &&
                    settings.DraftTarget.Reviewers.Contains(i.Manifest.Reviewer) &&
                    i.ApprovedAt <= now && now - i.ApprovedAt <= TimeSpan.FromDays(30) && i.Manifest.Seal() == i.Digest).ToArray();
                if (receipts.Length == 0) continue;
                if (receipts.Length != 1) return null;
                var r = receipts[0];
                var settlements = tx.Snapshot.Settlements.Where(s => s.Evidence.JobId == r.Manifest.Run &&
                    s.Evidence.TerminalConfirmed && s.Evidence.EvidenceReference == r.Manifest.AcceptedEvidence &&
                    s.Evidence.EvidenceReference.StartsWith("t04-candidate:", StringComparison.Ordinal) &&
                    s.RecordedAt <= r.ApprovedAt && now - s.RecordedAt <= TimeSpan.FromDays(30)).ToArray();
                if (settlements.Length == 0) continue;
                if (settlements.Length != 1 || records.Any(k => k.Candidate.ExecutionId == r.Manifest.Run)) return null;
                var observed = settlements[0].RecordedAt;
                records.Add(new(new(scope, r.Manifest.Run, observed, entry.Summary),
                    new(r.Manifest.ReportDigest, r.Digest, observed, r.ApprovedAt)));
            }
            return records;
        }, token);
    }

}
