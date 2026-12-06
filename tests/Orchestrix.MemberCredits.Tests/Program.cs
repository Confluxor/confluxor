using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

await EngineeringOutputReadChecks.RunAsync();
await DispatchAuthorityChecks.RunAsync();
await DispatchAuthorityChecks.CheckEligibleAsync();
await CalendarWindowChecks.RunAsync();
await ReceiptRecoveryChecks.RunAsync();
await Arithmetic();
await ConcurrentRecovery();
await PricingAndReports();
Console.WriteLine("PASS MemberCredits scenarios completed");

static async Task Arithmetic()
{
    var f = await Fixture.CreateAsync();
    var enrolment = new MemberCreditCommand(Guid.NewGuid(), MemberCreditChange.EnrolPilot, null, "Pilot enrolment");
    Check(await f.Change(enrolment) == SchedulingStatus.AlreadyApplied);
    Check(await f.Change(enrolment with { Operation = Guid.NewGuid() }) == SchedulingStatus.AlreadyApplied);
    var topUp = new MemberCreditCommand(Guid.NewGuid(), MemberCreditChange.TopUp, 10, "Additional allowance");
    Check(await f.Change(topUp) == SchedulingStatus.Applied);
    var work = await f.Enqueue(20);
    var lease = await f.Acquire(work.Id);
    Check(lease.Status == SchedulingStatus.Applied && (await f.Balance()).AvailableUsd == 40);
    var dispatch = await f.Dispatch(lease.Job!);
    Check(dispatch.Status == SchedulingStatus.Applied);
    var evidence = f.Evidence(work.Id, 12);
    Check((await f.Scheduler.ReconcileAsync(evidence)).Status == SchedulingStatus.Applied);
    Check(await f.Balance() is { AvailableUsd: 48, ReservedUsd: 0, SettledUsd: 12 });
    var revoke = new MemberCreditCommand(Guid.NewGuid(), MemberCreditChange.Revoke, 5, "Pilot adjustment");
    Check(await f.Change(revoke) == SchedulingStatus.Applied);
    Check(await f.Change(revoke) == SchedulingStatus.AlreadyApplied);
    Check(await f.Change(topUp) == SchedulingStatus.AlreadyApplied);
    Check(await f.Change(topUp with { Usd = 11 }) == SchedulingStatus.Conflict);
    Check((await f.Scheduler.ReconcileAsync(evidence)).Status == SchedulingStatus.AlreadyApplied);
    Check(await f.Balance() is { AvailableUsd: 43, ReservedUsd: 0, SettledUsd: 12, RevokedUsd: 5 });
}

static async Task ConcurrentRecovery()
{
    var f = await Fixture.CreateAsync();
    var a = await f.Enqueue(30);
    var b = await f.Enqueue(30);
    var admissions = await Task.WhenAll(Task.Run(() => f.Acquire(a.Id)), Task.Run(() => f.Acquire(b.Id)));
    var winner = admissions.Single(r => r.Status == SchedulingStatus.Applied).Job!;
    Check(await f.Change(new(Guid.NewGuid(), MemberCreditChange.Revoke, 21, "Exceeds unreserved allowance")) ==
        SchedulingStatus.Denied);
    Check(await f.Change(new(Guid.NewGuid(), MemberCreditChange.SetCeiling, 10, "Lower ceiling")) ==
        SchedulingStatus.Applied);
    var dispatchId = Guid.NewGuid();
    Check((await f.Dispatch(winner, dispatchId)).Status == SchedulingStatus.Applied);
    await f.RestartAsync();
    Check(await f.Scheduler.RecoverAsync() == 1);
    Check((await f.Dispatch(winner, dispatchId)).Status == SchedulingStatus.AlreadyApplied);
    Check((await f.Acquire(winner.Work.Id)).Status == SchedulingStatus.Denied);
    Check(await f.Balance() is { AvailableUsd: 20, ReservedUsd: 30, UnresolvedUsd: 30, HardCeilingUsd: 10 });
    Check((await f.Scheduler.ReconcileAsync(f.Evidence(winner.Work.Id, null))).Job!.State ==
        ScheduledState.ReconciliationRequired);
    Check(await f.Balance() is { ReservedUsd: 30, UnresolvedUsd: 30, SettledUsd: 0 });
    var known = f.Evidence(winner.Work.Id, 12);
    Check((await f.Scheduler.ReconcileAsync(known)).Status == SchedulingStatus.Applied);
    Check((await f.Scheduler.ReconcileAsync(known with { Id = Guid.NewGuid() })).Status == SchedulingStatus.Applied);
    Check(await f.Balance() is { AvailableUsd: 38, SettledUsd: 12, ReservedUsd: 0, UnresolvedUsd: 0 });
    var next = await f.Enqueue(1);
    Check((await f.Acquire(next.Id)).Status == SchedulingStatus.Deferred);
    Check(await f.Change(new(Guid.NewGuid(), MemberCreditChange.Revoke, 39, "Exceeds unspent allowance")) ==
        SchedulingStatus.Denied);
}

