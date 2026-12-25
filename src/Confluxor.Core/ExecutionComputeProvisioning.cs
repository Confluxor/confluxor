using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Confluxor.Core.Scheduling;

/// <summary>Installation compute limits for the registered providers, anchored to a managed workspace.</summary>
public sealed record ManagedExecutionCapacity(Guid Workspace, Guid Administrator,
    ImmutableArray<PersonalProviderFunding> Providers, ImmutableArray<CapacityDefinition> Capacity)
{
    public bool Valid => Workspace != Guid.Empty && Administrator != Guid.Empty &&
        ExecutionComputeProvisioning.Valid(Providers, Capacity);

    public SchedulingStatus Apply(SchedulingTransaction transaction)
    {
        if (!Valid || !transaction.IsWorkspaceAdministrator(Workspace, Administrator))
            return SchedulingStatus.Denied;
        var snapshot = transaction.Snapshot;
        if (Capacity.Any(desired => !snapshot.Accounts.Any(account => account.Definition == desired)) &&
            snapshot.Jobs.Any(job => job.State is ScheduledState.Leased or ScheduledState.Dispatching or ScheduledState.ReconciliationRequired))
            return SchedulingStatus.Conflict;
        return ExecutionComputeProvisioning.Apply(transaction, Capacity);
    }
}

internal static class ExecutionComputeProvisioning
{
    internal const int MaximumTokenCapacity = 100_000_000;
    internal static bool Valid(ImmutableArray<PersonalProviderFunding> providers, ImmutableArray<CapacityDefinition> capacity) =>
        providers is { IsDefault: false, Length: > 0 and <= 16 } &&
        providers.All(provider => provider is { Id.Length: > 0 and <= 128 } &&
            Enum.IsDefined(provider.Funding) && provider.Funding != ExecutionFunding.Unknown) &&
        providers.Select(provider => provider.Id).Distinct(StringComparer.Ordinal).Count() == providers.Length &&
        capacity is { IsDefault: false, Length: > 0 and <= 65 } &&
        capacity.All(account => account is { Id: var id, Limit: > 0, InitialConsumed: 0, StartsAt: null, EndsAt: null,
            TaskProjectId: null } && id != Guid.Empty && (account.Scope switch
            {
                CapacityScope.Global => account.ScopeId is null,
                CapacityScope.Provider => account.ScopeId is { Length: > 0 and <= 128 } provider &&
                    provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'),
                _ => false
            }) && account.Resource is { Currency: null, QuotaWindow: null } &&
            decimal.Truncate(account.Limit) == account.Limit && (account.Resource.Kind switch
            {
                ResourceKind.ConcurrentExecutions or ResourceKind.LocalComputeSlots => account.Limit <= 32,
                ResourceKind.InputTokens or ResourceKind.OutputTokens or ResourceKind.TotalTokens => account.Limit <= MaximumTokenCapacity,
                _ => false
            })) && capacity.Select(account => account.Id).Distinct().Count() == capacity.Length &&
        capacity.Select(account => (account.Scope, account.ScopeId, account.Resource)).Distinct().Count() == capacity.Length &&
        HasComputePair(capacity, CapacityScope.Global, null) &&
        capacity.Where(account => account.Scope == CapacityScope.Provider)
            .All(account => providers.Any(provider => provider.Id == account.ScopeId)) &&
        providers.All(provider => HasComputePair(capacity, CapacityScope.Provider, provider.Id));

    private static bool HasComputePair(ImmutableArray<CapacityDefinition> capacity, CapacityScope scope, string? provider) =>
        capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
            account.Resource.Kind == ResourceKind.ConcurrentExecutions) &&
        capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
            account.Resource.Kind == ResourceKind.OutputTokens);

    internal static bool Conflicts(SchedulingSnapshot snapshot, ImmutableArray<CapacityDefinition> capacity) =>
        capacity.Any(desired => snapshot.Accounts.Any(existing =>
            (existing.Definition.Id == desired.Id ||
             existing.Definition.Scope == desired.Scope && existing.Definition.ScopeId == desired.ScopeId &&
             existing.Definition.Resource == desired.Resource) && existing.Definition != desired));

    /// <summary>
    /// The final verification of a Build needs a global compute slot besides its provider's. An approved plan cannot change,
    /// so one that names only provider slots gets the global account here, with their sum as its limit. It allows nothing
    /// that the approved provider limits do not. An existing global account is kept, and nothing is added while a job
    /// that uses a slot is in flight.
    /// </summary>
    private static CapacityDefinition? GlobalVerificationSlots(SchedulingSnapshot snapshot, ImmutableArray<CapacityDefinition> capacity)
    {
        var resource = new ResourceKey(ResourceKind.LocalComputeSlots);
        var providers = capacity.Where(account => account.Scope == CapacityScope.Provider && account.Resource == resource)
            .OrderBy(account => account.Id).ToArray();
        if (providers.Length == 0 ||
            snapshot.Accounts.Any(account => account.Definition.Scope == CapacityScope.Global && account.Definition.Resource == resource) ||
            snapshot.Jobs.Any(job => job.Work.Resources.Any(item => item.Resource == resource) &&
                job.State is ScheduledState.Leased or ScheduledState.Dispatching or ScheduledState.ReconciliationRequired))
            return null;
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes("global-local-compute-slots/v1:" + providers[0].Id.ToString("D")));
        return providers[0] with { Id = new Guid(seed.AsSpan(0, 16)), Scope = CapacityScope.Global, ScopeId = null,
            Limit = Math.Min(32, providers.Sum(account => account.Limit)) };
    }

    internal static SchedulingStatus Apply(SchedulingTransaction transaction, ImmutableArray<CapacityDefinition> capacity)
    {
        if (Conflicts(transaction.Snapshot, capacity)) return SchedulingStatus.Conflict;
        var changed = false;
        foreach (var account in capacity)
        {
            var result = transaction.Configure(account).Status;
            if (result is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return result;
            changed |= result == SchedulingStatus.Applied;
        }
        if (GlobalVerificationSlots(transaction.Snapshot, capacity) is { } slots)
        {
            var result = transaction.Configure(slots).Status;
            if (result is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return result;
            changed |= result == SchedulingStatus.Applied;
        }
        return changed ? SchedulingStatus.Applied : SchedulingStatus.AlreadyApplied;
    }
}
