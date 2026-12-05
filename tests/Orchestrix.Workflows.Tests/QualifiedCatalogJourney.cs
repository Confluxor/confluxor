using System.Net;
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
    private sealed record Route(string Evidence, string Key, string Credential, QualifiedGateway Service, EngineeringRunGrant Grant);

    internal static async Task RunAsync(JsonObject settings, string path, FixtureStore seed, Guid workspace,
        Guid owner, Guid task, FileEngineeringCandidateStore artifacts)
    {
        var store = new FixtureStore { Now = seed.Now, Snapshot = seed.Snapshot };
        var clock = new FixtureClock(store.Now);
        var authority = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task, owner)!);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var routes = new List<Route>();
        foreach (var kind in new[] { "local", "prepaid", "metered" })
        {
            var fixture = QualifiedGatewayFixture.Write(Path.Combine(Path.GetDirectoryName(path)!, kind), store.Now,
                kind, provider: "qualified-" + kind, model: "source-model-v1", change: payload => payload["modelRevision"] = "source-revision-1", signer: signer);
            var service = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
            var grant = new EngineeringRunGrant(Guid.NewGuid(), owner, task, authority.Scope.Revision, "Build",
                service.Route.ProviderId, service.Route.Model, service.Funding.ToString(), service.Recipient,
                service.EvidenceDigest, 4 * service.MaximumUsd, service.ExpiresAt);
            routes.Add(new(fixture.Evidence, fixture.PublicKey, fixture.Credential, service, grant));
        }

        JsonObject Config(IEnumerable<Route> selected)
        {
            var config = (JsonObject)settings.DeepClone();
            config["profile"] = StockEngineeringCatalog.QualifiedProfile;
            config["gateways"] = JsonSerializer.SerializeToNode(new EngineeringGatewaySettings(
                selected.Select(r => r.Evidence).ToArray(), selected.Select(r => r.Grant).ToArray()),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            return config;
        }

        var history = new FixtureExecutionPersistence();
        StockEngineeringCatalog Load(JsonObject config, FixtureStore? selectedStore = null)
        {
            File.WriteAllText(path, config.ToJsonString());
            return StockEngineeringCatalog.Load(path, selectedStore ?? store, clock, routes[0].Key, history);
        }

        var config = Config(routes);
        await QualifiedRoutingChecks.RunAsync(config, authority, c => Load(c));
        await EngineeringFallbackChecks.RunAsync(config, (c, isolated) => Load(c, isolated), store, workspace, task, owner);
        foreach (var (field, value) in new[] { ("recipient", "another/recipient"), ("provider", "other"), ("funding", "Subscription"),
                                               ("model", "other-model"), ("qualificationSha256", new string('0', 64)) })
        {
            var invalid = (JsonObject)config.DeepClone();
            invalid["gateways"]!["runs"]![0]![field] = value;
            try { _ = Load(invalid); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Unqualified run grant accepted: " + field);
        }

        foreach (var r in routes)
        {
            var only = Load(Config([r]));
            await using var inventory = new ProviderRegistry();
            only.Register(inventory);
            var registration = inventory.ListRegistered().Single();
            Check(registration.Enabled && registration.Capabilities.ProviderId == r.Grant.Provider &&
                registration.Capabilities.Funding == r.Service.Funding, "single-provider topology");
            Check(await only.PrepareAsync(authority, WorkflowMode.Build, r.Grant.Run, default) is not null, "exact grant");
            foreach (var other in routes.Where(o => o != r))
                Check(await only.PrepareAsync(authority, WorkflowMode.Build, other.Grant.Run, default) is null, "cross-run fallback");
        }

        var analyzes = routes.ToDictionary(r => r.Grant.Provider, r => r.Grant with { Run = Guid.NewGuid(), Mode = "Analyze",
            MaximumRunUsd = r.Service.MaximumUsd });
        foreach (var grant in analyzes.Values)
            config["gateways"]!["runs"]!.AsArray().Add(JsonSerializer.SerializeToNode(grant,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var unavailableRun = Guid.NewGuid();
        var unavailableGrant = routes[0].Grant with { Run = unavailableRun, Mode = "Analyze" };
        config["gateways"]!["runs"]!.AsArray().Add(JsonSerializer.SerializeToNode(unavailableGrant,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var head = File.ReadAllText(Path.Combine(settings["bareRepository"]!.GetValue<string>(), "HEAD")).Trim();
        Check(head.StartsWith("ref: refs/heads/", StringComparison.Ordinal), "disposable Git default branch");
        config["draftTarget"] = new JsonObject { ["repositoryId"] = "42", ["repository"] = "fixture/repo",
            ["targetBranch"] = head["ref: refs/heads/".Length..], ["reviewers"] = new JsonArray(owner.ToString()) };
        var catalog = Load(config);
        await using var installed = new ProviderRegistry();
        catalog.Register(installed);
        Check(installed.ListRegistered().Select(r => r.Capabilities.ProviderId).ToHashSet()
            .SetEquals(routes.Select(r => r.Grant.Provider)), "mixed exact registrations");
        foreach (var invalid in new[] { authority with { Requester = Guid.NewGuid() },
                   authority with { Scope = authority.Scope with { Task = Guid.NewGuid().ToString() } },
                   authority with { Scope = authority.Scope with { Workspace = Guid.NewGuid().ToString() } },
                   authority with { Scope = authority.Scope with { Revision = "other" } } })
            Check(await catalog.PrepareAsync(invalid, WorkflowMode.Build, routes[0].Grant.Run, default) == null, "scope mismatch");
        Check(await catalog.PrepareAsync(authority, WorkflowMode.Assist, routes[0].Grant.Run, default) == null, "mode mismatch");

        var nearExpiry = (JsonObject)config.DeepClone();
        nearExpiry["gateways"]!["runs"]![0]!["expiresAt"] = store.Now.AddSeconds(2);
        Check(await Load(nearExpiry).PrepareAsync(authority, WorkflowMode.Build, routes[0].Grant.Run, default) == null,
            "grant expires during dispatch window");
        catalog = Load(config);
        var effects = new List<(GatewayInferenceProvider.Invocation Request, string Stage, decimal Debit)>();
        ProviderRegistry SyntheticRegistry(ProviderRegistry registrations, IEnumerable<Route> selected)
        {
            var synthetic = new ProviderRegistry();
            foreach (var route in selected)
            {
                var registered = registrations.ListRegistered().Single(x => x.Capabilities.ProviderId == route.Grant.Provider);
                synthetic.Register(registered.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(
                    new GatewayInferenceProvider(route.Service, registered.Capabilities,
                        () => new FixtureGateway(route, effects, unavailableRun), () => route.Credential)), registered.MonetaryEvidence);
            }
            return synthetic;
        }
        await using var registry = SyntheticRegistry(installed, routes);
        await store.TransactAsync(tx =>
        {
            var limits = new[] { new ResourceKey(ResourceKind.ConcurrentExecutions), new(ResourceKind.OutputTokens),
                new(ResourceKind.LocalComputeSlots), new(ResourceKind.PrepaidDebit, "USD"), new(ResourceKind.MonetarySpend, "USD") };
            foreach (var resource in limits.Where(k => k.Kind is ResourceKind.PrepaidDebit or ResourceKind.MonetarySpend))
                Check(tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, resource, 100000)).Status ==
                    SchedulingStatus.Applied, "workspace allowance");
            foreach (var r in routes)
            foreach (var resource in limits)
                Check(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, r.Grant.Provider, resource, 100000)).Status
                      == SchedulingStatus.Applied, "provider capacity");
            foreach (var resource in limits.Where(k => k.Kind is ResourceKind.PrepaidDebit or ResourceKind.MonetarySpend or ResourceKind.LocalComputeSlots))
                Check(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 100000)).Status
                      == SchedulingStatus.Applied, "global capacity");
            return true;
        });
        var drafts = new StockDraftArtifacts(catalog, artifacts);
        var engine = new EngineeringWorkflowService(store, history, registry, catalog, catalog,
            clock, backend: catalog.Verifier, gitReviews: drafts, outputs: artifacts, generatedCandidates: drafts);
        var missing = Guid.NewGuid();
        var denied = await engine.SubmitAsync(workspace, task, owner, missing, WorkflowMode.Build, default);
        Check(denied.Status == SchedulingStatus.Denied && !store.Snapshot.Jobs.Any(j => j.Work.Id == missing) &&
            effects.Count == 0, "missing run cannot trigger admission or fallback");
        foreach (var route in routes)
        {
            var resources = store.Snapshot.Accounts.Where(a =>
                (a.Definition.Scope != CapacityScope.Provider || a.Definition.ScopeId == route.Grant.Provider) &&
                (a.Definition.Resource.Kind != ResourceKind.MonetarySpend || route.Service.Funding == ExecutionFunding.MeteredMonetary) &&
                (a.Definition.Resource.Kind != ResourceKind.PrepaidDebit || route.Service.Funding == ExecutionFunding.PrepaidMonetaryCredit));
            var isolated = new FixtureStore { Now = store.Now, Snapshot = store.Snapshot with { Accounts = [.. resources] } };
            var only = Load(Config([route]), isolated);
            await using var oneRegistration = new ProviderRegistry();
            only.Register(oneRegistration);
            await using var oneTransport = SyntheticRegistry(oneRegistration, [route]);
            var singleEngine = new EngineeringWorkflowService(isolated, new FixtureExecutionPersistence(), oneTransport,
                only, only, clock, backend: only.Verifier, outputs: artifacts, generatedCandidates: artifacts);
            await Build(singleEngine, isolated, route);
        }
        foreach (var route in routes) await Build(engine, store, route);
        await ReviewedAuthorRoutingChecks(config, routes, authority, engine, store, history, workspace, task, owner, signer, c => Load(c));
        await NativeFinancialJourney(settings, path, store, workspace, task, owner, artifacts);
        await ParallelAuthors(settings, path, store, workspace, task, owner, routes, artifacts);

        foreach (var r in routes)
        {
            var run = analyzes[r.Grant.Provider].Run;
            Check((await engine.SubmitAsync(workspace, task, owner, run, WorkflowMode.Analyze, default)).Job?.State
                == ScheduledState.AwaitingClarification, "independent Analyze admission");
            var q = store.Snapshot.Clarifications.Last(e => e.JobId == run);
            Check((await store.TransactAsync(tx => tx.AnswerQuestion(run, q.Version, q.Inputs.Authority.Scope,
                owner, new Dictionary<string, string> { ["acceptance"] = "regression" }))).Status == SchedulingStatus.Applied, "Analyze answer");
            var before = effects.Count;
            var (analyzed, output) = await engine.ContinueAsync(workspace, task, owner, run, default);
            Check(analyzed.Job?.State == ScheduledState.Completed && output is EngineeringModeOutput.Analysis analysis &&
                analysis.Findings.SequenceEqual(["Inspect src/ranges.py"]) && effects.Count == before + 1 &&
                effects[^1].Request.Provider == r.Grant.Provider && effects[^1].Request.Scope.WorkId == run,
                $"Analyze outcome {r.Grant.Provider} {analyzed.Status}/{analyzed.Reason}");
        }

        int priorEffects = effects.Count;
        Check((await engine.SubmitAsync(workspace, task, owner, unavailableRun, WorkflowMode.Analyze, default)).Job?.State
            == ScheduledState.AwaitingClarification, "admit explicit local Analyze");
        var waiting = store.Snapshot.Clarifications.Last(e => e.JobId == unavailableRun);
        Check((await store.TransactAsync(tx => tx.AnswerQuestion(unavailableRun, waiting.Version, waiting.Inputs.Authority.Scope,
            owner, new Dictionary<string, string> { ["acceptance"] = "regression" }))).Status == SchedulingStatus.Applied,
            "authorise local Analyze");
        await engine.ContinueAsync(workspace, task, owner, unavailableRun, default);
        await engine.ContinueAsync(workspace, task, owner, unavailableRun, default);
        Check(effects.Count == priorEffects + 1 && effects[^1].Request.Scope.WorkId == unavailableRun &&
            effects[^1].Request.Provider == routes[0].Grant.Provider &&
            store.Snapshot.Jobs.Single(j => j.Work.Id == unavailableRun).State == ScheduledState.ReconciliationRequired,
            "lost local Analyze must retain uncertainty without paid fallback");
        async Task Build(EngineeringWorkflowService workflow, FixtureStore db, Route r)
        {
            var run = r.Grant.Run;
            var submitted = await workflow.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default);
            Check(submitted.Job?.State == ScheduledState.AwaitingClarification, "Build admission " + submitted);
            var question = db.Snapshot.Clarifications.Last(e => e.JobId == run);
            Check((await db.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
                owner, new Dictionary<string, string> { ["acceptance"] = "regression" }))).Status == SchedulingStatus.Applied, "answer");
            int before = effects.Count;
            var (done, _) = await workflow.ContinueAsync(workspace, task, owner, run, default);
            var review = await workflow.ReadReviewAsync(workspace, task, owner, run, default);
            var children = db.Snapshot.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:")).ToArray();
            var calls = effects.Skip(before).ToArray();
            Check(done.Job?.State == ScheduledState.Completed && review != null, "Build " + r.Grant.Provider +
                $" {done.Status}/{done.Reason}, calls={calls.Length}, children=" + string.Join(',', children.Select(c => $"{c.State}/{c.Reason}")));
            Check(calls.Select(c => c.Stage).SequenceEqual(["author-v2", "review-v2"]) &&
                calls.All(c => c.Request.Provider == r.Grant.Provider && c.Request.Scope.Task == task.ToString() &&
                    c.Request.Scope.Member == owner && c.Request.Scope.Revision == authority.Scope.Revision &&
                    c.Request.Scope.Workspace == workspace && c.Request.Recipient == r.Grant.Recipient) &&
                children.Length == 2 && children.All(j => j.TerminalConfirmed && j.State == ScheduledState.Completed &&
                    j.Work.Funding == r.Service.Funding && calls.Count(c => c.Request.Scope.Dispatch == j.DispatchId &&
                    c.Request.Scope.WorkId == j.Work.Id) == 1), "attributable child stages");
            Check(review!.Candidate.AuthorDispatch == calls[0].Request.Scope.Dispatch &&
                review.Candidate.ReviewDispatch == calls[1].Request.Scope.Dispatch &&
                review.Candidate.RequiredChecksPassed([PythonRangeBuildVerifier.CheckName]), "exact independent review");
            foreach (var child in children)
            {
                var debit = calls.Single(c => c.Request.Scope.Dispatch == child.DispatchId).Debit;
                var resource = r.Service.Funding switch { ExecutionFunding.Local => ResourceKind.LocalComputeSlots,
                    ExecutionFunding.PrepaidMonetaryCredit => ResourceKind.PrepaidDebit, _ => ResourceKind.MonetarySpend };
                var reservations = db.Snapshot.Reservations.Where(h => h.JobId == child.Work.Id &&
                    db.Snapshot.Accounts.Single(a => a.Definition.Id == h.AccountId).Definition.Resource.Kind == resource).ToArray();
                Check(reservations.Length == (resource == ResourceKind.LocalComputeSlots ? 2 : 3) && reservations.All(h => h.Held == 0 && h.Actual == debit && h.Reserved == (debit > 0 ? calls[0].Request.MaximumUsd : 1)),
                    "actual charge by funding " + resource);
                var tokenHolds = db.Snapshot.Reservations.Where(h => h.JobId == child.Work.Id &&
                    db.Snapshot.Accounts.Single(a => a.Definition.Id == h.AccountId).Definition.Resource.Kind == ResourceKind.OutputTokens).ToArray();
                Check(tokenHolds.Length == 2 && tokenHolds.All(h => h.Actual == 11 && h.Held == 0), "wire usage settlement");
            }
            await workflow.ContinueAsync(workspace, task, owner, run, default);
            Check(effects.Count == before + 2, "completed Build replayed");
        }
    }

    private static void Check(bool ok, string context)
    {
        if (!ok) throw new Exception("Qualified catalog fixture: " + context);
    }

    private sealed class FixtureGateway(Route route,
        List<(GatewayInferenceProvider.Invocation Request, string Stage, decimal Debit)> receipts, Guid unavailableRun, Func<JsonElement, Task<string>>? stageResponse = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var wire = await request.Content!.ReadAsByteArrayAsync(token);
            var call = JsonSerializer.Deserialize<GatewayInferenceProvider.Invocation>(wire, QualifiedGateway.Json)!;
            Check(call.Qualification == route.Service.EvidenceDigest && call.MaximumUsd == route.Service.MaximumUsd &&
                call.Model == route.Grant.Model && call.Recipient == route.Grant.Recipient, "gateway invocation scope");
            if (call.Scope.WorkId == unavailableRun)
            {
                receipts.Add((call, "unavailable", 0));
                return new(HttpStatusCode.ServiceUnavailable);
            }
            using var doc = JsonDocument.Parse(call.Input);
            string stage, response;
            if (doc.RootElement.TryGetProperty("stage", out var stageValue))
            {
                stage = stageValue.GetString()!;
                if (stageResponse is not null) response = await stageResponse(doc.RootElement);
                else Check(GeneratedRehearsalResponses.TryRespond(call.Input, out response), "fixture source response");
            }
            else
            {
                stage = doc.RootElement.GetProperty("mode").GetString()!;
                Check(stage == "Analyze", "unexpected fixture mode");
                var file = doc.RootElement.GetProperty("files")[0].GetProperty("path").GetString();
                response = JsonSerializer.Serialize(new { findings = new[] { "Inspect " + file },
                    breakdown = new[] { "Inspect the lower-bound comparison" }, reproduction = new[] { "Choose value equal to lower" },
                    acceptance = new[] { "Accept the inclusive lower endpoint" }, risks = new[] { "Upper bound must remain exclusive" },
                    automationVersusAssistance = "Review the candidate" });
            }
            var debit = call.MaximumUsd == 0 ? 0 : 0.25m;
            lock (receipts) receipts.Add((call, stage, debit));
            var receipt = new GatewayInferenceProvider.Receipt(1, call.Scope.Dispatch, Convert.ToHexString(SHA256.HashData(wire)),
                call.Model, call.Funding, call.PriceVersion, "USD", debit, response, 23, 0, null, 11, null);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(receipt, QualifiedGateway.Json),
                Encoding.UTF8, "application/json") };
        }
    }
}
