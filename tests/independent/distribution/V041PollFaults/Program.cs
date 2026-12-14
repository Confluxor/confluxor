using System.Data.Common;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var temporary = new ProbeFailure(true);
var interruptedRead = new PollStore(temporary);
var workflow = Worker(interruptedRead);
await workflow.RunNextEngineeringAsync(default);
Require(interruptedRead.Probes == 1, "A failed discovery must give up this poll without looping.");
await workflow.RunNextEngineeringAsync(default);
Require(interruptedRead.Probes == 2, "The next poll must probe afresh after a transient failure.");
Console.WriteLine("PASS transient combined discovery leaves no mutation and allows a later empty poll");

var permanent = new ProbeFailure(false);
var permanentRead = new PollStore(permanent);
await RequireSameFailure(Worker(permanentRead), permanent, default);
Require(permanentRead.Probes == 1, "A nontransient error must not trigger a fallback read.");
Console.WriteLine("PASS nontransient combined discovery propagates the exact failure");

using var cancellation = new CancellationTokenSource();
var cancelledRead = new PollStore(temporary, cancellation.Cancel);
await RequireSameFailure(Worker(cancelledRead), temporary, cancellation.Token);
Require(cancelledRead.Probes == 1 && cancellation.IsCancellationRequested,
    "The fault coinciding with cancellation must remain visible during shutdown.");
Console.WriteLine("PASS transient discovery failure during cancellation is not suppressed");
Console.WriteLine("V04.1 combined poll faults: 3 passed, 0 failed, 0 skipped.");

static EngineeringWorkflowService Worker(PollStore store) =>
    new(store, null!, null!, null!, null!, TimeProvider.System);

static async Task RequireSameFailure(EngineeringWorkflowService worker, ProbeFailure expected, CancellationToken token)
{
    try { await worker.RunNextEngineeringAsync(token); }
    catch (ProbeFailure observed) when (ReferenceEquals(expected, observed)) { return; }
    throw new InvalidOperationException("The original discovery failure must be propagated.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class ProbeFailure(bool transient) : DbException
{
    public override bool IsTransient => transient;
}

sealed class PollStore(ProbeFailure failure, Action? whenProbing = null)
    : IAtomicSchedulingStorage, IEngineeringPollReader, ISchedulingReads
{
    internal int Probes { get; private set; }

    public Task<(bool Expired, bool Eligible)> ProbeEngineeringPollAsync(CancellationToken token)
    {
        if (++Probes > 1) return Task.FromResult((false, false));
        whenProbing?.Invoke();
        return Task.FromException<(bool, bool)>(failure);
    }

    public Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token) =>
        throw new InvalidOperationException("Failed or empty combined discovery must not issue a secondary probe.");
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new InvalidOperationException("Failed or empty combined discovery must not enter a write transaction.");
    public Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token) =>
        throw new InvalidOperationException("Failed or empty combined discovery must not read a lease checkpoint.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Failed or empty combined discovery must not hydrate history.");
}
