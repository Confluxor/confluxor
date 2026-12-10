using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

var identity = PostgreSqlDeploymentIdentity.Orchestrix;
var password = Console.ReadLine() ?? throw new InvalidDataException();
var port = int.Parse(args[0]);
var jobIds = args.Skip(1).Select(Guid.Parse).ToArray();
var workspace = Guid.NewGuid();
var member = Guid.NewGuid();
var admin = Guid.NewGuid();
var task = Guid.NewGuid().ToString("D");
var clock = TimeProvider.System;
var utc = clock.GetUtcNow();
var now = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var token = bound.Token;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(
    purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestRuntime ? identity.Test.Runtime : identity.Test.Migrator
}, password);
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
{
    var applied = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Check(applied.Error == MigrationError.None && applied.Committed.Select(row => row.Id).SequenceEqual(Enumerable.Range(1001, 35).Select(id => (long)id)), "Disposable migration failed.");
}
await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var store = new PostgreSqlOrchestrationPersistence(connection);
var scheduler = new DurableScheduling(store);
var provider = new GatedProvider();
await using var registry = new ProviderRegistry();
registry.Register(provider.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(provider));
const string providerId = GatedProvider.Id;
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var tokens = new ResourceKey(ResourceKind.OutputTokens);
Check(await store.RegisterTaskAsync(new(task, null, now), token) == PersistenceWriteResult.Applied, "Task registration failed.");
await store.TransactAsync(tx =>
{
    Check(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "Workspace bootstrap failed.");
    Check(tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "Invitation failed.");
    Check(tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "Acceptance failed.");
    Check(tx.ChangeMemberCredit(workspace, admin, member, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 20, "Synthetic allowance"))
          == SchedulingStatus.Applied, "Allowance failed.");
    foreach (var capacity in new CapacityDefinition[]
    {
        new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10),
        new(Guid.NewGuid(), CapacityScope.Provider, providerId, concurrency, 10),
        new(Guid.NewGuid(), CapacityScope.Provider, providerId, tokens, 100)
    })
        Check(tx.Configure(capacity).Status == SchedulingStatus.Applied, "Capacity registration failed.");
    return true;
}, token);
var scope = new StepInputScope(workspace.ToString("D"), task, "v1");
var inputs = new ScheduledStepInputs(new(1, "policy-v1", "fixture", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
    [new("review", "Reviewed?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
    new(scope, member, member, []), "fixture",
    [new(scope, "review", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))])
    { UsageQuote = new("synthetic-v1", now.AddMinutes(-1), now.AddMinutes(20), 1, true), EngineeringPolicyDigest = new string('a', 64) };

async Task Queue(Guid id, decimal demand)
{
    var work = new ScheduledWork(id, providerId, task, null, "fixture", "v1", ExecutionFunding.Local, [new(tokens, demand)], now);
    var result = await scheduler.EnqueueWorkspaceAsync(work, inputs, token);
    Check(result.Status == SchedulingStatus.Applied, "Fixture enqueue failed.");
}

var request = new CoordinatedExecutionRequest(providerId, task, ExecutionRequest.ForPureInference("synthetic", "fixture-model", TimeSpan.FromSeconds(10)),
    new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumOutputTokens = 4 },
    new() { RequireNoUsageCreditConsumption = true }, new() { OutputTokens = 4, LocalComputeSlots = 1 }, TimeSpan.FromSeconds(15))
    { LocalComputeSlotsAvailable = 1 };
var dispatcher = new ScheduledExecution(scheduler, store, registry, new Resolver(request), clock);
Task<ScheduledExecutionResult> Run(Guid id) => dispatcher.RunAsync(id, "fixture", TimeSpan.FromSeconds(30), token);

await Queue(jobIds[0], 101);
Check((await Run(jobIds[0])).Scheduling.Reason == SchedulingReason.CapacityExhausted, "Provider output bound was not denied.");
await Queue(jobIds[1], 4);
async Task SetCeiling(decimal amount) => Check(await store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, admin, member,
    new(Guid.NewGuid(), MemberCreditChange.SetCeiling, amount, "Synthetic ceiling")), token) == SchedulingStatus.Applied, "Ceiling change failed.");
await SetCeiling(0);
Check((await Run(jobIds[1])).Scheduling.Reason == SchedulingReason.CapacityExhausted, "Financial ceiling was not denied.");
Check(provider.Invocations == 0, "Limit denials invoked the provider.");
await SetCeiling(20);
await Queue(jobIds[2], 4);
provider.ImmediateResult = new(ExecutionStatus.AuthenticationUnavailable, null, null, null, TimeSpan.Zero, null);
var credentials = await Run(jobIds[2]);
Check(credentials.Execution?.ProviderStatus == ExecutionStatus.AuthenticationUnavailable &&
      credentials.Scheduling.Job?.State == ScheduledState.ReconciliationRequired, "Credential refusal was not retained.");
await Queue(jobIds[3], 4);
provider.ImmediateResult = new(ExecutionStatus.UnknownProviderOutcome, null, null, null, TimeSpan.Zero, null)
    { UnavailableAdapter = GovernanceAdapter.Network };
