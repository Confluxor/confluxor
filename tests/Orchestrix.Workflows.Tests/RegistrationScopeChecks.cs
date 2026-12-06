using Orchestrix.Core.Scheduling;

// Exercise real public admission entry points and inspect the scope delivered to the storage boundary.
internal sealed class RegistrationScopeChecks(FixtureStore source) : IAtomicSchedulingStorage, ISchedulingMutations
{
    private SchedulingMutation.RegistrationScope? last;
    public Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token)
    {
        if (mutation.Registration is { } scope) last = scope;
        return source.TransactAsync(mutation.Apply, token);
    }

    public void Require(Guid job, Guid? workspace, Guid? task, Guid? predecessor, bool wakesWaiters, Guid? allowanceMember = null)
    {
        if (last is null || last.Work.Id != job || last.Workspace != workspace || last.EngineeringTask != task ||
            last.FallbackFrom != predecessor || last.AllowanceMember != allowanceMember || last.MayWakeCapacityWaiters != wakesWaiters)
            throw new InvalidOperationException("The admission entry point supplied an incorrect registration scope.");
        last = null;
    }

    public Task<int> RecoverExpiredAsync(CancellationToken token) => source.TransactAsync(tx => tx.Recover(), token);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) =>
        source.TransactAsync(transition, cancellationToken);
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => source.ReadAsync(cancellationToken);
}
