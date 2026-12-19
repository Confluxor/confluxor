using Confluxor.Core.Context;
using Confluxor.Core.Observability;
using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

/// <summary>One consistent read of the records needed to fence an acknowledged team dispatch.</summary>
public interface IDispatchAuthorityReader
{
    Task<DispatchAuthorityEvidence?> ReadDispatchAuthorityAsync(LeaseIdentity lease, Guid dispatch,
        CancellationToken token);
}

/// <summary>
/// Orders the start of a provider operation against durable scheduler and authority mutations.
/// Execute the launch callback at most once, under current, locked authority. Return its pending operation
/// after releasing the lease. Return null for a refusal, without invoking the callback. Never replay it.
/// </summary>
public interface IDispatchHandoffStorage
{
    Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        Func<CancellationToken, Task<T>> begin, CancellationToken token);
}

public sealed record SubscriptionInputDispatchCheck(string Provider, SubscriptionInputLimits Baseline, int Words, int Bytes, Guid Deployment = default)
{
    /// <summary>When the sender requires a committed permit, recheck this binding under the launch lock.</summary>
    public ProviderDispatchBinding? CommittedDispatch { get; init; }

    public string? PromptSha256 { get; init; }
    public bool PersonalBuild { get; init; }

    public bool AllowsHandoff(SubscriptionInputLimits current, ExecutionContextReceipt? receipt)
    {
        if (receipt?.SubscriptionBudget is not { } sealedBudget)
            return AllowedBy(current);
        var sealedInput = sealedBudget.EffectiveInputLimits;
        return PersonalBuild && receipt.PromptSha256 == PromptSha256 && PromptSha256 is not null &&
            sealedInput is not null && sealedInput.Within(current) && AllowedBy(sealedInput);
    }

    public bool AllowedBy(SubscriptionInputLimits limits) => (PersonalBuild ? limits.ValidPersonalWire : limits.Valid) &&
        Words >= 0 && Words <= limits.MaximumWords && Bytes > 0 && Bytes <= limits.MaximumSerializedBytes;
}

public interface ISubscriptionInputDispatchHandoffStorage : IDispatchHandoffStorage
{
    Task<Task<T>?> BeginSubscriptionInputHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        SubscriptionInputDispatchCheck check, Func<CancellationToken, Task<T>> begin, CancellationToken token);
}

internal sealed class ProviderHandoffDeniedException : Exception;

internal sealed class ProviderHandoff(DurableScheduling scheduler, LeaseIdentity lease, Guid dispatch, Func<bool> current)
{
    internal async Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> begin, CancellationToken token,
        SubscriptionInputDispatchCheck? subscription = null)
    {
        token.ThrowIfCancellationRequested();
        var pending = await scheduler.BeginDispatchHandoffAsync(lease, dispatch, Begin, token, subscription).ConfigureAwait(false);
        return await (pending ?? throw new ProviderHandoffDeniedException()).ConfigureAwait(false);

        Task<T> Begin(CancellationToken launchToken)
        {
            var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<T> started;
            try
            {
                // The short launch deadline cancels a callback stalled in its synchronous prefix.
                // Once the adapter returns its pending operation, only the operation deadline applies.
                using var cutoff = launchToken.UnsafeRegister(
                    static state => _ = ((CancellationTokenSource)state!).CancelAsync(), operation);
                launchToken.ThrowIfCancellationRequested();
                if (!current()) throw new ProviderHandoffDeniedException();
                operation.Token.ThrowIfCancellationRequested();
                started = begin(operation.Token);
            }
            catch
            {
                operation.Dispose();
                throw;
            }
            return AwaitOperationAsync(started, operation);
        }

        static async Task<T> AwaitOperationAsync(Task<T> pending, CancellationTokenSource operation)
        {
            using (operation)
                return await pending.ConfigureAwait(false);
        }
    }
}

public sealed record DispatchAuthorityEvidence(ScheduledJob Job, ClarificationEvent Registered, ClarificationEvent Latest,
    ScheduledJob? Parent, ClarificationEvent? ParentCheckpoint, ImmutableArray<WorkspaceMembership> Members,
    WorkSourceState? TaskSource, bool WorkspaceUsesCredit, MemberCreditEvent? Enrollment, CapacityDefinition? Allowance, ResourceReservation? AllowanceHold)
{
    public WorkspaceProviderPolicy? ProviderPolicy { get; init; }

    // Only this referenced parent can affect a generated stage. Domain validation checks the entire reference.
    public static Guid? ReferencedParent(ScheduledWork work) =>
        work.WorkReference.Split(':') is ["v02-stage", var id, _, _, _] && Guid.TryParseExact(id, "N", out var parent)
            ? parent : null;
}

