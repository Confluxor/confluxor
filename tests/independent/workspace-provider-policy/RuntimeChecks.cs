using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

internal static class RuntimeChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        var workspace = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var engineer = Guid.NewGuid();
        var store = new MemoryScheduler(now);
        var scheduler = new DurableScheduling(store);
        var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
        var task = await store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, engineer);
            tx.BootstrapWorkspace(foreign, engineer);
            tx.ChangeMemberCredit(workspace, engineer, engineer, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, null, "fixture"));
            tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [engineer])]);
            tx.ApplyWorkSourcePage(source, engineer, 0, new([
                new("1", "FIXTURE-1", "https://fixture.invalid/1", now, now, "v1", "Synthetic task", null, "open", ["owner"])
            ]), now, null);
            tx.SetSourceMapping(source, engineer, "owner", engineer, tx.ReadWorkSource(source, engineer)!.Version);
            foreach (var resource in new[] { new ResourceKey(ResourceKind.ConcurrentExecutions), new(ResourceKind.OutputTokens) })
            {
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 20));
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "primary", resource, 20));
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "alternate", resource, 20));
            }
            return tx.ReadBacklog(workspace, engineer, Guid.Empty, 10)!.Value.Single();
        });
        var authority = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task.Id, engineer))
            ?? throw new InvalidOperationException("Missing bound fixture authority.");
        var definition = new StepInputDefinition(1, "fixture", "analyze", WorkflowMode.Analyze,
            Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [
                new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])
            ]);
        ImmutableArray<StepInputEvidence> Evidence(StepInputScope scope) =>
            [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "fixture"))];

        var factories = 0;
        await using var registry = new ProviderRegistry();
        foreach (var provider in new[] { "primary", "alternate", "catalog:team/fixture" })
        {
            registry.Register(new(provider,
                ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
                CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
                CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
                ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty.Add(
                    ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported))
            {
                Funding = ExecutionFunding.Local, InferenceLocation = InferenceLocation.InsideDeployment
            }, true, _ => { factories++; throw new InvalidOperationException("Never initialize a provider during admission."); });
        }
        var configuration = ManagementOperationalConfiguration.Read(_ => null);
        var envelope = WorkspaceProviderPolicyApi.FromInstallation(registry, new string('a', 64), configuration, null);
        check(envelope.Eligible.SequenceEqual(["alternate", "catalog:team/fixture", "primary"]) && factories == 0,
            "installed namespaced provider joins the policy envelope without invoking an adapter");
        var stopped = ManagementOperationalConfiguration.Read(key => key == "ORCHESTRIX_MANAGEMENT_DISABLED_PROVIDERS"
            ? "catalog:team/fixture,_legacy" : null);
        var controls = new EngineeringOperationalControls();
        stopped.Apply(controls);
        check(stopped.Values.Valid && !controls.MayDispatch("_legacy") && !controls.MayDispatch("catalog:team/fixture") &&
            WorkspaceProviderPolicyApi.FromInstallation(registry, new string('a', 64), stopped, controls)
                .Eligible.SequenceEqual(["alternate", "primary"]), "installed declaration and effective stop retain qualified and historical identifiers");
        var admission = new EngineeringWorkflowAdmission(scheduler, registry, new Quote(now));
        Task<SchedulingResult> Admit(Guid run, string provider, Guid? fallback = null) =>
            admission.EnqueueAsync(workspace, task.Id, engineer,
                new(run, provider, task.Id.ToString("D"), null, "fixture", task.Revision, ExecutionFunding.Local,
                    [new(new(ResourceKind.OutputTokens), 5)], now),
                new(definition, [], [], ["primary", "alternate"], [ToolIsolationGuarantee.BlocksAllToolExecution], 5, 1, [])
                { FallbackFrom = fallback },
                new(WorkflowMode.Analyze, provider, ExecutionMode.PureInference, [], [], [], 5, false, false), Evidence(authority.Scope));
        var policyVersion = 0;
        void Restrict(params string[] providers) => store.Snapshot = store.Snapshot with
        {
            ProviderPolicies = [new(workspace, ++policyVersion, Guid.NewGuid(), providers.ToImmutableArray(), new string('b', 64))]
        };

        var first = Guid.NewGuid();
        check((await Admit(first, "primary")).Status == SchedulingStatus.Applied &&
            (await scheduler.CancelAsync(first)).Status == SchedulingStatus.Applied,
            "original provider inherits operator routing and leaves an effect-free predecessor");
        Restrict("primary");
        var replacement = Guid.NewGuid();
        check((await Admit(replacement, "alternate", first)) is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDenied } &&
            store.Snapshot.Jobs.All(job => job.Work.Id != replacement) && factories == 0,
            "workspace restriction blocks a valid fallback before enqueue, reservation or provider initialization");
        Restrict("primary", "alternate");
        check((await Admit(replacement, "alternate", first)).Status == SchedulingStatus.Applied,
            "the same fallback remains available when included in the workspace policy");
        Restrict("primary");
        check((await scheduler.EligibleAsync()).All(job => job.Work.Id != replacement) &&
            (await scheduler.AcquireAsync(replacement, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(40))) is
                { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDenied } &&
            store.Snapshot.Reservations.All(hold => hold.JobId != replacement),
            "tightening a policy removes queued work from eligibility and prevents reservation");
        Restrict("primary", "alternate");
        var leased = (await scheduler.AcquireAsync(replacement, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(40))).Job
            ?? throw new InvalidOperationException("Restored route did not acquire.");
        var checkpoint = store.Snapshot.Clarifications.Last(item => item.JobId == replacement).Inputs;
        Restrict("primary");
        var dispatch = Guid.NewGuid();
        check((await scheduler.DispatchGovernedAsync(leased, dispatch, checkpoint)) is
            { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDenied },
            "a policy update after claim fences the dispatch transaction");
        Restrict("primary", "alternate");
        check((await scheduler.DispatchGovernedAsync(leased, dispatch, checkpoint)).Status == SchedulingStatus.Applied &&
            await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System),
            "provider invocation authority is available for the exact acknowledged permitted lease");
        Restrict();
        check(!await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System) && factories == 0,
            "acknowledged dispatch loses provider invocation authority on a newer empty policy");

        var unrelated = Guid.NewGuid();
        var otherScope = new StepInputScope(foreign.ToString("D"), unrelated.ToString("D"), "v1");
        check((await scheduler.EnqueueWorkspaceAsync(new(unrelated, "alternate", otherScope.Task, null, "fixture",
            otherScope.Revision, ExecutionFunding.Local, [], now),
            new(definition, new(otherScope, engineer, engineer, []), "fixture", Evidence(otherScope)))).Status == SchedulingStatus.Applied,
            "an explicit empty policy has no cross-workspace effect");
    }

    private sealed class MemoryScheduler(DateTimeOffset now) : IAtomicSchedulingStorage
    {
        internal SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;

        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
        {
            var transaction = new SchedulingTransaction(Snapshot, now);
            var result = transition(transaction);
            Snapshot = transaction.Snapshot;
            return Task.FromResult(result);
        }

        public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
    }

    private sealed class Quote(DateTimeOffset now) : IEngineeringWorkflowEstimate
    {
        public MemberUsageQuote Find(ScheduledWork work) => new("fixture", now, now.AddHours(1), 1, true);
    }
}
