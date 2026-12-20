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
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CredentialGeneration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StableBuildRoute { get; init; }
}

/// <summary>An exact, authenticated terminal observation produced by a trusted provider adapter.</summary>
public sealed record AuthoritativeProviderOutcome(ProviderDispatchBinding Dispatch, Guid Receipt,
    ProviderTerminalOutcome Outcome, ImmutableArray<ResourceObservation> Observations)
{
    public bool RetainedEngineeringOutputVerified { get; init; }
    public bool OutputLimitExceeded { get; init; }
    public bool SenderAttestedNotSent { get; init; }
    public PrivateMeteredDebit? PrivateDebit { get; init; }
}

/// <summary>Usage and price verified against the independently signed private metered debit.</summary>
public sealed record PrivateMeteredDebit(long InputTokens, long OutputTokens, decimal ReservedUsd,
    decimal AmountUsd, string PriceVersion);

/// <summary>
/// Implementations must authenticate the provider evidence and match it to the original dispatch,
/// qualification, terminal status and reported usage. Absence or uncertainty returns null.
/// Lookup is read-only and cannot initiate or retry execution.
/// </summary>
public interface IProviderOutcomeAuthority
{
    string Qualification { get; }

    bool CanRead(ProviderDispatchBinding dispatch) => Qualification == dispatch.Qualification;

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

    public string EvidenceReference => "held-computation:" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{Dispatch.Dispatch:N}\n{Dispatch.ReservationDigest}\n{ProviderRequest:N}\n{PermitSha256}\n{RequestSha256}\n{OutputSha256}\n{InputTokens}\n{OutputTokens}\n{ReservedUsd:G29}\n{PriceVersion}"))));

    public bool MatchesFullHold(IEnumerable<(ResourceReservation Row, CapacityDefinition Account)> reservations)
    {
        var rows = reservations.ToArray();
        var money = rows.Where(x => x.Account.Resource == new ResourceKey(ResourceKind.MonetarySpend, "USD")).ToArray();
        return Dispatch.Funding == ExecutionFunding.MeteredMonetary &&
            ProviderRequest != Guid.Empty && InputTokens is > 0 and <= 65536 && OutputTokens is > 0 and <= 8192 &&
            ReservedUsd is > 0 and <= 0.50m && PriceVersion is { Length: > 0 and <= 256 } &&
            Digest(PermitSha256) && Digest(RequestSha256) && Digest(OutputSha256) &&
            money.Any(x => x.Account.Scope == CapacityScope.Global) &&
            money.Any(x => x.Account.Scope == CapacityScope.Provider && x.Account.ScopeId == Dispatch.Provider) &&
            money.Any(x => x.Account.WorkspaceFundingOwner == Dispatch.Workspace) &&
            SchedulingTransaction.ComputeReservationDigest(rows.Select(x =>
                (x.Row.AccountId, x.Account.Resource, x.Row.Reserved))) == Dispatch.ReservationDigest &&
            money.Concat(rows.Where(x => x.Account.Resource.Kind == ResourceKind.MemberAllowanceUsd))
                .All(x => x.Row.Reserved == ReservedUsd && x.Row.Held == x.Row.Reserved && x.Row.Actual is null);

        static bool Digest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    }
}

public interface IPendingMeteredComputationAuthority : IProviderOutcomeAuthority
{
    bool RetainsPendingComputation => false;

    Task<PendingMeteredComputation?> ReadPendingComputationAsync(ProviderDispatchBinding dispatch, CancellationToken token);

    Task<string?> ReadHeldOutputAsync(PendingMeteredComputation proof, CancellationToken token) =>
        Task.FromResult<string?>(null);
}

