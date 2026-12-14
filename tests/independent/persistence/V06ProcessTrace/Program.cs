using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

var child = args.Length == 8 && args[0] == "--continuation";
var parameters = child ? args[1..] : args;
if (parameters.Length < 2 || !int.TryParse(parameters[0], out var port) || !File.Exists(parameters[1]) ||
    (!child && parameters.Length != 2))
    throw new ArgumentException("Expected a disposable database port and fixture CA.");
var ca = parameters[1];
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected a fixture-only credential on standard input.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
Activity.DefaultIdFormat = ActivityIdFormat.W3C;
Activity.ForceDefaultIdFormat = true;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);

const string marker = "protected-observation-fixture";
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string label) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = label,
}, password);

var workerSpans = new ConcurrentQueue<WorkerSpan>();
using var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == EngineTrace.SourceName,
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    ActivityStopped = activity =>
    {
        if (activity.OperationName != nameof(EngineOperation.WorkerExecution)) return;
        workerSpans.Enqueue(new(activity.TraceId.ToHexString(), activity.SpanId.ToHexString(),
            activity.ParentSpanId.ToHexString(), activity.Links.Select(link =>
                new TraceLink(link.Context.TraceId.ToHexString(), link.Context.SpanId.ToHexString())).ToArray(),
            activity.TagObjects.ToDictionary(tag => tag.Key, tag => tag.Value?.ToString()),
            activity.Baggage.Select(item => item.Key).ToArray()));
    },
};
ActivitySource.AddActivityListener(listener);

if (child)
{
    var workspace = Guid.Parse(parameters[2]);
    var task = Guid.Parse(parameters[3]);
    var principal = Guid.Parse(parameters[4]);
    var run = Guid.Parse(parameters[5]);
    var mode = parameters[6];
    await using var source = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v06-trace-continuation");
    var store = new PostgreSqlOrchestrationPersistence(source);
    await using var providers = new ProviderRegistry();
    var unexpected = new NoDispatchPlans();
    var workflow = new EngineeringWorkflowService(store, store, providers, unexpected, unexpected, TimeProvider.System);
    workflow.Controls.StopDispatch();
    using var parent = EngineTrace.Start(EngineOperation.WorkerAcquisition) ??
        throw new InvalidOperationException("The child must have an independent execution trace.");
    var result = await workflow.ContinueAsync(workspace, task, principal, run, token);
    Need(result.Output is null && (mode == "current"
        ? result.Status is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDeferred }
        : result.Status.Status == SchedulingStatus.NotFound),
        "Expected the real unprivileged continuation decision and no provider output.");
    Console.WriteLine(JsonSerializer.Serialize(new ChildReceipt(Environment.ProcessId, parent.TraceId.ToHexString(),
        parent.SpanId.ToHexString(), workerSpans.ToArray())));
    return;
}

await using (var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-v06-trace-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None &&
        result.Committed.Select(row => (row.Id, row.Checksum)).SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "Apply exact ordered migrations through the disposable verified TLS connection.");
}

await using var admissionSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v06-trace-admission");
var admission = new PostgreSqlOrchestrationPersistence(admissionSource);
var scheduler = new DurableScheduling(admission);
var first = await AdmitAsync(engineSpan: true);
var second = await AdmitAsync(engineSpan: true);

var children = await Task.WhenAll(RunChildAsync(first, first.Workspace, first.Owner, "current"),
    RunChildAsync(second, second.Workspace, second.Owner, "current"));
Need(children[0].Process != children[1].Process && children.All(value => value.Process != Environment.ProcessId),
    "Continuation must run in two separate child processes.");
AssertSpan(first, children[0], expected: first.Trace);
AssertSpan(second, children[1], expected: second.Trace);
Need(children[0].Trace != children[1].Trace && first.Trace != second.Trace,
    "Parallel continuations cannot inherit each other's root or stored admission.");
Console.WriteLine("PASS exact persisted admission lineage links separate scoped production continuation processes");

var wrong = await RunChildAsync(first, first.Workspace, second.Owner, "denied");
var foreignWorkspace = await RunChildAsync(first, second.Workspace, first.Owner, "denied");
Need(wrong.Spans.Length == 0 && foreignWorkspace.Spans.Length == 0,
    "A foreign requester or workspace cannot open or learn a worker trace linked to the existing run.");
Console.WriteLine("PASS foreign requester and workspace produce no private worker span or admission link");

var untrusted = await AdmitAsync(engineSpan: false);
Need(untrusted.Trace is null, "A foreign ambient Activity must never persist as a trusted engine admission.");
AssertSpan(untrusted, await RunChildAsync(untrusted, untrusted.Workspace, untrusted.Owner, "current"), expected: null);
var snapshot = await admission.ReadAsync(token);
Need(snapshot.Reservations.IsEmpty && snapshot.Settlements.IsEmpty &&
    snapshot.Jobs.All(job => job is { State: ScheduledState.AwaitingClarification, Claims: 0, DispatchId: null, Lease: null }),
    "Trace observations cannot authorize a claim, reserve resources or start an effect.");
Console.WriteLine("PASS non-engine ambient context remains unlinked after a fresh process without widening effect authority");
Console.WriteLine("PASS V06 PostgreSQL process trace continuity (3 checks)");

