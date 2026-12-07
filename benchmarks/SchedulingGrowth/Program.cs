using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static Guid Key(int kind, int number) => new(number, checked((short)kind), 1, new byte[8]);
static int Tenant(int number) => Math.Abs(number % 2);
static LeaseIdentity Lease(int number) => new(Key(1, number), "growth-worker", Key(2, number), 1);
static ResourceKey Capacity() => new(ResourceKind.ConcurrentExecutions);
static ResourceKey Attempts() => new(ResourceKind.Attempts);
static SettlementEvidence Evidence(int n) => new(Key(4,n), Key(1,n), true, [new(Attempts(), 1)], "growth-settlement");

static void Initialize(SchedulingTransaction tx)
{
    for (var i = 0; i < 2; i++)
        Require(tx.BootstrapWorkspace(Key(5,i), Key(6,i)) == SchedulingStatus.Applied, "workspace bootstrap");
    foreach (var scope in new[] {CapacityScope.Global, CapacityScope.Provider})
        Require(tx.Configure(new(Key(7, (int)scope), scope, scope == CapacityScope.Global ? null : "fixture",
            Capacity(), 8)).Status == SchedulingStatus.Applied, "capacity configuration");
    Require(tx.Configure(new(Key(8,0), CapacityScope.Global, null, Attempts(), 20000)).Status ==
        SchedulingStatus.Applied, "attempt limit");
}

