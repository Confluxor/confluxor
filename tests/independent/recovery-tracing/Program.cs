using System.Collections.Concurrent;
using System.Diagnostics;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var cases = new (string Title, Func<RuntimeTelemetry, Task> Run)[]
{
    ("empty concurrent polls preserve partial and saturated useful history", EmptyHistory),
    ("explicit empty recovery traces eligibility with its caller", Explicit),
    ("concurrent positive hints recover a lease once and trace the losing race", Positive),
    ("legacy adapter uses the atomic recovery transaction without a hint", Legacy),
    ("failed eligibility keeps its exception and correlated recovery span", FailedProbe),
    ("cancelled eligibility preserves cancellation token and correlated recovery span", CancelledProbe),
    ("deferred recovery spans include successful, faulted and cancelled probe time", DiscoveryTiming),
    ("failed fenced transaction retains trace and propagates the exception", FailedMutation),
    ("two active engineering workers cancel pending discovery and unwind readiness", StopWorkers)
};
var failures = 0;
foreach (var test in cases)
{
    var state = Directory.CreateTempSubdirectory("ox-recovery-trace-");
    try
    {
        using var telemetry = new RuntimeTelemetry(new(1, 1, 4, 512, 1, 4, Guid.NewGuid(), null),
            state.FullName, 2, null, null, () => []);
        await test.Run(telemetry);
        Console.WriteLine("PASS " + test.Title);
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"FAIL {test.Title}: {e}");
        failures++;
    }
    finally { state.Delete(true); }
}
Console.WriteLine($"{cases.Length - failures} passed, {failures} failed, 0 skipped");
return failures == 0 ? 0 : 1;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static EngineeringWorkflowService Workflow(IAtomicSchedulingStorage storage) =>
    new(storage, null!, null!, null!, null!, TimeProvider.System);

static async Task EmptyHistory(RuntimeTelemetry telemetry)
{
    var store = new HintStore();
    var service = Workflow(store);
    using (EngineTrace.Start(EngineOperation.Stage, Guid.NewGuid())) { }
    for (var pass = 0; pass < 2; pass++)
    {
        var retained = telemetry.History().Spans;
        var pair = new ProbePair(false);
        store.Expired = pair.Wait;
        async Task Poll()
        {
            for (var i = 0; i < 300; i++) await service.RunNextEngineeringAsync(default);
        }
        await Task.WhenAll(Poll(), Poll()).WaitAsync(TimeSpan.FromSeconds(5));
        Require(telemetry.History().Spans.SequenceEqual(retained), "Empty polling changed useful history.");
        if (pass == 0)
            for (var i = 1; i < 512; i++)
                using (EngineTrace.Start(EngineOperation.Stage, Guid.NewGuid())) { }
    }
    Require(store.ExpiredChecks == 1200 && store.EngineeringChecks == 1200 && store.Attempts.Count == 0,
        "Unexpected discovery or transaction count.");
    await telemetry.StartAsync(default);
    await Until(() => telemetry.Read() is not null);
    Require(telemetry.Read()!.TraceEvictions == 0 && telemetry.History().Spans.Length == 512,
        "Useful traces evicted.");
    await telemetry.StopAsync(default);
}

static async Task Explicit(RuntimeTelemetry telemetry)
{
    var store = new HintStore();
    Activity? observed = null;
    store.Expired = _ => { observed = Activity.Current; return Task.FromResult(false); };
    using var parent = Parent();
    Require(await new DurableScheduling(store).RecoverAsync() == 0, "Explicit result.");
    var span = Correlated(telemetry, parent).Single();
    Require(observed?.SpanId.ToString() == span.Span && observed.Source.Name == EngineTrace.SourceName &&
        store.ExpiredChecks == 1 && store.Attempts.IsEmpty, "Explicit recovery did not enclose discovery.");
}

static async Task Positive(RuntimeTelemetry telemetry)
{
    var store = new HintStore { Expired = new ProbePair(true).Wait };
    var lease = store.SeedExpired();
    using var parent = Parent();
    var service = Workflow(store);
    await Task.WhenAll(service.RunNextEngineeringAsync(default), service.RunNextEngineeringAsync(default))
        .WaitAsync(TimeSpan.FromSeconds(5));
    var spans = Correlated(telemetry, parent);
    Require(store.ExpiredChecks == 2 && store.EngineeringChecks == 2 && spans.Length == 2 &&
        store.Attempts.Select(a => a.Result).Order().SequenceEqual([0, 1]) &&
        spans.Select(s => s.Span).Order().SequenceEqual(store.Attempts.Select(a => a.Span).Order()),
        "Expected both attempts inside distinct correlated recovery spans.");
    await VerifyRecovery(store, lease);
}

