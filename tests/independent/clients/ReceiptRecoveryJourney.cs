using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

internal sealed class ReceiptRecoveryJourney(Guid workspace, Guid other, Guid job, Guid dispatch, long version)
{
    public static async Task<ReceiptRecoveryJourney> MapAsync(WebApplication app, ManagementIdentity identity, Guid actor,
        Guid other, FixtureStore selection)
    {
        var workspace = Guid.NewGuid();
        await selection.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor));
        var store = new FixtureStore();
        var now = store.Now;
        await store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, actor);
            tx.BootstrapWorkspace(other, Guid.NewGuid());
            var resource = new ResourceKey(ResourceKind.ConcurrentExecutions);
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 2));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", resource, 2));
            return 0;
        });
        var work = new ScheduledWork(Guid.NewGuid(), "fixture", "recovery", "project", "fixture", "v1", ExecutionFunding.Local, [], now);
        var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
        var inputs = new ScheduledStepInputs(new(1,"p","step",WorkflowMode.Analyze,[WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
            [new("approved","Approved?",TimeSpan.FromHours(1),[new(ContextOrigin.Repository, "fixture")],["yes"])]),
            new(scope, actor, actor, []), "checkpoint", [new(scope,"approved","yes",new(ContextOrigin.Repository,"fixture",now,"v1"))]);
        var scheduler = new DurableScheduling(store);
        if ((await scheduler.EnqueueWorkspaceAsync(work, inputs)).Status != SchedulingStatus.Applied)
            throw new InvalidOperationException("Missing recovery fixture admission.");
        var lease = (await scheduler.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Job!;
        var dispatch = Guid.NewGuid();
        if ((await scheduler.DispatchGovernedAsync(lease, dispatch, inputs)).Status != SchedulingStatus.Applied)
            throw new InvalidOperationException("Missing recovery fixture intent.");
        var interrupted = (await scheduler.CancelAsync(work.Id)).Job!;
        var receipt = new ExecutionRecord(dispatch, work.TaskId, work.ProjectId, work.ProviderId, ExecutionMode.PureInference, now)
            .Finish(1, now, ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.BudgetDenied, CoordinationReason.BudgetPolicy,
                [], TimeSpan.Zero, new() { Attempts=0 }), false));
        ReconciliationApi.Map(app, new(store, (id, _) => Task.FromResult(id == dispatch ? receipt : null), new FixtureClock(now)),
            identity, _ => CryptoEvidence.VerifiedClassical);
        return new(workspace, other, work.Id, dispatch, interrupted.Version);
    }

    public async Task CheckAsync(EngineerClient cli, HttpClient http)
    {
        string List(Guid id) => $"/api/v1/workspaces/{id:D}/reconciliation";
        var path = List(workspace) + $"/{job:D}/receipts/{dispatch:D}?version={version}";
        if ((await http.GetAsync(List(other))).StatusCode != HttpStatusCode.NotFound ||
            (await http.PostAsync(List(other)+$"/{job:D}/receipts/{dispatch:D}?version={version}", null)).StatusCode != HttpStatusCode.NotFound ||
            !(await http.GetStringAsync(List(workspace))).Contains(dispatch.ToString("D"), StringComparison.Ordinal) ||
            !await cli.SelectWorkspaceAsync(workspace) || await cli.ExecuteAsync(["recovery","list"], true, true) != 0 ||
            (await http.PostAsync(path+"&amount=0",null)).StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException("Recovery authority or command contract changed.");
        if (await cli.ExecuteAsync(["recovery","resolve",job.ToString(),dispatch.ToString(),version.ToString()], true, true) != 0 ||
            !(await (await http.PostAsync(path,null)).Content.ReadAsStringAsync()).Contains("AlreadyApplied",StringComparison.Ordinal) ||
            (await http.GetStringAsync(List(workspace))) != "[]" || !await cli.SelectWorkspaceAsync(other))
            throw new InvalidOperationException("Recorded receipt failed to resolve or replay safely.");
        Console.WriteLine("PASS receipt recovery API and CLI: scoped list, cross-tenant denial, ignored-client-data rejection, resolution and replay.");
    }
}
