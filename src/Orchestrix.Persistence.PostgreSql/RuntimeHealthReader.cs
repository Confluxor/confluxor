using Npgsql;

namespace Orchestrix.Persistence.PostgreSql;

public sealed record SchedulerHealth(long Queued, long ActiveLeases, long Running, long Paused,
    long Reconciliation, long Cancelled, long RetryClaims, double? OldestEligibleSeconds, long ExpiredLeases,
    long DatabaseBytes, long? DatabaseConnections, bool OperationalSchemaReady)
{
    public IReadOnlyDictionary<string,long> ProviderLeases { get; init; } = new Dictionary<string,long>();
}

/// <summary>Instance-operator aggregates on the existing verified runtime connection. No provider calls.</summary>
public static class RuntimeHealthReader
{
    public static async Task<SchedulerHealth> ReadAsync(PostgreSqlConnectionSource source, string[] providers, CancellationToken token)
    {
        if (providers.Length > 128) throw new ArgumentOutOfRangeException(nameof(providers));
        await using var checkout = await source.OpenRuntimeCheckoutAsync(token);
        var connection = checkout.Connection;
        const string query = """
            SELECT count(*) FILTER (WHERE state IN (0,1)), count(*) FILTER (WHERE lease_expires_at > now()),
                count(*) FILTER (WHERE state IN (2,3)), count(*) FILTER (WHERE state=8),
                count(*) FILTER (WHERE state=4), count(*) FILTER (WHERE state=6),
                coalesce(sum(greatest(claims-1,0)),0),
                extract(epoch FROM now()-min(eligible_at) FILTER (WHERE state IN (0,1) AND eligible_at<=now()))::float8,
                count(*) FILTER (WHERE state IN (2,3) AND lease_expires_at<=now()),
                pg_database_size(current_database()), (SELECT numbackends FROM pg_catalog.pg_stat_database WHERE datname=current_database()),
                to_regclass('observability.operational_events') IS NOT NULL AND to_regclass('observability.incident_transitions') IS NOT NULL
            FROM orchestration.scheduled_jobs
            """;
        await using var command = new NpgsqlCommand(query, connection) { CommandTimeout = 3 };
        await using var reader = await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        var health = new SchedulerHealth(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.IsDBNull(7) ? null : reader.GetDouble(7),
            reader.GetInt64(8), reader.GetInt64(9), reader.IsDBNull(10) ? null : reader.GetInt32(10), reader.GetBoolean(11));
        await reader.CloseAsync();
        var leases = new Dictionary<string,long>(StringComparer.Ordinal);
        if (providers.Length > 0)
        {
            await using var capacity = new NpgsqlCommand("""
                SELECT provider_id, count(*) FROM orchestration.scheduled_jobs
                WHERE provider_id=ANY($1) AND state IN (2,3) AND lease_expires_at>now() GROUP BY provider_id
                """, connection) { CommandTimeout = 3 };
            capacity.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array |
                NpgsqlTypes.NpgsqlDbType.Text, Value = providers });
            await using var rows = await capacity.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token)) leases.Add(rows.GetString(0), rows.GetInt64(1));
        }
        return health with { ProviderLeases = leases };
    }
}

public sealed record PoolObservation(long? Idle, long? Used, long? Maximum);

/// <summary>Read only the pinned driver's connection gauges for this explicitly named runtime pool.</summary>
public sealed class RuntimePoolObserver : IDisposable
{
    private readonly System.Diagnostics.Metrics.MeterListener listener = new();
    private readonly string pool;
    private long? idle, used, maximum;

    public RuntimePoolObserver(PostgreSqlConnectionSource source)
    {
        pool = source.Purpose.ToString();
        listener.InstrumentPublished = (instrument, subscriber) =>
        {
            if (instrument.Meter.Name == "Npgsql" &&
                instrument.Name is "db.client.connection.count" or "db.client.connection.max")
                subscriber.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Capture(instrument.Name, value, tags));
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Capture(instrument.Name, value, tags));
        listener.Start();
    }

    private void Capture(string name, long value, ReadOnlySpan<KeyValuePair<string,object?>> tags)
    {
        bool matching = false;
        string? state = null;
        foreach (var pair in tags)
        {
            if (pair.Key == "db.client.connection.pool.name") matching = Equals(pair.Value, pool);
            if (pair.Key == "state") state = pair.Value as string;
        }
        if (!matching || value < 0) return;
        if (name == "db.client.connection.max") maximum = value;
        else if (state == "used") used = value;
        else if (state == "idle") idle = value;
    }

    public PoolObservation Read()
    {
        idle = used = maximum = null;
        listener.RecordObservableInstruments();
        return new(idle, used, maximum);
    }

    public void Dispose() => listener.Dispose();
}
