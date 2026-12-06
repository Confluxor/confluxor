using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class EngineeringFallbackChecks
{
    internal static async Task RunAsync(JsonObject source, Func<JsonObject, FixtureStore, StockEngineeringCatalog> load,
        FixtureStore seed, Guid workspace, Guid task, Guid member)
    {
        var store = new FixtureStore { Snapshot = seed.Snapshot, Now = seed.Now };
        var config = (JsonObject)source.DeepClone();
        var grants = config["gateways"]!["runs"]!.AsArray();
        foreach (var node in grants)
        {
            node!["mode"] = "Analyze";
            node["maximumRunUsd"] = node["provider"]!.GetValue<string>() == "qualified-local" ? 0 : 1;
        }
        var local = grants.Single(g => g!["provider"]!.GetValue<string>() == "qualified-local")!;
        var paid = grants.Single(g => g!["provider"]!.GetValue<string>() == "qualified-metered")!;
        var previous = Guid.Parse(local["run"]!.GetValue<string>());
        var replacement = Guid.Parse(paid["run"]!.GetValue<string>());
        paid["fallbackFrom"] = previous;
        bool invalid = false;
        try { load(config, store); }
        catch (InvalidDataException) { invalid = true; }
        if (!invalid) throw new Exception("Paid fallback lacked a separate grant.");
        paid["allowPaidFallback"] = true;
        var second = Guid.NewGuid();
        var duplicate = paid.DeepClone();
        duplicate["run"] = second;
        grants.Add(duplicate);
        var catalog = load(config, store);
        await using var registry = new ProviderRegistry();
        catalog.Register(registry);
        var scheduler = new DurableScheduling(store);
        var registration = new RegistrationScopeChecks(store);
        var service = new EngineeringWorkflowService(registration, new FixtureExecutionPersistence(), registry, catalog, catalog,
            new FixtureClock(store.Now), backend: catalog.Verifier);
        Task<SchedulingResult> Submit(Guid id) => service.SubmitAsync(workspace, task, member, id, WorkflowMode.Analyze, default);
        if ((await Submit(previous)).Job?.State != ScheduledState.AwaitingClarification ||
            (await Submit(replacement)).Status != SchedulingStatus.Denied)
            throw new Exception("Fallback allowed while the predecessor remained eligible.");
        registration.Require(replacement, workspace, task, previous, true, member);
        await scheduler.CancelAsync(previous);
        if ((await Submit(replacement)).Job?.State != ScheduledState.AwaitingClarification ||
            (await Submit(second)).Status != SchedulingStatus.Denied ||
            store.Snapshot.Clarifications.Last(e => e.JobId == replacement).Inputs.FallbackFrom != previous ||
            store.Snapshot.Jobs.Any(j => j.DispatchId.HasValue && (j.Work.Id == previous || j.Work.Id == replacement)))
            throw new Exception("Fallback failed to bind exactly one replacement without an external effect.");
        registration.Require(second, workspace, task, previous, true, member);
        Console.WriteLine("Governed fallback: explicit paid authority, terminal predecessor and single successor passed.");
    }
}
