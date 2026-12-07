using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

static Guid Key(int family, int number) => new(number, checked((short)family), 1, new byte[8]);
static ResourceKey Usd() => new(ResourceKind.MonetarySpend, "USD");
static ResourceKey Prepaid() => new(ResourceKind.PrepaidDebit, "USD");
static ResourceKey Slots() => new(ResourceKind.ConcurrentExecutions);
static void Require(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("Recovery check failed: " + name);
}
static DateTimeOffset Now() => DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
static int Tenant(int n) => n % 2;
static LeaseIdentity Lease(int n, int worker) => new(Key(1,n), $"worker-{worker}", Key(2 + worker,n),1);
static SettlementEvidence Evidence(int n, decimal? actual, bool known) =>
    new(Key(known ? 15 : 16,n),Key(1,n),true,[new(Usd(),actual)],"fixture-receipt");

static ScheduledStepInputs Inputs(int n)
{
    var workspace = Key(10,Tenant(n));
    var principal = Key(11,Tenant(n));
    var task = Key(12,n).ToString();
    var at = Now().AddMinutes(-1);
    var scope = new StepInputScope(workspace.ToString(),task,"v1");
    return new ScheduledStepInputs(new(1,"policy","review",WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue,WorkflowBoundary.Retry,WorkflowBoundary.Dispatch],
        [new("verified","Ready?",TimeSpan.FromHours(2),[new(ContextOrigin.Repository,"fixture")],["yes"])]),
        new(scope,principal,principal,[]),"test-checkpoint",
        [new(scope,"verified","yes",new(ContextOrigin.Repository,"fixture",at,"v1"))])
        {UsageQuote=new("price-v1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(100),30,true)};
}

static async Task Seed(IAtomicSchedulingStorage storage)
{
    await storage.TransactAsync(tx =>
    {
        foreach (var w in new[]{0,1})
        {
            var workspace = Key(10,w);
            var principal = Key(11,w);
            Require(tx.BootstrapWorkspace(workspace,principal)==SchedulingStatus.Applied,"workspace bootstrap");
            Require(tx.Configure(CapacityDefinition.WorkspaceFunding(Key(5,w),workspace,Usd(),100)).Status ==
                SchedulingStatus.Applied,"tenant capacity");
            Require(tx.Configure(CapacityDefinition.WorkspaceFunding(Key(17,w),workspace,Prepaid(),100)).Status ==
                SchedulingStatus.Applied,"prepaid tenant capacity");
            Require(tx.ChangeMemberCredit(workspace,principal,principal,
                new(Key(6,w),MemberCreditChange.EnrolPilot,null,"fixture enrolment")) == SchedulingStatus.Applied,"allowance");
        }
        foreach (var scope in new[]{CapacityScope.Global,CapacityScope.Provider})
        {
            var provider = scope == CapacityScope.Global ? null : "fixture";
            Require(tx.Configure(new(Key(7,(int)scope),scope,provider,Usd(),provider == null ? 100 : 50)).Status ==
                SchedulingStatus.Applied,"funding cap");
            Require(tx.Configure(new(Key(18,(int)scope),scope,provider,Prepaid(),provider == null ? 50 : 100)).Status ==
                SchedulingStatus.Applied,"prepaid cap");
            Require(tx.Configure(new(Key(8,(int)scope),scope,provider,Slots(),4)).Status ==
                SchedulingStatus.Applied,"occupancy cap");
        }
        Require(tx.Configure(new(Key(19,1),CapacityScope.Provider,"other",Usd(),100)).Status==SchedulingStatus.Applied,"second provider");
        Require(tx.Configure(new(Key(19,2),CapacityScope.Provider,"other",Slots(),4)).Status==SchedulingStatus.Applied,"second provider slots");
        return true;
    });
    var scheduler = new DurableScheduling(storage);
    for (var n=0; n<9; n++)
    {
        var prepaid = n is 4 or 5;
        var work = new ScheduledWork(Key(1,n),n >= 6 ? "other" : "fixture",Key(12,n).ToString(),null,"recovery","v1",
            prepaid ? ExecutionFunding.PrepaidMonetaryCredit : ExecutionFunding.MeteredMonetary,
            [new(prepaid ? Prepaid() : Usd(),30)],Now().AddMinutes(-1));
        if (storage is IOrchestrationPersistence persistence)
        {
            var task = new TaskMetadata(work.TaskId, work.ProjectId, DateTimeOffset.UnixEpoch);
            Require(await persistence.RegisterTaskAsync(task, CancellationToken.None) == PersistenceWriteResult.Applied,
                "register fixture task metadata");
        }
        var inputs=Inputs(n);
        var wrong = inputs with {Authority=inputs.Authority with {Requester=Key(11,1-Tenant(n))}};
        Require((await scheduler.EnqueueWorkspaceAsync(work,wrong)).Status == SchedulingStatus.Denied,"foreign requester");
        Require((await scheduler.EnqueueWorkspaceAsync(work,inputs)).Status == SchedulingStatus.Applied,"workspace admission");
    }
}
static Task<SchedulingResult> Acquire(DurableScheduling service, int n, int w) =>
    service.AcquireAsync(Key(1,n),Lease(n,w).WorkerId,Lease(n,w).Token,TimeSpan.FromMinutes(10));

static async Task<SchedulingResult> Dispatch(DurableScheduling service, int n, int worker)
{
    var job = (await service.ReadAsync()).Jobs.Single(j=>j.Work.Id==Key(1,n));
    Require(job.Lease==Lease(n,worker),"expected fence");
    return await service.DispatchGovernedAsync(job,Key(14,n),Inputs(n));
}
static async Task Balance(IAtomicSchedulingStorage store, int tenant, decimal available, decimal held, decimal spent)
{
    var principal = Key(11,tenant);
    var b = await store.TransactAsync(tx=>tx.ReadMemberCredit(Key(10,tenant),principal,principal));
    Require(b is not null && b.AvailableUsd==available && b.ReservedUsd==held && b.SettledUsd==spent,"allowance conservation");
}
static async Task Offline()
{
    var ram = new MemoryStore();
    await Seed(ram);
    var scheduler = new DurableScheduling(ram);
    foreach (var jobs in new[]{new[]{4,5},new[]{6,8}})
    {
        var competed = await Task.WhenAll(jobs.Select((n,i)=>Task.Run(()=>Acquire(scheduler,n,i))));
        var admitted = Array.FindIndex(competed,r=>r.Status==SchedulingStatus.Applied);
        Require(admitted >= 0 && competed.Count(r=>r.Status==SchedulingStatus.Applied)==1,
            jobs[0]==4 ? "shared global prepaid ceiling" : "member-only ceiling");
        Require((await scheduler.CancelAsync(Key(1,jobs[admitted]))).Status==SchedulingStatus.Applied,"release undispatched reservation");
    }
    var outcomes = await Task.WhenAll(Enumerable.Range(0,2).Select(n=>Task.Run(()=>Acquire(scheduler,n,n))));
    var winner = Array.FindIndex(outcomes,o=>o.Status==SchedulingStatus.Applied);
    Require(winner >= 0 && outcomes.Count(o=>o.Status==SchedulingStatus.Applied)==1,"shared provider ceiling");
    Require((await scheduler.ReadAsync()).Accounts.Single(a=>a.Definition.Id==Key(7,1)).Reserved==30,"provider hold");
    await Balance(ram,winner,20,30,0);
    await Balance(ram,1-winner,50,0,0);
    Require((await Dispatch(scheduler,winner,winner)).Status==SchedulingStatus.Applied,"new intent");
    Require((await Dispatch(scheduler,winner,winner)).Status==SchedulingStatus.AlreadyApplied,"lost intent acknowledgement");
    ram.Time=ram.Time.AddMinutes(11);
    Require(await scheduler.RecoverAsync()==1,"recover expired dispatch");
    Require((await Acquire(scheduler,winner,1-winner)).Status==SchedulingStatus.Denied,"uncertain attempt hidden from worker");
    Require((await scheduler.ReconcileAsync(Evidence(winner,null,false))).Job?.State==ScheduledState.ReconciliationRequired,"unknown retained");
    await Balance(ram,winner,20,30,0);
    var known=Evidence(winner,12,true);
    Require((await scheduler.ReconcileAsync(known)).Job?.State==ScheduledState.Completed,"later evidence");
    Require((await scheduler.SettleAsync(Lease(winner,winner),known)).Status==SchedulingStatus.AlreadyApplied,"expired matching fence replay");
    Require((await scheduler.SettleAsync(Lease(winner,1-winner),known)) is {Status:SchedulingStatus.Conflict,Job:null},"foreign lease replay");
    Require((await scheduler.SettleAsync(Lease(1-winner,1-winner),known)) is {Status:SchedulingStatus.Conflict,Job:null},"other job replay");
    Require((await scheduler.ReconcileAsync(known with {Observations=[new(Usd(),11)]})).Status==SchedulingStatus.Conflict,"conflicting evidence");
    await Balance(ram,winner,38,0,12);
    await Balance(ram,1-winner,50,0,0);
    var provider=(await scheduler.ReadAsync()).Accounts.Single(a=>a.Definition.Id==Key(7,1));
    Require(provider.Consumed==12 && provider.Reserved==0,"provider charge and release");
    Console.WriteLine("PASS competing tenants, uncertain exposure, reconciled debit and fenced settlement replay");
}

if (args is ["self-test"])
{
    await Offline();
    return;
}
var action=args[0];
var port=int.Parse(args[1]);
var n=int.Parse(args[2]);
var w=int.Parse(args[3]);
var password=Console.ReadLine() ?? throw new InvalidOperationException("Missing private fixture credential");
var migrator=action=="migrate";
var identity=PostgreSqlDeploymentIdentity.Orchestrix;
var lineage=PostgreSqlMigrationLineage.PortableV1;
var options=new PostgreSqlConnectionOptions(migrator ? PostgreSqlConnectionPurpose.TestMigration : PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback,identity,lineage)
    { Host="127.0.0.1",Port=port,Database=identity.Test.Database,Username=migrator ? identity.Test.Migrator : identity.Test.Runtime,
      ApplicationName="orchestrix-recovery-fixture"};
await using var source=new PostgreSqlConnectionSource(options,password);
if (migrator)
{
    var runner=new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage));
    var apply=await runner.RunAsync(source,new(MigrationAction.Apply,AllowMigration:true));
    Require(apply.Error==MigrationError.None && !apply.Committed.IsEmpty,"isolated migration");
    return;
}
var store=new PostgreSqlOrchestrationPersistence(source);
var durable=new DurableScheduling(store);
void Signal(string value) { Console.WriteLine(value); Console.Out.Flush(); }
void Pause() { Signal("boundary"); if(Console.ReadLine()!="continue") throw new InvalidOperationException("Unexpected fixture resume"); }
switch(action)
{
    case "seed": await Seed(store); break;
    case "claim":
        Signal("ready");
        Require(Console.ReadLine()=="go","start barrier");
        Signal((await Acquire(durable,n,w)).Status.ToString());
        break;
    case "interrupted-claim":
        await store.TransactAsync(tx=>{
            Require(tx.Acquire(Key(1,n),Lease(n,w).WorkerId,Lease(n,w).Token,TimeSpan.FromMinutes(10)).Status==SchedulingStatus.Applied,
                "uncommitted reservation");
            Pause();
            return true;
        });
        break;
    case "cancel":
        Require((await durable.CancelAsync(Key(1,n))).Status==SchedulingStatus.Applied,"cancellation");
        break;
    case "intent":
    case "effect":
        Require((await Dispatch(durable,n,w)).Status==SchedulingStatus.Applied,"fresh acknowledged dispatch");
        if(action=="effect")
        {
            // Every synthetic effect appends a line, so a duplicate call stays observable.
            using var audit=new FileStream("fixture-effects.log",FileMode.Append,FileAccess.Write,FileShare.Read);
            audit.Write(System.Text.Encoding.ASCII.GetBytes($"{n} 12\n")); audit.Flush(true);
        }
        Pause();
        break;
    case "inspect-replay":
        Require((await Dispatch(durable,n,w)).Status==SchedulingStatus.AlreadyApplied,"lost acknowledgement replay");
        await using (var registry = new ProviderRegistry())
        {
            var restarted = new ScheduledExecution(durable,store,registry,new UnexpectedResolution(),TimeProvider.System);
            var attempted = await restarted.RunAsync(Key(1,n),"restarted-fixture",TimeSpan.FromMinutes(1));
            Require(attempted.Scheduling.Status==SchedulingStatus.Denied && attempted.Execution is null,
                "restarted worker denied before resolution");
        }
        break;
    case "unknown":
        Require((await durable.ReconcileAsync(Evidence(n,null,false))).Job?.State==ScheduledState.ReconciliationRequired,"unknown");
        break;
    case "settle":
    case "interrupted-settle":
        var amount=decimal.Parse(args[4],System.Globalization.CultureInfo.InvariantCulture);
        var settled=await durable.ReconcileAsync(Evidence(n,amount,true));
        Signal(settled.Status.ToString());
        if(action=="interrupted-settle") Pause();
        break;
    case "fence":
        var known=Evidence(n,12,true);
        Require((await durable.SettleAsync(Lease(n,w),known)).Status==SchedulingStatus.AlreadyApplied,"matching replay");
        Require((await durable.SettleAsync(Lease(n,1-w),known)) is {Status:SchedulingStatus.Conflict,Job:null},"wrong worker");
        Require((await durable.ReconcileAsync(known with {Observations=[new(Usd(),13)]})).Status==SchedulingStatus.Conflict,"changed charge");
        break;
    default: throw new ArgumentException("Unknown test action");
}

sealed class MemoryStore : IAtomicSchedulingStorage
{
    private readonly object gate=new();
    private SchedulingSnapshot snapshot=SchedulingSnapshot.Empty;
    public DateTimeOffset Time {get;set;}=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> action,CancellationToken token=default)
    {
        lock(gate)
        {
            var tx=new SchedulingTransaction(snapshot,Time); var result=action(tx);
            var updated=tx.Snapshot;
            _=new SchedulingTransaction(updated,Time);
            snapshot=updated; return Task.FromResult(result);
        }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default) { lock(gate) return Task.FromResult(snapshot); }
}

sealed class UnexpectedResolution : IScheduledExecutionResolver
{
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work,CancellationToken token) =>
        throw new InvalidOperationException("Uncertain dispatch reached provider request resolution");
}
