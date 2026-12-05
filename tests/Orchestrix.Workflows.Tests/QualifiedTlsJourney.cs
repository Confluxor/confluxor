using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Workflows;

/// <summary>Real HTTPS recipients with the existing transactional test store. The Python harness provisions
/// only local fixture identities, Git objects, short-lived qualifications and synthetic intent authority.</summary>
internal static class QualifiedTlsJourney
{
    public static async Task RejectPeerAsync(string evidence, string trustKey, string endpoint)
    {
        var gateway = QualifiedGateway.Load(evidence, trustKey);
        if (gateway.Endpoint.Scheme != "https" || gateway.Endpoint.Host != "127.0.0.1" ||
            gateway.Endpoint.AbsoluteUri != endpoint) throw new Exception("TLS test requires its own loopback fixture.");
        await using var registry = new ProviderRegistry();
        gateway.Register(registry);
        var adapter = (GatewayInferenceProvider)await registry.AcquireAsync(gateway.Route.ProviderId, default);
        using var client = new HttpClient(adapter.CreateTransport()) { Timeout = TimeSpan.FromSeconds(5) };
        try { using var response = await client.GetAsync(gateway.Endpoint); }
        catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
        { return; }
        throw new Exception("Expected TLS peer rejection before HTTP.");
    }

