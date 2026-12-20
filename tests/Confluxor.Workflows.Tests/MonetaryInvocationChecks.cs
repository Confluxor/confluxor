using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

internal static class MonetaryInvocationChecks
{
    internal static async Task RunAsync()
    {
        foreach (var scenario in new[] { "workspace-missing", "workspace-insufficient", "workspace-exhausted" })
            await Check(ExecutionFunding.MeteredMonetary, scenario);
        foreach (var funding in new[] { ExecutionFunding.PrepaidMonetaryCredit, ExecutionFunding.MeteredMonetary, ExecutionFunding.Subscription })
        foreach (var scenario in new[] { "valid", "unknown", "wrong-receipt", "overrun", "no-proof", "wrong-member",
            "wrong-work", "wrong-version", "expired", "no-spending", "no-balance", "wrong-currency", "late-expiry", "invalid-output-billed", "ledger-overflow" })
        {
            if (scenario == "no-balance" && funding != ExecutionFunding.PrepaidMonetaryCredit) continue;
            if (scenario == "wrong-currency" && funding == ExecutionFunding.Subscription) continue;
            await Check(funding, scenario);
        }
        await Check(ExecutionFunding.Subscription, "valid", pauseSettlement: true);
        Console.WriteLine("PASS settled subscription after a directly paused durable reconciliation at the coordination cutoff");
    }

    private static async Task Check(ExecutionFunding funding, string scenario, bool pauseSettlement = false)
    {
        var store = new FixtureStore();
        var settlementPause = new PausingSettlementStorage(store);
        var scheduler = new DurableScheduling(pauseSettlement ? settlementPause : store);
        var now = store.Now;
        bool usesCredits = funding == ExecutionFunding.Subscription;
        var route = new RouteIdentity("synthetic-capped", "fixture-model");
        var capabilities = new ProviderCapabilities(route.ProviderId,
            ImmutableDictionary<ExecutionMode,CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
            CapabilitySupport.Unsupported, usesCredits ? CapabilitySupport.Supported : CapabilitySupport.Unsupported,
            CapabilitySupport.Supported, CapabilitySupport.Supported,
            CapabilitySupport.Unsupported, ImmutableDictionary<ExecutionSandbox,CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee,CapabilitySupport>.Empty
                .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
                .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
                .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported))
        { Funding = funding, PerInvocationMonetaryLimit = CapabilitySupport.Supported, PerInvocationUsageCreditLimit = CapabilitySupport.Supported,
            PreventsAdditionalUsageCredits = usesCredits ? CapabilitySupport.Unsupported : CapabilitySupport.Unknown };
        var proof = new VerifiedMonetaryRoute(route, funding, "price-v1", "USD", new string('A', 64), now.AddMinutes(-2), now.AddMinutes(5));
        var quota = new QuotaSnapshot(true, new(Primary: new(10, 60, now.AddMinutes(40)), Credits: new(10, true, false),
            SpendControlReached: false), ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = now };
        var account = new SyntheticAccount(capabilities, scenario, quota, () => store.Now = now.AddSeconds(8));
        int acquisitions = 0;
        await using var registry = new ProviderRegistry();
        registry.Register(capabilities, true, _ => { acquisitions++; return Task.FromResult<IProviderCapabilitySource>(account); },
            scenario == "no-proof" || usesCredits ? null : proof, scenario == "no-proof" || !usesCredits ? null :
                new VerifiedUsageCreditRoute(route, "price-v1", proof.EvidenceDigest, proof.VerifiedAt, proof.ExpiresAt));