static async Task Legacy(RuntimeTelemetry telemetry)
{
    var store = new AtomicStore();
    var lease = store.SeedExpired();
    using var parent = Parent();
    await Workflow(store).RunNextEngineeringAsync(default);
    var span = Correlated(telemetry, parent).Single();
    Require(store.TransactionSpans.SequenceEqual([span.Span, parent.SpanId.ToString()]),
        "Legacy recovery and engineering inspection must use separate transaction scopes.");
    await VerifyRecovery(store, lease);
}

static async Task VerifyRecovery(AtomicStore store, LeaseIdentity lease)
{
    var snapshot = await store.ReadAsync();
    var job = snapshot.Jobs.Single();
    Require(job.State == ScheduledState.Queued && job.Reason == SchedulingReason.LeaseExpired && job.Lease is null &&
        snapshot.Accounts.Length == 2 && snapshot.Accounts.All(a => a.Reserved == 0), "Recovery failed to release expired claim.");
    var stale = await new DurableScheduling(store).DispatchAsync(lease, Guid.NewGuid());
    Require(stale.Status != SchedulingStatus.Applied && stale.Reason == SchedulingReason.StaleLease, "Stale dispatch accepted.");
}

static Activity Parent() => EngineTrace.Start(EngineOperation.WorkerExecution, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())!;
static RuntimeSpan[] Correlated(RuntimeTelemetry telemetry, Activity parent)
{
    var spans = telemetry.History().Spans.Where(s => s.Operation == nameof(EngineOperation.Recovery)).ToArray();
    Require(spans.All(s => s.Parent == parent.SpanId.ToString() && s.Trace == parent.TraceId.ToString() &&
        s.Job == (Guid?)parent.GetTagItem("orchestrix.job") && s.Workspace == (Guid?)parent.GetTagItem("orchestrix.workspace") &&
        s.Task == (Guid?)parent.GetTagItem("orchestrix.task")), "Recovery lost correlation.");
    return spans;
}

static async Task FailedProbe(RuntimeTelemetry telemetry)
{
    var failure = new IOException("synthetic discovery failure");
    var store = new HintStore { Expired = async _ => { await Task.Yield(); throw failure; } };
    using var parent = Parent();
    try { await Workflow(store).RunNextEngineeringAsync(default); throw new InvalidOperationException("Failure swallowed."); }
    catch (IOException e) when (ReferenceEquals(e, failure)) { }
    Require(Correlated(telemetry, parent).Length == 1 && store.ExpiredChecks == 1 && store.EngineeringChecks == 0 &&
        store.Attempts.IsEmpty, "Failed discovery lost evidence or continued.");
}

static async Task CancelledProbe(RuntimeTelemetry telemetry)
{
    var store = new HintStore { Expired = async token => { await Task.Delay(Timeout.Infinite, token); return true; } };
    using var parent = Parent();
    using var stop = new CancellationTokenSource();
    var run = Workflow(store).RunNextEngineeringAsync(stop.Token);
    await stop.CancelAsync();
    try { await run.WaitAsync(TimeSpan.FromSeconds(5)); throw new InvalidOperationException("Cancellation swallowed."); }
    catch (OperationCanceledException e) when (e.CancellationToken == stop.Token && run.IsCanceled) { }
    Require(Correlated(telemetry, parent).Length == 1 && store.EngineeringChecks == 0 && store.Attempts.IsEmpty,
        "Cancelled probe lost evidence or continued.");
}

static async Task DiscoveryTiming(RuntimeTelemetry telemetry)
{
    using var parent = Parent();
    foreach (var outcome in new[] { "positive", "fault", "cancel" })
    {
        using var stop = new CancellationTokenSource();
        Activity? stopped = null;
        using var monitor = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EngineTrace.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == nameof(EngineOperation.Recovery)) stopped = activity;
            }
        };
        ActivitySource.AddActivityListener(monitor);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new HintStore
        {
            Expired = async token =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
                if (outcome == "fault") throw new IOException("timed discovery failure");
                return true;
            }
        };
        var run = Workflow(store).RunNextEngineeringAsync(stop.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var insideProbe = DateTime.UtcNow;
        var start = Stopwatch.GetTimestamp();
        await Task.Delay(40);
        var minimum = Stopwatch.GetElapsedTime(start);
        if (outcome == "cancel") await stop.CancelAsync();
        else release.SetResult();
        try { await run.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (IOException) when (outcome == "fault") { }
        catch (OperationCanceledException) when (outcome == "cancel" && run.IsCanceled) { }

        var retained = Correlated(telemetry, parent).Last();
        Require(stopped is not null && stopped.SpanId.ToString() == retained.Span &&
            stopped.StartTimeUtc <= insideProbe && stopped.Duration >= minimum &&
            retained.Start <= insideProbe && retained.Milliseconds >= minimum.TotalMilliseconds,
            $"{outcome} recovery omitted time spent awaiting discovery.");
    }
}

