using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var from = now.AddMinutes(-1);
var until = now.AddMinutes(1);
const string provider = "fixture-inference";
var usd = new ResourceKey(ResourceKind.MonetarySpend, "USD");
var attempts = new ResourceKey(ResourceKind.Attempts);
var global = Guid.NewGuid();
var providerAccount = Guid.NewGuid();
var local = new Team(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
var foreign = new Team(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
var store = new SnapshotStorage(now);
var scheduler = new DurableScheduling(store);
var memberActivity = new MemberActivityReports(store);
foreach (var team in new[] { local, foreign })
{
    await store.TransactAsync(tx =>
    {
        Require(tx.BootstrapWorkspace(team.Workspace, team.Admin) == SchedulingStatus.Applied &&
            tx.ChangeMembership(team.Workspace, team.Admin, team.Requester, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
            tx.ChangeMembership(team.Workspace, team.Requester, team.Requester, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
            "Bind each workspace requester and their separate operator.");
        Require(tx.ChangeMemberCredit(team.Workspace, team.Admin, team.Requester,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 50, "Bounded synthetic allowance")) == SchedulingStatus.Applied,
            "Enrol the exact workspace member without authorizing real spend.");
        return true;
    });
    Require((await scheduler.ConfigureAsync(CapacityDefinition.WorkspaceFunding(team.Account, team.Workspace, usd, 100))).Status ==
        SchedulingStatus.Applied, "Provision each workspace constraint.");
}
foreach (var definition in new CapacityDefinition[]
{
    new(global, CapacityScope.Global, null, usd, 200, InitialConsumed: 37),
    new(providerAccount, CapacityScope.Provider, provider, usd, 200, InitialConsumed: 19),
    new(Guid.NewGuid(), CapacityScope.Global, null, attempts, 20),
    new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.ConcurrentExecutions), 10),
    new(Guid.NewGuid(), CapacityScope.Provider, provider, new(ResourceKind.ConcurrentExecutions), 10),
})
    Require((await scheduler.ConfigureAsync(definition)).Status == SchedulingStatus.Applied, "Bound shared capacity.");

var selected = await DispatchAsync(local, ExecutionFunding.MeteredMonetary, 12);
await ObserveAsync(selected, actual: 4);
var unrelated = await DispatchAsync(null, ExecutionFunding.MeteredMonetary, 30);
await ObserveAsync(unrelated, actual: 29);
var initial = await scheduler.ReadAsync();
Require(initial.Accounts.Single(account => account.Definition.Id == global).Consumed == 70 &&
    initial.Accounts.Single(account => account.Definition.Id == providerAccount).Consumed == 52 &&
    initial.Settlements.Any(row => row.Evidence.JobId == unrelated.Work.Id && row.Evidence.Observations.Contains(new(usd, 29))),
    "The same global/provider books contain independently committed out-of-scope USD.");
var holds = initial.Reservations.Where(row => row.JobId == selected.Work.Id &&
    new[] { global, providerAccount, local.Account }.Contains(row.AccountId)).ToArray();
Require(holds.Length == 3 && holds.All(row => row is { Reserved: 12, Held: 0, Actual: 4 }),
    "All three real constraints record the one exact provider charge.");
var first = OperationalIntelligence.Project(initial, local.Workspace, from, until);
Require(first.Finance is { KnownSettledUsd: 4, ReservedUsd: 12, HeldUsd: 0, ReleasedUsd: 8, UnknownCharges: 0, Discrepancies: 0 } &&
    await MemberAsync(local) is { ProviderSettledUsd: 4, SettledUsdAttempts: 1, Balance.SettledUsd: 4 },
    "Provider reports must count the exact engineering settlement once, excluding unrelated and carry-in balances.");
Console.WriteLine("PASS engineering cost excludes shared-account carry-in and unrelated ledger USD without multiplying matched constraints");

var outside = await DispatchAsync(foreign, ExecutionFunding.MeteredMonetary, 10);
await ObserveAsync(outside, actual: 7);
var across = await scheduler.ReadAsync();
Require(across.Accounts.Single(account => account.Definition.Id == global).Consumed == 77 &&
    OperationalIntelligence.Project(across, local.Workspace, from, until).Finance.KnownSettledUsd == 4 &&
    OperationalIntelligence.Project(across, foreign.Workspace, from, until).Finance.KnownSettledUsd == 7 &&
    await MemberAsync(local) is { ProviderSettledUsd: 4, SettledUsdAttempts: 1 } &&
    await MemberAsync(foreign) is { ProviderSettledUsd: 7, SettledUsdAttempts: 1 } &&
    await memberActivity.ReadAsync(foreign.Workspace, local.Requester, foreign.Requester, from, until) is null,
    "The same provider accepts two real charges without leaking or aggregating a foreign workspace across report scope.");
Console.WriteLine("PASS same-provider foreign workspace settlement cannot inflate or disclose the scoped engineering total");

var subscription = await DispatchAsync(local, ExecutionFunding.Subscription, 0);
await ObserveAsync(subscription, actual: null);
var unknown = await DispatchAsync(local, ExecutionFunding.MeteredMonetary, 9);
await ObserveAsync(unknown, actual: null);
var pending = await scheduler.ReadAsync();
var report = OperationalIntelligence.Project(pending, local.Workspace, from, until);
Require(report.Finance is { KnownSettledUsd: 4, ReservedUsd: 21, HeldUsd: 9, ReleasedUsd: 8, UnknownCharges: 1,
        UnknownExposureUsd: 9, ReconciliationBacklog: 1 } &&
    await MemberAsync(local) is { ProviderSettledUsd: 4, SubscriptionAttempts: 1, UnratedAttempts: 1,
        SettledUsdAttempts: 1, Balance.UnresolvedUsd: 9 },
    "A confirmed subscription attempt is distinct from unrated monetary exposure, and known settled USD stays isolated.");
Console.WriteLine("PASS subscription and unresolved metered usage remain distinct from known engineering USD");
Console.WriteLine("PASS V04 engineering financial report scope (3 checks)");

async Task<ScheduledJob> DispatchAsync(Team? team, ExecutionFunding funding, decimal maximum)
{
    var work = new ScheduledWork(Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"),
        team is null ? "external-fixture" : "engineering", "fixture", "v1", funding,
        maximum > 0 ? [new(usd, maximum), new(attempts, 1)] : [new(attempts, 1)], now);
    var scope = new StepInputScope(team?.Workspace.ToString("D") ?? "outside-scope", work.TaskId, work.WorkVersion);
    ScheduledStepInputs? inputs = team is null ? null : new(
        new(1, "policy-v1", "analyze", WorkflowMode.Analyze, [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
            [new("ready", "Ready?", TimeSpan.FromMinutes(10), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
        new(scope, team.Requester, team.Requester, []), "fixture",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))])
    {
        EngineeringPolicyDigest = new string('a', 64),
        UsageQuote = new("fixture-v1", from, until, maximum, true),
    };
    var registration = inputs is null ? await scheduler.EnqueueAsync(work) : await scheduler.EnqueueWorkspaceAsync(work, inputs);
    Require(registration.Status == SchedulingStatus.Applied,
        $"Expected scoped registration. Actual {registration.Status}/{registration.Reason}.");
    var acquired = await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30));
    Require(acquired is { Status: SchedulingStatus.Applied, Job.Lease: not null },
        $"Expected exact lease. Actual {acquired.Status}/{acquired.Reason}.");
    var dispatch = Guid.NewGuid();
    var result = inputs is null ? await scheduler.DispatchAsync(acquired.Job!.Lease!, dispatch) :
        await scheduler.DispatchGovernedAsync(acquired.Job!, dispatch, inputs);
    Require(result is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Dispatching },
        "Record a deterministic dispatch without launching a provider.");
    return result.Job!;
}

async Task ObserveAsync(ScheduledJob job, decimal? actual)
{
    var subscription = job.Work.Funding == ExecutionFunding.Subscription;
    var receipt = new SettlementEvidence(Guid.NewGuid(), job.Work.Id, true,
        subscription ? [new(attempts, 1), new(new(ResourceKind.MemberAllowanceUsd), 0)] : [new(attempts, 1), new(usd, actual)], "fixture-usage");
    var result = await scheduler.SettleAsync(job.Lease!, receipt);
    var expected = subscription || actual.HasValue ? ScheduledState.Completed : ScheduledState.ReconciliationRequired;
    Require(result.Job?.State == expected, $"Require the exact fixture settlement disposition {expected}, observed {result.Status}/{result.Reason}.");
}

Task<MemberActivityReport?> MemberAsync(Team team) =>
    memberActivity.ReadAsync(team.Workspace, team.Requester, team.Requester, from, until);

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Team(Guid Workspace, Guid Admin, Guid Requester, Guid Account);

sealed class SnapshotStorage(DateTimeOffset now) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        var transaction = new SchedulingTransaction(snapshot, now);
        var result = transition(transaction);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
}
