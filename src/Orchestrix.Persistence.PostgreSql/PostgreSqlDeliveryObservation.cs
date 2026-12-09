using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOperationalDeliveryObservationReader
{
    public Task<OperationalDeliveryObservation?> ReadDeliveryObservationAsync(Guid workspace, Guid destination, CancellationToken token)
    {
        ValidateId(workspace);
        ValidateId(destination);
        return ReadAsync<OperationalDeliveryObservation?>(async (db, ct) =>
        {
            using var command = db.Command("""
                SELECT statement_timestamp(), c.expired, EXISTS(
                    SELECT FROM observability.operational_events e
                    WHERE e.workspace_id=c.workspace_id AND e.sequence>c.cursor_value)
                FROM observability.operational_consumers c
                WHERE c.workspace_id=$1 AND c.destination_id=$2
                """, Uuid(workspace), Uuid(destination));
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct)
                ? new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt64(1), reader.GetBoolean(2))
                : null;
        }, token);
    }
}