public sealed partial class DurableScheduling
{
    internal bool HasDurableDispatchJournal => storage is IDispatchGovernanceJournal;

    internal Task RecordInvocationEvaluationAsync(ScheduledJob job, Guid dispatch, ScheduledStepInputs? inputs,
        bool allowed, DateTimeOffset now, CancellationToken token, bool revokedDuringInvocation = false)
    {
        if (storage is not IDispatchGovernanceJournal journal) return Task.CompletedTask;
        var evaluation = DispatchDecision(job, inputs, "dispatch-input", dispatch, dispatch, allowed, now,
            revokedDuringInvocation ? (int)SchedulingReason.PolicyDenied : null);
        return journal.RecordDispatchEvaluationAsync(evaluation, token);
    }

    internal Task RecordDispatchPreparationRefusalAsync(ScheduledJob job, ScheduledStepInputs? inputs,
        CoordinationReason reason, DateTimeOffset now, CancellationToken token) =>
        storage is IScopedGovernanceJournal journal
            ? journal.AppendGovernanceAsync(DispatchDecision(job, inputs, "security-decision", Guid.NewGuid(),
                null, false, now, (int)reason), token)
            : Task.CompletedTask;

    private static OperationalEvent DispatchDecision(ScheduledJob job, ScheduledStepInputs? inputs, string kind,
        Guid request, Guid? dispatch, bool allowed, DateTimeOffset now, int? reason)
    {
        var scope = inputs?.Authority.Scope;
        Guid? workspace = Guid.TryParse(scope?.Workspace, out var owner) ? owner : null;
        Guid? task = Guid.TryParse(scope?.Task, out var workItem) ? workItem : null;
        var run = DispatchAuthorityEvidence.ReferencedParent(job.Work) ?? job.Work.Id;
        return new OperationalEvent(0, 1, kind, workspace, task, run, job.Work.Id,
            job.Lease?.Epoch, dispatch, null, null,
            dispatch is null ? (int)SecurityDecision.AuthorityDenied : null, null, now, default, null, null)
        {
            Governance = new(GovernanceRule.DispatchAuthority, allowed ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied,
                request, inputs?.Authority.Requester, PolicyDigest: inputs?.EngineeringPolicyDigest, After: reason)
        };
    }

    internal Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        Func<CancellationToken, Task<T>> begin, CancellationToken token, SubscriptionInputDispatchCheck? subscription = null) =>
        subscription is not null
            ? storage is ISubscriptionInputDispatchHandoffStorage subscriptionStorage
                ? subscriptionStorage.BeginSubscriptionInputHandoffAsync(lease, dispatch, subscription, begin, token)
                : Task.FromResult<Task<T>?>(null)
            : storage is IDispatchHandoffStorage scoped
            ? scoped.BeginDispatchHandoffAsync(lease, dispatch, begin, token)
            : Task.FromResult<Task<T>?>(null);

    public async Task<bool> MayInvokeTeamDispatchAsync(LeaseIdentity lease, Guid dispatch, TimeProvider clock,
        CancellationToken token = default, bool committedDispatch = false)
    {
        if (storage is IDispatchAuthorityReader reader)
        {
            var evidence = await reader.ReadDispatchAuthorityAsync(lease, dispatch, token).ConfigureAwait(false);
            return evidence is not null && SchedulingTransaction.MayInvokeTeamDispatch(evidence, lease, dispatch,
                clock.GetUtcNow(), committedDispatch);
        }
        // A store without scoped reads retains the original full integrity and authority checks.
        var snapshot = await storage.ReadAsync(token).ConfigureAwait(false);
        var utc = clock.GetUtcNow();
        var tx = new SchedulingTransaction(snapshot, utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond)));
        return snapshot.Jobs.SingleOrDefault(j => j.Work.Id == lease.JobId) is { Governed: true } job && job.Lease == lease &&
            snapshot.Clarifications.LastOrDefault(c => c.JobId == lease.JobId)?.Inputs.MembershipRevision is not null &&
            tx.MayInvokeDispatched(lease.JobId, dispatch);
    }
}