static async Task FailedMutation(RuntimeTelemetry telemetry)
{
    var failure = new IOException("synthetic transaction failure");
    var store = new HintStore { Expired = _ => Task.FromResult(true), MutationFailure = failure };
    using var parent = Parent();
    try { await Workflow(store).RunNextEngineeringAsync(default); throw new InvalidOperationException("Failure swallowed."); }
    catch (IOException e) when (ReferenceEquals(e, failure)) { }
    Require(Correlated(telemetry, parent).Length == 1 && store.ExpiredChecks == 1 && store.EngineeringChecks == 0,
        "Failed transaction lost evidence or continued.");
}

static async Task StopWorkers(RuntimeTelemetry telemetry)
{
    var store = new HintStore { Expired = async token => { await Task.Delay(Timeout.Infinite, token); return false; } };
    using var pump = new EngineeringPump(Workflow(store), TimeSpan.FromMilliseconds(5), 2, telemetry);
    await telemetry.StartAsync(default);
    try
    {
        await pump.StartAsync(default);
        await Until(() => telemetry.Read() is { ReadyWorkers: 2, BusyWorkers: 2 });
        await pump.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        await Until(() => telemetry.Read() is { ReadyWorkers: 0, BusyWorkers: 0 });
        Require(store.ExpiredChecks == 2 && store.EngineeringChecks == 0 && telemetry.History().Spans.Length == 2,
            "Pending polls did not unwind and retain diagnostics.");
    }
    finally { await telemetry.StopAsync(default); }
}

static async Task Until(Func<bool> done)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (!done()) await Task.Delay(10, timeout.Token);
}

sealed class ProbePair(bool result)
{
    private readonly TaskCompletionSource both = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int arrivals;
    public async Task<bool> Wait(CancellationToken token)
    {
        if (Interlocked.Increment(ref arrivals) == 2) both.SetResult();
        await both.Task.WaitAsync(token);
        return result;
    }
}

class AtomicStore : IAtomicSchedulingStorage
{
    private readonly object gate = new();
    private SchedulingSnapshot state = SchedulingSnapshot.Empty;
    private DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(100);
    public ConcurrentQueue<string?> TransactionSpans { get; } = new();
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            TransactionSpans.Enqueue(Activity.Current?.SpanId.ToString());
            var tx = new SchedulingTransaction(state, now);
            var result = transition(tx);
            state = tx.Snapshot;
            return Task.FromResult(result);
        }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default)
    {
        lock (gate) return Task.FromResult(state);
    }
    public LeaseIdentity SeedExpired()
    {
        var tx = new SchedulingTransaction(state, now);
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? "fixture" : null,
                new(ResourceKind.ConcurrentExecutions), 1));
        var job = Guid.NewGuid();
        tx.Enqueue(new(job, "fixture", "task", null, "work", "rev", ExecutionFunding.Local, [], now));
        var lease = tx.Acquire(job, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(5)).Job!.Lease!;
        state = tx.Snapshot;
        now = now.AddSeconds(5);
        return lease;
    }
}

sealed class HintStore : AtomicStore, ISchedulingReads, ISchedulingMutations
{
    public Func<CancellationToken, Task<bool>> Expired { get; set; } = _ => Task.FromResult(false);
    public IOException? MutationFailure { get; init; }
    public int ExpiredChecks, EngineeringChecks;
    public ConcurrentQueue<(string? Span, int Result)> Attempts { get; } = new();
    public Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token)
    {
        if (probe == SchedulingProbe.Expired)
        {
            Interlocked.Increment(ref ExpiredChecks);
            return Expired(token);
        }
        if (probe != SchedulingProbe.Engineering) throw new InvalidOperationException("Unexpected probe.");
        Interlocked.Increment(ref EngineeringChecks);
        return Task.FromResult(false);
    }
    public async Task<int> RecoverExpiredAsync(CancellationToken token)
    {
        if (MutationFailure is not null) throw MutationFailure;
        var recovered = await TransactAsync(tx => tx.Recover(), token);
        Attempts.Enqueue((Activity.Current?.SpanId.ToString(), recovered));
        return recovered;
    }
    public Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token) =>
        TransactAsync(mutation.Apply, token);
    public Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token) => throw new NotSupportedException();
}