public sealed partial class DurableScheduling
{
    internal async Task<SchedulingStatus> RecordHeldComputationAsync(EngineeringRunEvidence stage,
        ProviderRegistry registry, CancellationToken token)
    {
        if (stage.Job is not { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false } ||
            stage.Current?.ProviderDispatch is not { } binding ||
            registry.FindRegistration(binding.Provider)?.OutcomeAuthority is not IPendingMeteredComputationAuthority authority ||
            authority.Qualification != binding.Qualification ||
            await authority.ReadPendingComputationAsync(binding, token) is not { } computation || computation.Dispatch != binding)
            return SchedulingStatus.Deferred;

        return (await ApplyAsync(new SchedulingMutation.RecordHeldComputation(computation, Guid.NewGuid()), token)).Status;
    }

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
        if (authority is null || !authority.CanRead(original))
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
        (!observed.SenderAttestedNotSent ||
            original is { Funding: ExecutionFunding.Subscription, PersonalProviderManagedSubscription: true } &&
            observed.Outcome == ProviderTerminalOutcome.Failed && observed.Observations.IsDefaultOrEmpty && observed.PrivateDebit is null &&
            !observed.RetainedEngineeringOutputVerified && !observed.OutputLimitExceeded) &&
        (!observed.OutputLimitExceeded || original is { Funding: ExecutionFunding.Subscription, PersonalProviderManagedSubscription: true } &&
            observed.Outcome == ProviderTerminalOutcome.Failed && !observed.RetainedEngineeringOutputVerified) &&
        (!observed.RetainedEngineeringOutputVerified ||
            (original.Funding == ExecutionFunding.MeteredMonetary ||
                original is { Funding: ExecutionFunding.Subscription, PersonalProviderManagedSubscription: true }) &&
            observed.Outcome == ProviderTerminalOutcome.Succeeded) &&
        !observed.Observations.IsDefault && observed.Observations.Length <= 32 &&
        !observed.Observations.Any(row => row?.Resource is null || row.Amount is < 0 or > SchedulingTransaction.MaximumQuantity ||
            row.Resource == SchedulingTransaction.MemberAllowanceUsd) &&
        observed.Observations.Select(row => row.Resource).Distinct().Count() == observed.Observations.Length;
}

public sealed partial class SchedulingTransaction
{
    internal static string BuildOutputLimitReference(Guid dispatch) => $"build-output-limit:{dispatch:N}";
    private const string BuildNotSentPrefix = "build-not-sent:";
    internal static string BuildNotSentReference(Guid dispatch) => $"{BuildNotSentPrefix}{dispatch:N}";
    private static bool IsBuildNotSentReference(string reference) => reference.StartsWith(BuildNotSentPrefix, StringComparison.OrdinalIgnoreCase);

