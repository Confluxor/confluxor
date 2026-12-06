using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

internal static class ReceiptRecoveryChecks
{
    public static async Task RunAsync()
    {
        var f = await Fixture.CreateAsync();
        var work = await f.Enqueue(20);
        var leased = (await f.Acquire(work.Id)).Job!;
        var intent = (await f.Dispatch(leased)).Job!;
        var dispatch = intent.DispatchId!.Value;
        await f.RestartAsync(); // Lost settlement acknowledgement / interrupted scheduler process.
        Check(await f.Scheduler.RecoverAsync() == 1);
        var initial = new ExecutionRecord(dispatch, work.TaskId, work.ProjectId, work.ProviderId, ExecutionMode.PureInference, f.Time);
        ExecutionRecord? current = null;
        var reads = 0;
        var service = new WorkspaceReconciliation(f.Store, (_, _) => { reads++; return Task.FromResult(current); }, new Clock(f.Time));
        var cases = await service.ListAsync(f.Workspace, f.Admin, Guid.Empty, 20, default);
        var item = cases!.Value.Single();
        Task<ReceiptResolution> Resolve() => service.ResolveAsync(f.Workspace, f.Admin, work.Id, dispatch, item.Version, default);
        Check(item.Job == work.Id && item.Dispatch == dispatch);
        Check(await service.ListAsync(f.Workspace, f.Other, Guid.Empty, 20, default) is null);
        var otherWorkspace = Guid.NewGuid();
        await f.Store.TransactAsync(tx => tx.BootstrapWorkspace(otherWorkspace, f.Admin));
        Check((await service.ResolveAsync(otherWorkspace, f.Admin, work.Id, dispatch, item.Version, default)).Status == SchedulingStatus.NotFound);
        Check((await service.ResolveAsync(f.Workspace, f.Other, work.Id, dispatch, item.Version, default)).Status == SchedulingStatus.NotFound);
        Check((await service.ResolveAsync(f.Workspace, f.Admin, work.Id, Guid.NewGuid(), item.Version, default)).Status == SchedulingStatus.Conflict);
        Check(reads == 0);
        Check((await Resolve()).Status == SchedulingStatus.Conflict); // Missing response is ambiguous.
        current = initial.Start(1, Guid.NewGuid(), f.Time);
        Check((await Resolve()).Status == SchedulingStatus.Conflict); // A transmitted intent is no use receipt.
        current = current.Finish(2, f.Time, ExecutionCompletion.Interrupted());
        Check((await Resolve()).Status == SchedulingStatus.Conflict);
        Check(await f.Balance() is { AvailableUsd:30, UnresolvedUsd:20, SettledUsd:0 });

        var successful = ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.Succeeded, CoordinationReason.Completed,
            [], TimeSpan.Zero, new() { Attempts = 1, MeteredSpend = new(12, "USD") }) { ProviderStatus = ExecutionStatus.Succeeded }, false);
        current = new ExecutionRecord(dispatch, "other-task", work.ProjectId, work.ProviderId, ExecutionMode.PureInference, f.Time)
            .Start(1, Guid.NewGuid(), f.Time).Finish(2, f.Time, successful);
        Check((await Resolve()).Status == SchedulingStatus.Conflict);
        current = initial.Start(1, Guid.NewGuid(), f.Time).Finish(2, f.Time, successful);
        var results = await Task.WhenAll(Task.Run(Resolve), Task.Run(Resolve));
        Check(results.Count(r => r.Status == SchedulingStatus.Applied) == 1 && results.Count(r => r.Status == SchedulingStatus.AlreadyApplied) == 1);
        Check(results.All(r => r.State == ScheduledState.Completed));
        Check(await f.Balance() is { AvailableUsd:38, UnresolvedUsd:0, SettledUsd:12 });
        Check((await f.Store.ReadAsync()).Settlements.Single().Evidence.EvidenceReference == $"resolution:{dispatch:N}:{item.Version}:{f.Admin:N}");
        Check((await service.ListAsync(f.Workspace, f.Admin, Guid.Empty, 20, default))!.Value.IsEmpty);

        work = await f.Enqueue(20);
        intent = (await f.Dispatch((await f.Acquire(work.Id)).Job!)).Job!;
        dispatch = intent.DispatchId!.Value;
        await f.Scheduler.CancelAsync(work.Id);
        item = (await service.ListAsync(f.Workspace, f.Admin, Guid.Empty, 20, default))!.Value.Single();
        current = new ExecutionRecord(dispatch, work.TaskId, work.ProjectId, work.ProviderId, ExecutionMode.PureInference, f.Time)
            .Finish(1, f.Time, ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.BudgetDenied, CoordinationReason.BudgetPolicy,
                [], TimeSpan.Zero, new() { Attempts = 0 }), false));
        var revoking = new WorkspaceReconciliation(f.Store, async (_, _) =>
        {
            await f.Store.TransactAsync(tx => tx.ChangeMembership(f.Workspace, f.Admin, f.Other, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator));
            await f.Store.TransactAsync(tx => tx.ChangeMembership(f.Workspace, f.Other, f.Admin, 1, MembershipChange.Disable));
            return current;
        }, new Clock(f.Time));
        Check((await revoking.ResolveAsync(f.Workspace, f.Admin, work.Id, dispatch, item.Version, default)).Status == SchedulingStatus.NotFound);
        Check((await service.ResolveAsync(f.Workspace, f.Other, work.Id, dispatch, item.Version, default)).Status == SchedulingStatus.Applied);
        Check((await f.Store.ReadAsync()).Settlements.Count(s => s.Evidence.Id == dispatch) == 1);
        work = await f.Enqueue(20);
        intent = (await f.Dispatch((await f.Acquire(work.Id)).Job!)).Job!;
        dispatch = intent.DispatchId!.Value;
        await f.Scheduler.CancelAsync(work.Id);
        item = (await service.ListAsync(f.Workspace, f.Other, Guid.Empty, 20, default))!.Value.Single();
        current = new ExecutionRecord(dispatch, work.TaskId, work.ProjectId, work.ProviderId, ExecutionMode.PureInference, f.Time)
            .Start(1, Guid.NewGuid(), f.Time).Finish(2, f.Time, ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.Succeeded,
                CoordinationReason.Completed, [], TimeSpan.Zero, new() { Attempts = 1 }) { ProviderStatus = ExecutionStatus.Succeeded }, false));
        var partial = await service.ResolveAsync(f.Workspace, f.Other, work.Id, dispatch, item.Version, default);
        Check(partial is { Status: SchedulingStatus.Applied, State: ScheduledState.ReconciliationRequired });
        Check(await f.Balance() is { UnresolvedUsd:20, SettledUsd:12 });
        Check((await service.ResolveAsync(f.Workspace, f.Other, work.Id, dispatch, item.Version + 1234, default)).Status == SchedulingStatus.Conflict);
        var late = f.Evidence(work.Id, 8);
        Check((await f.Scheduler.ReconcileAsync(late)).Job?.State == ScheduledState.Completed);
        Check((await f.Scheduler.ReconcileAsync(late)).Status == SchedulingStatus.AlreadyApplied);
        Check((await f.Scheduler.ReconcileAsync(f.Evidence(work.Id, 9))).Status == SchedulingStatus.Conflict);
        Check(await f.Balance() is { UnresolvedUsd:0, SettledUsd:20 });
        Console.WriteLine("PASS receipt-only operator resolution, independent tenants, fencing, concurrent replay, known zero and revocation during recovery.");

        static void Check(bool pass, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        { if (!pass) throw new InvalidOperationException($"Recovery case failed at line {line}."); }
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