static (ScheduledWork Work, ScheduledStepInputs Inputs) WorkAndInputs(int n, DateTimeOffset at, bool queued = false)
{
    var tenant = Tenant(n);
    var task = Key(9,n).ToString();
    var work = new ScheduledWork(Key(1,n), "fixture", task, null, "growth-job", "v1",
        ExecutionFunding.Local, [new(Capacity(),1), new(Attempts(),1)], at);
    var scope = new StepInputScope(Key(5,tenant).ToString(), task, "v1");
    var inputs = new ScheduledStepInputs(new(1, "policy", "growth", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
        [new("ready", "Ready?", TimeSpan.FromDays(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
        new(scope, Key(6,tenant), Key(6,tenant), []), "checkpoint",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", at, "v1"))])
        { EngineeringPolicyDigest = queued ? "fixture-engineering-policy" : null };
    return (work, inputs);
}

static async Task Populate(DurableScheduling scheduler, int n, bool active, DateTimeOffset? fixedTime = null, bool queued = false)
{
    var tenant = Tenant(n);
    var at = fixedTime ?? DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 5);
    var (work, inputs) = WorkAndInputs(n, at, queued);
    if (active)
    {
        var denied = await scheduler.EnqueueWorkspaceAsync(work, inputs with
            {Authority = inputs.Authority with {Requester = Key(6,1-tenant)}});
        Require(denied.Status == SchedulingStatus.Denied, "cross-workspace admission");
    }
    Require((await scheduler.EnqueueWorkspaceAsync(work, inputs)).Status == SchedulingStatus.Applied, "enqueue");
    if (queued) return;
    var held = await scheduler.AcquireAsync(work.Id, Lease(n).WorkerId, Lease(n).Token, TimeSpan.FromHours(1));
    Require(held.Status == SchedulingStatus.Applied && held.Job?.Lease == Lease(n), "acquisition");
    Require((await scheduler.DispatchGovernedAsync(held.Job!, Key(3,n), inputs)).Status == SchedulingStatus.Applied, "dispatch");
    if (!active)
        Require((await scheduler.SettleAsync(Lease(n), Evidence(n))).Job?.State == ScheduledState.Completed, "settlement");
}

static void CheckState(SchedulingSnapshot snapshot, int count, bool settled)
{
    Require(snapshot.Jobs.Length == count + 2 && snapshot.Jobs.Count(j => j.State == ScheduledState.Completed) ==
        count + (settled ? 2 : 0), "history cardinality");
    Require(snapshot.Settlements.Length == count + (settled ? 2 : 0), "settlement count");
    Require(snapshot.Accounts.Single(a => a.Definition.Resource == Attempts()).Consumed == count + (settled ? 2 : 0),
        "accounted attempts");
    Require(snapshot.Accounts.All(a => a.Reserved == (settled ? 0 : 2)), "active holds");
    Require(snapshot.MembershipEvents.Select(m => m.Membership.Workspace).Distinct().Count() == 2, "two workspaces");
}

// Every action below uses real Core transitions. The native runner gives each measured
// transition its own tagged runtime connection. Setup, oracle and cleanup use separate tags.
static async Task MutationCycle(int tenant, DateTimeOffset at, Func<string, Func<DurableScheduling, Task>, Task> measure,
    Func<Task> expire)
{
    var main = -10 - tenant;
    var pending = -12 - tenant;
    var lost = -14 - tenant;
    var (work, inputs) = WorkAndInputs(main, at);
    ScheduledJob? claimed = null;
    await measure("setup-denial", async s =>
        Require((await s.EnqueueWorkspaceAsync(work, inputs with { Authority = inputs.Authority with { Requester = Key(6,1-tenant) } })).Status
            == SchedulingStatus.Denied, "mutation cross-workspace denial"));
    await measure("enqueue", async s => Require((await s.EnqueueWorkspaceAsync(work, inputs)).Status == SchedulingStatus.Applied, "mutation enqueue"));
    await measure("acquire", async s =>
    {
        var held = await s.AcquireAsync(work.Id, Lease(main).WorkerId, Lease(main).Token, TimeSpan.FromHours(1));
        Require(held.Status == SchedulingStatus.Applied && held.Job?.Lease == Lease(main), "mutation acquisition");
        claimed = held.Job;
    });
    await measure("renew", async s =>
    {
        var renewed = await s.RenewAsync(Lease(main), TimeSpan.FromMinutes(59));
        Require(renewed.Status == SchedulingStatus.Applied && renewed.Job?.Lease == Lease(main), "mutation renewal");
        claimed = renewed.Job;
    });
    await measure("dispatch", async s =>
        Require((await s.DispatchGovernedAsync(claimed!, Key(3,main), inputs)).Status == SchedulingStatus.Applied, "mutation dispatch"));
    var unknown = Evidence(main) with { Id = Key(11,main), Observations = [new(Attempts(), null)] };
    await measure("unknown", async s =>
        Require((await s.SettleAsync(Lease(main), unknown)).Job?.Reason == SchedulingReason.UnknownConsumption, "mutation unknown hold"));
    await measure("oracle-unknown", async s =>
    {
        var snapshot = await s.ReadAsync();
        var account = snapshot.Accounts.Single(a => a.Definition.Resource == Attempts());
        var holds = snapshot.Reservations.Where(r => r.JobId == work.Id).ToArray();
        Require(holds.Length == 3 && holds.Single(r => r.AccountId == account.Definition.Id) is { Held: 1, Actual: null } &&
            holds.Where(r => r.AccountId != account.Definition.Id).All(r => r.Held == 0 && r.Actual == 0) &&
            snapshot.Settlements.Count(e => e.Evidence.JobId == work.Id) == 1, "mutation unknown accounting");
    });
    await measure("reconcile", async s =>
        Require((await s.ReconcileAsync(Evidence(main))).Job?.State == ScheduledState.Completed, "mutation reconcile"));
    await measure("replay", async s =>
        Require((await s.ReconcileAsync(Evidence(main))).Status == SchedulingStatus.AlreadyApplied, "mutation replay"));

    await measure("setup-expiry", async s =>
    {
        foreach (var n in new[] { pending, lost })
        {
            var (w, i) = WorkAndInputs(n, at);
            Require((await s.EnqueueWorkspaceAsync(w, i)).Status == SchedulingStatus.Applied, "expiry setup enqueue");
            var held = await s.AcquireAsync(w.Id, Lease(n).WorkerId, Lease(n).Token, TimeSpan.FromSeconds(n == lost ? 30 : 1));
            Require(held.Job?.Lease == Lease(n), "expiry setup lease");
            if (n == lost)
            {
                Require((await s.DispatchGovernedAsync(held.Job!, Key(3,n), i)).Status == SchedulingStatus.Applied, "expiry setup dispatch");
                Require((await s.RenewAsync(Lease(n), TimeSpan.FromSeconds(1))).Status == SchedulingStatus.Applied, "expiry setup renewal");
            }
        }
    });
    await expire();
    await measure("recover", async s => Require(await s.RecoverAsync() == 2, "mutation expiry recovery"));
    await measure("oracle-recovery", async s =>
    {
        var snapshot = await s.ReadAsync();
        Require(snapshot.Jobs.Single(j => j.Work.Id == Key(1,pending)).State == ScheduledState.Queued &&
            snapshot.Jobs.Single(j => j.Work.Id == Key(1,lost)).State == ScheduledState.ReconciliationRequired &&
            snapshot.Reservations.Where(r => r.JobId == Key(1,pending)).All(r => r.Actual == 0 && r.Held == 0) &&
            snapshot.Reservations.Count(r => r.JobId == Key(1,lost) && r.Held == 1 && r.Actual is null) == 3,
            "mutation recovery accounting");
    });
    await measure("cancel", async s => Require((await s.CancelAsync(Key(1,pending))).Job?.State == ScheduledState.Cancelled, "mutation cancel"));
    await measure("cleanup", async s =>
        Require((await s.ReconcileAsync(Evidence(lost) with { Observations = [new(Attempts(),0)] })).Job?.State
            == ScheduledState.Completed, "mutation expiry reconciliation"));
}

static void VerifyMutationFinal(SchedulingSnapshot snapshot, int size)
{
    Require(snapshot.Jobs.Length == size+8 && snapshot.Jobs.Count(j => j.State == ScheduledState.Completed) == size+6 &&
        snapshot.Jobs.Count(j => j.State == ScheduledState.Cancelled) == 2 && snapshot.Settlements.Length == size+8,
        "mutation final cardinalities");
    Require(snapshot.Accounts.All(a => a.Reserved == 0 && a.Consumed == (a.Definition.Resource == Attempts() ? size+4 : 0)),
        "mutation final balances");
    for (var tenant=0; tenant<2; tenant++)
    foreach (var n in new[]{-10-tenant, -12-tenant, -14-tenant})
    {
        var target = Key(1,n);
        var registration = snapshot.Clarifications.Single(c => c.JobId == target && c.Kind == ClarificationEventKind.Registered);
        Require(registration.Inputs.Authority.Requester == Key(6,tenant) && registration.Inputs.Authority.Scope.Workspace == Key(5,tenant).ToString()
            && snapshot.Jobs.Single(j => j.Work.Id == target).Claims == 1, "mutation final tenant and claims");
    }
}

var action = args[0];
if (args is ["export-sql-growth-seed", var output, var clockAnchor])
{
    var past = new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
    var liveAt = DateTimeOffset.ParseExact(clockAnchor,"yyyy-MM-ddTHH:mm:ssZ",
        System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal);
    var merged = SchedulingSnapshot.Empty;
    using var file = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write));
    for (var batch = 0; batch <= 100; batch++)
    {
        var stamp = batch == 0 ? liveAt : past;
        var registered = new SchedulingTransaction(SchedulingSnapshot.Empty, past.AddYears(-1));
        Initialize(registered);
        var tx = new SchedulingTransaction(registered.Snapshot, stamp);
        var seed = new DurableScheduling(new SeedBatch(tx));
        if (batch == 0)
        {
            foreach (var n in new[]{-2,-1}) await Populate(seed,n,true,liveAt.AddSeconds(-5));
            await Populate(seed,-3,false,liveAt.AddSeconds(-5),queued:true);
        }
        else
        {
            for (var n = (batch-1)*100+1; n <= batch*100; n++)
                await Populate(seed,n,false,past.AddSeconds(-5));
        }
        var delta=tx.Snapshot;
        // Normalize generated event IDs by job and version; the independent full-domain validator
        // below still checks checkpoint scope, versions, reservations and every settlement.
        delta = delta with { Clarifications = [..delta.Clarifications.Select(c=>c with {
            Id=Key(100+checked((int)c.Version), System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(c.JobId.ToByteArray()))})] };
        var prior = merged.Accounts.ToDictionary(a=>a.Definition.Id);
        var accounts = delta.Accounts.Select(a=>prior.TryGetValue(a.Definition.Id,out var old)
            ? a with {Consumed=old.Consumed+a.Consumed, Reserved=old.Reserved+a.Reserved} : a).ToImmutableArray();
        merged = merged with { Accounts=accounts, MembershipEvents=batch==0 ? delta.MembershipEvents : merged.MembershipEvents,
            Jobs=merged.Jobs.AddRange(delta.Jobs),Reservations=merged.Reservations.AddRange(delta.Reservations),
            Settlements=merged.Settlements.AddRange(delta.Settlements),Clarifications=merged.Clarifications.AddRange(delta.Clarifications) };
        if (batch is 0 or 1 or 10 or 100)
            _ = new SchedulingTransaction(merged,liveAt);
        file.WriteLine(JsonSerializer.Serialize(delta with {Accounts=accounts,
            MembershipEvents=batch==0 ? delta.MembershipEvents : []}));
    }
    return;
}
if (action == "self-test")
{
    var utc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, utc);
    Initialize(tx);
    var scheduler = new DurableScheduling(new SeedBatch(tx));
    for (var n=1; n<=4; n++) await Populate(scheduler, n, false);
    foreach (var n in new[]{-2,-1}) await Populate(scheduler, n, true);
    var snapshot = tx.Snapshot;
    _ = new SchedulingTransaction(snapshot, utc);
    CheckState(snapshot, 4, false);
    foreach (var n in new[]{-2,-1})
    {
        Require((await scheduler.SettleAsync(Lease(n), Evidence(n))).Job?.TerminalConfirmed == true, "settle");
        Require((await scheduler.SettleAsync(Lease(n), Evidence(n))).Status == SchedulingStatus.AlreadyApplied,
            "settlement replay");
    }
    CheckState(tx.Snapshot, 4, true);
    var memory = new MutationMemory(tx.Snapshot, utc);
    var memoryScheduler = new DurableScheduling(memory);
    foreach (var tenant in new[] { 0, 1 })
        await MutationCycle(tenant, utc.AddSeconds(-5), (_, operation) => operation(memoryScheduler),
            () => { memory.Now = memory.Now.AddSeconds(2); return Task.CompletedTask; });
    VerifyMutationFinal(await memoryScheduler.ReadAsync(), 4);
    Console.WriteLine("PASS two mutation cycles, unknown exposure, recovery, cancellation, tenant and balance oracles");
    Console.WriteLine("PASS domain seed, workspace denial, accounting and replayable terminal state");
    return;
}

var port = int.Parse(args[1]);
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing private fixture credential");
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
var lineage = PostgreSqlMigrationLineage.PortableV1;
var migration = action is "migrate" or "upgrade";
var options = new PostgreSqlConnectionOptions(migration ? PostgreSqlConnectionPurpose.TestMigration :
    PostgreSqlConnectionPurpose.TestRuntime, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = migration ? identity.Test.Migrator : identity.Test.Runtime,
    ApplicationName = "growth-" + action + (args.Length > 3 ? "-" + args[3] : ""), CommandTimeoutSeconds = 240
};
await using var source = new PostgreSqlConnectionSource(options, password);
if (migration)
{
    var runner = new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage));
    var applied = await runner.RunAsync(source, new(MigrationAction.Apply, AllowMigration:true));
    Require(applied.Error == MigrationError.None && (action == "upgrade" || !applied.Committed.IsEmpty), "fresh portable migrations");
    var validated = await runner.RunAsync(source, new(MigrationAction.Validate));
    Require(validated.Error == MigrationError.None && validated.Plan?.Applied.Length > 0 &&
        (action == "upgrade" || validated.Plan.Applied.Length == applied.Committed.Length), "migration checksums");
    return;
}
var store = new PostgreSqlOrchestrationPersistence(source);
var durable = new DurableScheduling(store);
var size = int.Parse(args[2]);
if (action == "seed")
{
    await store.TransactAsync(tx => { Initialize(tx); return true; });

    // These governed fixture jobs do not use automatic engineering
    // task registration. Establish their legitimate prerequisites
    // through the same persistence contract used by the product.
    var registeredAt = DateTimeOffset.FromUnixTimeSeconds(
        DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10);
    foreach (var n in Enumerable.Range(1, size)
        .Concat(new[] { -2, -1, -10, -11, -12, -13, -14, -15 }))
    {
        Require(await store.RegisterTaskAsync(
            new(Key(9,n).ToString(), null, registeredAt), default)
            == PersistenceWriteResult.Applied,
            "fixture task registration");
    }

    for (var first=1; first<=size; first+=100)
    {
        var batchEnd = Math.Min(first+100, size+1);
        await store.TransactAsync(tx =>
        {
            // The batch uses only the real domain transitions on this private adapter transaction.
            var seed = new DurableScheduling(new SeedBatch(tx));
            for (var n=first; n<batchEnd; n++) Populate(seed,n,false).GetAwaiter().GetResult();
            return true;
        });
        // The parent owns this private directory. Publish completed transactions only.
        if (args.Length > 5 && args[5] != "-")
        {
            var counter = Path.Combine(args[5], "committed");
            File.WriteAllText(counter + ".pending", (batchEnd - 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            File.Move(counter + ".pending", counter, true);
        }
    }
    foreach (var n in new[]{-2,-1}) await Populate(durable,n,true);
    CheckState(await durable.ReadAsync(),size,false);
    return;
}
if (action == "finish")
{
    Require(await durable.RecoverAsync() == 0, "unexpired active work");
    foreach (var n in new[]{-2,-1})
    {
        Require((await durable.SettleAsync(Lease(n),Evidence(n))).Job?.State == ScheduledState.Completed, "terminal settlement");
        Require((await durable.SettleAsync(Lease(n),Evidence(n))).Status == SchedulingStatus.AlreadyApplied, "settlement replay");
    }
    CheckState(await durable.ReadAsync(),size,true);
    return;
}
if (action == "mutation-final")
{
    VerifyMutationFinal(await durable.ReadAsync(), size);
    return;
}
if (action == "mutation-cycle")
{
    var tenant = int.Parse(args[3]);
    var observations = new Dictionary<string, object>();
    await MutationCycle(tenant, DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()-5), async (name, operation) =>
    {
        await using var local = new PostgreSqlConnectionSource(options with { ApplicationName = $"growth-mut-{name}-{tenant}" }, password);
        var service = new DurableScheduling(new PostgreSqlOrchestrationPersistence(local));
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var allocated = GC.GetTotalAllocatedBytes(true);
        var start = Stopwatch.GetTimestamp();
        await operation(service);
        var elapsed = Stopwatch.GetElapsedTime(start);
        process.Refresh();
        observations.Add(name, new { latencyMs = elapsed.TotalMilliseconds, cpuMs = (process.TotalProcessorTime-cpu).TotalMilliseconds,
            allocatedBytes = GC.GetTotalAllocatedBytes(true)-allocated, rssBytes = process.WorkingSet64 });
    }, () => Task.Delay(TimeSpan.FromSeconds(1.5)));
    Console.WriteLine(JsonSerializer.Serialize(observations));
    return;
}
await using var registry = new ProviderRegistry();
var noPlans = new EmptyQueuePlans();
var workflow = new EngineeringWorkflowService(store, store, registry, noPlans, noPlans, TimeProvider.System);
var worker = int.Parse(args[3]);
#if !V04_REFERENCE
var activeId = worker==0 ? -2 : -1;
#endif
async Task Once()
{
    switch(action)
    {
        case "empty":
            await workflow.RunNextEngineeringAsync(default);
            break;
#if !V04_REFERENCE
        case "members-scoped":
        case "members-snapshot":
            var workspace = Key(5,worker);
            var administrator = Key(6,worker);
            var events = action == "members-scoped"
                ? await new WorkspaceMembershipReads(store).ReadMembershipHistoryAsync(workspace,administrator,default)
                : SchedulingTransaction.ReadAtCurrentTime(await store.ReadAsync(default), TimeProvider.System)
                    .ReadMembershipHistory(workspace,administrator);
            Require(events is { Length: 1 } && events.Value[0].Membership.Principal == administrator,
                "workspace member list must contain only its bootstrap administrator");
            break;
        case "authority":
            Require(await durable.MayInvokeTeamDispatchAsync(Lease(activeId),Key(3,activeId),TimeProvider.System), "active dispatch denied");
            break;
        case "checkpoint":
            var c = await store.ReadCheckpointAsync(Key(1,activeId),1,default);
            Require(c.Job?.Lease == Lease(activeId) && c.Current?.Kind == ClarificationEventKind.Dispatched &&
                c.Registration?.Kind == ClarificationEventKind.Registered && c.Reservations.Length==3 &&
                c.Reservations.All(r=>r.Held==1), "job checkpoint or capacity mismatch");
            break;
#endif
        default: throw new ArgumentException("Unknown workload");
    }
}

var repetitions = int.Parse(args[4]);
var barrier = args[5];
if (barrier != "-")
{
    for (var i=0;i<5;i++) await Once();
    File.WriteAllText(Path.Combine(barrier,$"ready-{worker}"),"");
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    while (!File.Exists(Path.Combine(barrier,"go"))) await Task.Delay(10,deadline.Token);
}
using var process = Process.GetCurrentProcess();
var cpu = process.TotalProcessorTime;
var allocated = GC.GetTotalAllocatedBytes(true);
var samples = new double[repetitions];
var start = Stopwatch.GetTimestamp();
for (var i=0;i<repetitions;i++)
{
    var since = Stopwatch.GetTimestamp();
    await Once();
    samples[i] = Stopwatch.GetElapsedTime(since).TotalMilliseconds;
}
var end = Stopwatch.GetTimestamp();
process.Refresh();
var measured = new { start, end, frequency = Stopwatch.Frequency, samples,
    allocatedBytes = GC.GetTotalAllocatedBytes(true)-allocated,
    cpuMs = (process.TotalProcessorTime-cpu).TotalMilliseconds, rssBytes = process.WorkingSet64 };
Console.WriteLine(JsonSerializer.Serialize(measured));

// Fixture-only batch binding. The adapter validates and persists the resulting snapshot atomically.
sealed class SeedBatch(SchedulingTransaction tx) : IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> transition, CancellationToken cancellationToken = default) =>
        Task.FromResult(transition(tx));
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(tx.Snapshot);
}

sealed class EmptyQueuePlans : IEngineeringWorkflowEstimate, IEngineeringWorkflowPlans
{
    public MemberUsageQuote? Find(ScheduledWork work) => throw new InvalidOperationException("Unexpected estimate");
    public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority authority, WorkflowMode mode, Guid run,
        CancellationToken token) => throw new InvalidOperationException("Unexpected admission");
    public Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken token) => throw new InvalidOperationException("Unexpected dispatch");
}

sealed class MutationMemory(SchedulingSnapshot initial, DateTimeOffset now) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = initial;
    public DateTimeOffset Now { get; set; } = now;
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> operation, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(snapshot, Now);
        var result = operation(tx);
        snapshot = tx.Snapshot;
        _ = new SchedulingTransaction(snapshot, Now);
        return Task.FromResult(result);
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
}
