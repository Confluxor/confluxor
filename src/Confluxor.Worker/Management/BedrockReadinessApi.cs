using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Management;

public enum BedrockReadinessAccessStatus
{
    Ok = 200,
    Unauthorized = 401,
    Forbidden = 403,
    ServiceUnavailable = 503
}

public sealed record BedrockReadinessCaller(
    Guid PrincipalId,
    Guid WorkspaceId,
    IReadOnlySet<string> Scopes,
    bool IsVerifiedMember);

public sealed record BedrockReadinessApiResponse(
    BedrockReadinessAccessStatus Status,
    Guid WorkspaceId,
    BedrockReadinessReport? Report,
    string? DenialReason = null);

/// <summary>Read-only management API contract for workspace-scoped AWS Bedrock setup readiness with zero secret disclosure.</summary>
public sealed partial class BedrockReadinessEndpoint
{
    public const string ReadinessRoute = "/api/v1/workspaces/{workspace:guid}/providers/bedrock/readiness";
    public const string ReadScope = "platform:providers:read";

    private static readonly JsonSerializerOptions WireJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly BedrockSetupReadinessEvaluator evaluator;
    private readonly Func<Guid, BedrockReadinessRequest?> workspaceRequestResolver;
    private readonly Func<Guid, Guid, bool> isAuthorizedWorkspaceMember;

    public BedrockReadinessEndpoint(
        BedrockSetupReadinessEvaluator evaluator,
        Func<Guid, BedrockReadinessRequest?> workspaceRequestResolver,
        Func<Guid, Guid, bool> isAuthorizedWorkspaceMember)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(workspaceRequestResolver);
        ArgumentNullException.ThrowIfNull(isAuthorizedWorkspaceMember);
        this.evaluator = evaluator;
        this.workspaceRequestResolver = workspaceRequestResolver;
        this.isAuthorizedWorkspaceMember = isAuthorizedWorkspaceMember;
    }

    public async Task<BedrockReadinessApiResponse> GetReadinessAsync(
        BedrockReadinessCaller? caller,
        Guid targetWorkspaceId,
        CancellationToken cancellationToken = default)
    {
        if (caller is null || caller.PrincipalId == Guid.Empty)
            return new(BedrockReadinessAccessStatus.Unauthorized, targetWorkspaceId, Report: null,
                DenialReason: "Authentication is required.");

        if (targetWorkspaceId == Guid.Empty ||
            !caller.IsVerifiedMember ||
            caller.WorkspaceId != targetWorkspaceId ||
            caller.Scopes is null ||
            !caller.Scopes.Contains(ReadScope) ||
            !isAuthorizedWorkspaceMember(caller.PrincipalId, targetWorkspaceId))
            return new(BedrockReadinessAccessStatus.Forbidden, targetWorkspaceId, Report: null,
                DenialReason: "Caller is not authorized to inspect Bedrock readiness for this workspace.");

        var request = workspaceRequestResolver(targetWorkspaceId);
        if (request is null)
        {
            var notConfigured = new BedrockReadinessReport(
                BedrockSetupState.NotConfigured,
                BedrockSessionState.Missing,
                VerifiedAccountId: null,
                VerifiedRegion: null,
                VerifiedModelId: null,
                RemainingSessionTtl: null,
                LocalAccountingVerified: false,
                CustodyVerified: false,
                ObsoleteCounterConfigDetected: false,
                NonAwsProvidersUnaffected: true,
                Findings: [],
                Guidance:
                [
                    new(BedrockActionScope.ReadOnlyReadiness,
                        "AWS Bedrock is not configured for this workspace; non-AWS providers remain unaffected.",
                        "Configure an eligible Bedrock deployment profile to begin read-only readiness checks.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false)
                ],
                EvaluatedAtUtc: DateTimeOffset.UtcNow);
            return new(BedrockReadinessAccessStatus.Ok, targetWorkspaceId, notConfigured);
        }

        var report = await evaluator.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        return new(BedrockReadinessAccessStatus.Ok, targetWorkspaceId, report);
    }

    public static string SerializeSanitizedJson(BedrockReadinessApiResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var json = JsonSerializer.Serialize(response, WireJsonOptions);
        json = AwsAccessKeyPattern().Replace(json, "[REDACTED]");
        json = AwsSessionTokenPattern().Replace(json, "[REDACTED]");
        return json;
    }

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[A-Z0-9_]{12,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AwsAccessKeyPattern();

    [GeneratedRegex(@"FwoGZXIvYXdz[A-Za-z0-9/+=_\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex AwsSessionTokenPattern();
}
