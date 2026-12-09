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
                WITH latest AS (
                  SELECT DISTINCT ON ((governance->>'request')::uuid)
                         (governance->>'request')::uuid AS request, governance, observed_at
                    FROM observability.operational_events
                   WHERE workspace_id=$1 AND task_id=$2 AND run_id=$3 AND persisted_at <= $8
                     AND (governance->>'request')::uuid > $5
                   ORDER BY (governance->>'request')::uuid, sequence DESC
                )
                SELECT request, (governance->>'rule')::int AS rule, (governance->>'outcome')::int AS outcome, observed_at
                  FROM latest
                 WHERE governance->>'version'='1' AND governance->>'actor'=$4
                   AND (governance->>'recipient' IS NULL OR governance->>'recipient'=$4)
                   AND (governance->>'workspace' IS NULL OR governance->>'workspace'=$6)
                   AND governance->>'privilegedEffect' IS NULL AND governance->>'deployment' IS NULL
                 ORDER BY request LIMIT $7
                """,Uuid(workspace),Uuid(task),Uuid(run),Text(actor.ToString("D")),Uuid(after),Text(workspace.ToString("D")),Big(limit+1),Time(watermark));
            var rows = new List<PersonalGovernanceDecision>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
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
