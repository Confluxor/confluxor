using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringGenerationStore
{
    private const string GenerationColumns = "version,operation_id,actor_id,action,source_version,inventory_revision,generation_id,generation_revision";

    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token)
    {
        if (deployment == Guid.Empty) throw new ArgumentException("A deployment is required.");
        return ReadAsync((db, ct) => GenerationState(db, deployment, ct), token);
    }

    private static async Task<EngineeringGenerationState> GenerationState(Session db, Guid deployment, CancellationToken token)
    {
        using var command = db.Command($"(SELECT false AS selected,{GenerationColumns} FROM orchestration.engineering_generation WHERE deployment_id=$1 ORDER BY version DESC LIMIT 1) " +
            $"UNION ALL (SELECT true AS selected,{GenerationColumns} FROM orchestration.engineering_generation WHERE deployment_id=$1 AND action IN (2,3) ORDER BY version DESC LIMIT 33)", Uuid(deployment));
        await using var reader = await command.ExecuteReaderAsync(token);
        EngineeringGenerationEvent? latest = null, selected = null;
        var selectedRows = new List<EngineeringGenerationEvent>();
        while (await reader.ReadAsync(token))
        {
            var value = GenerationEvent(reader, 1);
            if (reader.GetBoolean(0)) selectedRows.Add(value); else latest = value;
        }
        selected = selectedRows.MaxBy(entry => entry.Version);
        var previous = selectedRows.Where(entry => entry.Version != selected?.Version).OrderByDescending(entry => entry.Version).ToArray();
        return new(latest?.Version ?? 0, selected, latest, previous);
    }

    private static EngineeringGenerationEvent GenerationEvent(NpgsqlDataReader reader, int offset)
    {
        var value = new EngineeringGeneration(reader.GetGuid(offset + 6), reader.GetString(offset + 7));
        if (value.Id == Guid.Empty || !EngineeringGenerationInventory.Digest(value.Revision))
            throw new InvalidDataException("Invalid stored engineering generation.");
        return new(reader.GetInt64(offset), reader.GetGuid(offset + 1), reader.GetGuid(offset + 2),
            (InstallationControlAction)reader.GetInt16(offset + 3), reader.GetInt64(offset + 4), reader.GetString(offset + 5), value);
    }

    public async Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current, CancellationToken token)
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
                await db.ExecuteAsync("SELECT pg_advisory_xact_lock(1869767524, hashtext($1))", ct, Text(deployment.ToString("D")));
                if (!current()) throw new GenerationAuthorityWithdrawn();
                var state = await GenerationState(db, deployment, ct);
                async Task<EngineeringGenerationEvent?> Lookup(string selector, NpgsqlParameter value)
                {
                    using var lookup = db.Command($"SELECT {GenerationColumns} FROM orchestration.engineering_generation WHERE deployment_id=$1 AND {selector}", Uuid(deployment), value);
                    await using var reader = await lookup.ExecuteReaderAsync(ct);
                    return await reader.ReadAsync(ct) ? GenerationEvent(reader, 0) : null;
                }
                var prior = await Lookup("operation_id=$2", Uuid(command.Operation));
                var source = command.SourceVersion == 0 ? null : await Lookup("version=$2", Big(command.SourceVersion));
                var result = inventory.Decide(state, prior, source, actor, command);
                if (result is { Status: 201, Event: { } accepted })
                {
                    await RequireOneAsync(db, """
                        INSERT INTO orchestration.engineering_generation(deployment_id,version,operation_id,actor_id,action,source_version,
                            inventory_revision,generation_id,generation_revision)
                        VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9)
                        """, ct, Uuid(deployment), Big(accepted.Version), Uuid(accepted.Operation), Uuid(actor), Small((short)accepted.Action),
                        Big(accepted.SourceVersion), Text(accepted.Inventory), Uuid(accepted.Generation.Id), Text(accepted.Generation.Revision));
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
                        result.Event?.Generation.Revision ?? inventory.Revision,grantRevision,Deployment:deployment) }], ct);
                if (!current()) throw new GenerationAuthorityWithdrawn();
                if (result is { Status: 201, Event: { } selection } && !inventory.SelectionCurrent(selection.Generation))
                    throw new GenerationSelectionWithdrawn();
                committing();
                await transaction.CommitAsync(ct);
                return result;
            }, token);
        }
        catch (GenerationAuthorityWithdrawn)
        {
            await RecordGovernanceDecisionAsync(new(GovernanceRule.DeploymentControls, GovernanceOutcome.Denied, command.Operation, actor,
                inventory.Revision, grantRevision, Deployment: deployment), SecurityDecision.AuthorizationDenied, token);
            return (403, null);
        }
        catch (GenerationSelectionWithdrawn)
        {
            await RecordGovernanceDecisionAsync(new(GovernanceRule.DeploymentControls, GovernanceOutcome.Denied, command.Operation, actor,
                inventory.Revision, grantRevision, Deployment: deployment), SecurityDecision.AuthorizationDenied, token);
            return (422, null);
        }
    }

    private sealed class GenerationAuthorityWithdrawn : Exception;
    private sealed class GenerationSelectionWithdrawn : Exception;
}
