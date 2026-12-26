namespace Confluxor.Core.Scheduling;

public enum ReservationLimitState { NotRequired, Current, InstallationMissing, WorkspaceMissing, Exhausted }

/// <summary>Whether a new reservation could find its operator limits. It carries no amount and grants nothing.</summary>
public sealed record ReservationLimits(ReservationLimitState Capacity, ReservationLimitState Spending);

public sealed partial class SchedulingTransaction
{
    /// <summary>
    /// Reports the limits that <see cref="Acquire(Guid, string, Guid, TimeSpan)"/> requires of any new work in this workspace.
    /// Project and task limits depend on the exact work and stay with acquisition.
    /// </summary>
    public ReservationLimits ReadReservationLimits(Guid workspace, string provider, ExecutionFunding funding)
    {
        var scoped = ApplicableAccounts(new ScheduledWork(Guid.Empty, provider, "", null, "", "", funding, [], now), workspace);
        CapacityAccount[] Series(ResourceKey resource) => [.. scoped.Where(account => account.Definition.Resource == resource)];
        bool Has(CapacityAccount[] series, CapacityScope scope) =>
            series.Any(account => account.Definition.Scope == scope && Active(account.Definition));
        bool Exhausted(CapacityAccount[] series) => series.Any(account => Active(account.Definition) &&
            account.EffectiveLimit - account.EffectiveCommitted - account.Reserved <= 0);

        // Occupied execution slots are released by running work, so only missing slots are reported.
        var slots = Series(new(ResourceKind.ConcurrentExecutions));
        var output = Series(new(ResourceKind.OutputTokens));
        var capacity = MissingPeriod(slots) || MissingPeriod(output) || !output.Any(account => Active(account.Definition)) ||
            !Has(slots, CapacityScope.Global) || !Has(slots, CapacityScope.Provider) ? ReservationLimitState.InstallationMissing :
            Exhausted(output) ? ReservationLimitState.Exhausted : ReservationLimitState.Current;

        if (!MonetaryExecutionPolicy.IsMonetary(funding)) return new(capacity, ReservationLimitState.NotRequired);
        var money = Series(new(funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend : ResourceKind.PrepaidDebit, "USD"));
        var spending = MissingPeriod(money) || !Has(money, CapacityScope.Global) || !Has(money, CapacityScope.Provider)
            ? ReservationLimitState.InstallationMissing :
            !money.Any(account => account.Definition.WorkspaceFundingOwner == workspace && Active(account.Definition))
                ? ReservationLimitState.WorkspaceMissing :
            Exhausted(money) ? ReservationLimitState.Exhausted : ReservationLimitState.Current;
        return new(capacity, spending);
    }
}
