using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IGovernanceDecisionJournal
{
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification,
        CancellationToken token) =>
        RecordSecurityDecisionAsync(classification, decision, token);

    private static string SerializeAttribution(GovernanceAttribution decision)
    {
        if (decision.Request == Guid.Empty || decision.Actor == Guid.Empty ||
            !Enum.IsDefined(decision.Rule) || !Enum.IsDefined(decision.Outcome) ||
            !Digest(decision.ArtifactDigest) || !Digest(decision.PolicyDigest) ||
            decision.WarningVersion is < 1 || decision.Acknowledged.HasValue && !decision.WarningVersion.HasValue)
            throw new ArgumentException("Invalid governance attribution.", nameof(decision));
        return JsonSerializer.Serialize(decision, GovernanceAttributionJson.Default.GovernanceAttribution);

        static bool Digest(string? value) => value is null || value.Length == 64 && value.All(char.IsAsciiHexDigit);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(GovernanceAttribution))]
internal sealed partial class GovernanceAttributionJson : JsonSerializerContext;
