using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

// A recovery can change eligibility in either direction. Only a poll with no recovery
// can use both discovery bits without a fresh eligibility check.
var cases = new (bool Expired, bool Eligible, bool AfterRecovery, string[] Expected)[]
{
    (false, false, false, ["probe"]),
    (false, true, false, ["probe", "transaction"]),
    (true, false, true, ["probe", "transaction", "recheck", "transaction"]),
    (true, true, false, ["probe", "transaction", "recheck"])
};
foreach (var c in cases)
{
    var store = new ProbeStore(c.Expired, c.Eligible, c.AfterRecovery);
    var workflow = new EngineeringWorkflowService(store, null!, null!, null!, null!, TimeProvider.System);
    await workflow.RunNextEngineeringAsync(default);
    if (!store.Calls.SequenceEqual(c.Expected))
        throw new InvalidOperationException($"Unexpected poll calls for {c}: {string.Join(", ", store.Calls)}");
}
Console.WriteLine($"{cases.Length} passed, 0 failed, 0 skipped.");

sealed class ProbeStore(bool expired, bool eligible, bool afterRecovery)
    : IAtomicSchedulingStorage, IEngineeringPollReader, ISchedulingReads
{
    public List<string> Calls { get; } = [];
    public Task<(bool Expired, bool Eligible)> ProbeEngineeringPollAsync(CancellationToken token)
    {
        Calls.Add("probe");
        return Task.FromResult((expired, eligible));
    }
    public Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token)
    {
        if (probe != SchedulingProbe.Engineering) throw new InvalidOperationException("Unexpected discovery probe.");
        Calls.Add("recheck");
        return Task.FromResult(afterRecovery);
    }
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        Calls.Add("transaction");
        return Task.FromResult(transition(new SchedulingTransaction(SchedulingSnapshot.Empty, DateTimeOffset.UnixEpoch)));
    }
    public Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token) =>
        throw new InvalidOperationException("Unexpected checkpoint read.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected history read.");
}