static async Task PricingAndReports()
{
    var f = await Fixture.CreateAsync();
    foreach (var quote in new MemberUsageQuote?[] { null, f.Quote(20) with { Enforceable = false },
        f.Quote(20) with { ValidFrom = f.Time.AddMinutes(-2), ExpiresAt = f.Time.AddMinutes(-1) }, f.Quote(19) })
    {
        var work = await f.Enqueue(20, quote, useDefaultQuote: false);
        Check((await f.Acquire(work.Id)).Reason == SchedulingReason.MissingEstimate);
    }
    var expiring = await f.Enqueue(20, f.Quote(20) with { ExpiresAt = f.Time.AddSeconds(1) }, task: "expiring");
    var expiringLease = await f.Acquire(expiring.Id);
    Check(expiringLease.Status == SchedulingStatus.Applied);
    f.AdvanceSecond();
    Check((await f.Dispatch(expiringLease.Job!)).Status == SchedulingStatus.Deferred);
    Check(await f.Balance() is { AvailableUsd: 50, ReservedUsd: 0 });
    var unenrolled = await f.Enqueue(1, task: "unenrolled", requester: f.Other);
    Check((await f.Acquire(unenrolled.Id)).Reason == SchedulingReason.MissingCapacity);
    f.AdvanceSecond();
    var ticketStart = f.Time;
    var x = await f.Enqueue(20, task: "shared-ticket");
    var y = await f.Enqueue(3, funding: ExecutionFunding.Subscription, task: "shared-ticket");
    f.AdvanceSecond();
    var ticketEnd = f.Time;
    var z = await f.Enqueue(2, funding: ExecutionFunding.Local, task: "other-ticket");

    foreach (var work in new[] { x, y, z })
    {
        var lease = await f.Acquire(work.Id);
        Check(lease.Status == SchedulingStatus.Applied);
        Check((await f.Dispatch(lease.Job!)).Status == SchedulingStatus.Applied);
        var usage = work == x ? f.Evidence(work.Id, 12) :
            new SettlementEvidence(Guid.NewGuid(), work.Id, true,
                [new(Fixture.Attempts, 1), new(new(ResourceKind.MemberAllowanceUsd), work == y ? 3 : 2)], "fixture-usage");
        Check((await f.Scheduler.ReconcileAsync(usage)).Job!.State == ScheduledState.Completed);
        f.AdvanceSecond();
    }

    var reports = new MemberActivityReports(f.Store);
    var from = f.Time.AddHours(-1);
    var to = f.Time.AddHours(1);
    var report = await reports.ReadAsync(f.Workspace, f.Member, f.Member, from, to);
    Check(report is { Currency: "USD", SubscriptionAttempts: 1, UnratedAttempts: 1,
        SettledUsdAttempts: 1, ProviderSettledUsd: 12, Balance.SettledUsd: 17, DraftsPublished: null });
    Check(report!.Modes.Single() is { DistinctRequested: 4, ConfirmedAttempts: 3, Retries: 1 });
    var ticketCohort = await reports.ReadAsync(f.Workspace, f.Admin, f.Member, ticketStart, ticketEnd);
    Check(ticketCohort!.Modes.Single() is { DistinctRequested: 1, ConfirmedAttempts: 2, Retries: 1 });
    Check(await reports.ReadAsync(f.Workspace, f.Other, f.Member, from, to) is null);
    Check(await reports.ReadAsync(f.Workspace, f.Member, null, from, to) is null);
    Check((await reports.ReadAsync(f.Workspace, f.Admin, null, from, to))!.Balance!.SettledUsd == 17);
    Check((await reports.ReadAsync(f.Workspace, f.Admin, f.Member, from, to))!.Balance == report.Balance);
}

static void Check(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!condition) throw new InvalidOperationException($"T03 fixture failed at line {line}.");
}

