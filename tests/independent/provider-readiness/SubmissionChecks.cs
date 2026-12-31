using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using static Confluxor.Worker.Management.ProviderReadinessApi;

/// <summary>Runs ineligible submissions through real admission and scheduling. No provider may start and no amount may move.</summary>
internal static class SubmissionChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        await RestrictedProvider(check);
        await MissingAllowance(check);
        await MissingFinancialLimit(check);
    }

    private static async Task RestrictedProvider(Action<bool, string> check)
    {
        var f = new Fixture(ExecutionFunding.Local, quoteUsd: 0);
        f.Enrol(0);
        f.Restrict();
        var refused = await f.SubmitAsync();
        check(refused is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDenied } && f.Untouched && f.Store.Snapshot.Jobs.IsEmpty &&
            f.Readiness() is { Status: Unavailable } view && Reason(view, "workspace-policy") == "restricted-by-workspace",
            "submission to a restricted provider is refused with zero dispatches and zero charges");
        f.Restrict(Fixture.Provider);
        check((await f.SubmitAsync()).Status == SchedulingStatus.Applied && f.Readiness().Status == LivePending,
            "the same submission is admitted after the workspace restriction is corrected");
        f.Restrict();
        var (work, _) = f.Last;
        check(await f.AcquireAsync(work) is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDenied } && f.Untouched,
            "a restriction added after admission prevents the reservation and dispatch");
        f.Restrict(new WorkspaceRoutingLimit([new string('c', 64)], 0, [nameof(ExecutionFunding.Subscription)]), Fixture.Provider);
        check((await f.SubmitAsync()).Status == SchedulingStatus.Denied && f.Untouched && Reason(f.Readiness(), "workspace-policy") == "funding-restricted",
            "submission outside the workspace routing limit is refused with zero dispatches and zero charges");
    }

    private static async Task MissingAllowance(Action<bool, string> check)
    {
        var f = new Fixture(ExecutionFunding.MeteredMonetary, quoteUsd: 1);
        f.ConfigureMoney();
        check(await f.SubmitAsync() is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.MissingCapacity } && f.Untouched &&
            f.Store.Snapshot.Jobs.IsEmpty && Reason(f.Readiness(), "member-allowance") == "allowance-not-recorded",
            "submission with a blank allowance is refused with zero dispatches and zero charges");
        f.Enrol(0);
        check((await f.SubmitAsync()).Status == SchedulingStatus.Applied &&
            await f.AcquireAsync(f.Last.Work) is { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted } or
                { Status: SchedulingStatus.Deferred, Job.Reason: SchedulingReason.CapacityExhausted } &&
            f.Untouched && Reason(f.Readiness(), "member-allowance") == "allowance-exhausted",
            "submission with a zero allowance waits with zero dispatches and zero charges");
        f.TopUp(5);
        check((await f.AcquireAsync(f.Last.Work)).Status == SchedulingStatus.Applied && f.Readiness().Status == LivePending &&
            f.Store.Snapshot.Accounts.All(account => account.Consumed == 0) && f.Factories == 0,
            "the waiting submission reserves capacity after the allowance is corrected and is still uncharged");
    }

    private static async Task MissingFinancialLimit(Action<bool, string> check)
    {
        var f = new Fixture(ExecutionFunding.MeteredMonetary, quoteUsd: 1);
        f.Enrol(5);
        async Task<bool> Refused() => (await f.SubmitAsync()).Status == SchedulingStatus.Applied &&
            await f.AcquireAsync(f.Last.Work) is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.MissingCapacity } && f.Untouched;
        check(await Refused() && Reason(f.Readiness(), "spending-limit") == "installation-spending-limit-missing",
            "metered work without installation spending limits cannot reserve, dispatch or charge");
        f.ConfigureMoney(workspaceCeiling: false);
        check(await Refused() && Reason(f.Readiness(), "spending-limit") == "workspace-spending-limit-missing",
            "metered work without a workspace spending limit cannot reserve, dispatch or charge");
        f = new Fixture(ExecutionFunding.Local, quoteUsd: 0, capacity: false);
        f.Enrol(0);
        check(await Refused() && Reason(f.Readiness(), "execution-capacity") == "installation-capacity-missing",
            "work without execution capacity cannot reserve or dispatch");
    }

    private static string? Reason(ProviderView view, string check) => view.Checks.Single(item => item.Name == check).Reason;

    private sealed class Fixture
    {
        internal const string Provider = "fixture";
        private readonly DateTimeOffset now = Truncate(DateTimeOffset.UtcNow);
        private readonly Guid workspace = Guid.NewGuid(), engineer = Guid.NewGuid();
        private readonly ExecutionFunding funding;
        private readonly decimal quoteUsd;
        private readonly (Guid Id, string Revision) task;
        private readonly ProviderRegistry registry = new();
        private readonly DurableScheduling scheduler;
        private readonly StepInputDefinition definition = new(1, "fixture", "analyze", WorkflowMode.Analyze,
            Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),
            [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]);
        private int policy;
        internal MemoryScheduler Store { get; }
        internal int Factories { get; private set; }
        internal (ScheduledWork Work, SchedulingResult Result) Last { get; private set; }

        // SchedulingTransaction accepts microseconds. The Windows clock has a finer resolution.
        private static DateTimeOffset Truncate(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

        internal Fixture(ExecutionFunding funding, decimal quoteUsd, bool capacity = true)
        {
            (this.funding, this.quoteUsd) = (funding, quoteUsd);
            Store = new(now);
            scheduler = new(Store);
            var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
            task = Store.Transact(tx =>
            {
                tx.BootstrapWorkspace(workspace, engineer);
                tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [engineer])]);
                tx.ApplyWorkSourcePage(source, engineer, 0, new([
                    new("1", "FIXTURE-1", "https://fixture.invalid/1", now, now, "v1", "Synthetic task", null, "open", ["owner"])]), now, null);
                tx.SetSourceMapping(source, engineer, "owner", engineer, tx.ReadWorkSource(source, engineer)!.Version);
                if (capacity) Configure(tx, new(ResourceKind.ConcurrentExecutions));
                if (capacity) Configure(tx, new(ResourceKind.OutputTokens));
                var row = tx.ReadBacklog(workspace, engineer, Guid.Empty, 10)!.Value.Single();
                return (row.Id, row.Revision);
            });
            registry.Register(new(Provider,
                ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
                CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
                CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
                ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty.Add(
                    ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported))
            { Funding = funding, InferenceLocation = InferenceLocation.InsideDeployment }, true,
                _ => { Factories++; throw new InvalidOperationException("An ineligible submission must not start a provider."); });
        }

        private static void Configure(SchedulingTransaction tx, ResourceKey resource)
        {
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 20));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, Provider, resource, 20));
        }
        internal void ConfigureMoney(bool workspaceCeiling = true) => Store.Transact(tx =>
        {
            Configure(tx, new(ResourceKind.MonetarySpend, "USD"));
            if (workspaceCeiling) tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, new(ResourceKind.MonetarySpend, "USD"), 20));
            return true;
        });
        internal void Enrol(decimal usd) => Credit(MemberCreditChange.EnrolPilot, usd);
        internal void TopUp(decimal usd) => Credit(MemberCreditChange.TopUp, usd);
        private void Credit(MemberCreditChange change, decimal usd)
        {
            if (Store.Transact(tx => tx.ChangeMemberCredit(workspace, engineer, engineer, new(Guid.NewGuid(), change, usd, "fixture"))) !=
                SchedulingStatus.Applied) throw new InvalidOperationException("The fixture allowance change was refused.");
        }
        internal void Restrict(params string[] providers) => Restrict(null, providers);
        internal void Restrict(WorkspaceRoutingLimit? routing, params string[] providers) => Store.Snapshot = Store.Snapshot with
            { ProviderPolicies = [new(workspace, ++policy, Guid.NewGuid(), [.. providers], new string('b', 64)) { RoutingLimit = routing }] };

        /// <summary>No provider start, dispatch, reservation or charge.</summary>
        internal bool Untouched => Factories == 0 && Store.Snapshot.Reservations.IsEmpty &&
            Store.Snapshot.Jobs.All(job => job.DispatchId is null && job.Claims == 0) &&
            Store.Snapshot.Accounts.All(account => account is { Consumed: 0, Reserved: 0 });

        internal ProviderView Readiness()
        {
            var tx = new SchedulingTransaction(Store.Snapshot, now);
            var selected = Store.Snapshot.ProviderPolicies.LastOrDefault();
            return Evaluate(new(Provider, funding, true, false, "model-v1",
                new(true, true, true, new string('c', 64), now, now.AddMinutes(1), now.AddMinutes(5))), true, selected, new(CredentialState.Verified),
                tx.ReadReservationLimits(workspace, Provider, funding), tx.ReadMemberCredit(workspace, engineer, engineer)?.AvailableUsd, now);
        }

        private ScheduledWork Work() => new(Guid.NewGuid(), Provider, task.Id.ToString("D"), null, "fixture", task.Revision, funding,
            MonetaryExecutionPolicy.IsMonetary(funding)
                ? [new(new(ResourceKind.OutputTokens), 5), new(new(ResourceKind.MonetarySpend, "USD"), quoteUsd)]
                : [new(new(ResourceKind.OutputTokens), 5)], now);
        private MemberUsageQuote Quote => new("fixture", now, now.AddHours(1), quoteUsd, true);
        private ImmutableArray<StepInputEvidence> Evidence()
        {
            var authority = Store.Transact(tx => tx.ResolveBacklogAuthority(workspace, task.Id, engineer))!;
            return [new(authority.Scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "fixture"))];
        }

        /// <summary>The complete engineering admission path.</summary>
        internal async Task<SchedulingResult> SubmitAsync()
        {
            var work = Work();
            var result = await new EngineeringWorkflowAdmission(scheduler, registry, new Estimate(Quote)).EnqueueAsync(workspace, task.Id, engineer, work,
                new(definition, [], [], [Provider], [ToolIsolationGuarantee.BlocksAllToolExecution], 5, 1, []),
                new(WorkflowMode.Analyze, Provider, ExecutionMode.PureInference, [], [], [], 5, false, false), Evidence());
            Last = (work, result);
            return result;
        }
        internal Task<SchedulingResult> AcquireAsync(ScheduledWork work) =>
            scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(40));
    }

    private sealed class Estimate(MemberUsageQuote quote) : IEngineeringWorkflowEstimate
    {
        public MemberUsageQuote Find(ScheduledWork work) => quote;
    }

    internal sealed class MemoryScheduler(DateTimeOffset now) : IAtomicSchedulingStorage
    {
        internal SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
        internal T Transact<T>(Func<SchedulingTransaction, T> transition)
        {
            var transaction = new SchedulingTransaction(Snapshot, now);
            var result = transition(transaction);
            Snapshot = transaction.Snapshot;
            return result;
        }
        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
            Task.FromResult(Transact(transition));
        public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
    }
}
