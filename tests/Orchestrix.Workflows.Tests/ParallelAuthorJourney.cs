using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Workflows;

internal static partial class QualifiedCatalogJourney
{
    // Exercise the PostgreSQL payload contract with actual graph, routing and dispatch evidence before native integration.
    private static void VerifyCheckpointWire(ClarificationEvent entry)
    {
        var context = (System.Text.Json.Serialization.JsonSerializerContext)typeof(
            Orchestrix.Persistence.PostgreSql.PostgreSqlOrchestrationPersistence)
            .GetField("SchedulingTypes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var type = context.GetTypeInfo(typeof(ClarificationEvent))!;
        var wire = JsonSerializer.SerializeToUtf8Bytes(entry, type);
        var restored = (ClarificationEvent)JsonSerializer.Deserialize(wire, type)!;
        if (restored.Id != entry.Id || restored.Inputs.StageGraph?.Grants.Length != entry.Inputs.StageGraph?.Grants.Length ||
            restored.Inputs.ContextReceipt?.PromptSha256 != entry.Inputs.ContextReceipt?.PromptSha256 ||
            restored.Inputs.RoutingEvidence?.ProposedRoute != entry.Inputs.RoutingEvidence?.ProposedRoute)
            throw new Exception("Persisted checkpoint lost stage, route or context identity.");
    }

    private static async Task ParallelAuthors(JsonObject settings, string path, FixtureStore previous, Guid workspace,
        Guid task, Guid owner, List<Route> routes, FileEngineeringCandidateStore artifacts)
    {
        var left = routes.Single(r => r.Service.Funding == ExecutionFunding.Local);
        var right = routes.Single(r => r.Service.Funding == ExecutionFunding.MeteredMonetary);
        var files = new Dictionary<string, string> { ["src/ranges.py"] = "value = 3\n", ["src/bounds.py"] = "limit = 3\n" };
        string[] scenarios = ["accepted", "conflict", "cancel", "unknown"];
        foreach (var scenario in scenarios)
        {
            var run = Guid.NewGuid();
            var receipts = new List<(GatewayInferenceProvider.Invocation Request, string Stage, decimal Debit)>();
            var store = new FixtureStore { Now = previous.Now, Snapshot = previous.Snapshot };
            var clock = new FixtureClock(store.Now);
            var config = (JsonObject)settings.DeepClone();
            config.Remove("pythonRangeCheck");
            config["checks"] = new JsonArray("source-sha256");
            config["readPaths"] = new JsonArray("src/ranges.py", "src/bounds.py");
            config["writablePaths"] = config["readPaths"]!.DeepClone();
            config["parallelAuthorPaths"] = new JsonArray("src/bounds.py");
            config["expectedSourceSha256"] = JsonSerializer.SerializeToNode(files.ToDictionary(f => f.Key,
                f => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(f.Value)))));
            config["profile"] = StockEngineeringCatalog.QualifiedProfile;
            var runLimit = right.Service.MaximumUsd;
            var grants = new[] { left.Grant with { Run = run, MaximumRunUsd = runLimit },
                right.Grant with { Run = run, Role = "coauthor", MaximumRunUsd = runLimit } };
            config["gateways"] = JsonSerializer.SerializeToNode(new EngineeringGatewaySettings([left.Evidence, right.Evidence], grants),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            File.WriteAllText(path, config.ToJsonString());
            var catalog = StockEngineeringCatalog.Load(path, store, clock, left.Key);
            await using var registered = new ProviderRegistry();
            catalog.Register(registered);
            await using var registry = new ProviderRegistry();
            var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int entered = 0;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            foreach (var route in new[] { left, right })
            {
                var registration = registered.ListRegistered().Single(r => r.Capabilities.ProviderId == route.Grant.Provider);
                registry.Register(registration.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(
                    new GatewayInferenceProvider(route.Service, registration.Capabilities,
                        () => new FixtureGateway(route, receipts, Guid.Empty, Reply), () => route.Credential)), registration.MonetaryEvidence);
            }
            var engine = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, catalog, catalog,
                clock, backend: catalog.Verifier, outputs: artifacts, generatedCandidates: artifacts);
            Check((await engine.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default)).Job?.State ==
                ScheduledState.AwaitingClarification, "admitted parallel Build");
            var question = store.Snapshot.Clarifications.Last(c => c.JobId == run);
            Check((await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
                owner, new Dictionary<string, string> { ["acceptance"] = "regression" }))).Status == SchedulingStatus.Applied, "answer");
            var continuation = engine.ContinueAsync(workspace, task, owner, run, timeout.Token);
            try
            {
                var early = await Task.WhenAny(arrived.Task, continuation).WaitAsync(timeout.Token);
                Check(early == arrived.Task, "two independent author requests did not arrive");
                var graph = await engine.ReadGraphAsync(workspace, task, owner, run, default);
                Check(graph?.Stages.Count(s => s.State == "Dispatching" && s.Dispatch != null) == 2 &&
                    graph.Stages.Single(s => s.Role == "review") is { Job: null, Prerequisites: ["author", "coauthor"] },
                    "review raced unfinished authors");
                Check(await engine.ReadGraphAsync(workspace, task, Guid.NewGuid(), run, default) is null, "graph access");
                if (scenario == "cancel")
                {
                    Check((await engine.CancelAsync(workspace, task, owner, run, default)).Status == SchedulingStatus.Applied,
                        "parent cancellation failed");
                    var cancelled = await engine.ReadGraphAsync(workspace, task, owner, run, default);
                    Check(cancelled?.State == "Cancelled" && cancelled.Stages.Single(s => s.Role == "coauthor") is { } unpaid &&
                        unpaid.State == "ReconciliationRequired" && unpaid.Resources.Any(r => r.Kind == "MonetarySpend" && r.Held > 0),
                        "cancel released an in-flight monetary reservation");
                }
            }
            finally { release.TrySetResult(); }
            var (done, _) = await continuation;
            var reviewed = await engine.ReadReviewAsync(workspace, task, owner, run, default);
            foreach (var entry in store.Snapshot.Clarifications) VerifyCheckpointWire(entry);
            var final = (await engine.ReadGraphAsync(workspace, task, owner, run, default))!;
            var a = final.Stages.Single(s => s.Role == "author");
            var b = final.Stages.Single(s => s.Role == "coauthor");
            var rev = final.Stages.Single(s => s.Role == "review");
            Check(a.Provider == left.Grant.Provider && b.Provider == right.Grant.Provider &&
                a.Dispatch != b.Dispatch && a.Job != b.Job, "per-role routes and dispatch identities");
            if (scenario is "cancel" or "unknown")
            {
                Check(rev.Job == null && reviewed is null && b.Dispatch.HasValue, "blocked dependency reached review");
                var charge = b.Resources.Where(r => r.Kind == "MonetarySpend").ToArray();
                Check(charge.Length == 3 && charge.Any(r => r.Scope == "Workspace") && b.State == "ReconciliationRequired" && charge.All(r => r.Actual == null && r.Held > 0),
                    scenario + " paid sibling disposition " + b.State + "/" + b.Reason);
                Check(scenario == "cancel" ? final.State == "Cancelled" : a.State == "Completed", "sibling disposition");
                var before = Volatile.Read(ref entered);
                var restarted = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, catalog, catalog,
                    clock, backend: catalog.Verifier, outputs: artifacts, generatedCandidates: artifacts);
                await restarted.ContinueAsync(workspace, task, owner, run, default);
                var recovered = (await restarted.ReadGraphAsync(workspace, task, owner, run, default))!;
                Check(Volatile.Read(ref entered) == before && recovered.Stages.Single(s => s.Role == "coauthor").Dispatch == b.Dispatch &&
                    recovered.Stages.Single(s => s.Role == "review").Job == null, "restart retried unknown work");
                continue;
            }
            Check(b.Resources.Any(r => r.Kind == "MonetarySpend" && r.Held == 0 && r.Actual > 0), "paid coauthor settlement");
            if (scenario == "conflict")
                Check(done.Job?.State == ScheduledState.Rejected && reviewed is null && rev.Job == null && receipts.Count == 2,
                    "cross-partition proposal reached review");
            else
                Check(done.Job?.State == ScheduledState.Completed && reviewed?.Candidate.AuthorDispatch == a.Dispatch &&
                    reviewed!.Candidate.CoauthorDispatch == b.Dispatch && reviewed.Candidate.ReviewDispatch == rev.Dispatch &&
                    reviewed.Candidate.RequiredChecksPassed(["source-sha256"]) && reviewed.ReadChanges().Count == 2 &&
                    receipts.Count == 3, "combined verification, provenance and review");
            await engine.ContinueAsync(workspace, task, owner, run, default);
            Check(receipts.Count == (scenario == "conflict" ? 2 : 3), "parallel replay duplicated effect");

            async Task<string> Reply(JsonElement request)
            {
                if (request.GetProperty("stage").GetString() == "review-v2")
                {
                    var edits = request.GetProperty("edits").EnumerateArray().ToArray();
                    Check(edits.Length == 2 && edits.All(e => files[e.GetProperty("path").GetString()!] == e.GetProperty("utf8").GetString()),
                        "independent review did not receive reconciled candidate");
                    return JsonSerializer.Serialize(new { version = 2, policy = request.GetProperty("policy"),
                        diff = request.GetProperty("diff"), report = request.GetProperty("report"), disposition = "accept", findings = Array.Empty<string>() });
                }
                if (Interlocked.Increment(ref entered) == 2) arrived.TrySetResult();
                await release.Task.WaitAsync(timeout.Token);
                var writable = request.GetProperty("writable").EnumerateArray().Single();
                var name = writable.GetProperty("path").GetString()!;
                if (name == "src/bounds.py" && scenario is ("unknown" or "cancel"))
                    throw new HttpRequestException("Synthetic lost response after external dispatch.");
                if (name == "src/bounds.py" && scenario == "conflict") name = "src/ranges.py";
                var original = request.GetProperty("task").GetProperty("files").EnumerateArray().Single(f => f.GetProperty("path").GetString() == name);
                return JsonSerializer.Serialize(new { version = 2, policy = request.GetProperty("policy"),
                    baseRevision = request.GetProperty("baseRevision"), edits = new[] { new { path = name,
                    beforeSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original.GetProperty("text").GetString()!))),
                    utf8 = files[name] } } });
            }
        }
        Console.WriteLine($"Parallel engineering authors: {scenarios.Length} scenarios passed.");
    }
}
