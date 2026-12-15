using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringSchedulingReads
{
    private Task<T> ReadEngineeringAsync<T>(Func<Session, CancellationToken, Task<T>> read, CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            return await read(db, ct);
        }, token);

    public Task<PriorEngineeringStage?> ReadPriorStageAsync(string referencePrefix, CancellationToken token)
    {
        // work_reference has C collation. The next ASCII byte after ':' bounds this whole role prefix.
        if (!referencePrefix.EndsWith(':')) throw new ArgumentException("Invalid stage reference prefix.", nameof(referencePrefix));
        return ReadEngineeringAsync<PriorEngineeringStage?>(async (db, ct) =>
        {
            using var command = db.Command("""
                SELECT job_id,work_reference FROM orchestration.scheduled_jobs
                WHERE work_reference >= $1 AND work_reference < $2 LIMIT 2
                """, Text(referencePrefix), Text(referencePrefix[..^1] + ";"));
            await using var rows = await command.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) return null;
            var stage = new PriorEngineeringStage(rows.GetGuid(0), rows.GetString(1));
            if (await rows.ReadAsync(ct)) throw new InvalidOperationException("Ambiguous generated stage identity.");
            return stage;
        }, token);
    }

    public Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid run, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadEngineeringRunAsync(db, run, ct), token);

    private static async Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Session db, Guid run, CancellationToken ct)
    {
        var job = await ReadAuthorityJobAsync(db, run, ct);
        var current = await ReadCheckpointEventAsync(db, run, false, ct);
        new JobCheckpoint(job, current, null, []).Validate();
        if (job?.DispatchId is not { } dispatch) return new(job, current, false, false, null);
        using var command = db.Command("""
            SELECT EXISTS(SELECT FROM accounting.settlement_events
                WHERE job_id=$1 AND terminal_confirmed AND evidence_reference=$2),
                EXISTS(SELECT FROM accounting.settlement_events
                WHERE job_id=$1 AND terminal_confirmed AND evidence_reference LIKE 'execution:%' AND lower(evidence_reference)<>$2),
                (SELECT evidence_reference FROM accounting.settlement_events
                WHERE job_id=$1 AND terminal_confirmed ORDER BY event_id DESC LIMIT 1)
            """, Uuid(run), Text($"execution:{dispatch:N}"));
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new InvalidOperationException("Missing settlement projection.");
        return new(job, current, rows.GetBoolean(0), rows.GetBoolean(1), OptionalText(rows, 2));
    }

    public async Task<(Guid Dispatch, WorkflowMode Mode)?> ReadAuthorizedOutputAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token) =>
        await ReadAuthorizedOutputEvidenceAsync(workspace, task, requester, run, token) is { } accepted
            ? (accepted.Dispatch, accepted.Mode) : null;

    public Task<EngineeringOutputAuthority?> ReadAuthorizedOutputEvidenceAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token) =>
        ReadEngineeringAsync<EngineeringOutputAuthority?>(async (db, ct) =>
        {
            var source = await ReadAuthoritySourceAsync(db, task, ct);
            if (source is null || source.Registration.Key.Workspace != workspace) return null;
            var members = await ReadSourceMembersAsync(db, workspace, source, requester, ct);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            var authority = SchedulingTransaction.ResolveBacklogAuthority(workspace, task, requester,
                source, members, new DateTimeOffset(now));
            if (authority is null) return null;
            return (await ReadEngineeringRunAsync(db, run, ct)).AuthorizeOutputEvidence(authority);
        }, token);
}
