using NpgsqlTypes;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IRecoveryReceiptReader
{
    public Task<RecoveryReceipt?> ReadRecoveryReceiptAsync(Guid actor, RecoveryReceiptKey key, CancellationToken token) =>
        ReadAsync((db, ct) => ReadRecoveryReceiptAsync(db, actor, key, ct), token);

    private static async Task<RecoveryReceipt?> ReadRecoveryReceiptAsync(Session db, Guid actor, RecoveryReceiptKey key,
        CancellationToken ct)
    {
        if (!key.Valid || !await IsReconciliationAdminAsync(db, key.Workspace, actor, ct)) return null;
        var reference = FormattableString.Invariant($"resolution:{key.Receipt:N}:{key.ExpectedVersion}:");
        using var command = db.Command("""
            SELECT j.state,s.recorded_at FROM orchestration.scheduled_jobs j
              JOIN accounting.settlement_events s ON s.job_id=j.job_id AND s.event_id=j.dispatch_id
            WHERE j.job_id=$1 AND j.dispatch_id=$2 AND j.governed AND s.terminal_confirmed
              AND starts_with(s.evidence_reference,$3)
              AND EXISTS (SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
                 AND c.event_kind=$4 AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                 AND lower(btrim(c.payload #>> '{Inputs,Authority,Scope,Workspace}'))=ANY($5))
            """, Uuid(key.Job), Uuid(key.Receipt), Text(reference), Small((short)ClarificationEventKind.Registered),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Text, ScopeForms(key.Workspace)));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var state = (ScheduledState)reader.GetInt16(0);
        if (!Enum.IsDefined(state)) throw new InvalidDataException("Unknown recovery state.");
        return new(key, state, new(reader.GetDateTime(1)));
    }
}