    internal SchedulingResult RecordHeldComputation(PendingMeteredComputation computation, Guid eventId)
    {
        var binding = computation.Dispatch;
        if (!jobs.TryGetValue(binding.Job, out var job) ||
            job is not { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false } ||
            !MatchesProviderDispatch(job, binding) || !GeneratedParentAllows(job) ||
            !TryGeneratedStage(job.Work.WorkReference, out var parent, out _, out var role) ||
            role is not ("author" or "author-revision") ||
            clarifications.LastOrDefault(c => c.JobId == parent)?.Inputs.EngineeringIntent?.Intent.Imported != true ||
            clarifications.LastOrDefault(c => c.JobId == binding.Job) is not { RetainsEngineeringOutput: true } ||
            !computation.MatchesFullHold(reservations.Values.Where(r => r.JobId == binding.Job && r.Epoch == binding.LeaseEpoch)
                .Select(r => (r, accounts[r.AccountId].Definition))))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        var recorded = settlements.Values.Where(s => s.Evidence.JobId == binding.Job &&
            (s.Evidence.TerminalConfirmed || s.Evidence.EvidenceReference.StartsWith("held-computation:", StringComparison.Ordinal)))
            .Take(2).ToArray();
        var reference = computation.EvidenceReference;
        if (recorded.Length > 0 &&
            !(recorded is [var prior] && !prior.Evidence.TerminalConfirmed && prior.Evidence.EvidenceReference == reference))
            return new(SchedulingStatus.Conflict, SchedulingReason.Replay, job);
        if (recorded.Length == 0)
        {
            var evidence = new SettlementEvidence(eventId, binding.Job, false, [], reference);
            Validate(evidence);
            if (settlements.ContainsKey(eventId)) return new(SchedulingStatus.Conflict, SchedulingReason.Replay);
            settlements.Add(eventId, new(evidence, now));
        }
        // Successful computation no longer occupies execution slots. The original USD
        // and usage reservations remain held until independent debit reconciliation.
        var occupied = reservations.Values.Where(r => r.JobId == binding.Job && r.Epoch == binding.LeaseEpoch &&
            r.Held > 0 && Occupancy(accounts[r.AccountId].Definition.Resource.Kind)).ToArray();
        foreach (var row in occupied)
        {
            var account = accounts[row.AccountId];
            accounts[row.AccountId] = account with { Reserved = account.Reserved - row.Held };
            reservations[(row.JobId, row.Epoch, row.AccountId)] = row with { Held = 0, Actual = 0 };
        }
        if (recorded.Length > 0 && occupied.Length == 0)
            return new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, job);
        var saved = Save(job with { Version = job.Version + 1 }, SchedulingStatus.Applied);
        if (occupied.Length > 0) WakeCapacityWaiters();
        return saved;
    }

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
        var notSent = observation.SenderAttestedNotSent;
        if (notSent && (!HasBuildStageAttempt(job) || !DurableScheduling.ValidProviderObservation(binding, observation) ||
                job.State is not (ScheduledState.ReconciliationRequired or ScheduledState.Dispatching or ScheduledState.Completed) ||
                job.TerminalConfirmed && !settlements.Values.Any(row => row.Evidence.JobId == binding.Job &&
                    row.Evidence.Id == observation.Receipt && row.Evidence.EvidenceReference == BuildNotSentReference(binding.Dispatch))))
            return new(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
        if (observation.RetainedEngineeringOutputVerified &&
            clarifications.LastOrDefault(item => item.JobId == binding.Job && item.Kind == ClarificationEventKind.Dispatched)
                is not { RetainsEngineeringOutput: true })
            return new(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
        var prefix = $"late-provider:{binding.Dispatch:N}:";
        var execution = $"execution:{binding.Dispatch:N}";
        var reference = notSent ? BuildNotSentReference(binding.Dispatch) :
            observation.OutputLimitExceeded ? BuildOutputLimitReference(binding.Dispatch) :
            observation.RetainedEngineeringOutputVerified ? execution : prefix + (int)observation.Outcome;
        if (settlements.Values.Any(row => row.Evidence.JobId == binding.Job && row.Evidence.TerminalConfirmed &&
                (row.Evidence.EvidenceReference.StartsWith(prefix, StringComparison.Ordinal) ||
                 row.Evidence.EvidenceReference == BuildOutputLimitReference(binding.Dispatch) ||
                 row.Evidence.EvidenceReference == BuildNotSentReference(binding.Dispatch) ||
                 (observation.RetainedEngineeringOutputVerified || notSent) && row.Evidence.EvidenceReference == execution) &&
                row.Evidence.EvidenceReference != reference))
            return new(SchedulingStatus.Conflict, SchedulingReason.Replay);
        var amounts = observation.Observations;
        if (binding is { Funding: ExecutionFunding.Subscription, PersonalProviderManagedSubscription: true })
        {
            // The sender reports full usage, even when a profile reserves only an
            // output-token ceiling. Settle the exact quantities on its original accounts.
            var committed = reservations.Values.Where(row => row.JobId == binding.Job && row.Epoch == binding.LeaseEpoch)
                .Select(row => accounts[row.AccountId].Definition.Resource).Where(resource => !Occupancy(resource.Kind)).ToHashSet();
            amounts = notSent ? [.. committed.Select(resource => new ResourceObservation(resource, 0))] :
                [.. amounts.Where(observed => committed.Contains(observed.Resource))];
        }
        if (!notSent && ProviderCostKind(job.Work.Funding) is null && reservations.Values.Any(row => row.JobId == binding.Job &&
                row.Epoch == binding.LeaseEpoch && accounts[row.AccountId].Definition.Resource == MemberAllowanceUsd))
        {
            var attempts = observation.Observations.FirstOrDefault(row => row.Resource.Kind == ResourceKind.Attempts)?.Amount;
            amounts = amounts.Add(new(MemberAllowanceUsd, attempts == 1 ? CreditFor(job).Quote?.MaximumUsd : null));
        }
        return Reconcile(new(observation.Receipt, binding.Job, true,
            amounts.OrderBy(row => row.Resource.Kind).ThenBy(row => row.Resource.Currency, StringComparer.Ordinal)
                .ThenBy(row => row.Resource.QuotaWindow, StringComparer.Ordinal).ToImmutableArray(), reference), notSent);
    }
}