sealed class Fixture
{
    public static ResourceKey Money { get; } = new(ResourceKind.MonetarySpend, "USD");
    public static ResourceKey Attempts { get; } = new(ResourceKind.Attempts);
    public Store Store { get; private set; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    public DurableScheduling Scheduler => new(Store);
    public Guid Workspace { get; } = Guid.NewGuid();
    public Guid Member { get; } = Guid.NewGuid();
    public Guid Other { get; } = Guid.NewGuid();
    public Guid Admin { get; } = Guid.NewGuid();
    public DateTimeOffset Time => Store.Now;

    public static async Task<Fixture> CreateAsync()
    {
        var f = new Fixture();
        await f.Store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(f.Workspace, f.Admin);
            foreach (var member in new[] { f.Member, f.Other })
            {
                tx.ChangeMembership(f.Workspace, f.Admin, member, 0, MembershipChange.Invite);
                tx.ChangeMembership(f.Workspace, member, member, 1, MembershipChange.Accept);
            }
            foreach (var resource in new[] { new ResourceKey(ResourceKind.ConcurrentExecutions), Money })
            {
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 500));
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", resource, 500));
            }
            tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), f.Workspace, Money, 500));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, Attempts, 500));
            return tx.ChangeMemberCredit(f.Workspace, f.Admin, f.Member,
                new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, null, "Pilot enrolment"));
        });
        return f;
    }

    public Task<MemberCreditBalance> Balance() =>
        Store.TransactAsync(tx => tx.ReadMemberCredit(Workspace, Member, Member)!);

    public Task<SchedulingStatus> Change(MemberCreditCommand command) =>
        Store.TransactAsync(tx => tx.ChangeMemberCredit(Workspace, Admin, Member, command));

    public MemberUsageQuote Quote(decimal amount) => new("fixture-v1", Time.AddMinutes(-1), Time.AddHours(1), amount, true);

    public async Task<ScheduledWork> Enqueue(decimal amount, MemberUsageQuote? quote = null, bool useDefaultQuote = true,
        ExecutionFunding funding = ExecutionFunding.MeteredMonetary, string task = "fixture", Guid? requester = null)
    {
        var work = new ScheduledWork(Guid.NewGuid(), "fixture", task, "project", "fixture", "v1", funding,
            funding == ExecutionFunding.MeteredMonetary ? [new(Money, amount), new(Attempts, 1)] : [new(Attempts, 1)], Time);
        if ((await Scheduler.EnqueueWorkspaceAsync(work, Inputs(work, requester) with
            { UsageQuote = quote ?? (useDefaultQuote ? Quote(amount) : null) })).Status != SchedulingStatus.Applied)
            throw new InvalidOperationException("Fixture enqueue failed.");
        return work;
    }

    private ScheduledStepInputs Inputs(ScheduledWork work, Guid? requester = null)
    {
        var scope = new StepInputScope(Workspace.ToString("D"), work.TaskId, work.WorkVersion);
        return new(new(1, "policy", "fixture", WorkflowMode.Analyze,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
            [new("review", "Is the fixture reviewed?", TimeSpan.FromHours(1),
                [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
            new(scope, requester ?? Member, Admin, []), "fixture",
            [new(scope, "review", "yes", new(ContextOrigin.Repository, "fixture", work.EligibleAt, "v1"))]);
    }

    public Task<SchedulingResult> Acquire(Guid id) =>
        Scheduler.AcquireAsync(id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));

    public Task<SchedulingResult> Dispatch(ScheduledJob job, Guid? id = null) =>
        Scheduler.DispatchGovernedAsync(job, id ?? Guid.NewGuid(), Inputs(job.Work));

    public SettlementEvidence Evidence(Guid job, decimal? usd) =>
        new(Guid.NewGuid(), job, true, [new(Money, usd), new(Attempts, 1)], "fixture-usage");

    public void AdvanceSecond() => Store.Now = Time.AddSeconds(1);

    public async Task RestartAsync() =>
        Store = new(Time.AddMinutes(2), await Scheduler.ReadAsync());
}

sealed class Store(DateTimeOffset now, SchedulingSnapshot? initial = null) : IAtomicSchedulingStorage
{
    private readonly object gate = new();
    private SchedulingSnapshot snapshot = initial ?? SchedulingSnapshot.Empty;
    public DateTimeOffset Now { get; set; } = now;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            var transaction = new SchedulingTransaction(snapshot, Now);
            var result = transition(transaction);
            var updated = transaction.Snapshot;
            _ = new SchedulingTransaction(updated, Now);
            snapshot = updated;
            return Task.FromResult(result);
        }
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        lock (gate) return Task.FromResult(snapshot);
    }
}
