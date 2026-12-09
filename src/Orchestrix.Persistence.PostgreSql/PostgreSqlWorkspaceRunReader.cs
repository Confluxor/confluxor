using System.Collections.Immutable;
using System.Text.Json;
using Orchestrix.Core.Workflows;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceQuestionPageReader
{
    public Task<WorkspaceRunEvidence?> ReadRunStatusAsync(Guid workspace, Guid task, Guid actor, Guid run,
        CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadRunStatusAsync(db, workspace, task, actor, run, ct), token);

    private static async Task<WorkspaceRunEvidence?> ReadRunStatusAsync(Session db, Guid workspace, Guid task,
        Guid actor, Guid run, CancellationToken ct)
    {
        var job = await ReadAuthorityJobAsync(db, run, ct);
        if (job is not { Governed: true } || !Guid.TryParse(job.Work.TaskId, out var jobTask) || jobTask != task ||
            job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) return null;
        var source = await ReadAuthoritySourceAsync(db, task, ct);
        if (source is null || source.Registration.Key.Workspace != workspace) return null;
        var members = await ReadSourceMembersAsync(db, workspace, source, actor, ct);
        var item = SchedulingTransaction.ReadScopedBacklogItem(workspace, task, actor, source, members, await DirectoryClockAsync(db,ct));
        if (item?.Issue is null) return null;
        using var command = db.Command("""
            SELECT c.event_id, c.job_version, c.event_kind, c.payload::text,
                $2 AND EXISTS (SELECT FROM accounting.settlement_events WHERE job_id=c.job_id
                    AND evidence_reference LIKE 'v02-invalid-output:%'),
                $3 AND EXISTS (SELECT FROM accounting.settlement_events WHERE job_id=c.job_id
                    AND evidence_reference LIKE 'v02-verification-failed:%')
            FROM orchestration.clarification_events c WHERE c.job_id=$1 ORDER BY c.job_version LIMIT 1
            """, Uuid(run), Bool(job.State == ScheduledState.Completed),
            Bool(job.State == ScheduledState.Completed && job.Reason == SchedulingReason.WorkUnavailable));
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) return null;
        var first = JsonSerializer.Deserialize(rows.GetString(3), SchedulingTypes.ClarificationEvent);
        if (first is null || first.Id == Guid.Empty || first.Id != rows.GetGuid(0) || first.Version != rows.GetInt64(1) ||
            !Enum.IsDefined(first.Kind) || (short)first.Kind != rows.GetInt16(2))
            throw new InvalidOperationException("Inconsistent run checkpoint.");
        new JobCheckpoint(job, first, null, []).Validate();
        if (first.Inputs.Definition is null || !Guid.TryParse(first.Inputs.Authority.Scope.Workspace, out var scope) ||
            scope != workspace) return null;
        return new WorkspaceRunEvidence(job,first.Inputs,item,rows.GetBoolean(4),rows.GetBoolean(5)) {FreshUntil=source.Checkpoint.FreshUntil};
    }

    public async Task<ImmutableArray<ClarificationEvent>?> ReadQuestionsAsync(Guid workspace, Guid actor, Guid after,
        int limit, CancellationToken token) => (await ObserveQuestionPageAsync(workspace, actor, after, limit, token)).Value?.Data;

    public Task<WorkspaceResourceObservation<ImmutableArray<ClarificationEvent>>> ObserveQuestionPageAsync(
        Guid workspace, Guid actor, Guid after, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        return ReadEngineeringAsync<WorkspaceResourceObservation<ImmutableArray<ClarificationEvent>>>(async (db, ct) =>
        {
            var version = await SchedulingRevisionAsync(db, ct);
            var membership = await ReadCurrentMembersAsync(db, workspace, [actor], ct);
            if (membership is not [{ Status: MembershipStatus.Active }]) return new(version, null);
            var result = ImmutableArray.CreateBuilder<ClarificationEvent>();
            DateTimeOffset? expiresAt = null;
            while (result.Count < limit)
            {
                int size = Math.Min(32, limit - result.Count);
                var candidates = new List<(Guid Run, string Task)>(size);
                using (var command = db.Command("""
                    SELECT j.job_id,t.task_id FROM orchestration.scheduled_jobs j
                    JOIN orchestration.tasks t USING (task_key)
                    CROSS JOIN LATERAL (SELECT c.payload->'Inputs'->'Authority' AS authority
                        FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
                        ORDER BY c.job_version DESC LIMIT 1) latest
                    WHERE j.state=$1 AND j.governed AND j.job_id>$2 AND j.work_reference NOT LIKE 'v02-stage:%'
                        AND latest.authority#>>'{Scope,Workspace}'=$3
                        AND (latest.authority->>'Owner'=$4 OR latest.authority->'Delegates' ? $4)
                    ORDER BY j.job_id LIMIT $5
                    """, Small((short)ScheduledState.AwaitingClarification), Uuid(after), Text(workspace.ToString("D")),
                    Text(actor.ToString("D")), Int(size)))
                await using (var rows = await command.ExecuteReaderAsync(ct))
                    while (await rows.ReadAsync(ct)) candidates.Add((rows.GetGuid(0), rows.GetString(1)));

                foreach (var (run, taskValue) in candidates)
                {
                    if (!Guid.TryParse(taskValue, out var task)) continue;
                    var visible = await ReadRunStatusAsync(db, workspace, task, actor, run, ct);
                    if (visible?.FreshUntil is not { } cutoff) continue;
                    var current = await ReadCheckpointEventAsync(db, run, false, ct);
                    if (current is not { Kind: ClarificationEventKind.Opened or ClarificationEventKind.FollowUp
                        or ClarificationEventKind.Assigned }) throw new InvalidOperationException("Missing open clarification.");
                    new JobCheckpoint(visible.Job, current, null, []).Validate();
                    var scope = new StepInputScope(workspace.ToString("D"), task.ToString("D"), visible.Inputs.Authority.Scope.Revision);
                    if (current.Inputs.Authority.MayAnswer(scope, actor) &&
                        SchedulingTransaction.MatchesImportedAuthority(current.Inputs.Authority, visible.VisibleTask))
                    {
                        result.Add(current);
                        if (expiresAt is null || cutoff < expiresAt) expiresAt = cutoff;
                    }
                }
                if (candidates.Count < size) break;
                after = candidates[^1].Run;
            }
            return new(version, new(result.ToImmutable(), expiresAt));
        }, token);
    }
}
