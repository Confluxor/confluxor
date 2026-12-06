using Orchestrix.Core.Scheduling;

internal static class SchedulingDiscoveryTests
{
    internal static async Task EmptyAndInvalidRequestsNeverOpenLedger()
    {
        var store = new EmptyQueue();
        var scheduler = new DurableScheduling(store);
        if (!(await scheduler.EligibleAsync()).IsEmpty || await scheduler.RecoverAsync() != 0 ||
            !store.Probes.SequenceEqual([SchedulingProbe.Eligible, SchedulingProbe.Expired]))
            throw new InvalidOperationException("Incorrect empty queue behavior.");
        foreach (var limit in new[] { 0, 201 })
        {
            try { await scheduler.EligibleAsync(limit); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException("Invalid discovery bound accepted.");
        }
        if (store.Probes.Count != 2) throw new InvalidOperationException("Invalid request issued storage I/O.");
    }

    private sealed class EmptyQueue : IAtomicSchedulingStorage, ISchedulingReads
    {
        public List<SchedulingProbe> Probes { get; } = [];
        public Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token)
        {
            Probes.Add(probe);
            return Task.FromResult(false);
        }
        public Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected checkpoint read.");
        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
            throw new InvalidOperationException("Unexpected ledger mutation.");
        public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
            throw new InvalidOperationException("Unexpected history scan.");
    }
}
