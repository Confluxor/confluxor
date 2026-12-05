using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class EngineeringContextChecks
{
    internal static async Task RunAsync(JsonObject baseSettings, string catalogFile, FixtureStore store,
        StepInputAuthority authority, DraftPublicationIntent receipt, Guid run, string scratch)
    {
        // Synthetic historical intake for this resolver test. The installed journey creates its own
        // settlement and approval through actual verification and the authenticated product interface.
        var source = new ScheduledWork(receipt.Manifest.Run, StockEngineeringCatalog.RehearsalProvider,
            authority.Scope.Task, null, "approved-source", authority.Scope.Revision, Orchestrix.Core.ExecutionFunding.Local,
            [], store.Now.AddHours(-2));
        var completed = new ScheduledJob(source, ScheduledState.Completed, source.EligibleAt, null, 1, 4,
            new(source.Id, "fixture", Guid.NewGuid(), 1), store.Now.AddHours(-1), Guid.NewGuid(), true, Governed: true);
        store = new FixtureStore { Now = store.Now, Snapshot = store.Snapshot with {
            Jobs = [..store.Snapshot.Jobs, completed],
            Settlements = [..store.Snapshot.Settlements, new(new(Guid.NewGuid(), source.Id, true, [], receipt.Manifest.AcceptedEvidence),
                store.Now.AddHours(-1))] } };
        var reader = authority.Requester;
        authority = await store.TransactAsync(tx =>
        {
            var priorTask = tx.ReadBacklogItem(receipt.Manifest.Workspace, reader, receipt.Manifest.Task)!;
            var issue = priorTask.Issue!;
            var second = issue with { Id = "2", Key = "FIX-2", Title = "Check subsequent task" };
            var version = tx.ReadWorkSource(priorTask.Source, reader)!.Version;
            if (tx.ApplyWorkSourcePage(priorTask.Source, reader, version, new([issue, second]), store.Now, null)
                != SchedulingStatus.Applied) throw new Exception("Subsequent task intake failed.");
            var targetTask = tx.ReadBacklog(receipt.Manifest.Workspace, reader, Guid.Empty, 10)!.Value
                .Single(t => t.Issue?.Key == "FIX-2");
            return tx.ResolveBacklogAuthority(receipt.Manifest.Workspace, targetTask.Id, reader)!;
        });
        var settings = (JsonObject)baseSettings.DeepClone();
        var knowledgeFile = Path.Combine(scratch, "approved-knowledge.json");
        var knowledge = new ApprovedSummary(receipt.Manifest.Workspace, receipt.Manifest.Git.RepositoryKey,
            receipt.Manifest.Git.BaseCommit, receipt.Manifest.Task, Guid.Parse(authority.Scope.Task), authority.Scope.Revision,
            authority.Requester, StockEngineeringCatalog.RehearsalProvider, receipt.Digest, "Check regression using approved history.", store.Now.AddDays(1));
        void Write(params ApprovedSummary[] entries) => File.WriteAllText(knowledgeFile,
            JsonSerializer.Serialize(new ApprovedSummaries(1, entries), ApprovedSummaryJson.Default.ApprovedSummaries));

        var configuration = new JsonObject
        {
            ["documentPaths"] = new JsonArray("docs/decision.md", "docs/duplicate.md", "docs/large.md", "docs/sensitive.md"),
            ["maximumInputBytes"] = 3000, ["approvedKnowledgeFile"] = knowledgeFile,
            ["recipients"] = new JsonArray(StockEngineeringCatalog.RehearsalProvider)
        };
        settings["context"] = configuration;
        var evidence = new StepInputEvidence(authority.Scope, "acceptance", "regression",
            new(ContextOrigin.OwnerDecision, "question-answer", store.Now, "v1"));
        StockEngineeringCatalog Load()
        {
            File.WriteAllText(catalogFile, settings.ToJsonString());
            return StockEngineeringCatalog.Load(catalogFile, store, new FixtureClock(store.Now));
        }
        async Task<EngineeringInferencePlan?> Resolve(StockEngineeringCatalog catalog, params StepInputEvidence[] citations)
        {
            var plan = await catalog.PrepareAsync(authority, WorkflowMode.Analyze, run, default);
            if (plan is null) return null;
            return await catalog.ResolveAsync(plan.Work, new(plan.Step.Inputs, authority, "checkpoint", [.. citations]), default);
        }

        Write(knowledge, knowledge with { Workspace = Guid.NewGuid(), Summary = "Check foreign workspace." },
            knowledge with { Reader = Guid.NewGuid(), Summary = "Check foreign reader." },
            knowledge with { TargetTask = Guid.NewGuid(), Summary = "Check foreign task." },
            knowledge with { ExpiresAt = store.Now, Summary = "Check stale history." });
        var catalog = Load();
        var result = await Resolve(catalog, evidence) ?? throw new Exception("Missing scoped dispatch.");
        var prompt = result.Execution.Execution.Prompt;
        using var parsed = JsonDocument.Parse(prompt);
        var sources = parsed.RootElement.GetProperty("context").GetProperty("references").EnumerateArray().ToArray();
        if (sources.Length != 2 || sources[0].GetProperty("sourceId").GetString() != "docs/decision.md" ||
            sources[1].GetProperty("text").GetString() != knowledge.Summary ||
            sources[1].GetProperty("reviewReference").GetString() != receipt.Digest ||
            result.Execution.Execution.ContextReceipt is not { PromptSha256.Length: 64 } proof ||
            proof.Sources.Any(s => s.Version.Length == 0) ||
            prompt.Contains("Bearer", StringComparison.Ordinal) || prompt.Contains("untargeted", StringComparison.Ordinal))
            throw new Exception("Context rank, deduplication, budget, provenance or authorization changed.");
        if (result.Execution.Execution.ContextBudget?.Fits(prompt) != true ||
            new ExecutionContextBudget(8, 7, 2, 4).Fits("🙂") ||
            !new ExecutionContextBudget(8, 8, 2, 4).Fits("🙂"))
            throw new Exception("Context budget must account for UTF-8 and reserved protocol tokens.");
        if (await Resolve(catalog, evidence, evidence with { Value = "reproduction" }) is not null)
            throw new Exception("Conflicting owner evidence admitted.");

        Write(knowledge, knowledge with { Summary = "Check conflicting version of same source." });
        if (await Resolve(catalog, evidence) is not null) throw new Exception("Conflicting knowledge admitted.");
        Write();
        if ((await Resolve(catalog, evidence))?.Execution.Execution.ContextReceipt?.Sources.Any(
            s => s.Origin == nameof(ContextOrigin.ReviewedExecution)) != false) throw new Exception("Revoked knowledge disclosed.");
        Write(knowledge);
        configuration["recipients"] = new JsonArray("different-recipient");
        if ((await Resolve(Load(), evidence))?.Execution.Execution.ContextReceipt?.Sources.Any(
            s => s.SourceId.StartsWith("docs/") || s.Origin == nameof(ContextOrigin.ReviewedExecution)) != false)
            throw new Exception("Unapproved recipient received enhanced context.");
        configuration["maximumInputBytes"] = 256;
        if (await Resolve(Load(), evidence) is not null) throw new Exception("Required evidence silently truncated.");
        configuration["maximumInputBytes"] = 3000;
        configuration["documentPaths"] = new JsonArray("docs/../src/private-key.md");
        try { _ = Load(); }
        catch (InvalidDataException)
        {
            Console.WriteLine("PASS scoped immutable engineering context, promoted knowledge, attribution and window limits");
            return;
        }
        throw new Exception("Escaping context path admitted.");
    }
}
