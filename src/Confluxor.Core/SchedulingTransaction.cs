using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

/// <summary>Provider/OS independent transitions. Only an atomic storage adapter may publish a snapshot.</summary>
public sealed partial class SchedulingTransaction
{
    private readonly Dictionary<Guid, CapacityAccount> accounts;
    private readonly Dictionary<Guid, ScheduledJob> jobs;
    private readonly Dictionary<(Guid Job, long Epoch, Guid Account), ResourceReservation> reservations;
    private readonly Dictionary<Guid, RecordedSettlement> settlements;
    private readonly DateTimeOffset now;
    private readonly ImmutableDictionary<Guid, LegacyBuildAuthorAdoption> adoptedBuildAuthors;
    public DateTimeOffset TransactionTime => now;
    public const int FormatVersion = 1;
    internal const decimal MaximumQuantity = 1_000_000_000_000_000_000_000_000m;

    /// <summary>Use storage timestamp precision when projecting a snapshot at the current clock time.</summary>
    public static SchedulingTransaction ReadAtCurrentTime(SchedulingSnapshot snapshot, TimeProvider clock)
    {
        var utc = clock.GetUtcNow();
        return new(snapshot, utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond)));
    }

    public SchedulingTransaction(SchedulingSnapshot snapshot, DateTimeOffset transactionTime)
        : this(snapshot, transactionTime, ImmutableDictionary<Guid, ReservationTotals>.Empty) { }

    /// <summary>Storage supplies independently aggregated sums for reservation rows outside a scoped transition.</summary>
    public SchedulingTransaction(SchedulingSnapshot snapshot, DateTimeOffset transactionTime,
        ImmutableDictionary<Guid, ReservationTotals> outside)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        now = Instant(transactionTime);
        accounts = snapshot.Accounts.ToDictionary(x => x.Definition.Id);
        jobs = snapshot.Jobs.ToDictionary(x => x.Work.Id);
        reservations = snapshot.Reservations.ToDictionary(x => (x.JobId, x.Epoch, x.AccountId));
        settlements = snapshot.Settlements.ToDictionary(x => x.Evidence.Id);
        clarifications = snapshot.Clarifications.OrderBy(item => item.Version).ToList();
        acceptedBuildStageJobs = snapshot.AcceptedBuildStageJobs;
        adoptedBuildAuthors = snapshot.AdoptedBuildAuthors;
        membershipEvents = snapshot.MembershipEvents.ToList();
        memberships = membershipEvents.GroupBy(e => (e.Membership.Workspace, e.Membership.Principal))
            .ToDictionary(group => group.Key, group => group.MaxBy(e => e.Membership.Revision)!.Membership);
        workspaces = memberships.Keys.Select(key => key.Workspace).ToHashSet();
        workSources = snapshot.WorkSources.ToDictionary(source => source.Registration.Key);
        importedTaskSources = snapshot.WorkSources.SelectMany(source => source.Tasks)
            .ToDictionary(task => task.Id, task => task.Source);
        currentRemoteDraftEvidence = snapshot.CurrentRemoteDraftEvidence;
        draftEvents = snapshot.DraftEvents.ToList();
        draftContinuations = snapshot.DraftContinuations.ToList();
        draftIntents = snapshot.DraftIntents.ToDictionary(intent => intent.Digest, StringComparer.Ordinal);
        memberCreditEvents = snapshot.MemberCreditEvents.ToList();
        providerPolicies = snapshot.ProviderPolicies.ToImmutableDictionary(policy => policy.Workspace);
        if (providerPolicies.Values.Any(policy => !policy.Valid))
            throw new InvalidOperationException("Invalid workspace provider policy.");
        ValidateMembershipHistory();
        ValidateSnapshot(outside);
        ValidateMemberCredits();
    }

    public SchedulingSnapshot Snapshot => new(
        accounts.Values.OrderBy(x => x.Definition.Id).ToImmutableArray(),
        jobs.Values.OrderBy(x => x.Work.Id).ToImmutableArray(),
        reservations.Values.OrderBy(x => x.JobId).ThenBy(x => x.Epoch).ThenBy(x => x.AccountId).ToImmutableArray(),
        settlements.Values.OrderBy(x => x.Evidence.Id).ToImmutableArray())
        {
            Clarifications = clarifications.OrderBy(item => item.JobId).ThenBy(item => item.Version).ToImmutableArray(),
            AcceptedBuildStageJobs = acceptedBuildStageJobs,
            AdoptedBuildAuthors = adoptedBuildAuthors,
            MembershipEvents = membershipEvents.ToImmutableArray(),
            WorkSources = workSources.Values.ToImmutableArray(),
            CurrentRemoteDraftEvidence = currentRemoteDraftEvidence,
            DraftEvents = draftEvents.ToImmutableArray(),
            DraftContinuations = draftContinuations.ToImmutableArray(),
            DraftIntents = draftIntents.Values.ToImmutableArray(),
            MemberCreditEvents = memberCreditEvents.ToImmutableArray(),
            ProviderPolicies = providerPolicies.Values.ToImmutableArray()
        };

    public SchedulingResult Configure(CapacityDefinition definition)
    {
        Validate(definition);
        if (definition.Resource == MemberAllowanceUsd) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (accounts.TryGetValue(definition.Id, out var existing))
            return new(existing.Definition == definition ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Conflict);
        IEnumerable<ScheduledJob> affected = jobs.Values;
        if (definition.WorkspaceFundingOwner is { } workspace)
        {
            if (!workspaces.Contains(workspace)) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            if (accounts.Values.Any(a => a.Definition.ScopeId == definition.ScopeId && a.Definition.Resource == definition.Resource))
                return new(SchedulingStatus.Conflict);
            // Never install a fresh balance over an unresolved legacy liability.
            var history = jobs.Values.Where(j => ProviderCostKind(j.Work.Funding) == definition.Resource.Kind &&
                RegisteredWorkspace(j) == workspace).ToDictionary(j => j.Work.Id);
            affected = history.Values;
            if (history.Values.Any(j => j.State is ScheduledState.Leased or ScheduledState.Dispatching or ScheduledState.ReconciliationRequired))
                return new(SchedulingStatus.Conflict, SchedulingReason.UncertainDispatch);
            // Global/provider/project rows are views of the same effect. Count each settled attempt once.
            var settled = reservations.Values.Where(r => history.ContainsKey(r.JobId) && r.Actual > 0 &&
                accounts[r.AccountId].Definition.Resource == definition.Resource).GroupBy(r => (r.JobId, r.Epoch));
            var opening = definition.InitialConsumed;
            foreach (var attempt in settled)
            {
                var amount = attempt.Max(r => r.Actual!.Value);
                if (amount > opening) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
                opening -= amount;
            }
        }
        accounts.Add(definition.Id, new(definition, definition.InitialConsumed, 0));
        WakeCapacityWaiters(affected);
        return new(SchedulingStatus.Applied);
    }

    public SchedulingResult Enqueue(ScheduledWork work) => Enqueue(work, false);

    internal SchedulingResult EnqueueGoverned(ScheduledWork work) => Enqueue(work, true);

    private SchedulingResult Enqueue(ScheduledWork work, bool governed)
    {
        Validate(work);
        if (!governed && (IsImportedTask(work.TaskId) || work.WorkReference == PersonalProviderQualification.WorkReference ||
            work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (jobs.TryGetValue(work.Id, out var old))
            return new(old.Governed == governed && SameWork(old.Work, work) ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Conflict,
                SchedulingReason.Replay, old);
        var job = new ScheduledJob(work, ScheduledState.Queued, now, Instant(work.EligibleAt), 0, 1, Governed: governed);
        jobs.Add(work.Id, job);
        return new(SchedulingStatus.Applied, Job: job);
    }

    public ImmutableArray<ScheduledJob> Eligible(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 200);
        var bound = clarifications.Where(e => e.Kind == ClarificationEventKind.Registered && e.Inputs.EngineeringIntent is not null)
            .Select(e => e.JobId).ToHashSet();
        return jobs.Values.Where(j => !bound.Contains(j.Work.Id) &&
                j.Work.WorkReference != PersonalProviderQualification.WorkReference &&
                j.State is ScheduledState.Queued or ScheduledState.Deferred && j.EligibleAt <= now && MembershipAllows(j) && ProviderPolicyAllows(j))
            .OrderByDescending(j => j.Work.Priority).ThenBy(j => j.EnqueuedAt).ThenBy(j => j.Work.Id)
            .Take(limit).ToImmutableArray();
    }

    internal IEnumerable<ScheduledJob> EligibleEngineering()
    {
        var engineering = clarifications.Where(e => e.Inputs.EngineeringPolicyDigest is not null)
            .Select(e => e.JobId).ToHashSet();
        return jobs.Values.Where(j => engineering.Contains(j.Work.Id) && j.Governed &&
            !j.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) &&
            j.Work.WorkReference != PersonalProviderQualification.WorkReference &&
            j.State is ScheduledState.Queued or ScheduledState.Deferred && j.EligibleAt <= now && MembershipAllows(j) && ProviderPolicyAllows(j))
            .OrderByDescending(j => j.Work.Priority).ThenBy(j => j.EnqueuedAt).ThenBy(j => j.Work.Id);
    }

    public SchedulingResult Acquire(Guid id, string worker, Guid leaseToken, TimeSpan duration) =>
        Acquire(id, worker, leaseToken, duration, null);

    internal SchedulingResult Acquire(Guid id, string worker, Guid leaseToken, TimeSpan duration,
        EngineeringIntentExecution? engineeringIntent, PersonalProviderQualification? qualification = null,
        Func<bool>? hasCurrentQualificationAuthority = null)
    {
        Identifier(worker); Nonempty(leaseToken); LeaseDuration(duration);
        if (!jobs.TryGetValue(id, out var job)) return new(SchedulingStatus.NotFound);
        var registered = RegisteredInputs(job);
        if (job.Work.WorkReference == PersonalProviderQualification.WorkReference || qualification is not null)
        {
            if (qualification is null || !qualification.Current(now) || now + duration > qualification.ExpiresAt ||
                hasCurrentQualificationAuthority?.Invoke() != true || !qualification.Matches(job.Work, registered) ||
                FindMembership(qualification.Workspace, qualification.Owner) is not
                    { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active })
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        }
        var verificationOnly = IsIndependentBuildVerification(job, registered);
        if (engineeringIntent != registered?.EngineeringIntent || !MembershipAllows(job, admittedSource: verificationOnly) ||
            !verificationOnly && !ProviderPolicyAllows(job))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (registered?.BuildAttempt?.Recovery is not null && !BuildRecoveryCurrent(job))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (job.Lease is { } previous && previous.WorkerId == worker && previous.Token == leaseToken)
            return new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, job);
        if (jobs.Values.Any(j => j.Lease?.Token == leaseToken)) return new(SchedulingStatus.Conflict);
        if (job.State is not (ScheduledState.Queued or ScheduledState.Deferred) || job.EligibleAt is null || job.EligibleAt > now)
            return new(SchedulingStatus.Denied, SchedulingReason.NotEligible, job);
        if (job.Claims >= job.Work.MaximumClaims)
            return Save(job with { State = ScheduledState.Rejected, Reason = SchedulingReason.AttemptLimit,
                Version = job.Version + 1 }, SchedulingStatus.Denied);

        if (verificationOnly && (clarifications.LastOrDefault(entry => entry.JobId == id) is not { } checkpoint ||
            !(GeneratedStageSettled(job, checkpoint, "author") && GeneratedStageSettled(job, checkpoint, "review") ||
              Enumerable.Range(1, BuildStageRole.MaximumRevisionRounds).Any(round =>
                  GeneratedStageSettled(job, checkpoint, BuildStageRole.AuthorRevision(round)) &&
                  GeneratedStageSettled(job, checkpoint, BuildStageRole.ReviewRevision(round))))))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied, job);

        if (!verificationOnly && RateReconsideration(job.Work.ProviderId, registered?.Capacity) is { } retryAt)
            return Save(job with { State = ScheduledState.Deferred, EligibleAt = retryAt,
                Reason = SchedulingReason.CapacityExhausted, Version = job.Version + 1 }, SchedulingStatus.Deferred)
                with { RefusalScope = CapacityScope.Provider };
        var isolated = QuarantinedLeasesFor(job, registered, qualification);
        if (!verificationOnly && !EngineeringCapacityAvailable(job, isolated))
            return Save(job with { State = ScheduledState.Deferred, EligibleAt = null,
                Reason = SchedulingReason.CapacityExhausted, Version = job.Version + 1 }, SchedulingStatus.Deferred);

        var workspace = RegisteredWorkspace(registered);
        var scoped = ApplicableAccounts(job, registered);
        // Every configured series requires an explicit current period.
        if (MissingPeriod(scoped))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job);
        var relevant = scoped.Where(a => Active(a.Definition)).ToArray();
        var quantities = job.Work.Resources.ToDictionary(q => q.Resource, q => q.Amount);
        var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
        var output = new ResourceKey(ResourceKind.OutputTokens);
        if (qualification is not null &&
            (!relevant.Any(a => a.Definition.Resource == output && a.Definition.Scope == CapacityScope.Global) ||
             !relevant.Any(a => a.Definition.Resource == output && a.Definition.Scope == CapacityScope.Provider)))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job) { RefusedResource = output };
        if (!verificationOnly)
        {
            quantities[concurrency] = 1;
            if (!relevant.Any(a => a.Definition.Resource == concurrency && a.Definition.Scope == CapacityScope.Global) ||
                !relevant.Any(a => a.Definition.Resource == concurrency && a.Definition.Scope == CapacityScope.Provider))
                return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job) { RefusedResource = concurrency };
        }
        else if (!relevant.Any(a => a.Definition.Resource.Kind == ResourceKind.LocalComputeSlots && a.Definition.Scope == CapacityScope.Global))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job)
            { RefusedResource = new(ResourceKind.LocalComputeSlots) };
        foreach (var demand in quantities)
            if (!relevant.Any(a => a.Definition.Resource == demand.Key))
                return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job) { RefusedResource = demand.Key };
        foreach (var account in relevant)
        {
            // Every applicable configured limit is mandatory, including incompatible currencies/windows.
            if (!quantities.TryGetValue(account.Definition.Resource, out var amount))
                return new(SchedulingStatus.Denied, SchedulingReason.MissingEstimate, job)
                    { RefusedResource = account.Definition.Resource, RefusalScope = account.Definition.Scope };
            if (amount > ImportedFundingAvailable(account, job.Work) +
                QuarantinedOccupancy(account, isolated) + PersonalOutputIncrement(account, job.Work, workspace,
                    registered?.Authority.Requester, isolated.Count > 0, quantities.GetValueOrDefault(output)))
            {
                DateTimeOffset? reset = account.Definition.EndsAt;
                return Save(job with { State = ScheduledState.Deferred, EligibleAt = reset,
                    Reason = SchedulingReason.CapacityExhausted, Version = job.Version + 1 }, SchedulingStatus.Deferred)
                    with { RefusedResource = account.Definition.Resource, RefusalScope = account.Definition.Scope };
            }
        }
        if (job.Work.Funding is ExecutionFunding.MeteredMonetary or ExecutionFunding.PrepaidMonetaryCredit)
        {
            var kind = job.Work.Funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend : ResourceKind.PrepaidDebit;
            foreach (var currency in quantities.Keys.Where(k => k.Kind == kind))
            {
                var matching = relevant.Where(a => a.Definition.Resource == currency).ToArray();
                if (!matching.Any(a => a.Definition.Scope == CapacityScope.Global) ||
                    !matching.Any(a => a.Definition.Scope == CapacityScope.Provider) ||
                    registered?.RequireWorkspaceFundingAllowance == true && !matching.Any(a => a.Definition.WorkspaceFundingOwner.HasValue))
                    return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job) { RefusedResource = currency };
            }
        }
        var credit = CreditFor(job);
        if (!verificationOnly && credit.Required)
        {
            if (credit.Account is not { } member)
                return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity, job) { RefusedResource = MemberAllowanceUsd };
            if (!CurrentQuote(job, credit.Quote))
                return new(SchedulingStatus.Denied, SchedulingReason.MissingEstimate, job) { RefusedResource = MemberAllowanceUsd };
            var amount = credit.Quote!.MaximumUsd;
            if (amount > ImportedMemberFundingAvailable(member, credit.History, job.Work))
                return Save(job with { State = ScheduledState.Deferred, EligibleAt = null,
                    Reason = SchedulingReason.CapacityExhausted, Version = job.Version + 1 }, SchedulingStatus.Deferred) with { RefusedResource = MemberAllowanceUsd };
            relevant = [.. relevant, member];
            quantities.Add(MemberAllowanceUsd, amount);
        }
        var epoch = (long)job.Claims + 1;
        var expires = now.Add(duration);
        foreach (var account in relevant)
        {
            var amount = quantities[account.Definition.Resource];
            accounts[account.Definition.Id] = account with { Reserved = checked(account.Reserved + amount) };
            reservations.Add((id, epoch, account.Definition.Id), new(id, epoch, account.Definition.Id, amount, amount, null));
        }
        return Save(job with { State = ScheduledState.Leased, Lease = new(id, worker, leaseToken, epoch),
            LeaseExpiresAt = expires, Claims = job.Claims + 1, Version = job.Version + 1,
            Reason = SchedulingReason.None }, SchedulingStatus.Applied);
    }

    public SchedulingResult Renew(LeaseIdentity lease, TimeSpan duration)
    {
        LeaseDuration(duration);
        if (CheckLease(lease, out var job) is { } failure) return failure;
        if (job!.State is not (ScheduledState.Leased or ScheduledState.Dispatching))
            return new(SchedulingStatus.Conflict, SchedulingReason.StaleLease, job);
        return Save(job with { LeaseExpiresAt = now.Add(duration), Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    public SchedulingResult Dispatch(LeaseIdentity lease, Guid dispatchId) => Dispatch(lease, dispatchId, false);

    private SchedulingResult Dispatch(LeaseIdentity lease, Guid dispatchId, bool governed)
    {
        Nonempty(dispatchId);
        if (!jobs.TryGetValue(lease.JobId, out var existing)) return new(SchedulingStatus.NotFound);
        if (existing.Governed != governed) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied, existing);
        if (existing.Lease == lease && existing.DispatchId == dispatchId)
            return new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, existing);
        if (CheckLease(lease, out var job) is { } failure) return failure;
        if (job!.State != ScheduledState.Leased || job.DispatchId is not null ||
            jobs.Values.Any(j => j.DispatchId == dispatchId))
            return new(SchedulingStatus.Conflict, SchedulingReason.UncertainDispatch, job);
        var scoped = ApplicableAccounts(job, RegisteredInputs(job));
        if (MissingPeriod(scoped) || scoped.Any(account => Active(account.Definition) !=
            reservations.ContainsKey((lease.JobId, lease.Epoch, account.Definition.Id))))
        {
            // Current limits must be covered by this epoch before a first effect is authorized.
            ReleaseBeforeDispatch(job);
            return Save(job with { State = ScheduledState.Deferred, EligibleAt = now, Lease = null, LeaseExpiresAt = null,
                Reason = SchedulingReason.MissingCapacity, Version = job.Version + 1 }, SchedulingStatus.Deferred);
        }
        if (!CreditAllowsDispatch(job)) return Defer(lease, null) with { Status = SchedulingStatus.Deferred, Reason = SchedulingReason.MissingEstimate };
        return Save(job with { State = ScheduledState.Dispatching, DispatchId = dispatchId,
            Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    public SchedulingResult Defer(LeaseIdentity lease, DateTimeOffset? until)
    {
        if (until is { } instant) { Instant(instant); if (instant <= now) throw new ArgumentException("Deferral must be in the future."); }
        if (CheckLease(lease, out var job) is { } failure) return failure;
        if (job!.State != ScheduledState.Leased) return new(SchedulingStatus.Conflict, SchedulingReason.UncertainDispatch, job);
        ReleaseBeforeDispatch(job);
        return Save(job with { State = ScheduledState.Deferred, EligibleAt = until, Lease = null, LeaseExpiresAt = null,
            Reason = SchedulingReason.PolicyDeferred, Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    public SchedulingResult Wake(Guid id, DateTimeOffset eligibleAt)
    {
        eligibleAt = Instant(eligibleAt);
        if (!jobs.TryGetValue(id, out var job)) return new(SchedulingStatus.NotFound);
        if (job.State != ScheduledState.Deferred) return new(SchedulingStatus.Conflict, Job: job);
        return Save(job with { EligibleAt = eligibleAt, Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    public SchedulingResult Cancel(Guid id) => Cancel(id, recordClarification: true);

    private SchedulingResult Cancel(Guid id, bool recordClarification)
    {
        if (!jobs.TryGetValue(id, out var job)) return new(SchedulingStatus.NotFound);
        if (job.State == ScheduledState.Cancelled) return new(SchedulingStatus.AlreadyApplied, Job: job);
        if (job.State is ScheduledState.Completed or ScheduledState.Rejected) return new(SchedulingStatus.Conflict, Job: job);
        if (job.DispatchId is not null)
        {
            RecordUncertainBuildReservations(job);
            return Save(job with { State = ScheduledState.ReconciliationRequired, Reason = SchedulingReason.UncertainDispatch,
                Version = job.Version + 1 }, SchedulingStatus.Applied);
        }
        ReleaseBeforeDispatch(job);
        if (recordClarification && CurrentQuestion(id) is { } question)
            Record(job with { Version = job.Version + 1 }, ClarificationEventKind.Cancelled, null, question.Inputs, []);
        return Save(job with { State = ScheduledState.Cancelled, TerminalConfirmed = true, Lease = null,
            LeaseExpiresAt = null, Reason = SchedulingReason.Cancelled, Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    public SchedulingResult Settle(LeaseIdentity lease, SettlementEvidence evidence)
    {
        Validate(evidence);
        ArgumentNullException.ThrowIfNull(lease);
        if (lease.JobId != evidence.JobId || IsBuildNotSentReference(evidence.EvidenceReference)) return new(SchedulingStatus.Conflict);
        var failure = CheckLease(lease, out var job);
        if (failure is { Reason: not SchedulingReason.LeaseExpired })
            return failure with { Job = null };
        // A matching worker can recover an acknowledged settlement after expiry.
        // Only a current lease may submit new financial evidence through this path.
        if (Replay(evidence) is { } replay) return replay;
        if (failure is not null) return failure;
        if (job!.State != ScheduledState.Dispatching) return new(SchedulingStatus.Conflict, Job: job);
        return ApplySettlement(job, evidence);
    }

    public SchedulingResult Reconcile(SettlementEvidence evidence) => Reconcile(evidence, senderAttestedNotSent: false);

    private SchedulingResult Reconcile(SettlementEvidence evidence, bool senderAttestedNotSent)
    {
        Validate(evidence);
        if (IsBuildNotSentReference(evidence.EvidenceReference) != senderAttestedNotSent)
            return new(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
        if (Replay(evidence) is { } replay) return replay;
        if (!jobs.TryGetValue(evidence.JobId, out var job)) return new(SchedulingStatus.NotFound);
        // This zero-use local verification has a conclusive failure record. Financial
        // reconciliation must never convert it to successful candidate completion.
        if (job.State == ScheduledState.Completed && job.Reason == SchedulingReason.WorkUnavailable &&
            settlements.Values.Any(s => s.Evidence.JobId == evidence.JobId &&
                s.Evidence.EvidenceReference.StartsWith("v02-verification-failed:", StringComparison.Ordinal)))
            return new(SchedulingStatus.Conflict, SchedulingReason.WorkUnavailable, job);
        if (job.DispatchId is null || job.State is not (ScheduledState.ReconciliationRequired or ScheduledState.Dispatching or ScheduledState.Completed))
            return new(SchedulingStatus.Conflict, Job: job);
        return ApplySettlement(job, evidence);
    }

    public int Recover()
    {
        var recovered = 0;
        foreach (var job in jobs.Values.ToArray())
        {
            if (job.State is not (ScheduledState.Leased or ScheduledState.Dispatching) || job.LeaseExpiresAt > now) continue;
            if (job.DispatchId is not null)
            {
                RecordUncertainBuildReservations(job);
                Save(job with { State = ScheduledState.ReconciliationRequired, Reason = SchedulingReason.UncertainDispatch,
                    Version = job.Version + 1 }, SchedulingStatus.Applied);
            }
            else
            {
                ReleaseBeforeDispatch(job);
                Save(job with { State = job.Claims < job.Work.MaximumClaims ? ScheduledState.Queued : ScheduledState.Rejected,
                    EligibleAt = now, Lease = null, LeaseExpiresAt = null, Version = job.Version + 1,
                    Reason = job.Claims < job.Work.MaximumClaims ? SchedulingReason.LeaseExpired : SchedulingReason.AttemptLimit }, SchedulingStatus.Applied);
            }
            recovered++;
        }
        return recovered;
    }

    private SchedulingResult ApplySettlement(ScheduledJob job, SettlementEvidence evidence)
    {
        var active = reservations.Values.Where(r => r.JobId == job.Work.Id && r.Epoch == job.Lease!.Epoch).ToArray();
        var observations = evidence.Observations.ToDictionary(x => x.Resource, x => x.Amount);
        var resources = active.Select(r => accounts[r.AccountId].Definition.Resource).ToHashSet();
        if (observations.Keys.Any(k => !resources.Contains(k) || Occupancy(k.Kind)))
            return new(SchedulingStatus.Conflict, SchedulingReason.InvalidInput, job);
        if (resources.Contains(MemberAllowanceUsd) && ProviderCostKind(job.Work.Funding) is { } cost)
        {
            if (observations.ContainsKey(MemberAllowanceUsd))
                return new(SchedulingStatus.Conflict, SchedulingReason.InvalidInput, job);
            var actual = observations.GetValueOrDefault(new ResourceKey(cost, "USD"));
            // Round up only for the allowance ledger. Provider cost retains exact observed evidence.
            if (actual is { } amount && amount <= 1_000_000_000_000m)
                observations[MemberAllowanceUsd] = decimal.Ceiling(amount * 1_000_000m) / 1_000_000m;
        }
        if (resources.Contains(MemberAllowanceUsd) && ProviderCostKind(job.Work.Funding) is null &&
            observations.TryGetValue(MemberAllowanceUsd, out var debit) && debit is { } memberDebit &&
            memberDebit != 0 && memberDebit != CreditFor(job).Quote!.MaximumUsd)
            return new(SchedulingStatus.Conflict, SchedulingReason.InvalidInput, job);
        if (job.TerminalConfirmed && !evidence.TerminalConfirmed)
            return new(SchedulingStatus.Conflict, SchedulingReason.UncertainDispatch, job);
        // Validate the entire update before changing any capacity or reservation.
        foreach (var row in active)
        {
            var key = accounts[row.AccountId].Definition.Resource;
            if (row.Actual is { } known && observations.TryGetValue(key, out var supplied) && supplied is { } value && value != known)
                return new(SchedulingStatus.Conflict, SchedulingReason.Replay, job);
        }
        var terminal = job.TerminalConfirmed || evidence.TerminalConfirmed;
        var buildAttempt = HasBuildStageAttempt(job);
        var personalOutput = job.Governed && job.Work.Funding == ExecutionFunding.Subscription
            ? clarifications.LastOrDefault(entry => entry.JobId == job.Work.Id && entry.Kind == ClarificationEventKind.Dispatched)
                ?.ProviderDispatch : null;
        var overrun = false;
        foreach (var row in active)
        {
            var account = accounts[row.AccountId]; var key = account.Definition.Resource;
            var actual = row.Actual;
            var occupancy = Occupancy(key.Kind);
            if (occupancy) { if (terminal || buildAttempt) actual = 0; }
            else if (terminal && observations.TryGetValue(key, out var observed) && observed is not null) actual = observed;
            var revised = terminal && actual is not null
                ? row with { Held = 0, Actual = actual, SettlementBasis = buildAttempt && !occupancy ? BuildSettlementBasis.Reported : null }
                : buildAttempt ? UncertainBuildReservation(job, row, key.Kind) : row;
            var updated = UpdateReservation(account, row, revised);
            var limit = key == MemberAllowanceUsd
                ? CreditLimit(updated, CreditFor(job).History) : updated.EffectiveLimit;
            // Admission may supplement these exact global/provider output accounts without
            // rewriting their definitions. Apply the same current pinned authority to the
            // aggregate check while still flagging any per-dispatch reservation overrun.
            if (key.Kind == ResourceKind.OutputTokens &&
                personalOutput is { PersonalProviderManagedSubscription: true } dispatch &&
                dispatch.Dispatch == job.DispatchId && dispatch.LeaseEpoch == job.Lease!.Epoch)
                limit += PersonalOutputIncrement(updated, job.Work, dispatch.Workspace, dispatch.Principal, true, row.Reserved);
            overrun |= actual > row.Reserved || updated.EffectiveCommitted > limit;
        }
        settlements.Add(evidence.Id, new(evidence, now));
        var unresolved = !terminal || active.Any(row => reservations[(row.JobId, row.Epoch, row.AccountId)].Actual is null);
        var result = Save(job with { TerminalConfirmed = terminal,
            State = unresolved ? ScheduledState.ReconciliationRequired : ScheduledState.Completed,
            Reason = !terminal ? SchedulingReason.UncertainDispatch : unresolved ? SchedulingReason.UnknownConsumption :
                overrun ? SchedulingReason.ResourceOverrun : SchedulingReason.None, Version = job.Version + 1 }, SchedulingStatus.Applied);
        WakeCapacityWaiters();
        return result;
    }

    private bool HasBuildStageAttempt(ScheduledJob job) => job.Governed &&
        TryGeneratedStage(job.Work.WorkReference, out var run, out _, out var role) &&
        clarifications.LastOrDefault(entry => entry.JobId == job.Work.Id &&
            entry.Kind == ClarificationEventKind.Registered)?.Inputs.BuildAttempt is { } attempt &&
        attempt.MatchesReference(run, role, job.Work.WorkReference[(job.Work.WorkReference.LastIndexOf(':') + 1)..]);

    private static bool MayAssumeBuildCeiling(ScheduledJob job, ResourceKind kind) =>
        job.Work.Funding is ExecutionFunding.Subscription or ExecutionFunding.Local &&
        kind is ResourceKind.InputTokens or ResourceKind.OutputTokens or ResourceKind.TotalTokens;

    private static ResourceReservation UncertainBuildReservation(ScheduledJob job, ResourceReservation row, ResourceKind kind)
    {
        if (Occupancy(kind)) return row with { Held = 0, Actual = 0 };
        if (row.Actual is not null) return row;
        return MayAssumeBuildCeiling(job, kind)
            ? row with { Held = 0, SettlementBasis = BuildSettlementBasis.AssumedCeiling }
            : row with { SettlementBasis = BuildSettlementBasis.ReconciliationPending };
    }

    private CapacityAccount UpdateReservation(CapacityAccount account, ResourceReservation prior, ResourceReservation next)
    {
        var updated = account with
        {
            Reserved = account.Reserved - prior.Held + next.Held,
            Consumed = checked(account.Consumed + (next.Actual ?? 0) - (prior.Actual ?? 0)),
            AssumedCeilingExposure = checked(account.AssumedCeilingExposure - prior.AssumedCeilingExposure + next.AssumedCeilingExposure)
        };
        reservations[(prior.JobId, prior.Epoch, prior.AccountId)] = next;
        accounts[prior.AccountId] = updated;
        return updated;
    }

    private void RecordUncertainBuildReservations(ScheduledJob job)
    {
        if (job.Lease is not { } lease || !HasBuildStageAttempt(job)) return;
        foreach (var row in reservations.Values.Where(r => r.JobId == job.Work.Id && r.Epoch == lease.Epoch &&
                     r.Actual is null).ToArray())
        {
            var account = accounts[row.AccountId];
            UpdateReservation(account, row, UncertainBuildReservation(job, row, account.Definition.Resource.Kind));
        }
        WakeCapacityWaiters();
    }

    private void ReleaseBeforeDispatch(ScheduledJob job)
    {
        if (job.DispatchId is not null) throw new InvalidOperationException("A dispatch requires reconciliation.");
        foreach (var row in reservations.Values.Where(r => r.JobId == job.Work.Id && r.Actual is null).ToArray())
        {
            var account = accounts[row.AccountId];
            accounts[row.AccountId] = account with { Reserved = account.Reserved - row.Held };
            reservations[(row.JobId, row.Epoch, row.AccountId)] = row with { Held = 0, Actual = 0 };
        }
        WakeCapacityWaiters();
    }

    // Parents may be loaded for event attribution. Only the requested waiters may change.
    public void WakeAfterCapacityIncrease(IReadOnlySet<Guid> candidates, ExecutionFunding funding)
    {
        foreach (var id in candidates)
            if (jobs.TryGetValue(id, out var job) && job.Work.Funding == funding &&
                job.State == ScheduledState.Deferred && job.Reason == SchedulingReason.CapacityExhausted &&
                (job.EligibleAt == null || job.EligibleAt > now))
                jobs[id] = job with { EligibleAt = now, Version = checked(job.Version + 1) };
    }

    private void WakeCapacityWaiters(IEnumerable<ScheduledJob>? affected = null)
    {
        foreach (var job in (affected ?? jobs.Values).Where(j => j.State == ScheduledState.Deferred && j.Reason == SchedulingReason.CapacityExhausted).ToArray())
            jobs[job.Work.Id] = job with { EligibleAt = now, Version = job.Version + 1 };
    }

    private SchedulingResult? Replay(SettlementEvidence evidence)
    {
        if (!settlements.TryGetValue(evidence.Id, out var previous)) return null;
        return new(SameEvidence(previous.Evidence, evidence) ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Conflict,
            SchedulingReason.Replay, jobs.GetValueOrDefault(evidence.JobId));
    }

    private SchedulingResult? CheckLease(LeaseIdentity lease, out ScheduledJob? job)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!jobs.TryGetValue(lease.JobId, out job)) return new(SchedulingStatus.NotFound);
        if (job.Lease != lease) return new(SchedulingStatus.Conflict, SchedulingReason.StaleLease, job);
        if (job.LeaseExpiresAt <= now) return new(SchedulingStatus.Denied, SchedulingReason.LeaseExpired, job);
        return null;
    }

    private SchedulingResult Save(ScheduledJob job, SchedulingStatus status)
    {
        jobs[job.Work.Id] = job;
        return new(status, job.Reason, job);
    }

    private CapacityAccount[] ApplicableAccounts(ScheduledWork work, Guid? workspace) =>
        accounts.Values.Where(a => a.Definition.Resource != MemberAllowanceUsd &&
            MatchesScope(a.Definition, work, workspace) && ApplicableFunding(a.Definition.Resource.Kind, work.Funding)).ToArray();

    private CapacityAccount[] ApplicableAccounts(ScheduledJob job, ScheduledStepInputs? inputs)
    {
        var scoped = ApplicableAccounts(job.Work, RegisteredWorkspace(inputs));
        if (IsIndependentBuildVerification(job, inputs))
            return scoped.Where(account => account.Definition.Resource.Kind == ResourceKind.LocalComputeSlots).ToArray();
        return job.Governed && inputs is { Definition.Mode: WorkflowMode.Build,
                EngineeringIntent: { Intent: { Imported: true, Policy.SourceKind: "remote-git" } } intent,
                StageGraph: { QualifiedIntentGrant: not null } graph } &&
            intent.Intent.Run == job.Work.Id && intent.GrantRevision == graph.QualifiedIntentGrant &&
            graph.MatchesInferenceFreeVerifier(job.Work)
            ? scoped.Where(account => account.Definition.Resource.Kind != ResourceKind.OutputTokens).ToArray()
            : scoped;
    }

    private static bool IsIndependentBuildVerification(ScheduledJob job, ScheduledStepInputs? inputs) => job.Governed &&
        inputs is { Definition.Mode: WorkflowMode.Build, EngineeringIntent: { Intent.Policy.BuildPolicy: not null } intent,
            StageGraph: { QualifiedIntentGrant: not null } graph } && intent.Intent.Run == job.Work.Id &&
        intent.GrantRevision == graph.QualifiedIntentGrant && graph.MatchesInferenceFreeVerifier(job.Work);

    private bool MissingPeriod(CapacityAccount[] scoped) => scoped.GroupBy(a => (a.Definition.Scope,
        a.Definition.ScopeId, a.Definition.TaskProjectId, a.Definition.Resource)).Any(series => !series.Any(a => Active(a.Definition)));

    private bool Active(CapacityDefinition d) => (d.StartsAt is null || d.StartsAt <= now) && (d.EndsAt is null || now < d.EndsAt);
    private ScheduledStepInputs? RegisteredInputs(ScheduledJob job) => clarifications.LastOrDefault(
        e => e.JobId == job.Work.Id && IsBuildAuthorityCheckpoint(e))?.Inputs;

    private Guid? RegisteredWorkspace(ScheduledJob job) => RegisteredWorkspace(RegisteredInputs(job));

    private static Guid? RegisteredWorkspace(ScheduledStepInputs? inputs) =>
        inputs is { MembershipRevision: not null } && TryWorkspace(inputs.Authority.Scope.Workspace, out var workspace)
            ? workspace : null;

    private static bool MatchesScope(CapacityDefinition d, ScheduledWork w, Guid? workspace) => d.Scope switch
    {
        CapacityScope.Global or CapacityScope.Daily or CapacityScope.Monthly => true,
        CapacityScope.Provider => d.ScopeId == w.ProviderId,
        CapacityScope.Project when d.WorkspaceFundingOwner is { } owner => owner == workspace,
        CapacityScope.Project => d.ScopeId == w.ProjectId,
        CapacityScope.Task => d.ScopeId == w.TaskId && d.TaskProjectId == w.ProjectId,
        _ => false
    };
    private static bool Occupancy(ResourceKind kind) => kind is ResourceKind.ConcurrentExecutions or ResourceKind.LocalComputeSlots;
    private static bool Money(ResourceKind kind) => kind is ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit;
    private static bool ApplicableFunding(ResourceKind kind, ExecutionFunding funding) => kind switch
    {
        ResourceKind.MonetarySpend => funding == ExecutionFunding.MeteredMonetary,
        ResourceKind.PrepaidDebit => funding == ExecutionFunding.PrepaidMonetaryCredit,
        ResourceKind.UsageCredits or ResourceKind.SubscriptionPercent => funding == ExecutionFunding.Subscription,
        ResourceKind.LocalComputeSlots => funding == ExecutionFunding.Local,
        _ => true
    };
    private static bool SameWork(ScheduledWork a, ScheduledWork b) => a with { Resources = [] } == b with { Resources = [] }
        && a.Resources.SequenceEqual(b.Resources);
    private static bool SameEvidence(SettlementEvidence a, SettlementEvidence b) => a with { Observations = [] } == b with { Observations = [] }
        && a.Observations.SequenceEqual(b.Observations);

    private void ValidateSnapshot(ImmutableDictionary<Guid, ReservationTotals> outside)
    {
        if (clarifications.GroupBy(item => (item.JobId, item.Version)).Any(group => group.Count() != 1) ||
            clarifications.Any(item => !jobs.TryGetValue(item.JobId, out var job) || !job.Governed ||
                item.Id == Guid.Empty || item.Version < 1 || item.Version > job.Version ||
                !Enum.IsDefined(item.Kind) || !MatchesScope(job.Work, item.Inputs)))
            throw new InvalidOperationException("Invalid durable clarification history.");
        // Build transaction-local indexes once. Validation must still
        // inspect every reservation, account and job.
        var reservationsByAccount = reservations.Values.ToLookup(r => r.AccountId);
        var reservationsByJob = reservations.Values.ToLookup(r => r.JobId);

        if (outside.Any(pair => !accounts.ContainsKey(pair.Key) || pair.Value.Held < 0 || pair.Value.Actual < 0 ||
            pair.Value.AssumedCeiling < 0))
            throw new InvalidOperationException("Invalid out-of-scope reservation totals.");
        foreach (var account in accounts.Values)
        {
            var prior = outside.GetValueOrDefault(account.Definition.Id);
            Validate(account.Definition);
            if (account.ManagedCeiling is {} cap && (!GlobalFundingCeilings.Supported(account.Definition) && !FundingAllocationPool.Supports(account.Definition) ||
                cap < 0 || cap > account.Definition.Limit || decimal.Round(cap,6) != cap))
                throw new InvalidOperationException("Invalid durable financial ceiling.");
            var rows = reservationsByAccount[account.Definition.Id].ToArray();
            if (account.Reserved < 0 || account.Consumed < 0 || prior.Held + rows.Sum(r => r.Held) != account.Reserved ||
                account.Definition.InitialConsumed + prior.Actual + rows.Sum(r => r.Actual ?? 0) != account.Consumed ||
                prior.AssumedCeiling + rows.Sum(r => r.AssumedCeilingExposure) != account.AssumedCeilingExposure)
                throw new InvalidOperationException("Inconsistent durable resource accounting.");
        }
        foreach (var job in jobs.Values)
        {
            Validate(job.Work);
            Instant(job.EnqueuedAt);
            if (job.EligibleAt is { } eligible) Instant(eligible);
            if (job.LeaseExpiresAt is { } expires) Instant(expires);
            if (job.Lease is { } owner) Identifier(owner.WorkerId);
            if (job.State == ScheduledState.AwaitingClarification &&
                (!job.Governed || job.EligibleAt is not null || CurrentQuestion(job.Work.Id) is not
                    { Kind: ClarificationEventKind.Opened or ClarificationEventKind.FollowUp or ClarificationEventKind.Assigned }))
                throw new InvalidOperationException("A paused job requires an open clarification.");
            if (!Enum.IsDefined(job.State) || !Enum.IsDefined(job.Reason) || job.Version < 1 || job.Claims < 0 ||
                job.Claims > job.Work.MaximumClaims || (job.Lease is { } lease &&
                    (lease.JobId != job.Work.Id || lease.Epoch != job.Claims || lease.Token == Guid.Empty || job.LeaseExpiresAt is null)) ||
                (job.State is ScheduledState.Leased or ScheduledState.Dispatching or ScheduledState.ReconciliationRequired && job.Lease is null) ||
                (job.DispatchId is not null && (job.Lease is null || job.DispatchId == Guid.Empty)) ||
                ((job.Lease is null) != (job.LeaseExpiresAt is null)) ||
                (job.State is ScheduledState.Dispatching or ScheduledState.ReconciliationRequired or ScheduledState.Completed && job.DispatchId is null) ||
                (job.State is ScheduledState.Queued or ScheduledState.Deferred or ScheduledState.Cancelled or ScheduledState.Rejected or ScheduledState.AwaitingClarification && job.Lease is not null) ||
                (job.State == ScheduledState.Completed && !job.TerminalConfirmed))
                throw new InvalidOperationException("Invalid durable scheduling state.");
            var rows = reservationsByJob[job.Work.Id].ToArray();
            if (rows.Any(r => (r.Epoch < job.Claims || job.State is ScheduledState.Cancelled or ScheduledState.Deferred or ScheduledState.Queued or ScheduledState.Rejected or ScheduledState.AwaitingClarification)
                    && (r.Held != 0 || r.Actual != 0)) ||
                (job.State == ScheduledState.Completed && rows.Any(r => r.Held != 0 || r.Actual is null)) ||
                (job.State is ScheduledState.Leased or ScheduledState.Dispatching && rows.Any(r => r.Epoch == job.Claims &&
                    (r.Actual is not null || r.Held != r.Reserved))))
                throw new InvalidOperationException("Reservation state disagrees with its durable job.");
        }
        foreach (var row in reservations.Values)
            if (!accounts.ContainsKey(row.AccountId) || !jobs.ContainsKey(row.JobId) || row.Epoch < 1 ||
                row.Epoch > jobs[row.JobId].Claims || row.Reserved < 0 || row.Held < 0 || row.Held > row.Reserved || row.Actual < 0)
                throw new InvalidOperationException("Invalid durable reservation.");
            else if (row.SettlementBasis is { } basis && !(basis switch
            {
                BuildSettlementBasis.Reported => row is { Held: 0, Actual: not null },
                BuildSettlementBasis.AssumedCeiling => row is { Held: 0, Actual: null } &&
                    MayAssumeBuildCeiling(jobs[row.JobId], accounts[row.AccountId].Definition.Resource.Kind),
                BuildSettlementBasis.ReconciliationPending => row.Actual is null && row.Held == row.Reserved,
                _ => false
            })) throw new InvalidOperationException("Invalid durable settlement basis.");
        foreach (var settlement in settlements.Values)
        {
            Validate(settlement.Evidence); Instant(settlement.RecordedAt);
            if (!jobs.TryGetValue(settlement.Evidence.JobId, out var job) || job.DispatchId is null)
                throw new InvalidOperationException("Settlement evidence has no dispatched job.");
        }
    }

    private static void Validate(CapacityDefinition d)
    {
        ArgumentNullException.ThrowIfNull(d); Nonempty(d.Id); Validate(d.Resource); Quantity(d.Limit); Quantity(d.InitialConsumed);
        if (!Money(d.Resource.Kind) && d.Resource.Kind is not (ResourceKind.UsageCredits or ResourceKind.MemberAllowanceUsd) &&
            (decimal.Truncate(d.Limit) != d.Limit || decimal.Truncate(d.InitialConsumed) != d.InitialConsumed))
            throw new ArgumentException("Resource capacity must be integral.");
        if (!Enum.IsDefined(d.Scope)) throw new ArgumentException("Invalid capacity scope.");
        if (d.WorkspaceFundingOwner is not null)
        {
            if (!Money(d.Resource.Kind) || d.StartsAt is not null || d.EndsAt is not null || d.InitialConsumed > d.Limit)
                throw new ArgumentException("Invalid workspace funding allowance.");
        }
        else if (d.Scope is CapacityScope.Provider or CapacityScope.Project or CapacityScope.Task) Identifier(d.ScopeId);
        else if (d.ScopeId is not null) throw new ArgumentException("Unexpected scope identifier.");
        if (d.TaskProjectId is not null) { Identifier(d.TaskProjectId); if (d.Scope != CapacityScope.Task) throw new ArgumentException("Unexpected project scope."); }
        if ((d.StartsAt is null) != (d.EndsAt is null) || d.StartsAt >= d.EndsAt) throw new ArgumentException("Invalid capacity window.");
        if (d.StartsAt is { } start) { Instant(start); Instant(d.EndsAt!.Value); }
        if (d.Scope is CapacityScope.Daily or CapacityScope.Monthly && d.StartsAt is null)
            throw new ArgumentException("Calendar capacity requires an explicit window.");
        if (d.Scope == CapacityScope.Daily && (d.StartsAt!.Value.TimeOfDay != TimeSpan.Zero || d.EndsAt != d.StartsAt.Value.AddDays(1)))
            throw new ArgumentException("Daily capacity requires a UTC day.");
        if (d.Scope == CapacityScope.Monthly && (d.StartsAt!.Value.Day != 1 || d.StartsAt.Value.TimeOfDay != TimeSpan.Zero || d.EndsAt != d.StartsAt.Value.AddMonths(1)))
            throw new ArgumentException("Monthly capacity requires a UTC calendar month.");
        if (d.Resource.Kind == ResourceKind.SubscriptionPercent && (d.Scope != CapacityScope.Provider || d.EndsAt is null || d.Limit > 100 || d.InitialConsumed > 100))
            throw new ArgumentException("Subscription capacity requires a provider window and percentages.");
        if (Occupancy(d.Resource.Kind) && d.InitialConsumed != 0) throw new ArgumentException("Occupancy is reserved, not consumed.");
    }

    private static void Validate(ScheduledWork w)
    {
        ArgumentNullException.ThrowIfNull(w); Nonempty(w.Id); Identifier(w.ProviderId); Identifier(w.TaskId);
        if (w.ProjectId is not null) Identifier(w.ProjectId);
        Identifier(w.WorkReference); Identifier(w.WorkVersion); Instant(w.EligibleAt);
        if (!Enum.IsDefined(w.Funding) || w.Funding == ExecutionFunding.Unknown || w.MaximumClaims is < 1 or > 100 || w.Priority is < 0 or > 1000 || w.Resources.IsDefault)
            throw new ArgumentException("Invalid work definition.");
        var keys = new HashSet<ResourceKey>();
        foreach (var item in w.Resources)
        {
            ArgumentNullException.ThrowIfNull(item); Validate(item.Resource); Quantity(item.Amount);
            if (item.Resource == MemberAllowanceUsd) throw new ArgumentException("Member allowance is server bound.");
            if (!keys.Add(item.Resource)) throw new ArgumentException("Duplicate resource estimate.");
            if (item.Resource.Kind == ResourceKind.ConcurrentExecutions && item.Amount != 1)
                throw new ArgumentException("One execution occupies one concurrency slot.");
            if ((item.Resource.Kind == ResourceKind.MonetarySpend && w.Funding != ExecutionFunding.MeteredMonetary) ||
                (item.Resource.Kind == ResourceKind.PrepaidDebit && w.Funding != ExecutionFunding.PrepaidMonetaryCredit) ||
                (item.Resource.Kind is ResourceKind.UsageCredits or ResourceKind.SubscriptionPercent && w.Funding != ExecutionFunding.Subscription) ||
                (item.Resource.Kind == ResourceKind.LocalComputeSlots && w.Funding != ExecutionFunding.Local))
                throw new ArgumentException("Resource estimate and funding disagree.");
            if (!Money(item.Resource.Kind) && item.Resource.Kind != ResourceKind.UsageCredits && decimal.Truncate(item.Amount) != item.Amount)
                throw new ArgumentException("Resource count must be integral.");
            if (item.Resource.Kind == ResourceKind.SubscriptionPercent && item.Amount > 100) throw new ArgumentException("Invalid quota estimate.");
        }
        if (w.Funding == ExecutionFunding.MeteredMonetary && !keys.Any(k => k.Kind == ResourceKind.MonetarySpend) ||
            w.Funding == ExecutionFunding.PrepaidMonetaryCredit && !keys.Any(k => k.Kind == ResourceKind.PrepaidDebit))
            throw new ArgumentException("Monetary work requires its own currency estimate.");
    }

    private static void Validate(SettlementEvidence e)
    {
        ArgumentNullException.ThrowIfNull(e); Nonempty(e.Id); Nonempty(e.JobId); Identifier(e.EvidenceReference);
        if (e.FormatVersion != FormatVersion || e.Observations.IsDefault) throw new ArgumentException("Unsupported settlement format.");
        var seen = new HashSet<ResourceKey>();
        foreach (var observation in e.Observations)
        {
            Validate(observation.Resource);
            if (!seen.Add(observation.Resource)) throw new ArgumentException("Duplicate observation.");
            if (observation.Amount is { } amount)
            {
                Quantity(amount);
                if (observation.Resource == MemberAllowanceUsd && !IsAllowanceUsd(amount))
                    throw new ArgumentException("Invalid USD allowance observation.");
                if (observation.Resource != MemberAllowanceUsd && !Money(observation.Resource.Kind) && observation.Resource.Kind != ResourceKind.UsageCredits && decimal.Truncate(amount) != amount)
                    throw new ArgumentException("Resource observation must be integral.");
            }
        }
    }

    private static void Validate(ResourceKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Enum.IsDefined(key.Kind)) throw new ArgumentException("Unknown resource kind.");
        if (Money(key.Kind))
        {
            if (key.Currency is not { Length: 3 } currency || currency.Any(c => c is < 'A' or > 'Z'))
                throw new ArgumentException("Money requires an explicit uppercase currency.");
        }
        else if (key.Currency is not null) throw new ArgumentException("Nonmonetary resources have no currency.");
        if (key.Kind == ResourceKind.SubscriptionPercent) Identifier(key.QuotaWindow);
        else if (key.QuotaWindow is not null) throw new ArgumentException("Only subscription percentages have a quota window.");
    }

    private static void Quantity(decimal amount)
    {
        if (amount is < 0 or > MaximumQuantity) throw new ArgumentOutOfRangeException(nameof(amount));
    }
    private static void Nonempty(Guid id) { if (id == Guid.Empty) throw new ArgumentException("A nonempty identity is required."); }
    private static void Identifier(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 200 || value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/')))
            throw new ArgumentException("A bounded opaque identifier is required.");
    }
    private static void LeaseDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromSeconds(1) || duration > TimeSpan.FromSeconds(PersonalBuildTechnicalBounds.MaximumLeaseSeconds)) throw new ArgumentOutOfRangeException(nameof(duration));
    }
    private static DateTimeOffset Instant(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero || value == DateTimeOffset.MinValue || value == DateTimeOffset.MaxValue || value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw new ArgumentException("A finite UTC instant with microsecond precision is required.");
        return value;
    }
}
