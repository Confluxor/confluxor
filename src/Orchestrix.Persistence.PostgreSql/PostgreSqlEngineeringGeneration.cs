using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IProviderRegistrationChangeStore, IEngineeringRoutingChangeStore, IEngineeringExecutionChangeStore, ITelemetryProfileStore
{
    private const string EngineeringGenerationTable = "orchestration.engineering_generation";
    private const string TelemetryProfileTable = "orchestration.telemetry_profiles";
    private const string GenerationColumns = "version,operation_id,actor_id,action,source_version,inventory_revision,generation_id,generation_revision";

    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token)
    {
        if (deployment == Guid.Empty) throw new ArgumentException("A deployment is required.");
        return ReadAsync((db, ct) => GenerationState(db, deployment, EngineeringGenerationTable, ct), token);
    }

    public Task<EngineeringGenerationState> ReadTelemetryProfilesAsync(Guid deployment, CancellationToken token)
    {
        if (deployment == Guid.Empty) throw new ArgumentException("A deployment is required.");
        return ReadAsync((db, ct) => GenerationState(db, deployment, TelemetryProfileTable, ct), token);
    }

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeTelemetryProfileAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        string requestDigest, Func<bool> current, CancellationToken token)
    {
        if (!EngineeringGenerationInventory.Digest(requestDigest))
            throw new ArgumentException("An exact telemetry profile request digest is required.");
        return ChangeGenerationAsync(deployment, actor, grantRevision, inventory, command,
            new(GovernanceRule.TelemetryConfigurationAuthority, requestDigest, null), current, token, TelemetryProfileTable);
    }

    private static async Task<EngineeringGenerationState> GenerationState(Session db, Guid deployment, string table, CancellationToken token)
    {
        using var command = db.Command($"(SELECT false AS selected,{GenerationColumns} FROM {table} WHERE deployment_id=$1 ORDER BY version DESC LIMIT 1) " +
            $"UNION ALL (SELECT true AS selected,{GenerationColumns} FROM {table} WHERE deployment_id=$1 AND action IN (2,3) ORDER BY version DESC LIMIT 33)", Uuid(deployment));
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
        return ChangeGovernedGenerationAsync(deployment, actor, grantRevision, inventory, command,
            new(GovernanceRule.ProviderRegistrationAuthority, evidence.RequestDigest, evidence.DeclarationDigest), current, token);
    }

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringRoutingAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        EngineeringRoutingConsent consent, Func<bool> current, CancellationToken token) =>
        ChangeGovernedGenerationAsync(deployment, actor, grantRevision, inventory, command,
            new(GovernanceRule.EngineeringRoutingAuthority, consent.RequestDigest, consent.DeclarationDigest), current, token);

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringExecutionAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        EngineeringExecutionConsent consent, Func<bool> current, CancellationToken token) =>
        ChangeGovernedGenerationAsync(deployment, actor, grantRevision, inventory, command,
            new(GovernanceRule.EngineeringExecutionAuthority, consent.RequestDigest, consent.DeclarationDigest), current, token);

    private sealed record GenerationConsent(GovernanceRule Rule, string RequestDigest, string? DeclarationDigest);

    private Task<(int Status, EngineeringGenerationEvent? Event)> ChangeGovernedGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        GenerationConsent consent, Func<bool> current, CancellationToken token)
    {
        if (!EngineeringGenerationInventory.Digest(consent.RequestDigest) ||
            command.Action == InstallationControlAction.Stage && consent.DeclarationDigest != null ||
            command.Action == InstallationControlAction.Activate && !EngineeringGenerationInventory.Digest(consent.DeclarationDigest) ||
            command.Action is not (InstallationControlAction.Stage or InstallationControlAction.Activate))
            throw new ArgumentException("Exact configuration consent is required.", nameof(consent));
        return ChangeGenerationAsync(deployment, actor, grantRevision, inventory, command, consent, current, token);
    }

    private async Task<(int Status, EngineeringGenerationEvent? Event)> ChangeGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        GenerationConsent? consent, Func<bool> current, CancellationToken token, string table = EngineeringGenerationTable)
    {
        if (deployment == Guid.Empty || actor == Guid.Empty || grantRevision.Length != 64 || !grantRevision.All(char.IsAsciiHexDigit))
            throw new ArgumentException("A deployment, actor and current grant digest are required.");
        var rule = consent?.Rule ?? GovernanceRule.DeploymentControls;
        try
        {
            return await UseAsync(async (connection, committing, ct) =>
            {
                await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
                var db = new Session(connection, transaction);
                // All writers for this deployment and profile family share a lock, including the first insert.
                var lockScope = table == TelemetryProfileTable ? $"telemetry-profiles/{deployment:D}" : deployment.ToString("D");
                await db.ExecuteAsync("SELECT pg_advisory_xact_lock(1869767524, hashtext($1))", ct, Text(lockScope));
                if (!current()) throw new GenerationAuthorityWithdrawn();
                var state = await GenerationState(db, deployment, table, ct);
                async Task<EngineeringGenerationEvent?> Lookup(string selector, NpgsqlParameter value)
                {
                    using var lookup = db.Command($"SELECT {GenerationColumns} FROM {table} WHERE deployment_id=$1 AND {selector}", Uuid(deployment), value);
                    await using var reader = await lookup.ExecuteReaderAsync(ct);
                    return await reader.ReadAsync(ct) ? GenerationEvent(reader, 0) : null;
                }
                var prior = await Lookup("operation_id=$2", Uuid(command.Operation));
                var source = command.SourceVersion == 0 ? null : await Lookup("version=$2", Big(command.SourceVersion));
                async Task<bool> IsGovernedDecisionAsync(EngineeringGenerationEvent record, string? digest = null) =>
                    await db.ScalarAsync("""
                        SELECT EXISTS(SELECT FROM observability.operational_events WHERE workspace_id=$1 AND kind='security-decision'
                          AND governance->>'deployment'=$2 AND governance->>'actor'=$3 AND governance->>'request'=$4
                          AND ($5::text IS NULL OR governance->>'artifactDigest'=$5)
                          AND governance->>'outcome'=$6 AND governance->>'rule'=ANY($7))
                        """, ct, Uuid(Guid.Empty), Text(deployment.ToString("D")), Text(record.Actor.ToString("D")),
                        Text(record.Operation.ToString("D")), Text(digest),
                        Text(((int)GovernanceOutcome.Changed).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        Param(NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text, consent == null
                            ? new[] { RuleNumber(GovernanceRule.ProviderRegistrationAuthority), RuleNumber(GovernanceRule.EngineeringRoutingAuthority), RuleNumber(GovernanceRule.EngineeringExecutionAuthority) }
                            : [RuleNumber(consent.Rule)])) is true;
                static string RuleNumber(GovernanceRule value) => ((int)value).ToString(System.Globalization.CultureInfo.InvariantCulture);
                // The broader engineering grants can declare their own generation selection.
                // They cannot consume separately governed configuration consent.
                var matches = consent == null
                    ? (prior == null || !await IsGovernedDecisionAsync(prior)) &&
                        (command.Action != InstallationControlAction.Activate || source == null ||
                            !await IsGovernedDecisionAsync(source))
                    : prior != null ? await IsGovernedDecisionAsync(prior, consent.RequestDigest)
                        : consent.DeclarationDigest == null ||
                            source != null && await IsGovernedDecisionAsync(source, consent.DeclarationDigest);
                var result = matches ? inventory.Decide(state, prior, source, actor, command) : (Status: 409, Event: (EngineeringGenerationEvent?)null);

                if (result is { Status: 201, Event: { } accepted })
                {
                    NpgsqlParameter[] parameters = [Uuid(deployment), Big(accepted.Version), Uuid(accepted.Operation), Uuid(actor),
                        Small((short)accepted.Action), Big(accepted.SourceVersion), Text(accepted.Inventory), Uuid(accepted.Generation.Id),
                        Text(accepted.Generation.Revision)];
                    if (table == TelemetryProfileTable)
                        await RequireOneAsync(db, """
                            INSERT INTO orchestration.telemetry_profiles(deployment_id,version,operation_id,actor_id,action,source_version,
                                inventory_revision,generation_id,generation_revision)
                            VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9)
                            """, ct, parameters);
                    else
                        await RequireOneAsync(db, """
                            INSERT INTO orchestration.engineering_generation(deployment_id,version,operation_id,actor_id,action,source_version,
                                inventory_revision,generation_id,generation_revision)
                            VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9)
                            """, ct, parameters);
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
                    Governance = new(rule,outcome,command.Operation,actor,
                        consent?.RequestDigest ?? result.Event?.Generation.Revision ?? inventory.Revision,grantRevision,Deployment:deployment) }], ct);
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
            await RecordGovernanceDecisionAsync(new(rule, GovernanceOutcome.Denied, command.Operation, actor,
                consent?.RequestDigest ?? inventory.Revision, grantRevision, Deployment: deployment), SecurityDecision.AuthorizationDenied, token);
            return (403, null);
        }
        catch (GenerationSelectionWithdrawn)
        {
            await RecordGovernanceDecisionAsync(new(rule, GovernanceOutcome.Denied, command.Operation, actor,
                consent?.RequestDigest ?? inventory.Revision, grantRevision, Deployment: deployment), SecurityDecision.AuthorizationDenied, token);
            return (422, null);
        }
    }

    private sealed class GenerationAuthorityWithdrawn : Exception;
    private sealed class GenerationSelectionWithdrawn : Exception;
}
