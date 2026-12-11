using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Npgsql;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IDraftSchedulingReader, IPublishedDraftReceiptReader
{
    public Task<WorkspaceProjection.PublishedReceipt?> ReadPublishedReceiptAsync(Guid workspace, Guid task, Guid reviewer,
        Guid run, string digest, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadPublishedReceiptAsync(db, workspace, task, reviewer, run, digest, ct), token);

    private static async Task<WorkspaceProjection.PublishedReceipt?> ReadPublishedReceiptAsync(Session db, Guid workspace,
        Guid task, Guid reviewer, Guid run, string digest, CancellationToken ct)
    {
        if (await ReadEngineeringPresentationWindowAsync(db, workspace, task, reviewer, run, ct) is not { } current)
            return null;
        var checkpoint = await ReadCheckpointEventAsync(db, run, false, ct);
        var member = await CurrentMembershipAsync(db, workspace, reviewer, ct);
        var history = await ReadDraftRowsAsync(db, digest, ct);
        if (checkpoint?.Inputs.EngineeringIntent is not null &&
            (history.Intents is not [var intent] ||
             await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", ct) is not true ||
             await ReadCurrentRemoteDraftEvidenceAsync(db, run, ct) != intent.Manifest.AcceptedEvidence))
            return null;
        return PublishedDraftReceipt.Bind(workspace, task, reviewer, run, digest, current.Authority,
            current.Until, checkpoint, member, history);
    }

    public Task<DraftSchedulingHistory> ReadDraftHistoryAsync(string digest, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(digest);
        return UseAsync(async (connection, _, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, tx);
            await CheckSchedulingFormatAsync(db, false, ct);
            var result = await ReadDraftRowsAsync(db, digest, ct);
            await tx.RollbackAsync(ct);
            return result;
        }, token);
    }

    private static async Task<DraftSchedulingHistory> ReadDraftRowsAsync(Session db, string? digest, CancellationToken token)
    {
        NpgsqlCommand DraftRows(string sql, string order) => digest is null ? db.Command(sql + order) :
            db.Command(sql + " WHERE digest=$1" + order, Text(digest));
        var events = ImmutableArray.CreateBuilder<DraftPublicationEvent>();
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.draft_publication_events') IS NOT NULL", token) is true)
        {
            using var command = DraftRows("SELECT digest, has_receipt, payload::text FROM orchestration.draft_publication_events", " ORDER BY digest, has_receipt");
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var item = JsonSerializer.Deserialize(reader.GetString(2), SchedulingTypes.DraftPublicationEvent);
                if (item is null || item.Digest != reader.GetString(0) || (item.Receipt is not null) != reader.GetBoolean(1))
                    throw new InvalidOperationException("Invalid draft publication event.");
                events.Add(item);
            }
        }
        var intents = ImmutableArray.CreateBuilder<DraftPublicationIntent>();
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.draft_publication_intents') IS NOT NULL", token) is true)
        {
            using var command = DraftRows("SELECT digest, job_id, payload::text FROM orchestration.draft_publication_intents", "");
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var intent = JsonSerializer.Deserialize(reader.GetString(2), SchedulingTypes.DraftPublicationIntent);
                if (intent is null || intent.Manifest.Run != reader.GetGuid(1) || intent.Digest != reader.GetString(0) ||
                    intent.Manifest.Seal() != intent.Digest) throw new InvalidOperationException("Invalid draft publication intent.");
                intents.Add(intent);
            }
        }
        var continuations = ImmutableArray.CreateBuilder<DraftContinuationEvent>();
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.draft_publication_continuations') IS NOT NULL", token) is true)
        {
            using var command = DraftRows("SELECT digest, stage FROM orchestration.draft_publication_continuations", " ORDER BY digest, stage");
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                continuations.Add(new(reader.GetString(0), (DraftContinuationStage)reader.GetInt16(1)));
        }
        return new(intents.ToImmutable(), events.ToImmutable()) { Continuations = continuations.ToImmutable() };
    }
}
