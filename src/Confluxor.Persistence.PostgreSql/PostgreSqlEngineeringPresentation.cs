using System.Data;
using System.Collections.Immutable;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringPresentationReader, IDraftPublicationEvidenceReader
{
    public Task<string?> ReadPublicationEvidenceAsync(Guid workspace, Guid task, Guid actor, Guid run,
        string revision, string policy, CancellationToken token) =>
        UseAsync<string?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = AuthoritySession(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await ReadEngineeringPresentationWindowAsync(db, workspace, task, actor, run, ct) is not { } source) return null;
            var binding = await ReadPresentationBindingAsync(db, workspace, task, actor, run,
                EngineeringPresentationKind.PublicationManifest, source.Authority, source.Until, ct);
            return binding?.Revision == revision && binding.Policy == policy ? binding.CandidateReference : null;
        }, token);

    public Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, CancellationToken token) =>
        ReadEngineeringAsync<EngineeringPresentationRows?>(async (db,ct) =>
        {
            if (await ReadEngineeringPresentationWindowAsync(db,workspace,task,actor,run,ct, allowLocalBuild: kind == EngineeringPresentationKind.Graph) is not { } window || window.Authority.Requester!=actor) return null;
            var authority=window.Authority;
            var binding = await ReadPresentationBindingAsync(db,workspace,task,actor,run,kind,authority,window.Until,ct);
            if (binding == null) return null;
            var ids = new List<Guid> {run};
            if (kind == EngineeringPresentationKind.Graph)
            {
                var lifecycle = binding.BuildVersion is not null;
                var stages = EngineeringStageGraph.Roles(true, BuildStageRole.MaximumRevisionRounds).Length +
                    (lifecycle ? EngineeringStageGraph.Roles(false, BuildStageRole.MaximumRevisionRounds).Length * (BuildExecutionPolicyCeilings.MaximumAttemptsPerStage - 1) : 0);
                using var command=db.Command("""
                    SELECT job_id FROM orchestration.scheduled_jobs WHERE work_reference >= $1 AND work_reference < $2
                    ORDER BY work_reference LIMIT $3
                    """,Text($"v02-stage:{run:N}:"),Text($"v02-stage:{run:N};"),Int(stages+1));
                await using var rows=await command.ExecuteReaderAsync(ct);
                while (await rows.ReadAsync(ct)) ids.Add(rows.GetGuid(0));
                if (ids.Count>stages+1) return null;
            }
            var snapshot=await LoadSchedulingAsync(db,ct,ids.ToArray(),presentation:kind);
            if (snapshot.Jobs.Length!=ids.Count || snapshot.Jobs.Any(j =>
                snapshot.Clarifications.LastOrDefault(c=>c.JobId==j.Work.Id)?.Inputs is not { } inputs ||
                inputs.Authority.Scope!=authority.Scope || inputs.Authority.Requester!=actor)) return null;
            var intent = snapshot.Clarifications.LastOrDefault(row => row.JobId == run)?.Inputs.EngineeringIntent?.Intent;
            return new(binding, authority, snapshot)
            {
                Lineage = kind == EngineeringPresentationKind.Graph ? await ReadRunLineageAsync(db, run, ct) : null,
                Lifecycle = binding.BuildVersion is not null && intent is not null ? await ReadBuildProgressAsync(db, intent, ct) : null,
                Attempts = binding.BuildVersion is not null ? await ReadBuildAttemptProgressAsync(db, ids, ct) : []
            };
        },token);

    private static async Task<(StepInputAuthority Authority, DateTimeOffset Until)?> ReadEngineeringPresentationWindowAsync(
        Session db, Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token, bool allowLocalBuild = false)
    {
        var checkpoint = await ReadCheckpointEventAsync(db, run, false, token);
        if (checkpoint?.Inputs.EngineeringIntent is not { } binding)
            return await ReadBacklogWindowAsync(db, workspace, task, actor, token);
        var intent = binding.Intent;
        var sourceKind = intent.Policy.SourceKind;
        if (intent.Mode != WorkflowMode.Build ||
            (sourceKind != "remote-git" && !(allowLocalBuild && sourceKind is ("local-directory" or "local-git"))) ||
            intent.Workspace != workspace || intent.Task != task || intent.Principal != actor || intent.Run != run) return null;
        if (allowLocalBuild && (intent.Policy.BuildPolicy is not null ||
            await ReadBackfilledBuildVersionAsync(db, run, token) is not null))
            return await ReadEngineeringProjectAsync(db, workspace, actor, intent.Project, token) is not null &&
                MatchesSource(intent, binding.Source) && await ReadEngineeringSourceBaselineAsync(db, workspace, run, token) == binding.Source
                ? (checkpoint.Inputs.Authority, DateTimeOffset.MaxValue) : null;
        if (intent is { Imported: true, Policy.BuildPolicy: not null })
            return await IntentBindingIsCurrentAsync(db, intent, binding.Source, token, committedDispatch: true) &&
                await ReadAdmittedBuildBacklogAuthorityAsync(db, intent, token) is { } admitted
                ? (admitted, DateTimeOffset.MaxValue) : null;
        if (allowLocalBuild && intent.Imported && await IsRunSupersededAsync(db, run, token))
        {
            // Check current project and task access before presenting the sealed historical revision.
            if (await ReadEngineeringProjectAsync(db, workspace, actor, intent.Project, token) is null ||
                (await ReadAuthoritySourceAsync(db, task, token))?.Registration.Key != intent.Policy.WorkSource ||
                await ReadBacklogWindowAsync(db, workspace, task, actor, token) is not { } current ||
                !current.Authority.MayAnswer(current.Authority.Scope, actor) || !MatchesSource(intent, binding.Source) ||
                await ReadEngineeringSourceBaselineAsync(db, workspace, run, token) != binding.Source) return null;
            return (checkpoint.Inputs.Authority, current.Until);
        }
        if (!await IntentBindingIsCurrentAsync(db, intent, binding.Source, token)) return null;
        return intent.Imported ? await ReadBacklogWindowAsync(db, workspace, task, actor, token, intent)
            : (intent.DirectAuthority(), DateTimeOffset.MaxValue);
    }

    private static async Task<EngineeringPresentationBinding?> ReadPresentationBindingAsync(Session db,Guid workspace,
        Guid task,Guid actor,Guid run,EngineeringPresentationKind kind,StepInputAuthority authority,DateTimeOffset until,CancellationToken ct)
    {
        var job=await ReadAuthorityJobAsync(db,run,ct);
        var checkpoint=await ReadCheckpointEventAsync(db,run,false,ct);
        new JobCheckpoint(job,checkpoint,null,[]).Validate();
        string? reference=null;
        if (kind != EngineeringPresentationKind.Graph && checkpoint?.Inputs.EngineeringIntent is not null)
        {
            if (kind == EngineeringPresentationKind.Candidate && checkpoint.Inputs.EngineeringIntent.Intent.Imported)
            {
                // Imported review metadata uses the accepted staged candidate. The other views
                // retain the existing remote draft evidence and publication eligibility checks.
                reference = (await ReadEngineeringRunAsync(db, run, ct)).AcceptedIntegratedCandidate;
            }
            else
            {
                if (await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", ct) is not true)
                    return null;
                reference = await ReadCurrentRemoteDraftEvidenceAsync(db, run, ct);
            }
        }
        else if (kind!=EngineeringPresentationKind.Graph)
        {
            using var accepted=db.Command("""
                SELECT evidence_reference FROM accounting.settlement_events WHERE job_id=$1 AND terminal_confirmed
                AND starts_with(evidence_reference,'t04-candidate:') LIMIT 2
                """,Uuid(run));
            await using var rows=await accepted.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) return null;
            reference=rows.GetString(0);
            if (await rows.ReadAsync(ct)) return null;
        }
        var member = kind==EngineeringPresentationKind.Graph ? null : await CurrentMembershipAsync(db,workspace,actor,ct);
        var observationVersion = kind==EngineeringPresentationKind.Graph ? await SchedulingRevisionAsync(db,ct) : 0;
        var result = EngineeringPresentationBinding.Authorize(workspace,task,actor,run,kind,observationVersion,
            authority,job,checkpoint,member,reference,await DirectoryClockAsync(db,ct),until);
        if (result is null || kind != EngineeringPresentationKind.Graph ||
            checkpoint?.Inputs.EngineeringIntent?.Intent is not { Mode: WorkflowMode.Build } intent) return result;
        if (intent.Policy.BuildPolicy is not { } policy)
            return await ReadBackfilledBuildVersionAsync(db, run, ct) is { } backfilled
                ? result with { BuildVersion = backfilled } : result;
        var buildVersion = await db.ScalarAsync("""
            SELECT version FROM orchestration.engineering_runs WHERE run_id=$1 AND policy_digest=$2
            """, ct, Uuid(run), Text(policy.Digest()));
        return buildVersion is long version ? result with { BuildVersion = version } : null;
    }

    private static async Task<long?> ReadBackfilledBuildVersionAsync(Session db, Guid run, CancellationToken token)
    {
        if (!await BuildLifecycleSchemaAvailableAsync(db, token)) return null;
        return await db.ScalarAsync("""
            SELECT version FROM orchestration.engineering_runs WHERE run_id=$1 AND policy_digest IS NULL
            """, token, Uuid(run)) is long version ? version : null;
    }

    public Task<bool> IsUnclassifiedLegacyBuildAsync(EngineeringRunIntent intent, CancellationToken token) =>
        ReadEngineeringAsync(async (db, ct) =>
            await IsUnclassifiedLegacyBuildAsync(db, intent.Run, ct) &&
            await ReadEngineeringProjectAsync(db, intent.Workspace, intent.Principal, intent.Project, ct) is not null &&
            (await ReadCheckpointEventAsync(db, intent.Run, false, ct))?.Inputs.EngineeringIntent?.Intent == intent, token);

    private static async Task<bool> IsUnclassifiedLegacyBuildAsync(Session db, Guid run, CancellationToken token) =>
        await BuildLifecycleSchemaAvailableAsync(db, token) && await db.ScalarAsync("""
            SELECT EXISTS (SELECT FROM orchestration.engineering_runs
                WHERE run_id=$1 AND policy_digest IS NULL AND state=$2 AND blocked_reason=$3)
            """, token, Uuid(run), Small((short)BuildRunState.Blocked), Small((short)BuildReasonCode.LegacyStateUnclassified)) is true;

    private static async Task<SchedulingStatus> ValidateEngineeringPresentationAsync(Session db,Guid actor,
        WorkspaceProjection.EngineeringRead presentation,CancellationToken ct)
    {
        var expected = presentation.Binding;
        if (expected.Actor!=actor) return SchedulingStatus.Denied;
        if (await ReadEngineeringPresentationWindowAsync(db,expected.Workspace,expected.TaskId,actor,expected.Run,ct, allowLocalBuild: expected.Kind == EngineeringPresentationKind.Graph) is not { } window) return SchedulingStatus.Denied;
        var actual=await ReadPresentationBindingAsync(db,expected.Workspace,expected.TaskId,actor,expected.Run,expected.Kind,window.Authority,window.Until,ct);
        if (actual is null) return SchedulingStatus.Denied;
        if (actual != expected) return SchedulingStatus.Conflict;
        if (expected.Kind != EngineeringPresentationKind.Candidate) return SchedulingStatus.Applied;

        var accepted = await ReadEngineeringRunAsync(db, expected.Run, ct);
        if (accepted.Current?.Inputs.EngineeringIntent is not { Intent.Imported: true } binding)
            return SchedulingStatus.Applied;
        return presentation.Candidate is { } candidate && expected.CandidateReference is { } reference &&
            await HasAcceptedImportedReviewAsync(db, accepted, binding, reference, candidate, ct)
            ? SchedulingStatus.Applied : SchedulingStatus.Denied;
    }

    private static async Task<BuildRunProgress?> ReadBuildProgressAsync(Session db, EngineeringRunIntent intent, CancellationToken token)
    {
        var policy = intent.Policy.BuildPolicy;
        using var command = db.Command("""
            SELECT r.state,r.stage,r.stage_ordinal,r.version,r.blocked_reason,r.updated_at,
                COALESCE((SELECT (c.payload->>'RecordedAt')::timestamptz
                    FROM orchestration.clarification_events c WHERE c.job_id=r.run_id AND c.event_kind=8
                    ORDER BY c.job_version DESC LIMIT 1),i.created_at),clock_timestamp(),j.reason_code
            FROM orchestration.engineering_runs r JOIN orchestration.engineering_run_intents i USING(run_id)
            JOIN orchestration.scheduled_jobs j ON j.job_id=r.run_id
            WHERE r.run_id=$1 AND r.policy_digest IS NOT DISTINCT FROM $2
            """, Uuid(intent.Run), Text(policy?.Digest()));
        await using var row = await command.ExecuteReaderAsync(token);
        if (!await row.ReadAsync(token)) return null;
        var state = (BuildRunState)row.GetInt16(0);
        var stage = (BuildStage)row.GetInt16(1);
        var reason = !row.IsDBNull(4) ? (BuildReasonCode)row.GetInt16(4) : state switch
        {
            BuildRunState.Cancelled => BuildReasonCode.BuildCancelled,
            BuildRunState.Superseded => BuildReasonCode.BuildSuperseded,
            BuildRunState.Failed when !row.IsDBNull(8) => (BuildReasonCode)row.GetInt16(8),
            BuildRunState.Failed when stage is BuildStage.Review or BuildStage.ReviewRevision => BuildReasonCode.ReviewRejected,
            _ => BuildReasonCode.None
        };
        var updated = row.GetFieldValue<DateTimeOffset>(5);
        var runDeadline = policy is null ? (DateTimeOffset?)null : row.GetFieldValue<DateTimeOffset>(6).AddSeconds(policy.RunSeconds);
        var stageDeadline = policy is null ? (DateTimeOffset?)null : updated.AddSeconds(policy.Stage(stage).ScheduleToCloseSeconds);
        return new(state.ToString(), stage.ToString(), row.GetInt32(2), row.GetInt64(3),
            reason == BuildReasonCode.None ? null : reason.ToString(), BuildRunProgress.Remedy(reason),
            updated, row.GetFieldValue<DateTimeOffset>(7), runDeadline,
            state is BuildRunState.AwaitingApproval or BuildRunState.Blocked or BuildRunState.Published or BuildRunState.Failed or
                BuildRunState.Cancelled or BuildRunState.Superseded ? null : stageDeadline < runDeadline ? stageDeadline : runDeadline,
            state == BuildRunState.AwaitingApproval && policy?.ApprovalSeconds is { } seconds ? updated.AddSeconds(seconds) : null);
    }

    private static async Task<ImmutableArray<BuildAttemptProgress>> ReadBuildAttemptProgressAsync(Session db,
        List<Guid> selected, CancellationToken token)
    {
        using var command = db.Command("""
            SELECT step_key,attempt,job_id,dispatch_id,state,outcome_class,lease_expires_at,terminal_confirmed
            FROM orchestration.scheduled_jobs WHERE job_id=ANY($1) AND step_key IS NOT NULL ORDER BY step_key,attempt
            """, Ids(selected.ToArray()));
        await using var rows = await command.ExecuteReaderAsync(token);
        var result = ImmutableArray.CreateBuilder<BuildAttemptProgress>();
        while (await rows.ReadAsync(token))
        {
            var key = rows.GetString(0).Split(':');
            if (key.Length != 3 || key[0] != selected[0].ToString("N") || !short.TryParse(key[1], out var stage) ||
                !Enum.IsDefined((BuildStage)stage) || !int.TryParse(key[2], out var ordinal) || ordinal < 0)
                throw new InvalidDataException("A Build attempt has an invalid durable step identity.");
            result.Add(new(((BuildStage)stage).ToString(), ordinal, rows.GetInt32(1), rows.GetGuid(2),
                rows.IsDBNull(3) ? null : rows.GetGuid(3), ((ScheduledState)rows.GetInt16(4)).ToString(),
                rows.IsDBNull(5) ? null : ((BuildAttemptOutcome)rows.GetInt16(5)).ToString(),
                rows.IsDBNull(6) ? null : rows.GetFieldValue<DateTimeOffset>(6), rows.GetBoolean(7)));
        }
        return result.ToImmutable();
    }
}
