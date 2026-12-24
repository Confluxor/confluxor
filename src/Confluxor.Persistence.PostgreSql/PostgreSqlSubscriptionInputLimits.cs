using System.Data;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : ISubscriptionInputLimitConfiguration
{
    private const string InputCeilingTable = "orchestration.subscription_input_ceiling_events";

    private static async Task<SubscriptionInputLimitState> ReadInputCeilings(Session db, Guid deployment, CancellationToken token, long throughRevision = long.MaxValue)
    {
        using var command = db.Command($"""
            SELECT DISTINCT ON (provider_ref) provider_ref,maximum_words,maximum_serialized_bytes,revision
            FROM {InputCeilingTable} WHERE deployment_id=$1 AND revision <= $2 ORDER BY provider_ref,revision DESC
            """, Uuid(deployment), Big(throughRevision));
        await using var reader = await command.ExecuteReaderAsync(token);
        var ceilings = new List<SubscriptionInputCeiling>();
        long revision = 0;
        while (await reader.ReadAsync(token))
        {
            var entry = new SubscriptionInputCeiling(reader.GetString(0), new(reader.GetInt32(1), reader.GetInt32(2)));
            if (!entry.Limits.ValidStoredOverride || !WorkspaceProviderPolicy.ValidProvider(entry.Provider))
                throw new InvalidDataException("Invalid stored subscription input limits.");
            ceilings.Add(entry);
            revision = Math.Max(revision, reader.GetInt64(3));
        }
        return new(revision, ceilings.ToArray());
    }

    public Task<SubscriptionInputLimitState> ReadSubscriptionInputLimitsAsync(Guid deployment, CancellationToken token, long? throughRevision = null) =>
        ReadAsync((db, ct) => ReadInputCeilings(db, deployment, ct, throughRevision ?? long.MaxValue), token);

    public Task<SubscriptionInputLimits> ResolveSubscriptionInputLimitsAsync(Guid deployment, Guid workspace, string provider,
        SubscriptionInputLimits baseline, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            var ceilings = await ReadInputCeilings(db, deployment, ct);
            var ceiling = ceilings.Ceilings.SingleOrDefault(row => row.Provider == provider)?.Limits ?? baseline;
            var policy = await ReadProviderPolicyAsync(db, workspace, ct);
            return policy?.EffectiveSubscriptionInputLimits(provider, ceiling) ?? ceiling;
        }, token);

    public Task<int> ChangeSubscriptionInputLimitsAsync(Guid deployment, Guid actor, string grantRevision,
        SubscriptionInputLimitChange change, Func<bool> current, CancellationToken token)
    {
        if (deployment == Guid.Empty || actor == Guid.Empty || change.Operation == Guid.Empty ||
            change.ExpectedRevision is < 0 or long.MaxValue || !WorkspaceProviderPolicy.ValidRevision(grantRevision) ||
            !WorkspaceProviderPolicy.ValidProvider(change.Provider) || !change.Limits.ValidStoredOverride)
            throw new ArgumentException("Invalid subscription input limit change.");
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // Serialize with workspace policy, scheduling and the provider handoff.
            await CheckSchedulingFormatAsync(db, true, ct);
            if (!current()) return 404;
            bool replay;
            using (var lookup = db.Command($"""
                SELECT revision,actor_id,provider_ref,maximum_words,maximum_serialized_bytes
                FROM {InputCeilingTable} WHERE deployment_id=$1 AND operation_id=$2
                """, Uuid(deployment), Uuid(change.Operation)))
            {
                await using var reader = await lookup.ExecuteReaderAsync(ct);
                replay = await reader.ReadAsync(ct);
                if (replay && (reader.GetInt64(0) != change.ExpectedRevision + 1 || reader.GetGuid(1) != actor ||
                    reader.GetString(2) != change.Provider || reader.GetInt32(3) != change.Limits.MaximumWords ||
                    reader.GetInt32(4) != change.Limits.MaximumSerializedBytes))
                    return 409;
            }
            if (!replay)
            {
                var state = await ReadInputCeilings(db, deployment, ct);
                if (state.Revision != change.ExpectedRevision) return 409;
                await RequireOneAsync(db, $"""
                    INSERT INTO {InputCeilingTable}
                        (deployment_id,revision,operation_id,actor_id,provider_ref,maximum_words,maximum_serialized_bytes,recorded_at)
                    VALUES ($1,$2,$3,$4,$5,$6,$7,clock_timestamp())
                    """, ct, Uuid(deployment), Big(change.ExpectedRevision + 1), Uuid(change.Operation), Uuid(actor),
                    Text(change.Provider), Int(change.Limits.MaximumWords), Int(change.Limits.MaximumSerializedBytes));
            }
            var now = await DirectoryClockAsync(db, ct);
            var canonical = FormattableString.Invariant(
                $"subscription-input-ceiling-v1\n{deployment:D}\n{change.Operation:D}\n{change.ExpectedRevision}\n{change.Provider}\n{change.Limits.MaximumWords}\n{change.Limits.MaximumSerializedBytes}");
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            await AppendOperationalEventsAsync(db, [SecurityEvent(SecurityDecision.AuthorityAllowed, null, null, null, null, null, now) with
            {
                Governance = new(GovernanceRule.DeploymentControls, replay ? GovernanceOutcome.Replayed : GovernanceOutcome.Changed,
                    change.Operation, actor, digest, grantRevision, Deployment: deployment)
            }], ct);
            if (!current()) return 404;
            ct.ThrowIfCancellationRequested();
            committing();
            await transaction.CommitAsync(ct);
            return 200;
        }, token);
    }
}
