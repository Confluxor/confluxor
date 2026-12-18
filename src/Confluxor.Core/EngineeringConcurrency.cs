namespace Confluxor.Core.Scheduling;

/// <summary>Trusted scheduler limits for a model registration, shared execution runtime and team.</summary>
public sealed record EngineeringConcurrency(string Model, int RouteLimit, string? SharedRuntime = null,
    int? SharedLimit = null, int? WorkspaceLimit = null, int? MemberLimit = null, int? StartsPerMinute = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Model is { Length: > 0 and <= 128 } && RouteLimit is >= 1 and <= 1024 &&
        (SharedRuntime is null && SharedLimit is null || SharedRuntime is { Length: > 0 and <= 128 } &&
            !SharedRuntime.Any(char.IsControl) && SharedLimit is >= 1 and <= 1024) &&
        WorkspaceLimit is not (< 1 or > 1024) && MemberLimit is not (< 1 or > 1024) && StartsPerMinute is not (< 1 or > 60000);
}

public sealed partial class SchedulingTransaction
{
    public bool HasEngineeringSlot(string providerId, Workflows.StepInputAuthority actor, EngineeringConcurrency policy)
    {
        var limits = accounts.Values.Where(a => a.Definition.Resource.Kind == ResourceKind.ConcurrentExecutions &&
            a.Definition.Scope == CapacityScope.Provider && a.Definition.ScopeId == providerId && Active(a.Definition)).ToArray();
        var isolated = Guid.TryParseExact(actor.Scope.Workspace, "D", out var workspace)
            ? QuarantinedLeases(providerId, workspace, actor.Requester) : [];
        return limits.Length > 0 && limits.All(a => a.Consumed + a.Reserved - QuarantinedOccupancy(a, isolated) < a.Definition.Limit) &&
            EngineeringCapacityAvailable(providerId, actor, policy, isolated) && RateReconsideration(providerId, policy) is null;
    }

    // Reserve a prospective start with the lease. A transmitted dispatch counts for one full minute
    // even if the provider returns immediately. The external account may have other callers.
    private DateTimeOffset? RateReconsideration(string providerId, EngineeringConcurrency? policy)
    {
        if (policy?.StartsPerMinute is not { } maximum) return null;
        var cutoff = now.AddMinutes(-1);
        var recent = clarifications.Where(e => e.Kind == ClarificationEventKind.Dispatched &&
            e.RecordedAt > cutoff && jobs[e.JobId].Work.ProviderId == providerId).Select(e => e.RecordedAt.AddMinutes(1));
        var pending = jobs.Values.Where(j => j.Work.ProviderId == providerId && j.State == ScheduledState.Leased)
            .Select(j => j.LeaseExpiresAt!.Value);
        var releases = recent.Concat(pending).Order().ToArray();
        return releases.Length < maximum ? null : releases[releases.Length - maximum];
    }

    // Consult the occupancy already held by Acquire. No second slot ledger or non-atomic counters.
    private bool EngineeringCapacityAvailable(ScheduledJob candidate, IReadOnlyList<LeaseIdentity> isolated)
    {
        var inputs = clarifications.FirstOrDefault(e => e.JobId == candidate.Work.Id && e.Kind == ClarificationEventKind.Registered)?.Inputs;
        return EngineeringCapacityAvailable(candidate.Work.ProviderId, inputs?.Authority, inputs?.Capacity, isolated);
    }

    private bool EngineeringCapacityAvailable(string providerId, Workflows.StepInputAuthority? actor, EngineeringConcurrency? policy,
        IReadOnlyList<LeaseIdentity> isolated)
    {
        var checkpoints = clarifications.Where(e => e.Kind == ClarificationEventKind.Registered)
            .ToLookup(e => e.JobId, e => e.Inputs);
        var occupied = reservations.Values.Where(r => r.Held > 0 &&
                !(r is { Reserved: 1, Held: 1, Actual: null } && isolated.Any(lease => lease.JobId == r.JobId && lease.Epoch == r.Epoch)) &&
                accounts[r.AccountId].Definition is { Scope: CapacityScope.Global, Resource.Kind: ResourceKind.ConcurrentExecutions })
            .Select(r => r.JobId).Distinct()
            .Select(id => (Provider: jobs[id].Work.ProviderId, Inputs: checkpoints[id].FirstOrDefault())).ToArray();
        var provider = occupied.Where(x => x.Provider == providerId).ToArray();
        if (Full(provider.Select(x => x.Inputs?.Capacity?.RouteLimit), policy?.RouteLimit)) return false;

        if (policy?.SharedRuntime is { } shared && Full(occupied.Where(x => x.Inputs?.Capacity?.SharedRuntime == shared)
                .Select(x => x.Inputs?.Capacity?.SharedLimit), policy.SharedLimit)) return false;
        if (actor is null) return true;
        var workspace = occupied.Where(x => x.Inputs?.Authority.Scope.Workspace == actor.Scope.Workspace).ToArray();
        if (Full(workspace.Select(x => x.Inputs?.Capacity?.WorkspaceLimit), policy?.WorkspaceLimit)) return false;
        return !Full(workspace.Where(x => x.Inputs!.Authority.Requester == actor.Requester)
            .Select(x => x.Inputs?.Capacity?.MemberLimit), policy?.MemberLimit);

        static bool Full(IEnumerable<int?> activeLimits, int? incomingLimit)
        {
            var count = 0;
            var limit = incomingLimit ?? int.MaxValue;
            foreach (var active in activeLimits)
            {
                count++;
                if (active.HasValue) limit = Math.Min(limit, active.Value);
            }
            return count >= limit;
        }
    }
}