var network = await Run(jobIds[3]);
Check(network.Execution?.ProviderStatus == ExecutionStatus.UnknownProviderOutcome &&
      network.Scheduling.Job?.State == ScheduledState.ReconciliationRequired, "Network outcome was not retained.");

await Queue(jobIds[5], 4);
provider.ImmediateResult = new(ExecutionStatus.Succeeded, null, "synthetic", new(0, 0, null, 1, null), TimeSpan.Zero, 0)
    { LocalComputeSlotsUsed = 1 };
var interrupted = new ScheduledExecution(scheduler, store, registry, new Resolver(request), clock,
    stageOutput: (_, _, _) => throw new IOException("Synthetic interruption after persisted provider completion."));
try
{
    await interrupted.RunAsync(jobIds[5], "fixture-interrupted", TimeSpan.FromSeconds(30), token);
    throw new InvalidOperationException("The post-effect interruption was not exercised.");
}
catch (IOException error) when (error.Message.StartsWith("Synthetic interruption", StringComparison.Ordinal)) { }
Check((await scheduler.CancelAsync(jobIds[5], token)).Job?.State == ScheduledState.ReconciliationRequired,
    "Interruption did not require reconciliation.");

await Queue(jobIds[4], 4);
provider.ImmediateResult = null;
var active = Run(jobIds[4]);
await provider.Entered.Task.WaitAsync(token);
Check(await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, member, 2, MembershipChange.Disable), token)
    == SchedulingStatus.Applied, "Active membership withdrawal failed.");
var revoked = await active;
Check(provider.Stopped && revoked.Execution?.Reason == CoordinationReason.CallerCancelled && revoked.Scheduling.Job is { State: ScheduledState.ReconciliationRequired, DispatchId: not null },
    $"Active revocation did not preserve uncertainty ({revoked.Scheduling.Status}, {revoked.Execution?.Reason}).");
await using var reopened = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var recovered = new PostgreSqlOrchestrationPersistence(reopened);
var recoveredScheduler = new DurableScheduling(recovered);
await recoveredScheduler.RecoverAsync(token);
var stuck = (await recovered.ReadAsync(token)).Jobs.Single(j => j.Work.Id == jobIds[4]);
Check(stuck.State == ScheduledState.ReconciliationRequired &&
      (await recovered.ReadAsync(token)).Reservations.Any(r => r.JobId == stuck.Work.Id && r.Held > 0 && r.Actual is null),
      "Restart released an uncertain exposure.");
var confirmed = (await recovered.ReadAsync(token)).Jobs.Single(j => j.Work.Id == jobIds[5]);
var reconcile = new WorkspaceReconciliation(recovered, recovered.GetExecutionAsync, clock);
Check((await reconcile.ResolveAsync(workspace, admin, stuck.Work.Id, stuck.DispatchId!.Value, stuck.Version, token)).Status
    == SchedulingStatus.Conflict, "An uncertain completion was accepted as a terminal receipt.");
Check((await reconcile.ResolveAsync(workspace, admin, confirmed.Work.Id, confirmed.DispatchId!.Value, confirmed.Version, token)).Status
    == SchedulingStatus.Applied, "The authenticated terminal receipt did not reconcile.");
Check((await reconcile.ResolveAsync(workspace, admin, confirmed.Work.Id, confirmed.DispatchId.Value, confirmed.Version, token)).Status
    == SchedulingStatus.AlreadyApplied, "Reconciliation replay changed the outcome.");
await new ScheduledExecution(recoveredScheduler, recovered, registry, new Resolver(request), clock)
    .RunAsync(jobIds[4], "fixture-restart", TimeSpan.FromSeconds(30), token);
Check(provider.Invocations == 4, "The uncertain external effect was invoked twice.");
Console.WriteLine(member.ToString("D"));

static void Check(bool condition, string error)
{
    if (!condition) throw new InvalidOperationException(error);
}

sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
{
    public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint, CancellationToken token) =>
        Task.FromResult(checkpoint!.Inputs);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(null);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(request);
}

sealed class GatedProvider : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck
{
    public const string Id = "governance-fixture";
    private const CapabilitySupport Yes = CapabilitySupport.Supported;
    private const CapabilitySupport No = CapabilitySupport.Unsupported;
    public ProviderCapabilities Capabilities { get; } = new(Id,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, Yes), No, No, Yes, No, No,
        ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty.Add(ToolIsolationGuarantee.BlocksAllToolExecution, Yes)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, Yes).Add(ToolIsolationGuarantee.BlocksExternalSideEffects, Yes))
        { Funding = ExecutionFunding.Local, InferenceLocation = InferenceLocation.InsideDeployment, PreventsAdditionalUsageCredits = Yes };
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ExecutionResult? ImmediateResult { get; set; }
    public int Invocations { get; private set; }
    public bool Stopped { get; private set; }
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
    {
        Invocations++;
        if (ImmediateResult is { } result) return result;
        Entered.TrySetResult();
        try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        finally { Stopped = token.IsCancellationRequested; }
        throw new InvalidOperationException("The gated invocation must be cancelled.");
    }
}
