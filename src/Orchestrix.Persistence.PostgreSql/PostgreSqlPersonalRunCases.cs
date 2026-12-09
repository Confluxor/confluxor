using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IPersonalRunCaseReader
{
    public Task<PersonalRunCases?> ReadPersonalRunCasesAsync(Guid workspace, Guid actor, Guid task, Guid run, CancellationToken token) =>
        ReadAsync<PersonalRunCases?>(async (db, ct) =>
        {
            if (await CurrentMembershipAsync(db,workspace,actor,ct) is not {Status:MembershipStatus.Active}) return null;
            var authority=await ReadBacklogAuthorityAsync(db,workspace,task,actor,ct);
            if (authority?.Requester!=actor) return null;
            var target=new OperationalRunTarget(task,run,authority.Scope.Revision);
            var scope=new OperationalDisclosure(workspace,actor,"self-unresolved","",[target]);
            if (!await MatchesRegistrationsAsync(db,scope,ct)) return null;
            var (rows,watermark)=await ReadCurrentRunCasesAsync(db,workspace,actor,target,ct);
            return new(target,rows,watermark);
        },token);

    private static async Task<(List<PersonalRunCase>,DateTimeOffset)> ReadCurrentRunCasesAsync(Session db,Guid workspace,
        Guid actor,OperationalRunTarget target,CancellationToken token)
    {
        // The bounded work-reference scan only selects possible children. The independently
        // projected security event establishes the workspace, task, parent run, job, dispatch and actor.
        var stagePrefix=$"v02-stage:{target.Run:N}";
        using var command=db.Command("""
            WITH candidates AS MATERIALIZED (
                (SELECT job_id,dispatch_id,state,reason,version,governed FROM orchestration.scheduled_jobs WHERE job_id=$1)
                UNION ALL
                (SELECT job_id,dispatch_id,state,reason,version,governed FROM orchestration.scheduled_jobs
                 WHERE work_reference >= $2 AND work_reference < $3 AND job_id<>$1 ORDER BY work_reference LIMIT 65)
            ), cases AS MATERIALIZED (
                SELECT j.job_id,j.dispatch_id,j.version,j.reason,e.observed_at
                FROM candidates j CROSS JOIN LATERAL (
                    SELECT observed_at FROM observability.operational_events
                    WHERE workspace_id=$4 AND task_id=$5 AND run_id=$1 AND governance IS NOT NULL
                      AND (governance->>'request')::uuid=j.dispatch_id AND job_id=j.job_id AND dispatch_id=j.dispatch_id
                      AND kind='security-decision' AND state=$6 AND governance->>'version'='1'
                      AND governance->>'actor'=$7 AND (governance->>'recipient' IS NULL OR governance->>'recipient'=$7)
                      AND (governance->>'workspace' IS NULL OR governance->>'workspace'=$8)
                      AND governance->>'deployment' IS NULL AND governance->>'privilegedEffect' IS NULL
                      AND governance->>'rule'=$9 AND governance->>'outcome'=$10
                    ORDER BY sequence DESC LIMIT 1
                ) e
                WHERE j.state=$11 AND j.governed AND j.dispatch_id IS NOT NULL
            )
            SELECT cases.*,statement_timestamp(),budget.exhausted FROM
               (SELECT count(*) FILTER(WHERE job_id<>$1)>64 AS exhausted FROM candidates) budget
            LEFT JOIN cases ON true ORDER BY cases.job_id
            """,Uuid(target.Run),Text(stagePrefix+":"),Text(stagePrefix+";"),Uuid(workspace),Uuid(target.Task),
            Small((short)SecurityDecision.ReconciliationRequired),Text(actor.ToString("D")),Text(workspace.ToString("D")),
            Text(((int)GovernanceRule.DispatchAuthority).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Text(((int)GovernanceOutcome.Unconfirmed).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Small((short)ScheduledState.ReconciliationRequired));
        await using var reader=await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw new InvalidDataException("The run-case scope was lost.");
        var watermark=new DateTimeOffset(reader.GetDateTime(5));
        var rows=new List<PersonalRunCase>();
        do
        {
            if (reader.GetBoolean(6)) throw new OperationalQueryCapacityException();
            if (reader.IsDBNull(0)) continue;
            var reason=(SchedulingReason)reader.GetInt16(3);
            if (!Enum.IsDefined(reason)) throw new InvalidDataException("Unknown run-case reason.");
            rows.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetInt64(2),reason,new(reader.GetDateTime(4))));
        } while (await reader.ReadAsync(token));
        return (rows,watermark);
    }
}