    public static async Task RunAsync(string catalogFile, string trustKey, string endpoint)
    {
        var parameters = JsonSerializer.Deserialize(File.ReadAllBytes(catalogFile), StockEngineeringJson.Default.StockEngineeringSettings)!;
        var config = parameters.Gateways!;
        var endpoints = endpoint.Split(',').Select(value => new Uri(value)).ToArray();
        if (endpoints.Any(uri => uri.Scheme != "https" || uri.Host != "127.0.0.1" || uri.AbsolutePath != "/v1/dispatch") ||
            !endpoints.ToHashSet().SetEquals(config.EvidenceFiles.Select(path => QualifiedGateway.Load(path, trustKey).Endpoint)) ||
            parameters.NativeRoutes is { Length: > 0 }) throw new Exception("Fixture requires exact loopback routes.");
        var grant = config.Runs.Single(g => g.Role is null);
        var workspace = parameters.Workspace;
        var owner = grant.Member;
        var connection = new WorkSourceKey(workspace, parameters.Connection, parameters.Container);
        var utc = DateTimeOffset.UtcNow;
        var now = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
        var store = new FixtureStore { Now = now };
        var check = parameters.PythonRangeCheck!;
        string description = JsonSerializer.Serialize(new { operation = "include-lower-bound", path = check.Path, function = check.Function });
        await store.TransactAsync(tx =>
        {
            void Applied(SchedulingStatus s) { if (s != SchedulingStatus.Applied) throw new Exception("Synthetic intake " + s); }
            Applied(tx.BootstrapWorkspace(workspace, owner));
            Applied(tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 20, "Fixture")));
            tx.ConfigureWorkSources([new(connection, "fixture", TimeSpan.FromHours(1), [owner])]);
            Applied(tx.ApplyWorkSourcePage(connection, owner, 0, new([new("1", "TEST-1", "https://fixture.invalid/1",
                now, now, "v1", "Include lower endpoint", description, "open", ["engineer"])]), now, null));
            Applied(tx.SetSourceMapping(connection, owner, "engineer", owner, tx.ReadWorkSource(connection, owner)!.Version));
            foreach (var provider in config.Runs.Select(g => g.Provider).Distinct())
            foreach (var kind in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens, ResourceKind.LocalComputeSlots })
                Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, new(kind), 100000)).Status);
            foreach (var kind in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
                Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, new(kind), 100000)).Status);
            if (config.Runs.Any(g => g.Funding == nameof(ExecutionFunding.MeteredMonetary)))
            {
                Applied(tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, new(ResourceKind.MonetarySpend, "USD"), 10)).Status);
                foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
                    Applied(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : "fixture-metered",
                        new(ResourceKind.MonetarySpend, "USD"), 10)).Status);
            }
            return true;
        });
        // Share the task UUID chosen by the protocol fixture. No work, graph, review or settlement exists yet.
        var source = store.Snapshot.WorkSources.Single();
        store.Snapshot = store.Snapshot with { WorkSources = [source with { Tasks = [source.Tasks.Single() with { Id = grant.Task }] }] };
        var clock = new FixtureClock(now);
        var catalog = StockEngineeringCatalog.Load(catalogFile, store, clock, trustKey);
        await using var registry = new ProviderRegistry();
        catalog.Register(registry);
        var artifacts = new FileEngineeringCandidateStore(parameters.OutputDirectory);
        var workflow = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, catalog,
            catalog, clock, backend: catalog.Verifier, outputs: artifacts, generatedCandidates: artifacts);
        var result = await workflow.SubmitAsync(workspace, grant.Task, owner, grant.Run, WorkflowMode.Build, default);
        if (result.Job?.State != ScheduledState.AwaitingClarification)
            throw new Exception("TLS workflow admission " + result.Status + "/" + result.Reason);
        var question = store.Snapshot.Clarifications.Last(e => e.JobId == grant.Run);
        var answer = await store.TransactAsync(tx => tx.AnswerQuestion(grant.Run, question.Version,
            question.Inputs.Authority.Scope, owner, new Dictionary<string,string> { ["acceptance"] = "regression" }));
        if (answer.Status != SchedulingStatus.Applied) throw new Exception("TLS workflow answer " + answer.Status);
        var (completed, _) = await workflow.ContinueAsync(workspace, grant.Task, owner, grant.Run, default);
        var graph = await workflow.ReadGraphAsync(workspace, grant.Task, owner, grant.Run, default);
        if (graph?.State != "Completed" || await workflow.ReadReviewAsync(workspace, grant.Task, owner, grant.Run, default) is null)
            throw new Exception("TLS workflow " + completed.Status + "/" + completed.Reason + ", stages " +
                string.Join(", ", graph?.Stages.Select(s => s.Role + "=" + s.State + "/" + s.Reason) ?? []));
        var effects = graph.Stages.Where(s => s.Role is "author" or "review").ToArray();
        if (effects.Length != 2 || effects.Any(s => !s.TerminalConfirmed || s.Settlement is null || s.Claims != 1 ||
                s.Context is null || s.Resources.Any(r => r.Held != 0 || r.Actual == null) ||
                !s.Resources.Any(r => r.Kind == "OutputTokens" && r.Actual == 11) ||
                (s.Funding == "MeteredMonetary" && !s.Resources.Any(r => r.Kind == "MonetarySpend" && r.Actual == 0.25m))))
            throw new Exception("TLS workflow usage did not reconcile with both scoped receipts.");
        // Check the authoritative ledger before comparing the graph, including roles with no scheduled job.
        var ledger = store.Snapshot;
        foreach (var stage in effects)
        {
            var funding = config.Runs.Single(r => r.Role == stage.Role).Funding;
            var job = ledger.Jobs.Single(j => j.Work.Id == stage.Job);
            var holds = ledger.Reservations.Where(r => r.JobId == job.Work.Id)
                .Join(ledger.Accounts, r => r.AccountId, a => a.Definition.Id, (r, a) => (r, a.Definition))
                .Where(row => row.Definition.WorkspaceFundingOwner.HasValue &&
                    row.Definition.Resource.Kind == ResourceKind.MonetarySpend).ToArray();
            if (job.Work.Funding.ToString() != funding || stage.Funding != funding || stage.Dispatch != job.DispatchId)
                throw new Exception("Graph, job and configured role funding disagree for " + stage.Role);
            if (funding == nameof(ExecutionFunding.MeteredMonetary))
            {
                var (hold, account) = holds.Single();
                var settlement = ledger.Settlements.Single(s => s.Evidence.JobId == job.Work.Id);
                if (account.WorkspaceFundingOwner != workspace || account.Resource.Currency != "USD" ||
                    hold.Reserved != 1m || hold.Held != 0m || hold.Actual != 0.25m || !settlement.Evidence.TerminalConfirmed ||
                    settlement.Evidence.Observations.Single(o => o.Resource == account.Resource).Amount != hold.Actual)
                    throw new Exception("Incorrect stage reservation, workspace ownership or settlement for " + stage.Role);
                var projected = stage.Resources.Single(r => r.Scope == "Workspace" && r.Kind == "MonetarySpend");
                if ((projected.Reserved, projected.Held, projected.Actual) != (hold.Reserved, hold.Held, hold.Actual))
                    throw new Exception("Graph differs from workspace ledger for " + stage.Role);
            }
            else if (holds.Length != 0) throw new Exception("Workspace charged for " + funding);
        }
        foreach (var stage in graph.Stages.Where(s => s.Role.EndsWith("-revision", StringComparison.Ordinal)))
        {
            var planned = config.Runs.Single(r => r.Role == stage.Role);
            if (stage.PlannedFunding != planned.Funding || stage.Funding != nameof(ExecutionFunding.Unknown) ||
                stage.State != "NotRun" || stage.Job.HasValue || stage.Dispatch.HasValue || stage.Settlement.HasValue ||
                stage.Claims != 0 || !stage.Resources.IsEmpty)
                throw new Exception("Unscheduled revision has incorrect plan or execution evidence for " + stage.Role);
        }
        // The original installed client's funding predicate must identify exactly the metered executions.
        var charged = graph.Stages.Where(s => s.Funding == nameof(ExecutionFunding.MeteredMonetary)).Select(s => s.Role);
        var expected = effects.Where(s => config.Runs.Single(r => r.Role == s.Role).Funding == nameof(ExecutionFunding.MeteredMonetary))
            .Select(s => s.Role);
        if (!charged.SequenceEqual(expected))
            throw new Exception("Graph reports metered roles [" + string.Join(", ", charged) +
                "] for scheduled metered effects [" + string.Join(", ", expected) + "].");
        Console.WriteLine(JsonSerializer.Serialize(effects.ToDictionary(s => s.Role, s => new { dispatch = s.Dispatch })));
    }
}
