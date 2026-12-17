using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Confluxor.Core.Scheduling;

public enum ProviderTerminalOutcome { Succeeded, Failed }

/// <summary>Original scheduler and provider identities. Contains no credential or execution content.</summary>
public sealed record ProviderDispatchBinding(Guid Workspace, Guid Principal, Guid Job, Guid Dispatch,
    long LeaseEpoch, string Provider, string Model, ExecutionFunding Funding, string Qualification,
    string? FundingAuthority, string WorkRevision, string ReservationDigest)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PersonalProviderManagedSubscription { get; init; }
}

/// <summary>An exact, authenticated terminal observation produced by a trusted provider adapter.</summary>
public sealed record AuthoritativeProviderOutcome(ProviderDispatchBinding Dispatch, Guid Receipt,
    ProviderTerminalOutcome Outcome, ImmutableArray<ResourceObservation> Observations)
{
    public bool RetainedEngineeringOutputVerified { get; init; }
}

/// <summary>
/// Implementations must authenticate the provider evidence and match it to the original dispatch,
/// qualification, terminal status and reported usage. Absence or uncertainty returns null.
/// Lookup is read-only and cannot initiate or retry execution.
/// </summary>
public interface IProviderOutcomeAuthority
{
    string Qualification { get; }

    Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding dispatch, CancellationToken token);

    Task<AuthoritativeProviderOutcome?> VerifyResponseAsync(ProviderDispatchBinding dispatch,
        ExecutionResult response, CancellationToken token) => Task.FromResult<AuthoritativeProviderOutcome?>(null);
}

/// <summary>Resolves a previously staged engineering result using independent final provider evidence.</summary>
public interface IProviderRetainedEngineeringOutputAuthority : IProviderOutcomeAuthority
{
    Task<string?> ReadRetainedEngineeringOutputAsync(ProviderDispatchBinding dispatch, CancellationToken token);
}

/// <summary>Authenticated computational evidence. It has no settlement authority.</summary>
public sealed record PendingMeteredComputation(ProviderDispatchBinding Dispatch, Guid ProviderRequest,
    string PermitSha256, string RequestSha256, string OutputSha256, long InputTokens, long OutputTokens,
    decimal ReservedUsd, string PriceVersion)
{
    public const string Policy = "private-v1-reserve-until-reconciled";
}

public interface IPendingMeteredComputationAuthority : IProviderOutcomeAuthority
{
    Task<PendingMeteredComputation?> ReadPendingComputationAsync(ProviderDispatchBinding dispatch, CancellationToken token);
}

public sealed partial class DurableScheduling
{
    internal Task<SchedulingStatus> ReconcileRetainedEngineeringOutcomeAsync(Guid workspace, ScheduledJob job,
        ProviderRegistry providers, CancellationToken token) =>
        job is { State: ScheduledState.ReconciliationRequired, DispatchId: { } dispatch } &&
        providers.FindRegistration(job.Work.ProviderId)?.OutcomeAuthority is IProviderRetainedEngineeringOutputAuthority
            ? ReconcileProviderOutcomeAsync(workspace, job.Work.Id, dispatch, providers, token)
            : Task.FromResult(SchedulingStatus.Deferred);

    /// <summary>Trusted host reconciliation. Returns a status only and never discloses provider output.</summary>
    public async Task<SchedulingStatus> ReconcileProviderOutcomeAsync(Guid workspace, Guid job, Guid dispatch,
        ProviderRegistry providers, CancellationToken token = default)
    {
        var checkpoint = await ReadCheckpointAsync(job, 0, token).ConfigureAwait(false);
        var original = checkpoint.Current?.ProviderDispatch;
        if (original is null || original.Workspace != workspace || original.Job != job || original.Dispatch != dispatch ||
            checkpoint.Job?.DispatchId != dispatch || checkpoint.Job.Lease?.Epoch != original.LeaseEpoch)
            return SchedulingStatus.NotFound;
        var authority = providers.FindRegistration(original.Provider)?.OutcomeAuthority;
        if (authority is null || authority.Qualification != original.Qualification)
            return SchedulingStatus.Deferred;
        var observed = await authority.LookupAsync(original, token).ConfigureAwait(false);
        return await RecordProviderOutcomeAsync(original, observed).ConfigureAwait(false);
    }

    internal async Task<SchedulingStatus> RecordProviderOutcomeAsync(ProviderDispatchBinding original,
        AuthoritativeProviderOutcome? observed)
    {
        if (observed is null) return SchedulingStatus.Deferred;
        if (!ValidProviderObservation(original, observed))
            return SchedulingStatus.Conflict;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return (await ApplyAsync(new SchedulingMutation.RecordProviderOutcome(observed), deadline.Token)
            .ConfigureAwait(false)).Status;
    }

