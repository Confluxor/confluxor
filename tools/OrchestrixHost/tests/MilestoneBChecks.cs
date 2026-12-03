#:property PublishAot=false
#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj
using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;

var cases = new (string Name, Func<Task> Run)[]
{
    ("CapacityReplayPreservesOriginalAuthority", CapacityReplay),
    ("AdmissionReservesEveryMatchingScopeAtomically", AtomicScopes),
    ("MissingEstimatesAndCapacityDenyAdmission", MissingEvidence),
    ("CurrencyCreditsAndQuotaAreDistinct", UnitSeparation),
    ("KnownSettlementReleasesAndCountsActualOnce", KnownSettlement),
    ("UnknownUsageHoldsFundsUntilLateEvidence", UnknownSettlement),
    ("ConflictingSettlementCannotRewriteHistory", SettlementConflict),
    ("ExpiredUndispatchedLeaseRequeuesAndFencesOldOwner", LeaseRecovery),
    ("ExpiredDispatchCannotBeAutomaticallyRetried", UncertainRecovery),
    ("ConcurrentWorkersRespectGlobalAndProviderLimits", ConcurrentLimits),
    ("DeferralAndEligibilitySurviveStorageRestart", DurableDeferral),
    ("TaskScopesPreserveProjectIdentity", TaskScope),
    ("ActualOverrunIsRecordedAndBlocksFurtherAdmission", Overrun),
    ("UnknownEvidenceFormatFailsClosed", FormatVersion),
    ("DispatchReplayNeverReturnsFreshAuthority", DispatchReplay),
    ("CancellationReleasesOnlyUndispatchedResources", Cancellation),
    ("LeaseRenewalDoesNotUnfenceAnExpiredOwner", Renewal),
    ("ClaimLimitBoundsCrashRecovery", ClaimLimit),
    ("LostAcknowledgementRequiresIdentityReconciliation", LostAcknowledgement),
    ("QuotaResetUsesOnlyConfiguredWindow", QuotaWindow),
    ("ExpiredCalendarLimitCannotDisappear", ExpiredCalendar),
    ("PartialUsageIsNotMistakenForFinalUsage", PartialUsage),
    ("ZeroReservationIsClosedBeforeDispatch", ZeroReservation),
    ("CorruptTerminalStateCannotReleaseUnknownConsumption", CorruptTerminal),
    ("FractionalTokenEvidenceIsRejected", FractionalTokens),
    ("MonetaryAccountsDoNotBlockSubscriptionWork", FundingScope)
};
var failures = 0;
foreach (var test in cases)
{
    try { await test.Run(); Console.WriteLine($"B PASS {test.Name}"); }
    catch (Exception error) { failures++; Console.WriteLine($"B FAIL {test.Name}: {error.GetType().Name}"); }
}
Console.WriteLine($"Milestone B independent .NET tests: {cases.Length - failures} passed, {failures} failed, 0 skipped.");
return failures == 0 ? 0 : 1;

static void Check(bool value) { if (!value) throw new InvalidOperationException("Assertion failed."); }
static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } throw new InvalidOperationException("Expected rejection."); }
static async Task RejectAsync(Func<Task> action) { try { await action(); } catch (ArgumentException) { return; } throw new InvalidOperationException("Expected rejection."); }
static ResourceKey Money() => new(ResourceKind.MonetarySpend, "USD");
static ResourceKey Slots() => new(ResourceKind.ConcurrentExecutions);
static ScheduledWork Work(decimal amount = 4, string provider = "provider", string? project = null) => new(
    Guid.NewGuid(), provider, "task", project, "work:synthetic", "v1", ExecutionFunding.MeteredMonetary,
    [new(Money(), amount)], MemoryStore.Epoch);
static async Task<(MemoryStore Store, DurableScheduling Service)> Setup(decimal amount = 10, int concurrency = 10)
{
    var store = new MemoryStore(); var service = new DurableScheduling(store);
    foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
    {
        var id = scope == CapacityScope.Provider ? "provider" : null;
        Check((await service.ConfigureAsync(new(Guid.NewGuid(), scope, id, Slots(), concurrency))).Status == SchedulingStatus.Applied);
        Check((await service.ConfigureAsync(new(Guid.NewGuid(), scope, id, Money(), amount))).Status == SchedulingStatus.Applied);
    }
    return (store, service);
}
static async Task<ScheduledJob> Lease(DurableScheduling service, ScheduledWork? work = null)
{
    work ??= Work(); Check((await service.EnqueueAsync(work)).Status == SchedulingStatus.Applied);
    var acquired = await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10));
    Check(acquired.Status == SchedulingStatus.Applied); return acquired.Job!;
}
static SettlementEvidence Evidence(ScheduledJob job, decimal? amount, bool terminal = true) => new(
    Guid.NewGuid(), job.Work.Id, terminal, [new(Money(), amount)], "receipt:synthetic");
