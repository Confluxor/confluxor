using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected disposable PostgreSQL port and exact fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture password.");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
var token = timeout.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name
}, password);

await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration, "v091-binding-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var migrated = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Require(migrated.Error == MigrationError.None && migrated.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "exact fixture migration lineage");
}
await using var runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v091-binding-runtime");
var store = new PostgreSqlOrchestrationPersistence(runtime);
var scheduler = new DurableScheduling(store);
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var member = Guid.NewGuid();
const string route = "fixture-subscription";
const string model = "fixture";
var qualification = new string('A', 64);
var output = new ResourceKey(ResourceKind.OutputTokens);
var work = new ScheduledWork(Guid.NewGuid(), route, Guid.NewGuid().ToString("D"), null, "fixture", "r1",
    ExecutionFunding.Subscription, [new(output, 10)], now);
var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
var inputs = new ScheduledStepInputs(new(1, "fixture", "analysis", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
    [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
    new(scope, member, member, []), "fixture",
    [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))])
    { UsageQuote = new("included", now.AddMinutes(-1), now.AddMinutes(4), 1, true) };
Require(await store.TransactAsync(tx =>
{
    Require(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "workspace bootstrap");
    Require(tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "member invite");
    Require(tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "member acceptance");
    foreach (var level in new[] { CapacityScope.Global, CapacityScope.Provider })
    foreach (var resource in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
        Require(tx.Configure(new(Guid.NewGuid(), level, level == CapacityScope.Global ? null : route, resource, 10)).Status
            == SchedulingStatus.Applied, "capacity configured");
    return tx.ChangeMemberCredit(workspace, admin, member, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "fixture"));
}, token) == SchedulingStatus.Applied, "member allowance enrollment");
Require(await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, null, now), token)
    == PersistenceWriteResult.Applied, "durable task registration");
try
{
    var admission = await scheduler.EnqueueWorkspaceAsync(work, inputs, token);
    Require(admission.Status == SchedulingStatus.Applied, $"qualified workspace task enqueue {admission.Status}/{admission.Reason}");
}
catch (PostgreSqlPersistenceException error)
{
    throw new InvalidOperationException($"Fixture enqueue PostgreSQL state {error.SqlState ?? "unavailable"}.", error);
}

var starts = 0;
var provider = new FixtureProvider(route, async (request, ct) =>
{
    var binding = request.DurableProviderDispatch ?? throw new InvalidOperationException("Missing production commitment.");
    var checkpoint = await store.ReadCheckpointAsync(binding.Job, binding.LeaseEpoch, ct);
    var lease = checkpoint.Job?.Lease ?? throw new InvalidOperationException("Missing durable lease.");
    Require(checkpoint.Current?.ProviderDispatch == binding && binding.Job == work.Id && binding.Workspace == workspace &&
        binding.Principal == member && binding.Qualification == qualification && binding.Model == model &&
        binding.Funding == ExecutionFunding.Subscription && binding.ReservationDigest.Length == 64 &&
        checkpoint.Reservations.Any(row => row.Held > 0), "provider sees exact committed booking and reservation digest");
    Console.WriteLine("PASS ordinary governed scheduling supplies the persisted subscription binding without an outcome authority");

    var check = new SubscriptionInputDispatchCheck(route, SubscriptionInputLimits.Default, 1, 16)
        { CommittedDispatch = binding };
    foreach (var tampered in new[] { binding with { ReservationDigest = new string('0', 64) },
        binding with { Qualification = new string('B', 64) }, binding with { Principal = Guid.NewGuid() } })
        Require(await store.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch,
            check with { CommittedDispatch = tampered }, Start, ct) is null && starts == 0, "tampered binding reached transport");
    Console.WriteLine("PASS PostgreSQL refuses changed reservation, principal and qualification before transport");

    try
    {
        await ExecutionRequest.ForPureInference("fixture", model).StartSubscriptionProviderOperationAsync(check, Start, ct);
        throw new InvalidOperationException("An ungoverned request reached the committed sender boundary.");
    }
    catch (Exception denied) when (denied.GetType().FullName == "Confluxor.Core.Scheduling.ProviderHandoffDeniedException")
    {
        Require(starts == 0, "unguarded request invoked transport before refusal");
    }
    Console.WriteLine("PASS request without a scheduler-owned handoff cannot use a committed dispatch check");

    var accepted = await store.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch, check, Start, ct);
    Require(accepted is not null && await accepted == 1 && starts == 1, "current exact binding may begin once");
    Console.WriteLine("PASS current exact reservation passes the actual PostgreSQL launch fence");

    Require(await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, member, 2, MembershipChange.Disable), ct)
        == SchedulingStatus.Applied, "fixture withdrawal");
    Require(await store.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch, check, Start, token) is null && starts == 1,
        "committed binding retained authority after withdrawal");
    Console.WriteLine("PASS authority withdrawal fences the same previously committed reservation before transport");
    return new(ExecutionStatus.UnknownProviderOutcome, null, null, null, TimeSpan.Zero, null);

    Task<int> Start(CancellationToken launch)
    {
        launch.ThrowIfCancellationRequested();
        return Task.FromResult(Interlocked.Increment(ref starts));
    }
}, now);
await using var registry = new ProviderRegistry();
registry.Register(provider.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(provider),
    null, null, null, qualification);
var run = new CoordinatedExecutionRequest(route, work.TaskId, ExecutionRequest.ForPureInference("fixture", model),
    new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] },
    new() { MaximumOutputTokens = 10 }, new() { SubscriptionInference = true, RequireNoUsageCreditConsumption = true },
    new() { OutputTokens = 10 }, TimeSpan.FromSeconds(10));
var result = await new ScheduledExecution(scheduler, store, registry, new Resolver(run), TimeProvider.System)
    .RunAsync(work.Id, "fixture", TimeSpan.FromSeconds(35), token);
Require(starts == 1 && (await store.ReadCheckpointAsync(work.Id, 0, token)).Job?.State == ScheduledState.ReconciliationRequired,
    $"expected one call with unresolved original exposure, actual {starts}/{result.Scheduling.Status}/{result.Execution?.Reason}");
Console.WriteLine("PASS uncertain provider outcome retains original exposure");
Console.WriteLine("PASS V09.1 committed subscription dispatch (6 checks)");

static void Require(bool value, string assertion)
{
    if (!value) throw new InvalidOperationException(assertion);
}

sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
{
    public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
        CancellationToken token) => Task.FromResult(checkpoint!.Inputs);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(null);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken token) => Task.FromResult<CoordinatedExecutionRequest?>(request);
}

sealed class FixtureProvider(string id, Func<ExecutionRequest, CancellationToken, Task<ExecutionResult>> act, DateTimeOffset now)
    : IProviderCapabilitySource, IExecutionProvider, IQuotaDiscovery, IProviderHealthCheck
{
    public ProviderCapabilities Capabilities { get; } = new(id,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unsupported, CapabilitySupport.Supported, CapabilitySupport.Supported,
        CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported))
        { Funding = ExecutionFunding.Subscription, PreventsAdditionalUsageCredits = CapabilitySupport.Supported };
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token) => act(request, token);
    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken token) =>
        Task.FromResult(new QuotaSnapshot(true, new(Primary: new(10, 60, now.AddMinutes(40)), Credits: new(0, false, false),
            SpendControlReached: false), ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = now });
}
