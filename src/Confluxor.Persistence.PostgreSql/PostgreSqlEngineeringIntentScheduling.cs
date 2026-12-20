using System.Data;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringIntentScheduling
{
    Task IEngineeringIntentScheduling.RecordEngineeringTaskConflictAsync(EngineeringRunIntent intent, CancellationToken token) =>
        AppendGovernanceAsync(IntentAdmissionDecision(intent, TaskExecutionConflict, default), token);

    async Task<SchedulingResult> IEngineeringIntentScheduling.RegisterEngineeringIntentAsync(
        SchedulingMutation.RegisterEngineeringIntent mutation, CancellationToken token)
    {
        var binding = mutation.Binding;
        var intent = binding.Intent;
        SchedulingResult? admission = null;
        var denied = new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        try
        {
            return await TransactAsync(mutation.ApplyVerified,
                mutation.RequiresWholeRunCapacity ? null : MutationDependencies.For(mutation), token, mutation,
                acknowledged: (result, now) => IntentAdmissionDecision(intent, result, now),
                checkBeforeCommit: async (db, result, ct) =>
                {
                    if (result.Job is not null && (!await IntentBindingIsCurrentAsync(db, intent, binding.Source, ct) ||
                        !mutation.AuthorityIsCurrent()))
                        throw new EngineeringIntentAuthorityWithdrawn();
                    if (result.Job is not null && result.Status is SchedulingStatus.Applied or SchedulingStatus.Deferred &&
                        intent is { Imported: true, Mode: WorkflowMode.Build })
                        await RecordTaskExecutionHeadAsync(db, intent, ct);
                },
                mayApply: async (db, ct) => mutation.AuthorityIsCurrent() &&
                    await IntentBindingIsCurrentAsync(db, intent, binding.Source, ct) &&
                    (admission = await ReadEngineeringAdmissionDecisionAsync(db, intent, ct)) is null,
                deny: () => admission ?? denied);
        }
        catch (EngineeringTaskExecutionConflict)
        {
            await ((IEngineeringIntentScheduling)this).RecordEngineeringTaskConflictAsync(intent, token);
            return TaskExecutionConflict;
        }
        catch (EngineeringIntentAuthorityWithdrawn)
        {
            await AppendGovernanceAsync(IntentAdmissionDecision(intent, denied, default), token);
            return denied;
        }
    }

    public Task<bool> IsEngineeringIntentCurrentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        CancellationToken token) => ReadCurrentIntentAsync(intent, source, admittedBuild: false, token);

    public Task<bool> IsAdmittedBuildCurrentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        CancellationToken token) => ReadCurrentIntentAsync(intent, source, admittedBuild: true, token);

    private Task<bool> ReadCurrentIntentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source, bool admittedBuild,
        CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            var current = (!admittedBuild || intent.Policy.BuildPolicy is { } policy &&
                    await ReadBuildStageClockAsync(db, intent, policy.Digest(), ct) is { Revoked: false }) &&
                await IntentBindingIsCurrentAsync(db, intent, source, ct, committedDispatch: admittedBuild);
            await transaction.RollbackAsync(ct);
            return current;
        }, token);

    private static async Task<bool> IntentBindingIsCurrentAsync(Session db, EngineeringRunIntent intent,
        EngineeringSourceBaseline source, CancellationToken token, bool committedDispatch = false)
    {
        if (intent.Imported && intent.Policy.WorkSource is null || !MatchesSource(intent, source) ||
            intent.AcceptedProjection is { } projection && projection.SourceDigest != source.Digest ||
            await db.ScalarAsync("SELECT to_regclass('orchestration.engineering_source_baselines') IS NOT NULL", token) is not true ||
            await ValidateEngineeringIntentProjectionAsync(db, intent.Principal, intent, token, committedDispatch) != SchedulingStatus.Applied)
            return false;
        return await ReadEngineeringSourceBaselineAsync(db, intent.Workspace, intent.Run, token) == source;
    }

    private static OperationalEvent IntentAdmissionDecision(EngineeringRunIntent intent, SchedulingResult result, DateTimeOffset now)
    {
        var allowed = result.Job is not null && result.Status is
            SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied or SchedulingStatus.Deferred;
        var outcome = allowed ? result.Status == SchedulingStatus.AlreadyApplied ? GovernanceOutcome.Replayed : GovernanceOutcome.Changed
            : result.Status == SchedulingStatus.Conflict ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied;
        return SecurityEvent(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied, null,
            null, null, null, result.Reason, now) with
        {
            Governance = new(GovernanceRule.EngineeringAdmission, outcome, intent.Operation, intent.Principal,
                After: (int)result.Status) { Workspace = allowed ? intent.Workspace : null }
        };
    }

    private sealed class EngineeringIntentAuthorityWithdrawn : Exception;
}