static async Task<ScheduledJob> Dispatch(DurableScheduling service, ScheduledJob job)
{
    var result = await service.DispatchAsync(job.Lease!, Guid.NewGuid()); Check(result.Status == SchedulingStatus.Applied); return result.Job!;
}
static async Task CorruptTerminal()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service));
    var snapshot = await service.ReadAsync();
    var corrupt = snapshot with { Jobs = [snapshot.Jobs[0] with { State = ScheduledState.Completed, TerminalConfirmed = true }] };
    try { _ = new SchedulingTransaction(corrupt, MemoryStore.Epoch); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException("Corrupt terminal accounting accepted.");
}
static async Task FractionalTokens()
{
    var (_, service) = await Setup();
    await RejectAsync(() => service.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.TotalTokens), 1.5m)));
}
static async Task FundingScope()
{
    var (_, service) = await Setup();
    var work = Work() with { Funding = ExecutionFunding.Subscription, Resources = [] };
    await service.EnqueueAsync(work);
    Check((await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Applied);
    Check((await service.ReadAsync()).Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Reserved == 0));
}
static async Task CapacityReplay()
{
    var (store, service) = await Setup(); var definition = (await service.ReadAsync()).Accounts[0].Definition;
    Check((await service.ConfigureAsync(definition)).Status == SchedulingStatus.AlreadyApplied);
    Check((await service.ConfigureAsync(definition with { Limit = definition.Limit + 1 })).Status == SchedulingStatus.Conflict);
    Check((await service.ReadAsync()).Accounts.Single(x => x.Definition.Id == definition.Id).Definition == definition);
}
static async Task ExpiredCalendar()
{
    var (store, service) = await Setup();
    await service.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Daily, null, Money(), 5,
        StartsAt: store.Now, EndsAt: store.Now.AddDays(1)));
    store.Now += TimeSpan.FromDays(1);
    var work = Work(); await service.EnqueueAsync(work);
    Check((await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Reason == SchedulingReason.MissingCapacity);
    await service.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Daily, null, Money(), 5,
        StartsAt: store.Now, EndsAt: store.Now.AddDays(1)));
    Check((await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Applied);
}
static async Task PartialUsage()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service));
    await service.SettleAsync(job.Lease!, Evidence(job, 1, terminal: false));
    Check((await service.ReadAsync()).Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Reserved == 4 && a.Consumed == 0));
    Check((await service.ReconcileAsync(Evidence(job, 3))).Job!.State == ScheduledState.Completed);
    Check((await service.ReadAsync()).Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Reserved == 0 && a.Consumed == 3));
}
static async Task ZeroReservation()
{
    var (_, service) = await Setup(); var job = await Lease(service, Work(0)); await service.CancelAsync(job.Work.Id);
    Check((await service.ReadAsync()).Reservations.All(r => r.Actual == 0 && r.Held == 0));
}
static async Task AtomicScopes()
{
    var (_, service) = await Setup();
    await service.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Task, "task", Money(), 3));
    var work = Work(); await service.EnqueueAsync(work);
    Check((await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Deferred);
    var snapshot = await service.ReadAsync(); Check(snapshot.Accounts.All(a => a.Reserved == 0) && snapshot.Reservations.IsEmpty);
}
static async Task MissingEvidence()
{
    var service = new DurableScheduling(new MemoryStore()); var work = Work(); await service.EnqueueAsync(work);
    Check((await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Reason == SchedulingReason.MissingCapacity);
    var (_, configured) = await Setup(); await configured.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.InputTokens), 100));
    await configured.EnqueueAsync(work);
    Check((await configured.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Reason == SchedulingReason.MissingEstimate);
}
static async Task UnitSeparation()
{
    var (_, service) = await Setup();
    await RejectAsync(() => service.EnqueueAsync(Work() with { Resources = [new(new(ResourceKind.UsageCredits, "USD"), 1)] }));
    await RejectAsync(() => service.EnqueueAsync(Work() with { Resources = [new(new(ResourceKind.MonetarySpend), 1)] }));
    await RejectAsync(() => service.EnqueueAsync(Work() with { Funding = ExecutionFunding.Subscription }));
    var euro = Work() with { Resources = [new(new(ResourceKind.MonetarySpend, "EUR"), 4)] }; await service.EnqueueAsync(euro);
    Check((await service.AcquireAsync(euro.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Denied);
}
static async Task KnownSettlement()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service)); var evidence = Evidence(job, 2);
    Check((await service.SettleAsync(job.Lease!, evidence)).Job!.State == ScheduledState.Completed);
    Check((await service.SettleAsync(job.Lease!, evidence)).Status == SchedulingStatus.AlreadyApplied);
    var snapshot = await service.ReadAsync(); Check(snapshot.Accounts.All(a => a.Reserved == 0));
    Check(snapshot.Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Consumed == 2));
    Check(snapshot.Settlements.Length == 1);
}
static async Task UnknownSettlement()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service));
    var result = await service.SettleAsync(job.Lease!, Evidence(job, null)); Check(result.Job!.State == ScheduledState.ReconciliationRequired);
    var interim = await service.ReadAsync(); Check(interim.Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Reserved == 4 && a.Consumed == 0));
    Check(interim.Accounts.Where(a => a.Definition.Resource == Slots()).All(a => a.Reserved == 0));
    Check((await service.ReconcileAsync(Evidence(job, 3))).Job!.State == ScheduledState.Completed);
    Check((await service.ReadAsync()).Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Reserved == 0 && a.Consumed == 3));
}
static async Task SettlementConflict()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service)); var evidence = Evidence(job, 2);
    await service.SettleAsync(job.Lease!, evidence);
    Check((await service.ReconcileAsync(evidence with { Observations = [new(Money(), 1)] })).Status == SchedulingStatus.Conflict);
    Check((await service.ReconcileAsync(Evidence(job, 1))).Status == SchedulingStatus.Conflict);
    Check((await service.ReadAsync()).Settlements.Length == 1);
}
static async Task LeaseRecovery()
{
    var (store, service) = await Setup(); var job = await Lease(service); store.Now += TimeSpan.FromSeconds(11);
    Check(await service.RecoverAsync() == 1); Check((await service.ReadAsync()).Accounts.All(a => a.Reserved == 0));
    var next = await service.AcquireAsync(job.Work.Id, "other", Guid.NewGuid(), TimeSpan.FromSeconds(10));
    Check(next.Status == SchedulingStatus.Applied && next.Job!.Lease!.Epoch == 2);
    Check((await service.DispatchAsync(job.Lease!, Guid.NewGuid())).Reason == SchedulingReason.StaleLease);
}
static async Task UncertainRecovery()
{
    var (store, service) = await Setup(); var job = await Dispatch(service, await Lease(service)); store.Now += TimeSpan.FromSeconds(11);
    Check(await service.RecoverAsync() == 1);
    Check((await service.ReadAsync()).Jobs.Single().State == ScheduledState.ReconciliationRequired);
    Check((await service.EligibleAsync()).IsEmpty && (await service.ReadAsync()).Accounts.All(a => a.Reserved > 0));
    Check((await service.AcquireAsync(job.Work.Id, "other", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Denied);
    Check((await service.ReconcileAsync(Evidence(job, 2))).Job!.State == ScheduledState.Completed);
}
static async Task ConcurrentLimits()
{
    var (_, service) = await Setup(1000, 2); var work = Enumerable.Range(0, 32).Select(_ => Work()).ToArray();
    foreach (var item in work) await service.EnqueueAsync(item);
    var results = await Task.WhenAll(work.Select(item => service.AcquireAsync(item.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))));
    Check(results.Count(r => r.Status == SchedulingStatus.Applied) == 2);
    var snapshot = await service.ReadAsync(); Check(snapshot.Accounts.Where(a => a.Definition.Resource == Slots()).All(a => a.Reserved == 2));
}
static async Task DurableDeferral()
{
    var (store, service) = await Setup(); var job = await Lease(service); await service.DeferAsync(job.Lease!, store.Now.AddMinutes(1));
    var restored = new MemoryStore(await service.ReadAsync()) { Now = store.Now }; var recovered = new DurableScheduling(restored);
    Check((await recovered.EligibleAsync()).IsEmpty); restored.Now += TimeSpan.FromMinutes(1);
    Check((await recovered.EligibleAsync()).Single().Work.Id == job.Work.Id);
}
static async Task TaskScope()
{
    var (_, service) = await Setup(); await service.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Task, "task", Money(), 1, TaskProjectId: "one"));
    await Lease(service, Work(project: "two")); var work = Work(project: "one"); await service.EnqueueAsync(work);
    Check((await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Deferred);
}
static async Task Overrun()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service));
    Check((await service.SettleAsync(job.Lease!, Evidence(job, 11))).Reason == SchedulingReason.ResourceOverrun);
    var next = Work(1); await service.EnqueueAsync(next);
    Check((await service.AcquireAsync(next.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10))).Status == SchedulingStatus.Deferred);
    Check((await service.ReadAsync()).Accounts.Where(a => a.Definition.Resource == Money()).All(a => a.Consumed == 11));
}
static async Task FormatVersion()
{
    var (_, service) = await Setup(); var job = await Dispatch(service, await Lease(service));
    await RejectAsync(() => service.SettleAsync(job.Lease!, Evidence(job, 2) with { FormatVersion = 2 }));
    Check((await service.ReadAsync()).Settlements.IsEmpty);
}
static async Task DispatchReplay()
{
    var (_, service) = await Setup(); var job = await Lease(service); var id = Guid.NewGuid();
    Check((await service.DispatchAsync(job.Lease!, id)).Status == SchedulingStatus.Applied);
    Check((await service.DispatchAsync(job.Lease!, id)).Status == SchedulingStatus.AlreadyApplied);
    Check((await service.DispatchAsync(job.Lease!, Guid.NewGuid())).Status == SchedulingStatus.Conflict);
}
static async Task Cancellation()
{
    var (_, service) = await Setup(); var before = await Lease(service); await service.CancelAsync(before.Work.Id);
    Check((await service.ReadAsync()).Accounts.All(a => a.Reserved == 0));
    var after = await Dispatch(service, await Lease(service)); await service.CancelAsync(after.Work.Id);
    Check((await service.ReadAsync()).Jobs.Single(j => j.Work.Id == after.Work.Id).State == ScheduledState.ReconciliationRequired);
    Check((await service.ReadAsync()).Accounts.All(a => a.Reserved > 0));
}
static async Task Renewal()
{
    var (store, service) = await Setup(); var job = await Lease(service);
    store.Now += TimeSpan.FromSeconds(5); Check((await service.RenewAsync(job.Lease!, TimeSpan.FromSeconds(20))).Status == SchedulingStatus.Applied);
    store.Now += TimeSpan.FromSeconds(21); Check((await service.RenewAsync(job.Lease!, TimeSpan.FromSeconds(20))).Reason == SchedulingReason.LeaseExpired);
}
static async Task ClaimLimit()
{
    var (store, service) = await Setup(); await Lease(service, Work() with { MaximumClaims = 1 }); store.Now += TimeSpan.FromSeconds(11);
    await service.RecoverAsync(); Check((await service.ReadAsync()).Jobs.Single().State == ScheduledState.Rejected);
}
static async Task LostAcknowledgement()
{
    var (store, service) = await Setup(); var job = await Lease(service); var dispatch = Guid.NewGuid(); store.LoseNextAcknowledgement = true;
    try { await service.DispatchAsync(job.Lease!, dispatch); throw new InvalidOperationException("Expected lost acknowledgement."); }
    catch (IOException) { }
    Check((await service.DispatchAsync(job.Lease!, dispatch)).Status == SchedulingStatus.AlreadyApplied);
    Check((await service.ReadAsync()).Jobs.Single().DispatchId == dispatch);
}
static async Task QuotaWindow()
{
    var store = new MemoryStore(); var service = new DurableScheduling(store); var key = new ResourceKey(ResourceKind.SubscriptionPercent, QuotaWindow: "window-1");
    foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        await service.ConfigureAsync(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? "provider" : null, Slots(), 10));
    await service.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Provider, "provider", key, 95, 90, store.Now, store.Now.AddHours(1)));
    var work = Work() with { Funding = ExecutionFunding.Subscription, Resources = [new(key, 6)] }; await service.EnqueueAsync(work);
    var denied = await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(10));
    Check(denied.Status == SchedulingStatus.Deferred && denied.Job!.EligibleAt == store.Now.AddHours(1));
    Reject(() => new SchedulingTransaction(SchedulingSnapshot.Empty, store.Now).Configure(new(Guid.NewGuid(), CapacityScope.Provider, "provider", key, 95)));
}

sealed class MemoryStore(SchedulingSnapshot? snapshot = null) : IAtomicSchedulingStorage
{
    public static readonly DateTimeOffset Epoch = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
    private SchedulingSnapshot state = snapshot ?? SchedulingSnapshot.Empty;
    private readonly SemaphoreSlim gate = new(1, 1);
    public DateTimeOffset Now { get; set; } = Epoch;
    public bool LoseNextAcknowledgement { get; set; }
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested(); var tx = new SchedulingTransaction(state, Now); var result = transition(tx);
            state = tx.Snapshot;
            if (LoseNextAcknowledgement) { LoseNextAcknowledgement = false; throw new IOException("Synthetic lost acknowledgement."); }
            return result;
        }
        finally { gate.Release(); }
    }
    public async Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken); try { return state; } finally { gate.Release(); }
    }
}
