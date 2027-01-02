using System.Data;
using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringRunIntentStore
{
    public Task<bool> EngineeringRunIntentsAvailableAsync(CancellationToken token) =>
        ReadAsync(async (db, ct) => await db.ScalarAsync("""
            SELECT has_table_privilege(intents, 'SELECT') AND has_table_privilege(intents, 'INSERT')
               AND NOT has_table_privilege(intents, 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(intents, 'UPDATE,REFERENCES')
            FROM (SELECT to_regclass('orchestration.engineering_run_intents') AS intents) AS schema
            """, ct) is true, token);

    public Task<EngineeringRunIntentResult> CreateEngineeringRunIntentAsync(Guid workspace, Guid principal,
        EngineeringRunIntentRequest request, Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resolvePolicy);
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || principal == Guid.Empty || request is not { Valid: true })
            return Task.FromResult(new EngineeringRunIntentResult(SchedulingStatus.Denied));

        var requestIdentity = FormattableString.Invariant(
            $"engineering-intent/v1/{workspace:N}/{principal:N}/{request.Operation:N}/{request.Project:N}/{request.Profile:N}/{request.ProfileRevision}/{(int)request.Mode}/{request.ImportedTask:N}/{request.ExpectedTaskRevision?.Length}:{request.ExpectedTaskRevision}/{request.Prompt?.Length}:{request.Prompt}");
        var digest = HashPersonal(request.Supersedes is { } predecessor
            ? $"engineering-successor/v1/{predecessor:N}/{requestIdentity}" : requestIdentity);
        return UseAsync<EngineeringRunIntentResult>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: true, ct) != BuildReasonCode.None)
                return new(SchedulingStatus.Deferred);
            var now = await DirectoryClockAsync(db, ct);
            var result = new EngineeringRunIntentResult(SchedulingStatus.Denied);
            if (currentAuthority() && await ReadEngineeringProjectAsync(db, workspace, principal, request.Project, ct) is not null)
            {
                var profile = await ReadLatestCodeProfileAsync(db, workspace, request.Project, request.Profile, ct);
                if (profile?.Revision == request.ProfileRevision && resolvePolicy(profile.Binding) is { } policy &&
                    policy.Binding == profile.Binding)
                    result = await ReserveRunIntentAsync(db, workspace, principal, request, policy, digest, now, ct);
            }

            await RecordRunIntentAsync(db, workspace, principal, request.Operation, result.Status, now, ct);
            if (result.Intent is { } intent &&
                (intent.Imported && !await AuthorizesSavedImportedIntentAsync(db, intent, ct) ||
                 !currentAuthority() || resolvePolicy(intent.Policy.Binding) != intent.Policy))
            {
                await transaction.RollbackAsync(ct);
                await using var denial = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                await RecordRunIntentAsync(new(connection, denial), workspace, principal, request.Operation,
                    SchedulingStatus.Denied, now, ct);
                committing();
                await denial.CommitAsync(ct);
                return new(SchedulingStatus.Denied);
            }
            committing();
            await transaction.CommitAsync(ct);
            return result;
        }, token);
    }

    private static async Task<EngineeringRunIntentResult> ReserveRunIntentAsync(Session db, Guid workspace, Guid principal,
        EngineeringRunIntentRequest request, EngineeringProfilePolicy policy, string digest, DateTimeOffset now, CancellationToken ct)
    {
        if (!policy.AllowsIntent(request.Mode, request.ImportedTask, request.ExpectedTaskRevision))
            return new(SchedulingStatus.Denied);
        if (request.ImportedTask is { } imported &&
            !await AuthorizesImportedIntentAsync(db, workspace, principal, imported, request.ExpectedTaskRevision!,
                policy.WorkSource, ct, allowContentRevision: policy.BuildPolicy is not null))
        {
            if (request.Mode == WorkflowMode.Build && policy.BuildPolicy is not null &&
                await ReadImportedBuildSourceRefusalAsync(db, workspace, imported, principal, policy.WorkSource,
                    request.ExpectedTaskRevision!, null, now, ct) is { } reason)
                return new(reason == BuildReasonCode.SourceChanged ? SchedulingStatus.Conflict : SchedulingStatus.Deferred)
                    { BuildReason = reason };
            return new(SchedulingStatus.Denied);
        }

        var saved = await ReadRunIntentAsync(db, workspace, principal, request.Operation, policy, ct);
        if (saved is not null)
            return saved.RequestDigest == digest && saved.Project == request.Project && saved.Profile == request.Profile &&
                saved.ProfileRevision == request.ProfileRevision && saved.Policy == policy
                ? new(SchedulingStatus.AlreadyApplied, saved) : new(SchedulingStatus.Conflict);

        // A later step never accepts a longer instruction, so the request is refused before a run exists.
        if (request is { Mode: WorkflowMode.Build, ImportedTask: { } issueTask } && policy.SourceKind == "remote-git" &&
            await ReadAuthoritySourceAsync(db, issueTask, ct) is { Tasks: [var requested] } &&
            Encoding.UTF8.GetByteCount(string.IsNullOrWhiteSpace(requested.Issue.Description)
                ? requested.Issue.Title : requested.Issue.Description) > MaximumImportedInstructionBytes)
            return new(SchedulingStatus.Conflict) { BuildReason = BuildReasonCode.InputLimitExceeded };

        if (request.Supersedes is { } predecessor &&
            (!await TaskExecutionSchemaAvailableAsync(db, ct) ||
             !await IsEligiblePredecessorIdentityAsync(db, workspace, request.Project, request.ImportedTask!.Value,
                 request.Profile, predecessor, ct)))
            return new(SchedulingStatus.Denied) { Reason = SchedulingReason.TaskExecutionConflict };

        var lifecyclePolicy = request.Mode == WorkflowMode.Build ? policy.BuildPolicy : null;
        if (lifecyclePolicy is not null && (!lifecyclePolicy.Validate().IsEmpty || !await BuildLifecycleSchemaAvailableAsync(db, ct)))
            return new(SchedulingStatus.Denied) { Reason = SchedulingReason.PolicyDenied };
        var contentRevision = request.ImportedTask is { } task && request.Mode == WorkflowMode.Build &&
            await BuildLifecycleSchemaAvailableAsync(db, ct) && await ReadAuthoritySourceAsync(db, task, ct) is { Tasks: [var importedTask] }
            ? importedTask.Issue.ContentRevision : null;
        var intent = new EngineeringRunIntent(workspace, principal, request.Operation, request.Project, request.Profile,
            request.ProfileRevision, request.ImportedTask ?? Guid.NewGuid(), request.ExpectedTaskRevision ?? digest,
            request.ImportedTask.HasValue, Guid.NewGuid(), request.Mode, policy, digest)
            { Supersedes = request.Supersedes, TaskContentRevision = contentRevision };
        if (await db.ScalarAsync("SELECT EXISTS(SELECT FROM orchestration.scheduled_jobs WHERE job_id=$1)", ct,
                Uuid(intent.Run)) is true)
            return new(SchedulingStatus.Conflict);
        var insert = """
            INSERT INTO orchestration.engineering_run_intents
                (workspace_id, principal_id, operation_id, project_id, profile_id, profile_revision, task_id,
                 task_revision, run_id, mode, repository_id, source_kind, source_policy, execution_policy,
                 request_digest, prompt, created_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17)
            """;
        if (intent.Supersedes.HasValue)
            insert = insert.Replace("prompt, created_at)", "prompt, created_at, supersedes_run)", StringComparison.Ordinal)
                .Replace("$16,$17)", "$16,$17,$18)", StringComparison.Ordinal);
        var parameters = new[] { Uuid(workspace), Uuid(principal), Uuid(request.Operation), Uuid(intent.Project), Uuid(intent.Profile),
            Big(intent.ProfileRevision), Uuid(intent.Task), Text(intent.TaskRevision), Uuid(intent.Run),
            Small((short)intent.Mode), Uuid(policy.Repository), Text(policy.SourceKind), Text(policy.SourcePolicy),
            Text(policy.ExecutionPolicy), Text(digest), Text(request.Prompt), Time(now) };
        if (intent.Supersedes.HasValue) parameters = [.. parameters, Uuid(intent.Supersedes)];
        if (intent.TaskContentRevision is { } content)
        {
            insert = insert.Replace("request_digest, prompt", "request_digest, task_content_revision, prompt", StringComparison.Ordinal)
                .Replace("$15,$16", FormattableString.Invariant($"$15,${parameters.Length + 1},$16"), StringComparison.Ordinal);
            parameters = [.. parameters, Text(content)];
        }
        await RequireOneAsync(db, insert, ct, parameters);
        if (lifecyclePolicy is not null) await RecordBuildAdmissionAsync(db, intent.Run, lifecyclePolicy, now, ct);
        return new(SchedulingStatus.Applied, intent);
    }

    private static async Task<bool> AuthorizesImportedIntentAsync(Session db, Guid workspace, Guid principal, Guid task,
        string expectedRevision, WorkSourceKey? source, CancellationToken ct, bool allowContentRevision = false)
    {
        if (source is null || await ReadAuthoritySourceAsync(db, task, ct) is not { } imported || imported.Registration.Key != source)
            return false;
        var authority = await ReadBacklogAuthorityAsync(db, workspace, task, principal, ct);
        return authority is not null && authority.MayAnswer(authority.Scope, principal) &&
            (authority.Scope.Revision == expectedRevision || allowContentRevision && imported.Tasks is [var item] &&
                item.Issue.ContentRevision == expectedRevision);
    }

    private static async Task<EngineeringRunIntent?> ReadRunIntentAsync(Session db, Guid workspace, Guid principal,
        Guid operation, EngineeringProfilePolicy policy, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT project_id, profile_id, profile_revision, task_id, task_revision, run_id, mode,
                   repository_id, source_kind, source_policy, execution_policy, request_digest, prompt IS NULL,
                   (to_jsonb(i)->>'supersedes_run')::uuid, to_jsonb(i)->>'task_content_revision'
            FROM orchestration.engineering_run_intents i
            WHERE workspace_id=$1 AND principal_id=$2 AND operation_id=$3
            """, Uuid(workspace), Uuid(principal), Uuid(operation));
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        return new(workspace, principal, operation, row.GetGuid(0), row.GetGuid(1), row.GetInt64(2), row.GetGuid(3),
            row.GetString(4), row.GetBoolean(12), row.GetGuid(5), (WorkflowMode)row.GetInt16(6), policy with
            {
                Repository = row.GetGuid(7), SourceKind = row.GetString(8), SourcePolicy = row.GetString(9),
                ExecutionPolicy = row.GetString(10)
            }, row.GetString(11)) { Supersedes = row.IsDBNull(13) ? null : row.GetGuid(13),
                TaskContentRevision = row.IsDBNull(14) ? null : row.GetString(14) };
    }

    private static async Task<bool> BuildLifecycleSchemaAvailableAsync(Session db, CancellationToken token) =>
        await db.ScalarAsync("SELECT to_regclass('orchestration.engineering_runs') IS NOT NULL", token) is true;

    private static Task RecordRunIntentAsync(Session db, Guid workspace, Guid principal, Guid operation,
        SchedulingStatus status, DateTimeOffset now, CancellationToken ct)
    {
        var outcome = status switch
        {
            SchedulingStatus.Applied => GovernanceOutcome.Changed,
            SchedulingStatus.AlreadyApplied => GovernanceOutcome.Replayed,
            SchedulingStatus.Conflict => GovernanceOutcome.Conflict,
            _ => GovernanceOutcome.Denied
        };
        // Record the operation and outcome without retaining the prompt or a guessable prompt hash in audit.
        var allowed = status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied;
        var attribution = new GovernanceAttribution(GovernanceRule.EngineeringAdmission, outcome, operation, principal)
            { Workspace = allowed ? workspace : null };
        return AppendOperationalEventsAsync(db, [SecurityEvent(allowed
            ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied, null, null, null, null, null, now)
            with { Governance = attribution }], ct);
    }
}
