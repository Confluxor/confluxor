using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IInstallationStopPolicyStore
{
    private const string StopColumns = "version,operation_id,actor_id,action,source_version,base_revision,admission_enabled,dispatch_enabled,publication_enabled,disabled_providers";

    public Task<InstallationControlState> ReadStopPolicyAsync(Guid deployment, CancellationToken token)
    {
        if (deployment == Guid.Empty) throw new ArgumentException("A deployment is required.");
        return ReadAsync((db, ct) => StopState(db, deployment, ct), token);
    }

    private static async Task<InstallationControlState> StopState(Session db, Guid deployment, CancellationToken token)
    {
        using var command = db.Command($"(SELECT false AS selected,{StopColumns} FROM orchestration.installation_stop_policy WHERE deployment_id=$1 ORDER BY version DESC LIMIT 1) " +
            $"UNION ALL (SELECT true AS selected,{StopColumns} FROM orchestration.installation_stop_policy WHERE deployment_id=$1 AND action IN (2,3) ORDER BY version DESC LIMIT 33)", Uuid(deployment));
        await using var reader = await command.ExecuteReaderAsync(token);
        InstallationControlEvent? latest = null, selected = null;
        var selectedRows = new List<InstallationControlEvent>();
        while (await reader.ReadAsync(token))
        {
            var value = StopEvent(reader, 1);
            if (reader.GetBoolean(0)) selectedRows.Add(value); else latest = value;
        }
        selected = selectedRows.MaxBy(entry => entry.Version);
        var previous = selectedRows.Where(entry => entry.Version != selected?.Version).Select(entry => entry.Version).OrderDescending();
        return new(latest?.Version ?? 0, selected, latest) { RollbackVersions = selected == null ? [] : [.. previous, 0] };
    }

    private static InstallationControlEvent StopEvent(NpgsqlDataReader reader, int offset)
    {
        var value = new InstallationStopPolicy(reader.GetBoolean(offset + 6), reader.GetBoolean(offset + 7),
            reader.GetBoolean(offset + 8), reader.GetFieldValue<string[]>(offset + 9));
        if (!value.Valid) throw new InvalidDataException("Invalid stored operational policy.");
        return new(reader.GetInt64(offset), reader.GetGuid(offset + 1), reader.GetGuid(offset + 2),
            (InstallationControlAction)reader.GetInt16(offset + 3), reader.GetInt64(offset + 4), reader.GetString(offset + 5), value);
    }

    public async Task<(int Status, InstallationControlEvent? Event)> ChangeStopPolicyAsync(Guid deployment, Guid actor,
        string grantRevision, InstallationStopPolicy baseline, InstallationControlCommand command, Func<bool> current, CancellationToken token)
    {
        if (deployment == Guid.Empty || actor == Guid.Empty || grantRevision.Length != 64 || !grantRevision.All(char.IsAsciiHexDigit))
            throw new ArgumentException("A deployment, actor and current grant digest are required.");
        try
        {
            return await UseAsync(async (connection, committing, ct) =>
            {
                await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
                var db = new Session(connection, transaction);
                // All writers for this deployment take the same transaction lock, including its first insert.
                await db.ExecuteAsync("SELECT pg_advisory_xact_lock(1869767523, hashtext($1))", ct, Text(deployment.ToString("D")));
                if (!current()) throw new StopAuthorityWithdrawn();
                var state = await StopState(db, deployment, ct);
                async Task<InstallationControlEvent?> Lookup(string selector, NpgsqlParameter value)
                {
                    using var lookup = db.Command($"SELECT {StopColumns} FROM orchestration.installation_stop_policy WHERE deployment_id=$1 AND {selector}", Uuid(deployment), value);
                    await using var reader = await lookup.ExecuteReaderAsync(ct);
                    return await reader.ReadAsync(ct) ? StopEvent(reader, 0) : null;
                }
                var prior = await Lookup("operation_id=$2", Uuid(command.Operation));
                var source = command.SourceVersion == 0 ? null : await Lookup("version=$2", Big(command.SourceVersion));
                var result = InstallationStopPolicyTransitions.Decide(baseline, state, prior, source, actor, command);
                if (result is { Status: 201, Event: { } accepted })
                {
                    var v = accepted.Value;
                    await RequireOneAsync(db, """
                        INSERT INTO orchestration.installation_stop_policy(deployment_id,version,operation_id,actor_id,action,source_version,
                            base_revision,admission_enabled,dispatch_enabled,publication_enabled,disabled_providers)
                        VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
                        """, ct, Uuid(deployment), Big(accepted.Version), Uuid(accepted.Operation), Uuid(actor), Small((short)accepted.Action),
                        Big(accepted.SourceVersion), Text(accepted.BaseRevision), Param(NpgsqlDbType.Boolean, v.AdmissionEnabled),
                        Param(NpgsqlDbType.Boolean, v.DispatchEnabled), Param(NpgsqlDbType.Boolean, v.PublicationEnabled),
                        Param(NpgsqlDbType.Array | NpgsqlDbType.Text, v.DisabledProviders));
                }
                var outcome = result.Status switch
                {
                    201 => GovernanceOutcome.Changed,
                    200 => GovernanceOutcome.Replayed,
                    409 => GovernanceOutcome.Conflict,
                    _ => GovernanceOutcome.Denied
                };
                var clock = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct) ?? throw new InvalidOperationException());
                var allowed = result.Status is 200 or 201;
                await AppendOperationalEventsAsync(db, [SecurityEvent(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied,
                    null,null,null,null,null,new DateTimeOffset(clock)) with {
                    Governance = new(GovernanceRule.DeploymentControls,outcome,command.Operation,actor,
                        result.Event?.Value.Revision ?? baseline.Revision,grantRevision,Deployment:deployment) }], ct);
                if (!current()) throw new StopAuthorityWithdrawn();
                committing();
                await transaction.CommitAsync(ct);
                return result;
            }, token);
        }
        catch (StopAuthorityWithdrawn)
        {
            await RecordGovernanceDecisionAsync(new(GovernanceRule.DeploymentControls, GovernanceOutcome.Denied, command.Operation, actor,
                baseline.Revision, grantRevision, Deployment: deployment), SecurityDecision.AuthorizationDenied, token);
            return (403, null);
        }
    }

    private sealed class StopAuthorityWithdrawn : Exception;
}
