using System.Data;
using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringRunSourceStore
{
    private Func<EngineeringRunIntent, EngineeringSourceBaseline, AcceptedTaskProjection?>? acceptedProjection;

    public void BindAcceptedTaskProjection(Func<EngineeringRunIntent, EngineeringSourceBaseline, AcceptedTaskProjection?> select)
    {
        ArgumentNullException.ThrowIfNull(select);
        if (Interlocked.CompareExchange(ref acceptedProjection, select, null) is not null)
            throw new InvalidOperationException("An accepted task projection selector is already bound.");
    }

    private static async Task<bool> AuthorizesSavedImportedIntentAsync(Session db, EngineeringRunIntent intent,
        CancellationToken ct) => intent.AcceptedProjection is null &&
        (intent.Policy.BuildPolicy is null || intent.TaskContentRevision is null)
        ? await AuthorizesImportedIntentAsync(db, intent.Workspace, intent.Principal, intent.Task, intent.TaskRevision,
            intent.Policy.WorkSource, ct)
        : await ReadBacklogWindowAsync(db, intent.Workspace, intent.Task, intent.Principal, ct, intent) is not null;

    private const int MaximumImportedInstructionBytes = 8192;

    public Task<bool> EngineeringSourceBaselinesAvailableAsync(CancellationToken token) =>
        ReadAsync(async (db, ct) => await db.ScalarAsync("""
            SELECT has_table_privilege(baselines, 'SELECT') AND has_table_privilege(baselines, 'INSERT')
               AND NOT has_table_privilege(baselines, 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(baselines, 'UPDATE,REFERENCES')
            FROM (SELECT to_regclass('orchestration.engineering_source_baselines') AS baselines) AS schema
            """, ct) is true, token);

    public Task<EngineeringSourceAcquisition?> ReadEngineeringSourceAcquisitionAsync(Guid workspace, Guid principal,
        Guid operation, Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resolvePolicy);
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || principal == Guid.Empty || operation == Guid.Empty)
            return Task.FromResult<EngineeringSourceAcquisition?>(null);

        return UseAsync<EngineeringSourceAcquisition?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = AuthoritySession(connection, transaction);
            if (await db.ScalarAsync("SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE", ct)
                is not short version || version != SchedulingTransaction.FormatVersion)
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: true, ct) != BuildReasonCode.None) return null;
            var acquisition = await ReadAuthorizedSourceAcquisitionAsync(db, workspace, principal, operation, resolvePolicy,
                currentAuthority, ct);
            return currentAuthority() ? acquisition : null;
        }, token);
    }

    public Task<EngineeringSourceBaseline?> SealEngineeringSourceAsync(EngineeringRunIntent intent,
        EngineeringSourceBaseline captured, Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resolvePolicy);
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (!MatchesSource(intent, captured))
            return Task.FromResult<EngineeringSourceBaseline?>(null);

        return UseAsync<EngineeringSourceBaseline?>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = AuthoritySession(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: true, ct) != BuildReasonCode.None) return null;
            var current = await ReadAuthorizedSourceAcquisitionAsync(db, intent.Workspace, intent.Principal, intent.Operation,
                resolvePolicy, currentAuthority, ct);
            if (current?.Intent != intent) return null;
            if (current.Baseline is { } previous) return currentAuthority() ? previous : null;
            var lifecycle = intent.Mode == WorkflowMode.Build ? intent.Policy.BuildPolicy : null;
            var now = await DirectoryClockAsync(db, ct);
            if (lifecycle is not null && (current.CaptureCloseBy is not { } closeBy || now >= closeBy)) return null;

            await RequireOneAsync(db, """
                INSERT INTO orchestration.engineering_source_baselines
                    (workspace_id,run_id,repository_id,source_policy,artifact_digest)
                VALUES ($1,$2,$3,$4,$5)
                """, ct, Uuid(captured.Workspace), Uuid(captured.Run), Uuid(captured.Repository),
                Text(captured.SourcePolicy), Text(captured.Digest));
            if (lifecycle is not null && !await RecordBuildSourceSealAsync(db, intent.Run, lifecycle, now, ct)) return null;
            await AppendOperationalEventsAsync(db, [SecurityEvent(SecurityDecision.AuthorityAllowed, null, null, null, null, null, now)
                with { Governance = new GovernanceAttribution(GovernanceRule.SourceAuthority, GovernanceOutcome.Changed,
                    intent.Operation, intent.Principal, captured.Digest, captured.SourcePolicy) { Workspace = intent.Workspace } }], ct);
            if (intent.Imported && !await AuthorizesSavedImportedIntentAsync(db, intent, ct) ||
                !currentAuthority() || resolvePolicy(intent.Project, intent.Policy.Binding) != intent.Policy)
                return null;
            committing();
            await transaction.CommitAsync(ct);
            return captured;
        }, token);
    }

    public Task<T?> WithEngineeringLocalDeliveryAuthorityAsync<T>(EngineeringRunIntent intent, EngineeringSourceBaseline baseline,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolve, Func<bool> current,
        Func<CancellationToken, Task<T>> effect, CancellationToken token) where T : class =>
        UseAsync<T?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = AuthoritySession(connection, transaction);
            if (await db.ScalarAsync("SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE", ct)
                is not short version || version != SchedulingTransaction.FormatVersion)
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            var acquisition = await ReadAuthorizedSourceAcquisitionAsync(db, intent.Workspace, intent.Principal,
                intent.Operation, resolve, current, ct);
            if (acquisition?.Intent != intent || acquisition.Baseline != baseline ||
                !await HasCompletedLocalBuildAsync(db, intent, baseline, ct) || !current() ||
                resolve(intent.Project, intent.Policy.Binding) != intent.Policy) return null;
            return await effect(ct);
        }, token);

    private static async Task<bool> HasCompletedLocalBuildAsync(Session db, EngineeringRunIntent intent,
        EngineeringSourceBaseline baseline, CancellationToken token, bool requireRemoteVerification = false,
        WorkspaceProjection.ImportedBuildReview? importedReview = null)
    {
        var result = await ReadEngineeringRunAsync(db, intent.Run, token);
        return result is { HasConflictingReceipt: false, Job: { State: ScheduledState.Completed, TerminalConfirmed: true } } &&
            (result.AcceptedIntegratedCandidate is not null || result.HasExactReceipt &&
                (!requireRemoteVerification || result.Job.DispatchId is { } dispatch &&
                    await ReadRemoteDraftReferenceAsync(db, intent.Run, dispatch, token) is not null)) &&
            result.Current?.Inputs.EngineeringIntent is { } binding && binding.Intent == intent && binding.Source == baseline &&
            await ReadEngineeringSourceBaselineAsync(db, intent.Workspace, intent.Run, token) == baseline &&
            (importedReview is null || await HasAcceptedImportedReviewAsync(db, result, binding,
                importedReview.Reference, importedReview.Candidate, token));
    }

    public Task<string?> ReadEngineeringIntentPromptAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        CancellationToken token) =>
        UseAsync<string?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = AuthoritySession(connection, transaction);
            if (!await IntentBindingIsCurrentAsync(db, intent, source, ct)) return null;
            if (intent.Imported)
            {
                // Use the same snapshot that established the exact revision and current assignment above.
                if (intent is not { Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } ||
                    await ReadAuthoritySourceAsync(db, intent.Task, ct) is not { Tasks: [var task] } workSource ||
                    workSource.Registration.Key != intent.Policy.WorkSource) return null;
                var description = task.Issue.Description;
                // Preserve structured Build directives exactly, including the original whitespace.
                var instruction = string.IsNullOrWhiteSpace(description) ? task.Issue.Title : description;
                return !string.IsNullOrWhiteSpace(instruction) && !instruction.Contains('\0') &&
                    Encoding.UTF8.GetByteCount(instruction) <= MaximumImportedInstructionBytes ? instruction : null;
            }
            return await db.ScalarAsync("""
                SELECT prompt FROM orchestration.engineering_run_intents
                WHERE workspace_id=$1 AND principal_id=$2 AND operation_id=$3 AND run_id=$4
                """, ct, Uuid(intent.Workspace), Uuid(intent.Principal), Uuid(intent.Operation), Uuid(intent.Run)) as string;
        }, token);

    private static async Task<SchedulingStatus> ValidateEngineeringIntentProjectionAsync(Session db, Guid actor,
        EngineeringRunIntent intent, CancellationToken ct, bool committedDispatch = false)
    {
        if (intent.Principal != actor || !intent.MatchesProfileTask() ||
            await ReadEngineeringProjectAsync(db, intent.Workspace, actor, intent.Project, ct) is null)
            return SchedulingStatus.Denied;
        var profile = await ReadLatestCodeProfileAsync(db, intent.Workspace, intent.Project, intent.Profile, ct);
        if (profile?.Revision != intent.ProfileRevision || profile.Binding != intent.Policy.Binding ||
            intent.Imported && !(committedDispatch && intent is { Policy.BuildPolicy: not null, TaskContentRevision: not null }
                ? await ReadAdmittedBuildSourceAuthorityAsync(db, intent, ct)
                : await AuthorizesSavedImportedIntentAsync(db, intent, ct)))
            return SchedulingStatus.Denied;
        var saved = await ReadRunIntentAsync(db, intent.Workspace, actor, intent.Operation, intent.Policy, ct);
        return saved is not null && saved == (intent with { AcceptedProjection = null }) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    private static bool MatchesSource(EngineeringRunIntent intent, EngineeringSourceBaseline baseline) =>
        baseline.Valid && baseline.Workspace == intent.Workspace && baseline.Run == intent.Run &&
        baseline.Repository == intent.Policy.Repository && baseline.SourcePolicy == intent.Policy.SourcePolicy;

    private async Task<EngineeringSourceAcquisition?> ReadAuthorizedSourceAcquisitionAsync(Session db,
        Guid workspace, Guid principal, Guid operation, Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken ct)
    {
        if (!currentAuthority()) return null;
        Guid project;
        Guid profile;
        long revision;
        DateTimeOffset admittedAt;
        using (var lookup = db.Command("""
            SELECT project_id,profile_id,profile_revision,created_at FROM orchestration.engineering_run_intents
            WHERE workspace_id=$1 AND principal_id=$2 AND operation_id=$3
            """, Uuid(workspace), Uuid(principal), Uuid(operation)))
        await using (var row = await lookup.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return null;
            project = row.GetGuid(0);
            profile = row.GetGuid(1);
            revision = row.GetInt64(2);
            admittedAt = row.GetFieldValue<DateTimeOffset>(3);
        }
        if (await ReadEngineeringProjectAsync(db, workspace, principal, project, ct) is null) return null;
        var current = await ReadLatestCodeProfileAsync(db, workspace, project, profile, ct);
        if (current?.Revision != revision || resolvePolicy(project, current.Binding) is not { } policy ||
            policy.Binding != current.Binding) return null;

        var intent = await ReadRunIntentAsync(db, workspace, principal, operation, policy, ct);
        if (intent is null || intent.Policy != policy || !intent.MatchesProfileTask()) return null;
        var baseline = await ReadEngineeringSourceBaselineAsync(db, workspace, intent.Run, ct);
        if (baseline is not null && !MatchesSource(intent, baseline)) return null;
        if (baseline is not null && acceptedProjection?.Invoke(intent, baseline) is { } projection)
        {
            intent = intent with { AcceptedProjection = projection };
            if (await ReadAuthorityJobAsync(db, intent.Run, ct) is not null &&
                ((await ReadCheckpointEventAsync(db, intent.Run, true, ct))?.Inputs.EngineeringIntent is not { } original ||
                    original.Source != baseline || !intent.MatchesAcceptedSource(original.Intent, baseline))) return null;
        }
        if (intent.Imported && !await AuthorizesSavedImportedIntentAsync(db, intent, ct)) return null;
        if (baseline is null && intent.Mode == WorkflowMode.Build && policy.BuildPolicy is { } build)
        {
            BuildSourceInstruction? instruction = null;
            if (intent.Imported)
            {
                if (intent.TaskContentRevision is not { } contentRevision ||
                    await ReadAuthoritySourceAsync(db, intent.Task, ct) is not { Tasks: [var task] } source ||
                    source.Registration.Key != intent.Policy.WorkSource || task.Issue.ContentRevision != contentRevision) return null;
                instruction = new(contentRevision, string.IsNullOrWhiteSpace(task.Issue.Description) ? task.Issue.Title : task.Issue.Description);
                if (!instruction.Valid) return null;
            }
            return new(intent, null)
            {
                CaptureTimeRemaining = build.SourceCaptureBudget(admittedAt, await DirectoryClockAsync(db, ct)),
                CaptureCloseBy = build.SourceCaptureCloseBy(admittedAt),
                Instruction = instruction
            };
        }
        return new(intent, baseline);
    }

    private static async Task<EngineeringSourceBaseline?> ReadEngineeringSourceBaselineAsync(Session db, Guid workspace,
        Guid run, CancellationToken ct)
    {
        using var query = db.Command("""
            SELECT repository_id,source_policy,artifact_digest FROM orchestration.engineering_source_baselines
            WHERE workspace_id=$1 AND run_id=$2
            """, Uuid(workspace), Uuid(run));
        await using var row = await query.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? new(workspace, run, row.GetGuid(0), row.GetString(1), row.GetString(2)) : null;
    }
}