        var workspace = Guid.NewGuid();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var cap = new MonetaryAmount(2, "USD");
        var kind = funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend : ResourceKind.PrepaidDebit;
        var money = usesCredits ? new ResourceKey(ResourceKind.UsageCredits) : new ResourceKey(kind, "USD");
        var work = new ScheduledWork(Guid.NewGuid(), route.ProviderId, "task", null, "scoped", "r1", funding, [new(money, 2)], now);
        var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
        var inputs = new ScheduledStepInputs(new(1, "policy", "fixture", WorkflowMode.Analyze,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
            [new("review", "Reviewed?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
            new(scope, member, admin, []), "fixture", [new(scope, "review", "yes", new(ContextOrigin.Repository,"fixture",now,"v1"))])
            { UsageQuote = new("price-v1", now.AddMinutes(-1), now.AddMinutes(5), usesCredits ? 0 : cap.Amount, true) };
        await store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, admin);
            tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite);
            tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
            if (!usesCredits && scenario != "workspace-missing")
            {
                var limit = scenario == "workspace-insufficient" ? 1m : 10m;
                var consumed = scenario == "workspace-exhausted" ? limit : 0m;
                if (tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, money, limit, consumed)).Status != SchedulingStatus.Applied)
                    throw new Exception("Fixture workspace allowance could not be provisioned.");
            }
            foreach (var level in new[] { CapacityScope.Global, CapacityScope.Provider })
            foreach (var resource in new[] { money, new ResourceKey(ResourceKind.ConcurrentExecutions) })
                tx.Configure(new(Guid.NewGuid(), level, level == CapacityScope.Global ? null : route.ProviderId, resource, 10));
            return tx.ChangeMemberCredit(workspace, admin, member, new(Guid.NewGuid(),MemberCreditChange.EnrolPilot,10,"Fixture"));
        });
        if ((await scheduler.EnqueueWorkspaceAsync(work, inputs)).Status != SchedulingStatus.Applied)
            throw new Exception("Could not enqueue funded fixture.");
        var grant = new MonetaryRouteAuthorisation(workspace, scenario == "wrong-member" ? Guid.NewGuid() : member,
            scenario == "wrong-work" ? Guid.NewGuid() : work.Id, work.TaskId, work.WorkVersion, route, funding,
            scenario == "wrong-version" ? "other" : "price-v1", cap, now.AddHours(-1), scenario == "expired" ? now : scenario == "late-expiry" ? now.AddSeconds(6) : now.AddHours(1));
        var request = new CoordinatedExecutionRequest(route.ProviderId, work.TaskId, ExecutionRequest.ForPureInference("fixture",route.Model),
            new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new(),
            new() { MonetaryApiSpending = scenario != "no-spending", MonetaryCeiling = cap, MonetaryRoute = grant,
                RequireNoUsageCreditConsumption = true },
            funding == ExecutionFunding.MeteredMonetary ? new() { MeteredSpend = cap } : new() { PrepaidCreditDebit = cap }, TimeSpan.FromSeconds(5))
            { PrepaidBalance = scenario == "no-balance" ? null : new(5,"USD") };
        if (usesCredits)
        {
            request = request with { Budget = new() { MaximumAdditionalUsageCredits = 2 },
                SpendingAuthorisation = new() { SubscriptionInference = true, AdditionalUsageCredits = scenario != "no-spending",
                    UsageCreditRoute = new(new(grant.Workspace, grant.Member, grant.WorkId, grant.Revision), grant.Task,
                        route, grant.PriceVersion, 2, grant.ValidFrom, grant.ExpiresAt) }, Estimate = new() { AdditionalUsageCredits = 2 } };
        }
        var comparison = new RouteComparison("fixture", "fixture", ExecutionMode.PureInference, ["1","2"],
            [new(route,"1","v1",now,true,TimeSpan.Zero,1),new(route,"2","v1",now,true,TimeSpan.Zero,1)]);
        var selection = new RoutingRequest(work.TaskId,"fixture",now,request.Requirements,request.ExecutionAuthorisation,
            request.Budget,request.SpendingAuthorisation,new("fixture"),
            [new RouteSnapshot(route,"v1",now,true,true,true,true,request.Estimate){PrepaidBalance=request.PrepaidBalance, SubscriptionQuota = usesCredits ? new(quota,now) : null}],comparison)
            { AllowAuthorisedSubscriptionCredits = usesCredits, FundingScope = new(workspace, member, work.Id, work.WorkVersion) };
        var routed = EvidenceRouter.Evaluate(registry, selection).ProposedRoute;
        var eligibleAtRouting = scenario is not ("wrong-member" or "wrong-work" or "no-balance" or "no-proof" or "wrong-version" or "expired" or "no-spending");
        if ((routed == route) != eligibleAtRouting || EvidenceRouter.Evaluate(registry, selection with { IsFallback = true }).ProposedRoute is not null)
            throw new Exception("Unexpected paid route or automatic fallback " + scenario + " / " + EvidenceRouter.Evaluate(registry, selection).Assessments.Single());
        if (eligibleAtRouting && EvidenceRouter.Evaluate(registry, selection with { IsFallback = true,
            Spending = selection.Spending with { PaidFallback = true } }).ProposedRoute != route)
            throw new Exception("Explicit fallback was not eligible for comparison.");
        if (usesCredits && EvidenceRouter.Evaluate(registry, selection with { AllowAuthorisedSubscriptionCredits = false }).ProposedRoute is not null)
            throw new Exception("Zero-additional-credit policy selected a credit-consuming route.");
        // Even a real persistence object and a fabricated dispatch ID cannot confer a resource hold.
        if (scenario == "valid")
        {
            var unreserved = await new ExecutionCoordinator(registry, new FixtureClock(now), new FixtureExecutionPersistence())
                .ExecuteAsync(request with { PersistenceExecutionId = Guid.NewGuid() });
            if (unreserved.Outcome != CoordinatedExecutionOutcome.BudgetDenied || acquisitions != 0)
                throw new Exception("Caller-supplied dispatch identity conferred financial authority.");
        }
        var dispatcher = new ScheduledExecution(scheduler, new FixtureExecutionPersistence(), registry, new Resolver(request),
            new StoreClock(store), stageOutput: pauseSettlement ? (_, _, _) =>
            {
                settlementPause.Arm();
                return Task.CompletedTask;
            } : null);
        ScheduledExecutionResult result;
        if (pauseSettlement)
        {
            var pending = dispatcher.RunAsync(work.Id, "worker", TimeSpan.FromSeconds(30));
            try
            {
                var arrived = await Task.WhenAny(settlementPause.Entered, pending).WaitAsync(TimeSpan.FromSeconds(3));
                if (arrived == pending)
                {
                    var early = await pending;
                    throw new Exception($"The fixture ended before settlement: {early.Scheduling.Status}/{early.Scheduling.Reason}, {early.Execution?.Outcome}/{early.Execution?.Reason}");
                }
                store.Now = now.AddSeconds(5); // the coordination window has closed; settlement margin remains
                var inFlight = store.Snapshot.Jobs.Single(entry => entry.Work.Id == work.Id);
                if (inFlight is not { State: ScheduledState.Dispatching, TerminalConfirmed: false, Lease: not null } ||
                    inFlight.LeaseExpiresAt <= store.Now ||
                    store.Snapshot.Reservations.Where(row => row.JobId == work.Id).Any(row => row.Held != row.Reserved || row.Actual is not null))
                    throw new Exception("The coordination cutoff prematurely ended the lease or released exposure before settlement.");
            }
            finally { settlementPause.Release(); }
            result = await pending;
        }
        else result = await dispatcher.RunAsync(work.Id,"worker",TimeSpan.FromSeconds(30));
        var effectExpected = scenario is "valid" or "unknown" or "wrong-receipt" or "overrun" or "wrong-currency" or "invalid-output-billed" or "ledger-overflow";
        if (account.Invoked != (effectExpected ? 1 : 0) || acquisitions != (effectExpected || scenario == "late-expiry" ? 1 : 0))
            throw new Exception($"Wrong funded dispatch count {scenario}: {acquisitions}/{account.Invoked}, {result.Execution?.Reason}");
        if (scenario.StartsWith("workspace-", StringComparison.Ordinal))
        {
            var expectedReason = scenario == "workspace-missing" ? SchedulingReason.MissingCapacity : SchedulingReason.CapacityExhausted;
            if (result.Scheduling.Reason != expectedReason || store.Snapshot.Reservations.Any(r => r.JobId == work.Id) ||
                store.Snapshot.Jobs.Single(j => j.Work.Id == work.Id).DispatchId.HasValue)
                throw new Exception("Workspace financial denial must precede every reservation and external dispatch.");
        }
        if (!effectExpected) return;
        var state = store.Snapshot.Jobs.Single(j => j.Work.Id == work.Id);
        var holds = store.Snapshot.Reservations.Where(r => r.JobId == work.Id &&
            store.Snapshot.Accounts.Single(a => a.Definition.Id == r.AccountId).Definition.Resource.Kind is not ResourceKind.ConcurrentExecutions).ToArray();
        if (usesCredits)
        {
            var allowance = holds.Single(r => store.Snapshot.Accounts.Single(a => a.Definition.Id == r.AccountId)
                .Definition.Resource.Kind == ResourceKind.MemberAllowanceUsd);
            if (allowance.Held != 0 || allowance.Actual != 0) throw new Exception("Subscription credit units charged to a monetary account.");
            holds = holds.Where(r => r != allowance).ToArray();
        }
        if (holds.Length != (usesCredits ? 2 : 4)) throw new Exception("Missing global, provider, workspace or requesting member hold.");
        if (scenario is "valid" or "invalid-output-billed")
        {
            if (result.Execution?.Outcome != (scenario == "invalid-output-billed" ? CoordinatedExecutionOutcome.ResultValidationFailed : CoordinatedExecutionOutcome.Succeeded) || state.State != ScheduledState.Completed ||
                holds.Any(r => r.Actual != 1.25m || r.Held != 0)) throw new Exception("Unknown or estimated monetary settlement.");
        }
        else if (scenario == "overrun")
        {
            if (result.Execution?.ObservedResourceLimitExceeded != true || state.Reason != SchedulingReason.ResourceOverrun ||
                holds.Any(r => r.Actual != 3)) throw new Exception("Unreported provider cap violation.");
        }
        else if (result.Execution?.Reason != (scenario == "ledger-overflow" ? CoordinationReason.ObservedResourceLimitExceeded :
            usesCredits ? CoordinationReason.UsageCreditReceiptUnavailable : CoordinationReason.MonetaryReceiptUnavailable) ||
            state.State != ScheduledState.ReconciliationRequired || holds.Any(r => r.Held != 2 || r.Actual is not null))
            throw new Exception("Unknown monetary exposure released or attributed incorrectly.");
        await dispatcher.RunAsync(work.Id,"restart",TimeSpan.FromSeconds(30));
        if (account.Invoked != 1) throw new Exception("Duplicate charge after terminal or uncertain effect.");
    }

    private sealed class StoreClock(FixtureStore store) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => store.Now;
    }

    private sealed class PausingSettlementStorage(IAtomicSchedulingStorage inner) : IAtomicSchedulingStorage, IDispatchHandoffStorage
    {
        private int armed;
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Entered => entered.Task;
        public void Arm() => Interlocked.Exchange(ref armed, 1);
        public void Release() => release.TrySetResult();
        public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return await inner.TransactAsync(transition, token);
        }
        public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => inner.ReadAsync(token);
        public Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
            Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
            ((IDispatchHandoffStorage)inner).BeginDispatchHandoffAsync(lease, dispatch, begin, token);
    }

    private sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
    {
        public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint, CancellationToken token) =>
            Task.FromResult(checkpoint!.Inputs);
        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
            Task.FromResult<CoordinatedExecutionRequest?>(null);
        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token) =>
            Task.FromResult<CoordinatedExecutionRequest?>(request);
    }

    private sealed class SyntheticAccount(ProviderCapabilities capabilities, string scenario, QuotaSnapshot quota, Action advance) :
        IProviderCapabilitySource, IMonetaryBoundExecution, IUsageCreditBoundExecution, IQuotaDiscovery, IProviderHealthCheck
    {
        public int Invoked { get; private set; }
        public ProviderCapabilities Capabilities => capabilities;
        public Task<ProviderHealth> CheckHealthAsync(CancellationToken token)
        {
            if (scenario == "late-expiry") advance();
            return Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
        }
        public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token) =>
            throw new Exception("Uncapped paid path reached.");
        public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken token) => Task.FromResult(quota);
        public Task<ExecutionResult> ExecuteWithCreditLimitAsync(ExecutionRequest request, TaskExecutionRequirements scope,
            ServiceTier? tier, UsageCreditInvocationLimit limit, CancellationToken token)
        {
            if (request.ScheduledScope?.Dispatch != limit.Dispatch || limit.Authorisation.MaximumCredits != 2 ||
                request.ScheduledScope.Member != limit.Authorisation.Scope.Member) throw new Exception("Unbound credit invocation.");
            Invoked++;
            return Task.FromResult(new ExecutionResult(scenario == "invalid-output-billed" ? ExecutionStatus.InvalidOutput : ExecutionStatus.Succeeded, null, "synthetic", new(1,0,null,1,null),
                TimeSpan.Zero,0) { UsageCreditReceipt = scenario == "unknown" ? null : new(
                scenario == "wrong-receipt" ? Guid.NewGuid() : limit.Dispatch, limit.Authorisation.EntitlementVersion,
                scenario == "ledger-overflow" ? decimal.MaxValue : scenario == "overrun" ? 3 : 1.25m) });
        }
        public Task<ExecutionResult> ExecuteWithMonetaryLimitAsync(ExecutionRequest request, TaskExecutionRequirements scope,
            ServiceTier? tier, MonetaryInvocationLimit limit, CancellationToken token)
        {
            if (limit.Dispatch == Guid.Empty || limit.Authorisation.Route.Model != request.Model || limit.Authorisation.Maximum != new MonetaryAmount(2,"USD"))
                throw new Exception("Missing accepted effect bound.");
            // This synthetic upstream charges a fixed 1.25 through the capped path. Overrun mode
            // simulates a broken enforcer reporting excess actuals, never a real bill.
            Invoked++;
            MonetaryChargeReceipt? receipt = scenario == "unknown" ? null : new(
                scenario == "wrong-receipt" ? Guid.NewGuid() : limit.Dispatch, capabilities.Funding,
                limit.Authorisation.PriceVersion, new(scenario == "ledger-overflow" ? decimal.MaxValue : scenario == "overrun" ? 3m : 1.25m,scenario == "wrong-currency" ? "EUR" : "USD"));
            return Task.FromResult(new ExecutionResult(scenario == "invalid-output-billed" ? ExecutionStatus.InvalidOutput : ExecutionStatus.Succeeded,null,"synthetic",new(1,0,null,1,null),
                TimeSpan.Zero,0) { ChargeReceipt = receipt });
        }
    }
}