public sealed partial class SchedulingTransaction
{
    /// <summary>Checks the exact delegated dispatch against this transaction's authoritative snapshot and clock.</summary>
    public bool MayBeginProviderHandoff(LeaseIdentity lease, Guid dispatch) =>
        jobs.TryGetValue(lease.JobId, out var job) && job is { Governed: true } && job.Lease == lease &&
        clarifications.LastOrDefault(c => c.JobId == lease.JobId) is { Kind: ClarificationEventKind.Dispatched } checkpoint &&
        checkpoint.Inputs.MembershipRevision is not null && checkpoint.Inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered &&
        MayInvokeDispatched(lease.JobId, dispatch);

    public static bool MayBeginProviderHandoff(DispatchAuthorityEvidence evidence, LeaseIdentity lease, Guid dispatch,
        DateTimeOffset now) => MayInvokeTeamDispatch(evidence, lease, dispatch, now) &&
        evidence.Latest.Inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered;

    internal static bool MayInvokeTeamDispatch(DispatchAuthorityEvidence evidence, LeaseIdentity lease, Guid dispatch,
        DateTimeOffset now, bool committedDispatch = false)
    {
        var job = evidence.Job;
        if (job.State != ScheduledState.Dispatching || !job.Governed || job.Work.Id != lease.JobId ||
            lease.Token == Guid.Empty || lease.Epoch != job.Claims || job.Lease != lease ||
            dispatch == Guid.Empty || job.DispatchId != dispatch || job.LeaseExpiresAt is not { } until || until <= now)
            return false;
        Validate(job.Work);
        var registered = evidence.Registered;
        var latest = evidence.Latest;
        if (!ValidCheckpoint(job, latest) || !ValidCheckpoint(job, registered) || registered.Kind != ClarificationEventKind.Registered ||
            latest.Kind != ClarificationEventKind.Dispatched || registered.Version > latest.Version ||
            latest.Inputs.Authority.Requester != registered.Inputs.Authority.Requester ||
            latest.Inputs.Authority.Scope != registered.Inputs.Authority.Scope || latest.Inputs.MembershipRevision is null ||
            !MembershipAllows(new(job, latest, evidence.Parent, evidence.ParentCheckpoint, true,
                evidence.Members, evidence.TaskSource), now, committedDispatch))
            return false;

        var intent = registered.Inputs.EngineeringIntent;
        if (evidence.ParentCheckpoint is { } parent &&
            !GeneratedStageReceiptMatches(job.Work, parent.Inputs, latest.Inputs)) return false;
        if (evidence.ParentCheckpoint?.Inputs is { StageGraph: { QualifiedIntentGrant: not null } graph, EngineeringIntent: { } qualified } &&
            (!QualifiedStageDispatchMatches(job, dispatch, qualified, graph, latest.ProviderDispatch) ||
                latest.ProviderDispatch?.ReservationDigest is not { Length: 64 } seal || !seal.All(char.IsAsciiHexDigit)))
            return false;
        if (latest.Inputs.EngineeringIntent != intent || intent is not null && !intent.MatchesReceipt(latest.Inputs.ContextReceipt))
            return false;

        if (evidence.ProviderPolicy is { } policy && (!policy.Valid ||
            !TryWorkspace(registered.Inputs.Authority.Scope.Workspace, out var policyWorkspace) ||
            policyWorkspace != policy.Workspace || !policy.Allows(job.Work, latest.Inputs, prepared: true)))
            return false;

        if (!evidence.WorkspaceUsesCredit) return evidence.Enrollment is null && evidence.Allowance is null && evidence.AllowanceHold is null;
        var grant = evidence.Enrollment;
        var hold = evidence.AllowanceHold;
        var quote = registered.Inputs.UsageQuote;
        return grant?.Command.Change == MemberCreditChange.EnrolPilot &&
            TryWorkspace(registered.Inputs.Authority.Scope.Workspace, out var workspace) && grant.Workspace == workspace &&
            grant.Member == registered.Inputs.Authority.Requester && evidence.Allowance is { } account &&
            account.Id == grant.Command.Operation && MatchesEnrollment(account, grant) && hold is not null &&
            hold.JobId == lease.JobId && hold.Epoch == lease.Epoch && hold.AccountId == grant.Command.Operation &&
            CurrentQuote(job, quote, now) && hold.Reserved == quote!.MaximumUsd &&
            hold.Held == hold.Reserved && hold.Actual is null;

    }
}
