using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal static class WorkspaceFundingChecks
{
    public static async Task RunAsync()
    {
        foreach (var funding in new[] { ExecutionFunding.MeteredMonetary, ExecutionFunding.PrepaidMonetaryCredit })
            await ExerciseAsync(funding);
        Console.WriteLine("PASS 2 workspace funding journeys with shared reservations, retained uncertainty and legacy accounting");
    }

    private static async Task ExerciseAsync(ExecutionFunding funding)
    {
        var store = new FixtureStore();
        var scheduling = new DurableScheduling(store);
        var workspace = Guid.NewGuid();
        var other = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var cost = new ResourceKey(funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend : ResourceKind.PrepaidDebit, "USD");
        var slot = new ResourceKey(ResourceKind.ConcurrentExecutions);
        var ceiling = CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, cost, 3m);
        await store.TransactAsync(tx =>
        {
            foreach (var tenant in new[] { workspace, other })
            {
                tx.BootstrapWorkspace(tenant, admin);
                foreach (var member in new[] { first, second })
                {
                    tx.ChangeMembership(tenant, admin, member, 0, MembershipChange.Invite);
                    tx.ChangeMembership(tenant, member, member, 1, MembershipChange.Accept);
                    tx.ChangeMemberCredit(tenant, admin, member, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "fixture"));
                }
            }
            foreach (var resource in new[] { cost, slot })
            {
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 50));
                foreach (var provider in new[] { "first", "second" })
                    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, resource, 50));
            }
            return tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), other, cost, 3m));
        });
        var a = await Enqueue(workspace, first, "first");
        var b = await Enqueue(workspace, second, "second");
        var independent = await Enqueue(other, first, "first");
        Require((await Acquire(a)).Reason == SchedulingReason.MissingCapacity, "another workspace authorised a lease");
        Require((await scheduling.ConfigureAsync(ceiling)).Status == SchedulingStatus.Applied, "configure workspace");
        Require((await scheduling.ConfigureAsync(ceiling)).Status == SchedulingStatus.AlreadyApplied, "workspace replay");
        Require((await scheduling.ConfigureAsync(ceiling with { Id = Guid.NewGuid(), Limit = 100 })).Status ==
            SchedulingStatus.Conflict, "an additional account replaced the ceiling");
        var admissions = await Task.WhenAll(Task.Run(() => Acquire(a)), Task.Run(() => Acquire(b)));
        var accepted = admissions.Single(r => r.Status == SchedulingStatus.Applied).Job!;
        var waiting = admissions.Single(r => r.Reason == SchedulingReason.CapacityExhausted).Job!;
        Require((await Acquire(independent)).Status == SchedulingStatus.Applied, "one workspace blocked another");
        await scheduling.CancelAsync(independent.Id);
        var registered = store.Snapshot.Clarifications.Single(e => e.JobId == accepted.Work.Id).Inputs;
        Require((await scheduling.DispatchGovernedAsync(accepted, Guid.NewGuid(), registered)).Status == SchedulingStatus.Applied,
            "workspace dispatch denied");
        await scheduling.CancelAsync(accepted.Work.Id);
        store = new FixtureStore { Snapshot = await scheduling.ReadAsync(), Now = store.Now.AddMinutes(5) };
        scheduling = new(store);
        await scheduling.WakeAsync(waiting.Work.Id, store.Now);
        Require((await Acquire(waiting.Work)).Reason == SchedulingReason.CapacityExhausted, "restart released uncertainty");
        Require(store.Snapshot.Accounts.Single(x => x.Definition.Id == ceiling.Id) is { Reserved: 2, Consumed: 0 },
            "wrong unresolved workspace balance");
        await scheduling.ReconcileAsync(new(Guid.NewGuid(), accepted.Work.Id, true, [new(cost, null)], "unknown"));
        Require(store.Snapshot.Accounts.Single(x => x.Definition.Id == ceiling.Id).Reserved == 2, "unknown charge released");
        var receipt = new SettlementEvidence(Guid.NewGuid(), accepted.Work.Id, true, [new(cost, 1)], "charge");
        Require((await scheduling.ReconcileAsync(receipt)).Job?.State == ScheduledState.Completed &&
            (await scheduling.ReconcileAsync(receipt)).Status == SchedulingStatus.AlreadyApplied, "charge settlement replay");
        Require((await Acquire(waiting.Work)).Status == SchedulingStatus.Applied, "released funds did not wake waiting member");
        Require(store.Snapshot.Accounts.Single(x => x.Definition.Id == ceiling.Id) is { Consumed: 1, Reserved: 2 },
            "workspace received duplicate or incorrect charge");
        Require(await store.TransactAsync(tx => tx.ReadMemberCredit(workspace, admin, registered.Authority.Requester)) is
            { SettledUsd: 1, ReservedUsd: 0 }, "duplicate member debit");

        // Rehydrate the pre-V03 shape. An existing paid lease remains reconcilable, and introducing
        // a workspace account cannot start a fresh balance over it or discard its known charge.
        var old = new FixtureStore { Now = store.Now };
        var oldSnapshot = store.Snapshot;
        var workspaceAccounts = oldSnapshot.Accounts.Where(row => row.Definition.WorkspaceFundingOwner.HasValue)
            .Select(row => row.Definition.Id).ToHashSet();
        old.Snapshot = oldSnapshot with
        {
            Accounts = [.. oldSnapshot.Accounts.Where(row => !workspaceAccounts.Contains(row.Definition.Id))],
            Reservations = [.. oldSnapshot.Reservations.Where(row => !workspaceAccounts.Contains(row.AccountId))],
            Clarifications = [.. oldSnapshot.Clarifications.Select(e => e with
                { Inputs = e.Inputs with { RequireWorkspaceFundingAllowance = false } })]
        };
        var prior = new DurableScheduling(old);
        Require((await prior.ConfigureAsync(ceiling)).Reason == SchedulingReason.UncertainDispatch,
            "legacy in-flight exposure crossed new account");
        await prior.CancelAsync(waiting.Work.Id);
        Require((await prior.ConfigureAsync(ceiling)).Status == SchedulingStatus.Denied, "legacy spend disappeared at provisioning");
        Require((await prior.ConfigureAsync(ceiling with { InitialConsumed = 1 })).Status == SchedulingStatus.Applied,
            "verified opening amount double counted global and provider spend");

        async Task<ScheduledWork> Enqueue(Guid tenant, Guid member, string provider)
        {
            var work = new ScheduledWork(Guid.NewGuid(), provider, Guid.NewGuid().ToString("N"), other.ToString("N"),
                "fixture", "v1", funding, [new(cost, 2)], store.Now);
            var scope = new StepInputScope(tenant.ToString("D"), work.TaskId, work.WorkVersion);
            var rule = new StepInputRequirement("revision", "Which revision?", TimeSpan.FromHours(1),
                [new(ContextOrigin.Repository, "fixture")], ["v1"]);
            var inputs = new ScheduledStepInputs(new(1, "v1", "fixture", WorkflowMode.Analyze,
                [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch], [rule]), new(scope, member, member, []), "fixture",
                [new(scope, "revision", "v1", new(ContextOrigin.Repository, "fixture", store.Now, "v1"))])
                { UsageQuote = new("price", store.Now.AddHours(-1), store.Now.AddHours(1), 2, true) };
            Require((await scheduling.EnqueueWorkspaceAsync(work, inputs)).Status == SchedulingStatus.Applied, "enqueue");
            return work;
        }

        Task<SchedulingResult> Acquire(ScheduledWork work) =>
            scheduling.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromMinutes(1));
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted) throw new InvalidOperationException("Workspace funding fixture: " + message);
    }
}
