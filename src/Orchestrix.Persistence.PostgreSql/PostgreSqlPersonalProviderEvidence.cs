using System.Globalization;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IPersonalProviderEvidenceReader
{
    public Task<PersonalProviderEvidencePage?> ReadPersonalProviderEvidenceAsync(Guid workspace, Guid actor, Guid task,
        Guid run, CancellationToken token) =>
        ReadAsync<PersonalProviderEvidencePage?>(async (db, ct) =>
        {
            if (await CurrentMembershipAsync(db, workspace, actor, ct) is not { Status: MembershipStatus.Active }) return null;
            var authority = await ReadBacklogAuthorityAsync(db, workspace, task, actor, ct);
            if (authority?.Requester != actor) return null;
            var target = new OperationalRunTarget(task, run, authority.Scope.Revision);
            if (!await MatchesRegistrationsAsync(db, new(workspace, actor, "self-provider-evidence", "", [target]), ct))
                return null;
            var (rows, watermark) = await ReadCurrentProviderEvidenceAsync(db, workspace, actor, target, ct);
            return new(target, rows, watermark);
        }, token);

    private static async Task<(List<PersonalProviderEvidence>, DateTimeOffset)> ReadCurrentProviderEvidenceAsync(
        Session db, Guid workspace, Guid actor, OperationalRunTarget target, CancellationToken token)
    {
        // The prefix only bounds the candidate set. The attributed outbox head independently
        // authenticates the parent run and connects the exact dispatch to its immutable checkpoint.
        var prefix = $"v02-stage:{target.Run:N}";
        using var command = db.Command("""
            WITH candidates AS MATERIALIZED (
                (SELECT job_id,dispatch_id,lease_epoch,task_key,provider_id,governed FROM orchestration.scheduled_jobs WHERE job_id=$1)
                UNION ALL
                (SELECT job_id,dispatch_id,lease_epoch,task_key,provider_id,governed FROM orchestration.scheduled_jobs
                 WHERE work_reference >= $2 AND work_reference < $3 AND job_id<>$1 ORDER BY work_reference LIMIT 65)
            ), evidence AS MATERIALIZED (
                SELECT j.job_id,j.dispatch_id,labels.provider_id,completion.evidence->>'ProviderStatus' AS provider_status,
                       CASE WHEN labels.provider_id IS NOT NULL AND labels.model_ok THEN context.model END AS model,
                       CASE WHEN labels.provider_id IS NOT NULL AND labels.model_ok THEN context.model_revision END AS model_revision,
                       head.observed_at
                FROM candidates j
                CROSS JOIN LATERAL (
                    SELECT event_id,job_version,payload FROM orchestration.clarification_events
                    WHERE job_id=j.job_id AND event_kind=$9 ORDER BY job_version DESC LIMIT 1
                ) c
                CROSS JOIN LATERAL (
                    SELECT schema_version,kind,job_id,dispatch_id,lease_epoch,source_id,source_version,state,governance,observed_at
                    FROM observability.operational_events
                    WHERE workspace_id=$4 AND task_id=$5 AND run_id=$1 AND governance IS NOT NULL
                      AND (governance->>'request')::uuid=c.event_id
                    ORDER BY sequence DESC LIMIT 1
                ) head
                CROSS JOIN LATERAL (
                    SELECT c.payload #>> '{Inputs,ContextReceipt,Model}' AS model,
                           c.payload #>> '{Inputs,ContextReceipt,ModelRevision}' AS model_revision,
                           c.payload #>> '{Inputs,ContextReceipt,Version}'='1'
                             AND (c.payload #>> '{Inputs,ContextReceipt,QualifiedRuntimeVersion}') COLLATE "C" ~ '^[0-9a-fA-F]{64}$'
                             AND c.payload #>> '{Inputs,ContextReceipt,PolicyDigest}'=head.governance->>'policyDigest' AS qualified
                ) context
                LEFT JOIN orchestration.executions x ON x.execution_id=j.dispatch_id AND x.task_key=j.task_key
                    AND x.provider_id=j.provider_id
                LEFT JOIN observability.execution_completions completion ON completion.execution_id=x.execution_id
                CROSS JOIN LATERAL (
                    SELECT CASE WHEN x.provider_id ~ $13 AND completion.evidence->>'ProviderStatus' IS NOT NULL
                                THEN x.provider_id END AS provider_id,
                           context.qualified AND context.model COLLATE "C" ~ $13
                             AND context.model_revision COLLATE "C" ~ $13 AS model_ok
                ) labels
                WHERE j.governed AND j.dispatch_id IS NOT NULL AND head.schema_version=1 AND head.kind='dispatch-input'
                  AND head.job_id=j.job_id AND head.dispatch_id=j.dispatch_id AND head.lease_epoch=j.lease_epoch
                  AND head.source_id=c.event_id AND head.source_version=c.job_version AND head.state=$9
                  AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                  AND c.payload #>> '{Inputs,Authority,Scope,Revision}'=$8
                  AND c.payload #>> '{Inputs,Authority,Scope,Task}'=$12
                  AND c.payload #>> '{Inputs,Authority,Scope,Workspace}'=$7
                  AND c.payload #>> '{Inputs,Authority,Requester}'=$6
                  AND c.payload #>> '{Inputs,EngineeringPolicyDigest}'=head.governance->>'policyDigest'
                  AND head.governance->>'version'='1' AND head.governance->>'actor'=$6
                  AND (head.governance->>'recipient' IS NULL OR head.governance->>'recipient'=$6)
                  AND (head.governance->>'workspace' IS NULL OR head.governance->>'workspace'=$7)
                  AND head.governance->>'deployment' IS NULL AND head.governance->>'privilegedEffect' IS NULL
                  AND head.governance->>'rule'=$10 AND head.governance->>'outcome'=$11
            )
            SELECT evidence.*,statement_timestamp(),budget.exhausted FROM
                (SELECT count(*) FILTER(WHERE job_id<>$1)>64 AS exhausted FROM candidates) budget
            LEFT JOIN evidence ON true ORDER BY evidence.job_id
            """, Uuid(target.Run), Text(prefix + ":"), Text(prefix + ";"), Uuid(workspace), Uuid(target.Task),
            Text(actor.ToString("D")), Text(workspace.ToString("D")), Text(target.Revision),
            Small((short)ClarificationEventKind.Dispatched),
            Text(((int)GovernanceRule.DispatchAuthority).ToString(CultureInfo.InvariantCulture)),
            Text(((int)GovernanceOutcome.Allowed).ToString(CultureInfo.InvariantCulture)), Text(target.Task.ToString("D")),
            Text("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$"));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw new InvalidDataException("The provider evidence scope was lost.");
        var watermark = new DateTimeOffset(reader.GetDateTime(7));
        var rows = new List<PersonalProviderEvidence>();
        do
        {
            if (reader.GetBoolean(8)) throw new OperationalQueryCapacityException();
            if (reader.IsDBNull(0)) continue;
            ExecutionStatus? outcome = int.TryParse(OptionalText(reader, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var status) &&
                Enum.IsDefined((ExecutionStatus)status) ? (ExecutionStatus)status : null;
            var provider = outcome.HasValue ? OptionalText(reader, 2) : null;
            var model = OptionalText(reader, 4);
            var revision = OptionalText(reader, 5);
            if (ContextDisclosure.ContainsCredential(provider)) provider = null;
            if (provider is null || ContextDisclosure.ContainsCredential(model) || ContextDisclosure.ContainsCredential(revision))
                model = revision = null;
            rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), provider, model, revision, outcome, new(reader.GetDateTime(6))));
        } while (await reader.ReadAsync(token));
        return (rows, watermark);
    }
}
