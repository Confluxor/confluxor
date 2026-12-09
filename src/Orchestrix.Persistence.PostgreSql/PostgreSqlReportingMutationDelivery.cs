using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private static async Task<SchedulingStatus> ValidateOutcomeMutationReceiptAsync(Session db, Guid actor,
        WorkspaceProjection.OutcomeMutationReceipt receipt, CancellationToken token)
    {
        var entry = receipt.Entry;
        if (await CurrentMembershipAsync(db, entry.Workspace, actor, token) is not { Status: MembershipStatus.Active })
            return SchedulingStatus.Denied;
        if (await SchedulingRevisionAsync(db, token) != receipt.SchedulerVersion)
            return SchedulingStatus.Conflict;
        var expectedSource = receipt.Kind switch
        {
            ReportingMutationKind.Confirmation when entry.Kind == ReportingEntryKind.Signal => "human-review",
            ReportingMutationKind.Annotation when entry.Kind == ReportingEntryKind.Signal => "human-metadata",
            ReportingMutationKind.Redaction when entry.Kind == ReportingEntryKind.Redaction => null,
            _ => throw new ArgumentException("Invalid report receipt kind.", nameof(receipt))
        };

        // The scheduler lock covers both the committed row check and the actual bounded body handoff.
        // No later redaction can race a signal receipt, even when the same operation is retried.
        return await db.ScalarAsync("""
            SELECT EXISTS (SELECT FROM observability.reporting_events e WHERE e.workspace_id=$1 AND e.event_id=$2
                AND e.kind=$3 AND e.logical_id=$4 AND e.revision=$5 AND e.recorded_at=$6 AND e.payload=$7::jsonb
                AND (($10::text IS NULL AND e.logical_id=$8 AND e.payload->>'actor'=$9) OR
                     ($10 IS NOT NULL AND e.payload->'signal'->>'source'=$10 AND e.payload->'signal'->>'task'=$8::text
                      AND e.payload->'signal'->>'eventId'=$2::text AND e.payload->'signal'->>'actor'=$9
                      AND NOT EXISTS (SELECT FROM observability.reporting_events redacted
                          WHERE redacted.workspace_id=e.workspace_id AND redacted.kind=2 AND redacted.logical_id=$8))))
            """, token, Uuid(entry.Workspace), Uuid(entry.EventId),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = (short)entry.Kind },
            Uuid(entry.LogicalId), Big(entry.Revision), Time(entry.RecordedAt), Text(entry.PayloadJson),
            Uuid(receipt.Task), Text(actor.ToString("D")), Text(expectedSource)) is true
            ? SchedulingStatus.Applied : SchedulingStatus.Denied;
    }
}
