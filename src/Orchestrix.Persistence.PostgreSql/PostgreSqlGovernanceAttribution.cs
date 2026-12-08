using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IGovernanceDecisionJournal, IDispatchGovernanceJournal, IScopedGovernanceJournal
{
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification,
        CancellationToken token) =>
        RecordSecurityDecisionAsync(classification, decision, token);

    public Task RecordDispatchEvaluationAsync(OperationalEvent evaluation, CancellationToken token)
    {
        if (evaluation.Kind != "dispatch-input" || evaluation.Governance is not { Rule: GovernanceRule.DispatchAuthority } ||
            evaluation.Dispatch is null)
            throw new ArgumentException("A scoped dispatch evaluation is required.", nameof(evaluation));

        return AppendGovernanceAsync(evaluation, token);
    }

    public Task AppendGovernanceAsync(OperationalEvent entry, CancellationToken token)
    {
        if (entry.Governance is null) throw new ArgumentException("Typed governance evidence is required.", nameof(entry));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            await AppendOperationalEventsAsync(db, [entry with { ObservedAt = new DateTimeOffset(now) }], ct);
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }

    private static string SerializeAttribution(GovernanceAttribution decision)
    {
        if (decision.Request == Guid.Empty || decision.Actor == Guid.Empty || decision.Workspace == Guid.Empty ||
            decision.Recipient == Guid.Empty ||
            !Enum.IsDefined(decision.Rule) || !Enum.IsDefined(decision.Outcome) ||
            (decision.Resource is { } resource && !Enum.IsDefined(resource)) ||
            (decision.CapacityScope is { } scope && !Enum.IsDefined(scope)) ||
            (decision.Adapter is { } adapter && !Enum.IsDefined(adapter)) ||
            !Digest(decision.ArtifactDigest) || !Digest(decision.PolicyDigest) ||
            decision.PrivilegedEffect is { } effect && (decision.Rule != GovernanceRule.GuardrailEligibility ||
                effect.RegistryVersion != 1 || effect.RegistryEpoch < 1 || effect.RuleVersion < 1 ||
                !Identifier(effect.Rule) || !Identifier(effect.Operation) || effect.Exposure is < 1 or > 2 ||
                effect.MaximumUsd < 0 || effect.ExpiresAt.Offset != TimeSpan.Zero || effect.Restoration != 1 ||
                !Digest(effect.ReasonSha256) || effect.ResourceId is null || effect.ResourceId == Guid.Empty ||
                effect.ResourceKind is null or < 1 or > 4) ||
            decision.WarningVersion is < 1 || decision.Acknowledged.HasValue && !decision.WarningVersion.HasValue)
            throw new ArgumentException("Invalid governance attribution.", nameof(decision));
        return JsonSerializer.Serialize(decision, GovernanceAttributionJson.Default.GovernanceAttribution);

        static bool Digest(string? value) => value is null || value.Length == 64 && value.All(char.IsAsciiHexDigit);
        static bool Identifier(string? value) => value is { Length: > 0 and <= 80 } && char.IsAsciiLetterLower(value[0]) &&
            value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(GovernanceAttribution))]
internal sealed partial class GovernanceAttributionJson : JsonSerializerContext;
