using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IProviderRegistrationChangeStore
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

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current,
        CancellationToken token) => ChangeGenerationAsync(deployment, actor, grantRevision, inventory, command, null, current, token);

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeProviderRegistrationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        ProviderRegistrationEvidence evidence, Func<bool> current, CancellationToken token)
    {
        if (!EngineeringGenerationInventory.Digest(evidence.RequestDigest) ||
            command.Action == InstallationControlAction.Stage && evidence.DeclarationDigest != null ||
            command.Action == InstallationControlAction.Activate && !EngineeringGenerationInventory.Digest(evidence.DeclarationDigest) ||
            command.Action is not (InstallationControlAction.Stage or InstallationControlAction.Activate))
            throw new ArgumentException("Exact registration evidence is required.", nameof(evidence));
        return ChangeGenerationAsync(deployment, actor, grantRevision, inventory, command, evidence, current, token);
    }

    private async Task<(int Status, EngineeringGenerationEvent? Event)> ChangeGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        ProviderRegistrationEvidence? registration, Func<bool> current, CancellationToken token)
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
                Task<object?> HasRegistration(Guid operation, string digest) => db.ScalarAsync("""
                    SELECT EXISTS(SELECT FROM observability.operational_events WHERE workspace_id=$1 AND kind='security-decision'
                      AND governance->>'deployment'=$2 AND governance->>'actor'=$3 AND governance->>'request'=$4
                      AND governance->>'artifactDigest'=$5 AND governance->>'outcome'=$6 AND governance->>'rule'=$7)
                    """, ct, Uuid(Guid.Empty), Text(deployment.ToString("D")), Text(actor.ToString("D")), Text(operation.ToString("D")),
                    Text(digest), Text(((int)GovernanceOutcome.Changed).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    Text(((int)GovernanceRule.DeploymentControls).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                var matches = registration == null ||
                    (prior != null && await HasRegistration(prior.Operation, registration.RequestDigest) is true ||
                    prior == null && (registration.DeclarationDigest == null ||
                        source != null && await HasRegistration(source.Operation, registration.DeclarationDigest) is true));
                var result = matches ? inventory.Decide(state, prior, source, actor, command) : (Status: 409, Event: (EngineeringGenerationEvent?)null);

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
                        registration?.RequestDigest ?? result.Event?.Generation.Revision ?? inventory.Revision,grantRevision,Deployment:deployment) }], ct);
                if (result is { Status: 201, Event: { } selection } && !inventory.SelectionCurrent(selection.Generation))
                    throw new GenerationSelectionWithdrawn();
                if (!current()) throw new GenerationAuthorityWithdrawn();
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
