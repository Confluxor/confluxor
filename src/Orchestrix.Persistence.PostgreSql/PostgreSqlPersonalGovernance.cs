using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IPersonalGovernanceReader
{
    public Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid workspace, Guid actor, Guid task, Guid run,
        Guid after, int limit, CancellationToken token)
    {
        if (workspace == Guid.Empty || actor == Guid.Empty || task == Guid.Empty || run == Guid.Empty || limit is < 1 or > 25)
            throw new ArgumentException("An exact personal run scope and bounded page are required.");
        return ReadAsync<PersonalGovernancePage?>(async (db, ct) =>
        {
            if (await CurrentMembershipAsync(db, workspace, actor, ct) is not { Status:MembershipStatus.Active }) return null;
            var current = await ReadBacklogAuthorityAsync(db, workspace, task, actor, ct);
            if (current?.Requester != actor) return null;
            var target = new OperationalRunTarget(task,run,current.Scope.Revision);
            if (!await MatchesRegistrationsAsync(db,new(workspace,actor,"self-governance","",[target]),ct)) return null;
            var watermark = await DirectoryClockAsync(db,ct);
            using var command = db.Command("""
                WITH RECURSIVE scan(request,steps,visible_count,visible,governance,observed_at) AS (
                    SELECT $5::uuid,0,0,false,NULL::jsonb,NULL::timestamptz
                    UNION ALL
                    SELECT candidate.request, prior.steps+1, prior.visible_count+allowed.visible::int,
                           allowed.visible, head.governance, head.observed_at
                      FROM scan prior
                      CROSS JOIN LATERAL (
                          SELECT (governance->>'request')::uuid AS request
                            FROM observability.operational_events
                           WHERE workspace_id=$1 AND task_id=$2 AND run_id=$3 AND governance IS NOT NULL
                             AND governance->>'actor'=$4 AND (governance->>'request')::uuid>prior.request
                           ORDER BY (governance->>'request')::uuid LIMIT 1
                      ) candidate
                      CROSS JOIN LATERAL (
                          SELECT governance, observed_at, persisted_at FROM observability.operational_events
                           WHERE workspace_id=$1 AND task_id=$2 AND run_id=$3 AND governance IS NOT NULL
                             AND (governance->>'request')::uuid=candidate.request
                           ORDER BY sequence DESC LIMIT 1
                      ) head
                      CROSS JOIN LATERAL (SELECT coalesce(head.persisted_at <= $8
                             AND head.governance->>'version'='1' AND head.governance->>'actor'=$4
                             AND (head.governance->>'recipient' IS NULL OR head.governance->>'recipient'=$4)
                             AND (head.governance->>'workspace' IS NULL OR head.governance->>'workspace'=$6)
                             AND head.governance->>'privilegedEffect' IS NULL AND head.governance->>'deployment' IS NULL,
                             false) AS visible) allowed
                     WHERE prior.steps<129 AND prior.visible_count<$7
                )
                SELECT scan.request, (scan.governance->>'rule')::int AS rule,
                       (scan.governance->>'outcome')::int AS outcome, scan.observed_at, budget.exhausted
                  FROM (SELECT EXISTS(SELECT FROM scan WHERE steps=129 AND visible_count<$7) AS exhausted) budget
                  LEFT JOIN scan ON scan.visible ORDER BY scan.request
                """,Uuid(workspace),Uuid(task),Uuid(run),Text(actor.ToString("D")),Uuid(after),Text(workspace.ToString("D")),Big(limit+1),Time(watermark));
            var rows = new List<PersonalGovernanceDecision>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (reader.GetBoolean(4)) throw new OperationalQueryCapacityException();
                if (reader.IsDBNull(0)) continue;
                var rule = (GovernanceRule)reader.GetInt32(1);
                var outcome = (GovernanceOutcome)reader.GetInt32(2);
                if (!Enum.IsDefined(rule) || !Enum.IsDefined(outcome)) throw new InvalidDataException("Unknown governance decision format.");
                rows.Add(new(reader.GetGuid(0),rule,outcome,new DateTimeOffset(reader.GetDateTime(3))));
            }
            if (rows.Count <= limit) return new(target,rows,watermark,null);
            rows.RemoveAt(limit);
            return new(target,rows,watermark,rows[^1].Request);
        },token);
    }
}