    internal static bool ValidProviderObservation(ProviderDispatchBinding original, AuthoritativeProviderOutcome observed) =>
        observed.Dispatch == original && observed.Receipt != Guid.Empty && Enum.IsDefined(observed.Outcome) &&
        (!observed.RetainedEngineeringOutputVerified ||
            original.Funding == ExecutionFunding.MeteredMonetary &&
            observed.Outcome == ProviderTerminalOutcome.Succeeded) &&
        !observed.Observations.IsDefault && observed.Observations.Length <= 32 &&
        !observed.Observations.Any(row => row?.Resource is null || row.Amount is < 0 or > SchedulingTransaction.MaximumQuantity ||
            row.Resource == SchedulingTransaction.MemberAllowanceUsd) &&
        observed.Observations.Select(row => row.Resource).Distinct().Count() == observed.Observations.Length;
}

public sealed partial class SchedulingTransaction
{
    private string ReservationDigest(LeaseIdentity lease) => ComputeReservationDigest(
        reservations.Values.Where(row => row.JobId == lease.JobId && row.Epoch == lease.Epoch)
            .Select(row => (row.AccountId, accounts[row.AccountId].Definition.Resource, row.Reserved)));

    public static string ComputeReservationDigest(IEnumerable<(Guid Account, ResourceKey Resource, decimal Reserved)> rows)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("orchestrix-provider-reservations-v1\n"u8);
        foreach (var (account, resource, reserved) in rows.OrderBy(row => row.Account))
        {
            var value = FormattableString.Invariant(
                $"{account:N}:{(int)resource.Kind}:{resource.Currency}:{resource.QuotaWindow}:{reserved.ToString("G29", CultureInfo.InvariantCulture)}\n");
            hash.AppendData(Encoding.UTF8.GetBytes(value));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private bool MatchesProviderDispatch(ScheduledJob job, ProviderDispatchBinding binding) =>
        job.DispatchId == binding.Dispatch && job.Lease is { } lease && lease.Epoch == binding.LeaseEpoch &&
        clarifications.LastOrDefault(e => e.JobId == binding.Job && e.Kind == ClarificationEventKind.Dispatched)
            ?.ProviderDispatch == binding && ReservationDigest(lease) == binding.ReservationDigest;

    internal SchedulingResult RecordProviderOutcome(AuthoritativeProviderOutcome observation)
    {
        var binding = observation.Dispatch;
        if (!jobs.TryGetValue(binding.Job, out var job) || !MatchesProviderDispatch(job, binding))
            return new(SchedulingStatus.Conflict, SchedulingReason.StaleLease);
        if (observation.RetainedEngineeringOutputVerified &&
            clarifications.LastOrDefault(item => item.JobId == binding.Job && item.Kind == ClarificationEventKind.Dispatched)
                is not { RetainsEngineeringOutput: true })
            return new(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
        var prefix = $"late-provider:{binding.Dispatch:N}:";
        var execution = $"execution:{binding.Dispatch:N}";
        var reference = observation.RetainedEngineeringOutputVerified ? execution : prefix + (int)observation.Outcome;
        if (settlements.Values.Any(row => row.Evidence.JobId == binding.Job && row.Evidence.TerminalConfirmed &&
                (row.Evidence.EvidenceReference.StartsWith(prefix, StringComparison.Ordinal) ||
                 observation.RetainedEngineeringOutputVerified && row.Evidence.EvidenceReference == execution) &&
                row.Evidence.EvidenceReference != reference))
            return new(SchedulingStatus.Conflict, SchedulingReason.Replay);
        var amounts = observation.Observations;
        if (ProviderCostKind(job.Work.Funding) is null && reservations.Values.Any(row => row.JobId == binding.Job &&
                row.Epoch == binding.LeaseEpoch && accounts[row.AccountId].Definition.Resource == MemberAllowanceUsd))
        {
            var attempts = amounts.FirstOrDefault(row => row.Resource.Kind == ResourceKind.Attempts)?.Amount;
            amounts = amounts.Add(new(MemberAllowanceUsd, attempts == 1 ? CreditFor(job).Quote?.MaximumUsd : null));
        }
        return Reconcile(new(observation.Receipt, binding.Job, true,
            amounts.OrderBy(row => row.Resource.Kind).ThenBy(row => row.Resource.Currency, StringComparer.Ordinal)
                .ThenBy(row => row.Resource.QuotaWindow, StringComparer.Ordinal).ToImmutableArray(), reference));
    }
}