async Task<AdmittedRun> AdmitAsync(bool engineSpan)
{
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var owner = Guid.NewGuid();
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    var authority = await admission.TransactAsync(tx =>
    {
        Need(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, admin, owner, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
            "Bind exact source administrator and requesting member.");
        tx.ConfigureWorkSources([..tx.Snapshot.WorkSources.Select(row => row.Registration),
            new(source, "fixture", TimeSpan.FromMinutes(10), [owner])]);
        var now = tx.TransactionTime;
        Need(tx.ApplyWorkSourcePage(source, admin, 0, new([
            new("1", "TEST-1", "https://fixture.invalid/issues/1", now, now, "v1", marker, null, "open", ["owner"])
        ]), now, null) == SchedulingStatus.Applied &&
            tx.SetSourceMapping(source, admin, "owner", owner, 1) == SchedulingStatus.Applied,
            "Import synthetic source and verify the exact owner.");
        var task = tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single().Id;
        return tx.ResolveBacklogAuthority(workspace, task, owner)!;
    }, token);
    var taskId = Guid.Parse(authority.Scope.Task);
    var run = Guid.NewGuid();
    var work = new ScheduledWork(run, "fixture", authority.Scope.Task, null, "fixture", authority.Scope.Revision,
        ExecutionFunding.Local, [], DateTimeOffset.UtcNow);
    var definition = new StepInputDefinition(1, "policy-v1", "analyze", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume],
        [new("confirm", marker, TimeSpan.FromMinutes(10), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]);
    using var span = engineSpan ? EngineTrace.Start(EngineOperation.Admission, run, workspace, taskId) ??
        throw new InvalidOperationException("Expected a production admission span.") : new Activity("foreign-fixture").Start();
    span.AddBaggage(marker, marker);
    span.SetTag("foreign-payload", marker);
    var input = new ScheduledStepInputs(definition, authority, "fixture", []) { EngineeringPolicyDigest = new string('a', 64) };
    var result = await scheduler.EnqueueWorkspaceAsync(work, input, token);
    Need(result is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification },
        "An actual governed admission must persist before any execution effects.");
    var persisted = (await admission.ReadCheckpointAsync(run, 0, token)).Registration?.AdmissionTraceParent;
    Need(persisted == (engineSpan ? span.Id : null), "The SQL registration must retain only the exact engine admission frame.");
    return new(workspace, owner, taskId, run, persisted is not null ? new TraceLink(span.TraceId.ToHexString(), span.SpanId.ToHexString()) : null);
}

async Task<ChildReceipt> RunChildAsync(AdmittedRun run, Guid workspace, Guid principal, string mode)
{
    var scratch = Directory.CreateTempSubdirectory("confluxor-v06-trace-child-");
    try
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The .NET host is unavailable."))
        {
            WorkingDirectory = scratch.FullName, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        start.Environment.Clear();
        start.Environment["HOME"] = scratch.FullName;
        start.Environment["TMPDIR"] = scratch.FullName;
        foreach (var value in new[] { Assembly.GetExecutingAssembly().Location, "--continuation", parameters[0], ca,
            workspace.ToString("D"), run.Task.ToString("D"), principal.ToString("D"), run.Run.ToString("D"), mode })
            start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the owned fixture child.");
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            await process.StandardInput.WriteLineAsync(password.AsMemory(), token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            var payload = await stdout;
            var error = (await stderr).Replace(password, "[redacted]", StringComparison.Ordinal);
            Need(process.ExitCode == 0, $"The confined trace child exited {process.ExitCode}: {error}");
            Need(!payload.Contains(marker, StringComparison.Ordinal) && !payload.Contains(password, StringComparison.Ordinal),
                "Raw idea/input and credentials must never enter the receipt.");
            return JsonSerializer.Deserialize<ChildReceipt>(payload) ??
                throw new InvalidOperationException("No bounded child observation returned.");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); }
        }
    }
    finally { scratch.Delete(recursive: true); }
}

static void AssertSpan(AdmittedRun expectedRun, ChildReceipt child, TraceLink? expected)
{
    var span = child.Spans.Single();
    Need(span.Trace == child.Trace && span.Parent == child.Parent && span.Span != child.Parent &&
        span.Links.SequenceEqual(expected is null ? [] : new[] { expected }) &&
        (expected is null || span.Trace != expected.Trace) &&
        span.Tags.OrderBy(tag => tag.Key, StringComparer.Ordinal).SequenceEqual(new Dictionary<string, string?>
        {
            ["confluxor.job"] = expectedRun.Run.ToString("D"), ["confluxor.task"] = expectedRun.Task.ToString("D"),
            ["confluxor.workspace"] = expectedRun.Workspace.ToString("D"),
        }.OrderBy(tag => tag.Key, StringComparer.Ordinal)) && span.Baggage.Length == 0,
        "The real continuation span must keep its local parent, exact invocation scope and only an authorized historical link.");
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record AdmittedRun(Guid Workspace, Guid Owner, Guid Task, Guid Run, TraceLink? Trace);
sealed record TraceLink(string Trace, string Span);
sealed record WorkerSpan(string Trace, string Span, string Parent, TraceLink[] Links, Dictionary<string, string?> Tags, string[] Baggage);
sealed record ChildReceipt(int Process, string Trace, string Parent, WorkerSpan[] Spans);

sealed class NoDispatchPlans : IEngineeringWorkflowPlans, IEngineeringWorkflowEstimate
{
    public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode, Guid run,
        CancellationToken token) => throw new InvalidOperationException("The fixture does not prepare external execution.");

    public Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current,
        CancellationToken token) => throw new InvalidOperationException("The fixture does not prepare external inference.");

    public MemberUsageQuote? Find(ScheduledWork work) =>
        throw new InvalidOperationException("The fixture does not authorize monetary pricing.");
}
