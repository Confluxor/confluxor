using System.Globalization;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IPersonalIncidentReader
{
    public Task<PersonalIncidentPage?> ReadPersonalIncidentsAsync(Guid workspace, Guid actor, Guid task, Guid run,
        CancellationToken token) => ReadAsync<PersonalIncidentPage?>(async (db, ct) =>
        {
            if (await CurrentMembershipAsync(db, workspace, actor, ct) is not { Status: MembershipStatus.Active }) return null;
            var authority = await ReadBacklogAuthorityAsync(db, workspace, task, actor, ct);
            if (authority?.Requester != actor) return null;
            var target = new OperationalRunTarget(task, run, authority.Scope.Revision);
            if (!await MatchesRegistrationsAsync(db, new(workspace, actor, "self-incidents", "", [target]), ct)) return null;
            return await ReadCurrentPersonalIncidentsAsync(db, workspace, actor, target, ct);
        }, token);

    private static async Task<PersonalIncidentPage> ReadCurrentPersonalIncidentsAsync(Session db, Guid workspace,
        Guid actor, OperationalRunTarget target, CancellationToken token)
    {
        using var command = db.Command("""
            WITH recent AS MATERIALIZED (
                SELECT job_id,source_id,observed_at,sequence,kind,schema_version,state,governance
                FROM observability.operational_events
                WHERE workspace_id=$1 AND task_id=$2 AND run_id=$3
                ORDER BY sequence DESC LIMIT 257
            ), budget AS (SELECT count(*)>256 AS exhausted FROM recent)
            SELECT evidence.job_id,evidence.source_id,evidence.observed_at,statement_timestamp(),budget.exhausted
            FROM budget
            LEFT JOIN LATERAL (
                SELECT e.job_id,e.source_id,e.observed_at,e.sequence
                FROM recent e
                JOIN accounting.settlement_events s ON s.event_id=e.source_id AND s.job_id=e.job_id
                WHERE e.kind='verification'
                  AND e.schema_version=1 AND e.state=0 AND e.governance IS NOT NULL
                  AND e.governance->>'version'='1' AND e.governance->>'request'=e.source_id::text
                  AND e.governance->>'recipient'=$4 AND e.governance->>'workspace'=$5
                  AND e.governance->>'actor' IS NULL AND e.governance->>'deployment' IS NULL
                  AND e.governance->>'privilegedEffect' IS NULL
                  AND e.governance->>'rule'=$6 AND e.governance->>'outcome'=$7
                  AND s.terminal_confirmed AND s.recorded_at=e.observed_at
                  AND s.evidence_reference='v02-verification-failed:'||(e.governance->>'artifactDigest')
                  AND EXISTS (SELECT FROM orchestration.clarification_events c
                    WHERE c.job_id=e.job_id AND c.event_kind=$8
                      AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                      AND c.payload #>> '{Inputs,EngineeringPolicyDigest}'=e.governance->>'policyDigest'
                      AND c.payload #>> '{Inputs,Authority,Requester}'=$4
                      AND c.payload #>> '{Inputs,Authority,Scope,Workspace}'=$5
                      AND c.payload #>> '{Inputs,Authority,Scope,Task}'=$9
                      AND c.payload #>> '{Inputs,Authority,Scope,Revision}'=$10)
                ORDER BY e.sequence DESC LIMIT 26
            ) evidence ON true ORDER BY evidence.sequence DESC
            """, Uuid(workspace), Uuid(target.Task), Uuid(target.Run), Text(actor.ToString("D")), Text(workspace.ToString("D")),
            Text(((int)GovernanceRule.OperationalMonitoring).ToString(CultureInfo.InvariantCulture)),
            Text(((int)GovernanceOutcome.Changed).ToString(CultureInfo.InvariantCulture)),
            Small((short)ClarificationEventKind.Registered), Text(target.Task.ToString("D")), Text(target.Revision));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw new InvalidDataException("The personal incident scope was lost.");
        var watermark = new DateTimeOffset(reader.GetDateTime(3));
        var truncated = reader.GetBoolean(4);
        var rows = new List<PersonalIncident>();
        do
        {
            if (rows.Count == 25) return new(target, rows, watermark, true);
            if (!reader.IsDBNull(0)) rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), new(reader.GetDateTime(2))));
        } while (await reader.ReadAsync(token));
        return new(target, rows, watermark, truncated);
    }
}
