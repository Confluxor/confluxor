using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static partial class QualifiedCatalogJourney
{
    private static async Task ReviewedAuthorRoutingChecks(JsonObject config, List<Route> routes,
        StepInputAuthority actor, EngineeringWorkflowService workflow, FixtureStore db, FixtureExecutionPersistence executions,
        Guid workspace, Guid task, Guid owner, ECDsa signer, Func<JsonObject, StockEngineeringCatalog> load)
    {
        var approvals = new JsonObject();
        var durations = new Dictionary<string, TimeSpan>();
        foreach (var route in routes)
        {
            var run = route.Grant.Run;
            var prepared = await workflow.PrepareDraftAsync(workspace, task, owner, run, default);
            if (prepared == null) throw new Exception("Previously verified candidate did not produce a local approval manifest.");
            var seal = prepared.Seal();
            var approved = await workflow.ApproveDraftAsync(workspace, task, owner, run, seal, default);
            Check(approved.Status == Orchestrix.Core.Scheduling.SchedulingStatus.Applied, "exact local approval");
            var candidate = (await workflow.ReadReviewAsync(workspace, task, owner, run, default))!.Candidate;
            var execution = await executions.GetExecutionAsync(candidate.AuthorDispatch!.Value, default);
            durations[route.Grant.Provider] = execution!.Completion!.CoordinationDuration!.Value;
            approvals.Add(route.Grant.Provider, seal);
        }
        var next = Guid.NewGuid();
        var profile = (JsonObject)config.DeepClone();
        var gateway = profile["gateways"]!;
        gateway["routing"] = new JsonObject { ["version"] = "reviewed-author-v1", ["priority"] = "Latency",
            ["minimumReviewedFixtures"] = 1 };
        gateway["reviewedAuthorFixtures"] = new JsonArray(new JsonObject { ["sourceTask"] = task.ToString(),
            ["sourceRevision"] = actor.Scope.Revision, ["approvals"] = approvals });
        var newGrants = new JsonArray();
        foreach (var r in routes)
        {
            var grant = r.Grant with { Run = next, MaximumRunUsd = 1 };
            if (r.Service.Funding == ExecutionFunding.Local) newGrants.Add(Node(grant));
            newGrants.Add(Node(grant with { Role = "author" }));
        }
        gateway["runs"] = newGrants;
        var catalog = load(profile);
        var plan = await catalog.PrepareAsync(actor, WorkflowMode.Build, next, default);
        var role = await catalog.PrepareStageAsync(actor, Guid.NewGuid(), next, default, "author");
        var selected = plan?.Step.StageGraph?.Find("author")?.Provider;
        Check(selected is not null && durations[selected] == durations.Values.Min() && role?.Work.ProviderId == selected,
            "cohort selected the route with measured coordinator latency");
        var assessments = role!.Step.RoutingEvidence!.Assessments;
        Check(assessments.Length == routes.Count && assessments.All(a =>
            a.ReviewVersions.SequenceEqual([approvals[a.Route.ProviderId]!.GetValue<string>()]) &&
            a.AverageLatencyTicks == durations[a.Route.ProviderId].Ticks && a.AverageTotalTokens == 34 && a.ReviewedFixtures == 1),
            "routing evidence binds all exact independently approved source runs");
        var saved = db.Snapshot;
        var dispatch = saved.Clarifications.Last(c => c.Inputs.ContextReceipt is not null);
        VerifyCheckpointWire(dispatch with { Inputs = dispatch.Inputs with { RoutingEvidence = role.Step.RoutingEvidence } });
        db.Snapshot = saved with { DraftIntents = saved.DraftIntents.RemoveAt(0) };
        Check(await catalog.PrepareAsync(actor, WorkflowMode.Build, next, default) is null, "incomplete approval cohort");
        db.Snapshot = saved with { DraftIntents = [..saved.DraftIntents.Select(i => i with { ApprovedAt = db.Now.AddDays(-31) })] };
        Check(await catalog.PrepareAsync(actor, WorkflowMode.Build, next, default) is null, "stale approval cohort");
        db.Snapshot = saved;
        gateway["reviewedAuthorFixtures"]![0]!["sourceRevision"] = "other-revision";
        Check(await load(profile).PrepareAsync(actor, WorkflowMode.Build, next, default) is null, "stale source ticket");
        gateway["reviewedAuthorFixtures"]![0]!["sourceRevision"] = actor.Scope.Revision;
        var local = routes.Single(r => r.Service.Funding == ExecutionFunding.Local);
        var changed = QualifiedGatewayFixture.Write(Path.Combine(Path.GetDirectoryName(local.Evidence)!, "drift"),
            db.Now, "local", local.Grant.Provider, local.Grant.Model, p => p["modelRevision"] = "source-revision-2", signer);
        var replacement = Orchestrix.Worker.Inference.QualifiedGateway.Load(changed.Evidence, changed.PublicKey, new FixtureClock(db.Now));
        var files = gateway["evidenceFiles"]!.AsArray();
        files[files.IndexOf(files.Single(f => f!.GetValue<string>() == local.Evidence))] = changed.Evidence;
        foreach (var grant in newGrants.Where(g => g!["provider"]!.GetValue<string>() == local.Grant.Provider))
            grant!["qualificationSha256"] = replacement.EvidenceDigest;
        Check(await load(profile).PrepareAsync(actor, WorkflowMode.Build, next, default) is null,
            "unchanged model alias and new independently attested revision cannot reuse an old observation");
        Console.WriteLine("PASS approved author feedback, three measured routes, missing approval, stale approval, stale source and model drift");
        static JsonNode Node(EngineeringRunGrant g) => JsonSerializer.SerializeToNode(g,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
    }
}
