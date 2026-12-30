using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Confluxor.Core;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

public enum BedrockSetupState
{
    NotConfigured,
    Ready,
    ExpiringSoon,
    NotReady
}

public enum BedrockSessionState
{
    Missing,
    Active,
    ExpiringSoon,
    Expired,
    RevokedOrDenied
}

public enum BedrockActionScope
{
    ReadOnlyReadiness,
    ScopedOperatorReauth,
    ScopedAdminRenewal
}

public enum BedrockReadinessFailureCode
{
    None,
    AccountMismatch,
    RegionMismatch,
    UnsupportedRegionPartition,
    UnsupportedModel,
    MissingLocalAccountingBound,
    MissingCostBound,
    ObsoleteCountTokensConfiguration,
    SenderRoleMissingOrDenied,
    ReconcilerCustodyInvalid,
    ReconcilerKeySharesPermitAuthority,
    CustodyTrustSeparationInvalid,
    UnsafeCustodyPermissions,
    SessionExpired,
    SessionRevokedOrDenied,
    UpstreamVerificationUnavailable
}

public sealed record BedrockActionGuidance(
    BedrockActionScope Scope,
    string Summary,
    string OfficialAwsFlow,
    bool RequiresMfaOrReauth,
    bool MutatesAwsIam = false);

public sealed record BedrockReadinessFinding(
    BedrockReadinessFailureCode Code,
    string Component,
    string Message,
    BedrockActionGuidance? Guidance = null);

public sealed record BedrockTariffInput(
    string Account,
    string Region,
    string Model,
    string Endpoint,
    string PriceVersion,
    string Contract,
    decimal InputUsdPerMillion,
    decimal OutputUsdPerMillion,
    decimal OtherMaximumUsd,
    string SourceSha256,
    DateTimeOffset ExpiresAt);

public sealed record BedrockModelSelectionInput(
    string ModelId,
    string? ModelRevision,
    string Region,
    int InputBytes,
    int InputTokens,
    int OutputTokens,
    string PriceVersion,
    decimal MaximumUsd,
    LocalTokenQualification? LocalInputAccounting,
    BedrockTariffInput? Tariff,
    bool RequireInputTokenCount = false,
    TimeSpan? MaxCallDuration = null);

public sealed record BedrockCustodyInput(
    string SenderCustodyDirectory,
    string ExpectedSenderRoleArn,
    string ExpectedReconcilerRoleArn,
    string PermitAuthorityKeyPath,
    string ReconcilerPublicKeyPath,
    string? LegacyCounterRoleArn = null);

public sealed record BedrockReadinessRequest(
    string ExpectedAccountId,
    string ExpectedRegion,
    BedrockModelSelectionInput Model,
    BedrockCustodyInput Custody,
    TimeSpan? ProactiveRenewalWindow = null,
    bool BedrockEnabled = true);

public sealed record BedrockReadinessReport(
    BedrockSetupState State,
    BedrockSessionState SessionState,
    string? VerifiedAccountId,
    string? VerifiedRegion,
    string? VerifiedModelId,
    TimeSpan? RemainingSessionTtl,
    bool LocalAccountingVerified,
    bool CustodyVerified,
    bool ObsoleteCounterConfigDetected,
    bool NonAwsProvidersUnaffected,
    IReadOnlyList<BedrockReadinessFinding> Findings,
    IReadOnlyList<BedrockActionGuidance> Guidance,
    DateTimeOffset EvaluatedAtUtc,
    DateTimeOffset? ExpiresAtUtc = null);

/// <summary>Evaluates AWS Bedrock readiness, custody separation, local accounting, and session TTL without mutating IAM or dispatching inference.</summary>
public sealed class BedrockSetupReadinessEvaluator
{
    private static readonly TimeSpan DefaultProactiveRenewalWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultSenderDeadlineWindow = TimeSpan.FromSeconds(PersonalBuildLimits.Compatibility.ExecutionSeconds);
    private static readonly JsonSerializerOptions CredentialJsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 4
    };

    private readonly TimeProvider clock;
    private readonly Func<Uri, HttpMessageHandler> transportFactory;

    public BedrockSetupReadinessEvaluator(TimeProvider clock, Func<Uri, HttpMessageHandler> transportFactory)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(transportFactory);
        this.clock = clock;
        this.transportFactory = transportFactory;
    }

    public async Task<BedrockReadinessReport> EvaluateAsync(BedrockReadinessRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();

        var findings = new List<BedrockReadinessFinding>();
        var guidance = new List<BedrockActionGuidance>
        {
            ReadOnlyBaselineGuidance()
        };
        var secretsToRedact = new List<string>();

        if (!request.BedrockEnabled)
        {
            return new BedrockReadinessReport(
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
                findings,
                guidance,
                now);
        }

        void AddFinding(BedrockReadinessFailureCode code, string component, string message, BedrockActionGuidance? action = null)
        {
            findings.Add(new(code, component, message, action));
            if (action is not null && !guidance.Contains(action))
                guidance.Add(action);
        }

        bool allowNetwork = true;
        if (IsChinaPartition(request.ExpectedRegion) || IsChinaPartition(request.Model.Region))
        {
            allowNetwork = false;
            AddFinding(
                BedrockReadinessFailureCode.UnsupportedRegionPartition,
                "region",
                "China AWS partition regions (cn-*) are unsupported and blocked.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Select an eligible standard AWS commercial region outside the cn-* partition.",
                    "Update the configured Bedrock region and re-evaluate readiness.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }
        else if (!AwsSigV4Signer.IsValidRegion(request.ExpectedRegion))
        {
            allowNetwork = false;
            AddFinding(
                BedrockReadinessFailureCode.RegionMismatch,
                "region",
                "Configured AWS region is invalid.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Configure a valid regional AWS endpoint identifier.",
                    "Update the deployment Bedrock region and re-run readiness verification.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }
        else if (!string.Equals(request.ExpectedRegion, request.Model.Region, StringComparison.Ordinal) ||
            (request.Model.Tariff is not null &&
                !string.Equals(request.Model.Tariff.Region, request.ExpectedRegion, StringComparison.Ordinal)))
        {
            AddFinding(
                BedrockReadinessFailureCode.RegionMismatch,
                "region",
                "Configured model or tariff region does not match the expected AWS region.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Align the expected region, model region, and tariff region before enabling Bedrock.",
                    "Re-run readiness verification after aligning regional configuration.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        if (!IsValidAccountId(request.ExpectedAccountId))
        {
            allowNetwork = false;
            AddFinding(
                BedrockReadinessFailureCode.AccountMismatch,
                "account",
                "Expected AWS account ID must be exactly 12 ASCII digits.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Provide the exact 12-digit AWS account ID for this workspace deployment.",
                    "Verify the target account ID using `aws sts assume-role` or `aws sso login`.",
                    RequiresMfaOrReauth: true,
                    MutatesAwsIam: false));
        }

        bool obsoleteCounterConfigDetected = DetectObsoleteCounterConfiguration(request);
        if (obsoleteCounterConfigDetected)
        {
            AddFinding(
                BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration,
                "accounting",
                "Obsolete CountTokens / bedrock-counter.json counter-role configuration detected; superseded by #38 local token and cost accounting.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Remove legacy CountTokens flags, counter role ARNs, and bedrock-counter.json files.",
                    "Switch to local token accounting bounds per #38 and remove obsolete counter-role artifacts.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        bool localAccountingOk = EvaluateLocalAccountingAndCost(request, now, AddFinding);
        bool localAccountingVerified = localAccountingOk && !obsoleteCounterConfigDetected;

        bool custodyStaticOk = EvaluateCustodySeparation(request.Custody, AddFinding);

        var (sessionState, credential, remainingTtl) = LoadSenderCredential(
            request.Custody.SenderCustodyDirectory, now, secretsToRedact, AddFinding);

        string? verifiedAccountId = null;
        string? verifiedRegion = null;
        string? verifiedModelId = null;
        bool stsConfirmedSenderRole = false;

        if (allowNetwork && credential is not null && sessionState is not (BedrockSessionState.Missing or BedrockSessionState.Expired))
        {
            bool stsOk = false;
            try
            {
                using var stsRequest = AwsSigV4Signer.CreateStsGetCallerIdentityRequest(request.ExpectedRegion, credential, now);
                using var stsClient = new HttpClient(transportFactory(stsRequest.RequestUri!), disposeHandler: false)
                {
                    Timeout = TimeSpan.FromSeconds(10)
                };
                using var stsResponse = await stsClient.SendAsync(stsRequest, cancellationToken).ConfigureAwait(false);
                var stsBody = await stsResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (stsResponse.StatusCode == HttpStatusCode.OK)
                {
                    var (account, arn) = ParseCallerIdentity(stsBody);
                    if (account is null || arn is null)
                    {
                        AddFinding(
                            BedrockReadinessFailureCode.UpstreamVerificationUnavailable,
                            "sts",
                            "STS GetCallerIdentity response could not be parsed.",
                            OperatorReauthGuidance());
                    }
                    else
                    {
                        stsOk = true;
                        verifiedAccountId = account;
                        if (!string.Equals(account, request.ExpectedAccountId, StringComparison.Ordinal))
                        {
                            AddFinding(
                                BedrockReadinessFailureCode.AccountMismatch,
                                "sts",
                                "Authenticated AWS account does not match the expected workspace account.",
                                new(BedrockActionScope.ScopedOperatorReauth,
                                    "Re-authenticate with the AWS role belonging to the expected account.",
                                    "Run `aws sso login` or `aws sts assume-role` for the configured workspace account.",
                                    RequiresMfaOrReauth: true,
                                    MutatesAwsIam: false));
                        }

                        if (!string.Equals(arn, request.Custody.ExpectedSenderRoleArn, StringComparison.Ordinal))
                        {
                            AddFinding(
                                BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                                "sts",
                                "Authenticated AWS caller ARN does not match the expected Bedrock sender role.",
                                OperatorReauthGuidance());
                        }
                        else
                        {
                            stsConfirmedSenderRole = true;
                        }

                        var window = request.ProactiveRenewalWindow ?? DefaultProactiveRenewalWindow;
                        if (remainingTtl is { } ttl && ttl <= window)
                        {
                            sessionState = BedrockSessionState.ExpiringSoon;
                            guidance.Add(OperatorReauthGuidance());
                        }
                        else
                        {
                            sessionState = BedrockSessionState.Active;
                        }
                    }
                }
                else if (stsResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    var errorCode = ParseAwsErrorCode(stsBody);
                    sessionState = BedrockSessionState.RevokedOrDenied;
                    if (errorCode is "ExpiredToken" or "ExpiredTokenException" or "InvalidClientTokenId")
                    {
                        AddFinding(
                            BedrockReadinessFailureCode.SessionRevokedOrDenied,
                            "sts",
                            "Short-lived AWS STS session token is expired or revoked.",
                            OperatorReauthGuidance());
                    }
                    else
                    {
                        AddFinding(
                            BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                            "sts",
                            "AWS STS denied caller identity verification for the configured sender role.",
                            OperatorReauthGuidance());
                    }
                }
                else
                {
                    AddFinding(
                        BedrockReadinessFailureCode.UpstreamVerificationUnavailable,
                        "sts",
                        "AWS STS identity verification returned an unexpected status.",
                        ReadOnlyBaselineGuidance());
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
            {
                AddFinding(
                    BedrockReadinessFailureCode.UpstreamVerificationUnavailable,
                    "sts",
                    "AWS STS identity verification was unavailable.",
                    ReadOnlyBaselineGuidance());
            }

            if (stsOk && IsValidModelIdentifier(request.Model.ModelId))
            {
                try
                {
                    var modelUri = new Uri($"https://bedrock.{request.ExpectedRegion}.amazonaws.com/foundation-models/{Uri.EscapeDataString(request.Model.ModelId)}");
                    using var modelRequest = AwsSigV4Signer.CreateBedrockControlPlaneRequest(
                        HttpMethod.Get, modelUri, ReadOnlySpan<byte>.Empty, request.ExpectedRegion, credential, now);
                    using var modelClient = new HttpClient(transportFactory(modelUri), disposeHandler: false)
                    {
                        Timeout = TimeSpan.FromSeconds(10)
                    };
                    using var modelResponse = await modelClient.SendAsync(modelRequest, cancellationToken).ConfigureAwait(false);
                    var modelBody = await modelResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                    if (modelResponse.StatusCode == HttpStatusCode.OK && IsModelActive(modelBody))
                    {
                        verifiedModelId = request.Model.ModelId;
                        verifiedRegion = request.ExpectedRegion;
                    }
                    else if (modelResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        AddFinding(
                            BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                            "bedrock-control-plane",
                            "AWS Bedrock denied model metadata verification for the sender role.",
                            OperatorReauthGuidance());
                    }
                    else if (modelResponse.StatusCode == HttpStatusCode.TooManyRequests || (int)modelResponse.StatusCode >= 500)
                    {
                        AddFinding(
                            BedrockReadinessFailureCode.UpstreamVerificationUnavailable,
                            "bedrock-control-plane",
                            "AWS Bedrock model control-plane verification was temporarily unavailable.",
                            ReadOnlyBaselineGuidance());
                    }
                    else
                    {
                        AddFinding(
                            BedrockReadinessFailureCode.UnsupportedModel,
                            "bedrock-control-plane",
                            "Configured Bedrock model is unavailable or not active in the target region.",
                            new(BedrockActionScope.ScopedAdminRenewal,
                                "Select an active eligible model supported by local token accounting.",
                                "Verify regional model availability and update the model selection configuration.",
                                RequiresMfaOrReauth: false,
                                MutatesAwsIam: false));
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                {
                    AddFinding(
                        BedrockReadinessFailureCode.UpstreamVerificationUnavailable,
                        "bedrock-control-plane",
                        "AWS Bedrock model control-plane verification was unavailable.",
                        ReadOnlyBaselineGuidance());
                }
            }
        }

        bool hasCustodyFinding = findings.Any(f => f.Code is
            BedrockReadinessFailureCode.SenderRoleMissingOrDenied or
            BedrockReadinessFailureCode.ReconcilerCustodyInvalid or
            BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority or
            BedrockReadinessFailureCode.CustodyTrustSeparationInvalid or
            BedrockReadinessFailureCode.UnsafeCustodyPermissions);

        bool custodyVerified = custodyStaticOk && credential is not null && stsConfirmedSenderRole && !hasCustodyFinding;

        BedrockSetupState state;
        if (findings.Count > 0 ||
            sessionState is BedrockSessionState.Missing or BedrockSessionState.Expired or BedrockSessionState.RevokedOrDenied ||
            !localAccountingVerified || !custodyVerified || obsoleteCounterConfigDetected)
        {
            state = BedrockSetupState.NotReady;
        }
        else if (sessionState == BedrockSessionState.ExpiringSoon)
        {
            state = BedrockSetupState.ExpiringSoon;
        }
        else
        {
            state = BedrockSetupState.Ready;
        }

        var redactedFindings = findings
            .Select(f => f with
            {
                Message = RedactSecrets(f.Message, secretsToRedact),
                Guidance = f.Guidance is null ? null : RedactGuidance(f.Guidance, secretsToRedact)
            })
            .ToArray();
        var redactedGuidance = guidance
            .Select(g => RedactGuidance(g, secretsToRedact))
            .Distinct()
            .ToArray();

        var maxCallDuration = request.Model.MaxCallDuration ?? DefaultSenderDeadlineWindow;
        if (maxCallDuration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(request), "Route maxCallDuration cannot be negative.");

        var lastUsableAtUtc = remainingTtl is { } remainingForExpiry
            ? now + remainingForExpiry - maxCallDuration
            : (DateTimeOffset?)null;

        return new BedrockReadinessReport(
            state,
            sessionState,
            verifiedAccountId,
            verifiedRegion,
            verifiedModelId,
            remainingTtl,
            localAccountingVerified,
            custodyVerified,
            obsoleteCounterConfigDetected,
            NonAwsProvidersUnaffected: true,
            redactedFindings,
            redactedGuidance,
            now,
            lastUsableAtUtc);
    }

    private static bool EvaluateLocalAccountingAndCost(
        BedrockReadinessRequest request,
        DateTimeOffset now,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        var model = request.Model;
        bool tokenOk = false;
        if (model.LocalInputAccounting is not { } local)
        {
            addFinding(
                BedrockReadinessFailureCode.MissingLocalAccountingBound,
                "accounting",
                "Local input token accounting qualification is required per #38.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Supply a verified local token accounting qualification for the selected model.",
                    "Configure local token accounting evidence before enabling Bedrock dispatch.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }
        else if (AwsSigV4Signer.IsValidRegion(model.Region) && IsValidModelIdentifier(model.ModelId))
        {
            var endpoint = new Uri($"https://bedrock-runtime.{model.Region}.amazonaws.com/model/{Uri.EscapeDataString(model.ModelId)}/converse");
            tokenOk = LocalTokenAccounting.Qualified(local, model.ModelId, model.ModelRevision, endpoint, model.InputTokens, now) &&
                LocalTokenAccounting.ArtifactReady(local);
            if (!tokenOk)
            {
                addFinding(
                    BedrockReadinessFailureCode.MissingLocalAccountingBound,
                    "accounting",
                    "Local input token accounting qualification is invalid, expired, or mismatched for this model.",
                    new(BedrockActionScope.ScopedAdminRenewal,
                        "Refresh the local token accounting qualification for the exact model, revision, and endpoint.",
                        "Verify the selected model matches an approved local accounting contract per #38.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false));
            }
        }

        bool costOk = false;
        if (model.Tariff is not { } tariff || tariff.ExpiresAt <= now)
        {
            addFinding(
                BedrockReadinessFailureCode.MissingCostBound,
                "cost-bound",
                "A current cost tariff bound is required before enabling Bedrock execution.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Provide an unexpired, source-verified Bedrock tariff bound for this account and model.",
                    "Update the regional tariff bound and re-run readiness verification.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }
        else if (!AwsSigV4Signer.IsValidRegion(model.Region) || !IsValidModelIdentifier(model.ModelId))
        {
            addFinding(
                BedrockReadinessFailureCode.MissingCostBound,
                "cost-bound",
                "Cost tariff cannot be verified for an invalid region or model identifier.",
                null);
        }
        else if (!string.Equals(tariff.Account, request.ExpectedAccountId, StringComparison.Ordinal) ||
            !string.Equals(tariff.Region, request.ExpectedRegion, StringComparison.Ordinal))
        {
            addFinding(
                BedrockReadinessFailureCode.MissingCostBound,
                "cost-bound",
                "Cost tariff account or region does not match the configured Bedrock deployment.",
                null);
        }
        else
        {
            try
            {
                var route = new NativeInferenceRoute(
                    "bedrock-readiness",
                    NativeInferenceRoute.Converse,
                    model.ModelId,
                    "scoped-aws",
                    model.InputBytes,
                    model.OutputTokens,
                    TimeoutSeconds: Math.Max(1, (int)Math.Ceiling((model.MaxCallDuration ?? DefaultSenderDeadlineWindow).TotalSeconds)),
                    Region: model.Region,
                    Funding: "metered")
                {
                    LocalInputAccounting = model.LocalInputAccounting,
                    RequireInputTokenCount = false
                };
                var mappedTariff = new ProviderPreventiveLimits.BedrockTariff(
                    tariff.Account, tariff.Region, tariff.Model, tariff.Endpoint, tariff.PriceVersion,
                    tariff.Contract, tariff.InputUsdPerMillion, tariff.OutputUsdPerMillion,
                    tariff.OtherMaximumUsd, tariff.SourceSha256, tariff.ExpiresAt);
                costOk = ProviderPreventiveLimits.BedrockExposure(
                    mappedTariff, route, model.PriceVersion, model.InputTokens, model.OutputTokens, model.MaximumUsd, now).HasValue;
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                costOk = false;
            }

            if (!costOk)
            {
                addFinding(
                    BedrockReadinessFailureCode.MissingCostBound,
                    "cost-bound",
                    "Cost tariff exposure bound does not cover the configured token and monetary limits.",
                    null);
            }
        }

        return tokenOk && costOk;
    }

    private static bool EvaluateCustodySeparation(
        BedrockCustodyInput custody,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        bool ok = true;
        string? senderRole = ExtractRoleName(custody.ExpectedSenderRoleArn);
        string? reconcilerRole = ExtractRoleName(custody.ExpectedReconcilerRoleArn);
        if (senderRole is null || reconcilerRole is null)
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "custody",
                "Expected sender and reconciler assumed-role ARNs must be valid STS assumed-role ARNs.",
                OperatorReauthGuidance());
        }
        else if (string.Equals(custody.ExpectedSenderRoleArn, custody.ExpectedReconcilerRoleArn, StringComparison.Ordinal) ||
            string.Equals(senderRole, reconcilerRole, StringComparison.Ordinal))
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                "custody",
                "Bedrock sender and reconciler must use distinct IAM assumed roles.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Configure separate sender and reconciler IAM roles before enabling Bedrock.",
                    "Provision distinct least-privilege sender and reconciler role bindings through your operator process.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        var (permitKey, permitUnsafe) = LoadPublicKeySpki(custody.PermitAuthorityKeyPath);
        var (reconcilerKey, reconcilerUnsafe) = LoadPublicKeySpki(custody.ReconcilerPublicKeyPath);
        if (permitUnsafe || reconcilerUnsafe)
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "custody",
                "Public key custody file uses unsafe permissions or is a symlink.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Replace symlinked keys with regular owner-only (0600) files.",
                    "Ensure custody key files are regular files with chmod 0600.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }
        else if (permitKey is null || reconcilerKey is null)
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.ReconcilerCustodyInvalid,
                "custody",
                "Permit authority or reconciler ES256 public key is missing or invalid.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Provide valid, distinct P-256 ES256 SubjectPublicKeyInfo key files.",
                    "Restore valid custody public keys before re-evaluating readiness.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }
        else if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(permitKey), SHA256.HashData(reconcilerKey)))
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority,
                "custody",
                "Reconciler public key must be distinct from the permit authority signing key.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Rotate the reconciler verification key to a separate P-256 key pair.",
                    "Install distinct permit-authority and reconciler ES256 public keys.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        return ok;
    }

    private static (BedrockSessionState State, AwsSigningCredential? Credential, TimeSpan? RemainingTtl) LoadSenderCredential(
        string directory,
        DateTimeOffset now,
        List<string> secretsToRedact,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Sender custody directory must be an absolute path.", OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null);
        }

        var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Directory.Exists(normalizedDir))
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Sender custody directory is missing.", OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null);
        }

        var credentialPath = Path.Combine(normalizedDir, "bedrock-sender.json");
        var linkInfo = new FileInfo(credentialPath);
        bool fileOrLinkExists = linkInfo.Exists || linkInfo.LinkTarget is not null;

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                using var root = PosixPrivateStorage.OpenDirectory(normalizedDir, requirePrivate: true);
                PosixPrivateStorage.RequireExclusiveAcl(root);

                using var withdrawal = PosixPrivateStorage.OpenReceipt(root, "withdrawn");
                if (withdrawal is not null)
                {
                    addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                        "Bedrock sender is withdrawn and unavailable for dispatch.", OperatorReauthGuidance());
                    return (BedrockSessionState.RevokedOrDenied, null, null);
                }

                using var pendingFence = PosixPrivateStorage.OpenReceipt(root, BedrockCredentialActivation.PendingFile);
                if (pendingFence is not null)
                {
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Pending Bedrock credential activation fence is present; sender custody is incomplete.",
                        OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null);
                }

                if (!fileOrLinkExists)
                {
                    addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                        "Active Bedrock sender credential (bedrock-sender.json) is missing.", OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null);
                }

                if (linkInfo.LinkTarget is not null)
                {
                    addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                        "Sender credential file must not be a symlink.",
                        new(BedrockActionScope.ScopedAdminRenewal,
                            "Replace symlinked credential file with a regular owner-only (0600) file.",
                            "Publish bedrock-sender.json atomically with chmod 0600.",
                            RequiresMfaOrReauth: false,
                            MutatesAwsIam: false));
                    return (BedrockSessionState.Missing, null, null);
                }

                using var receipt = PosixPrivateStorage.OpenReceipt(root, "bedrock-sender.json");
                if (receipt is null)
                {
                    addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                        "Active Bedrock sender credential (bedrock-sender.json) is missing.", OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null);
                }

                PosixPrivateStorage.RequireExclusiveAcl(receipt);
                var bytes = DedicatedProviderSender.Read(root, "bedrock-sender.json", 16384);

                using var configReceipt = PosixPrivateStorage.OpenReceipt(root, "configuration.json");
                if (configReceipt is null)
                {
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Active sender configuration.json is missing.",
                        OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null);
                }

                DedicatedProviderSender.Configuration? config;
                try
                {
                    var configBytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
                    config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json);
                }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    config = null;
                }

                var expectedDigest = config?.Sender?.CredentialSha256;
                if (config is null || string.IsNullOrEmpty(expectedDigest) ||
                    !string.Equals(expectedDigest, DedicatedProviderSender.Digest(bytes), StringComparison.Ordinal))
                {
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Active bedrock-sender.json digest does not match sender configuration.json.",
                        OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null);
                }
                return ParseCredentialBytes(bytes, now, secretsToRedact, addFinding);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                    "Sender custody directory or credential file has unsafe POSIX permissions (expected 0700 directory and 0600 regular file).",
                    new(BedrockActionScope.ScopedAdminRenewal,
                        "Restrict sender custody directory to chmod 0700 and bedrock-sender.json to chmod 0600.",
                        "Repair owner-only POSIX permissions and re-run readiness verification.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false));
                return (BedrockSessionState.Missing, null, null);
            }
        }

        if (!fileOrLinkExists)
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Active Bedrock sender credential (bedrock-sender.json) is missing.", OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null);
        }

        if (linkInfo.LinkTarget is not null)
        {
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                "Sender credential file must not be a symlink.", null);
            return (BedrockSessionState.Missing, null, null);
        }

        return ParseCredentialBytes(File.ReadAllBytes(credentialPath), now, secretsToRedact, addFinding);
    }

    private static (BedrockSessionState State, AwsSigningCredential? Credential, TimeSpan? RemainingTtl) ParseCredentialBytes(
        byte[] bytes,
        DateTimeOffset now,
        List<string> secretsToRedact,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        BedrockSignedTransport.Credential? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<BedrockSignedTransport.Credential>(bytes, QualifiedGateway.Json);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null ||
            !GatewayInferenceProvider.ValidToken(parsed.AccessKeyId) ||
            !GatewayInferenceProvider.ValidToken(parsed.SecretAccessKey) ||
            !GatewayInferenceProvider.ValidToken(parsed.SessionToken) ||
            !AwsSigV4Signer.IsSafeCredentialValue(parsed.AccessKeyId, 128) ||
            !AwsSigV4Signer.IsSafeCredentialValue(parsed.SecretAccessKey, 256) ||
            parsed.Expiration is not { } expiration)
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Bedrock sender credential file is malformed or missing a short-lived STS session token/expiration.",
                OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null);
        }

        var signingCredential = new AwsSigningCredential(
            parsed.AccessKeyId, parsed.SecretAccessKey, parsed.SessionToken, expiration);

        secretsToRedact.Add(signingCredential.AccessKeyId);
        secretsToRedact.Add(signingCredential.SecretAccessKey);
        if (signingCredential.SessionToken is not null)
            secretsToRedact.Add(signingCredential.SessionToken);

        var remaining = expiration - now;
        if (remaining <= TimeSpan.Zero)
        {
            addFinding(BedrockReadinessFailureCode.SessionExpired, "session",
                "Short-lived AWS STS sender session has expired.",
                OperatorReauthGuidance());
            return (BedrockSessionState.Expired, null, remaining);
        }

        return (BedrockSessionState.Active, signingCredential, remaining);
    }

    private static (byte[]? Spki, bool Unsafe) LoadPublicKeySpki(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return (null, false);
        var info = new FileInfo(path);
        if (!info.Exists && info.LinkTarget is null)
            return (null, false);
        if (info.LinkTarget is not null)
            return (null, true);
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                return (null, true);
        }
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length is <= 0 or > 4096)
                return (null, false);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(bytes, out var consumed);
            if (consumed != bytes.Length || ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                return (null, false);
            return (ecdsa.ExportSubjectPublicKeyInfo(), false);
        }
        catch (Exception error) when (error is IOException or CryptographicException or UnauthorizedAccessException)
        {
            return (null, false);
        }
    }

    private static bool DetectObsoleteCounterConfiguration(BedrockReadinessRequest request)
    {
        if (request.Model.RequireInputTokenCount || !string.IsNullOrWhiteSpace(request.Custody.LegacyCounterRoleArn))
            return true;
        if (string.IsNullOrWhiteSpace(request.Custody.SenderCustodyDirectory) ||
            !Path.IsPathFullyQualified(request.Custody.SenderCustodyDirectory))
            return false;
        var counterPath = Path.Combine(request.Custody.SenderCustodyDirectory, "bedrock-counter.json");
        var info = new FileInfo(counterPath);
        return info.Exists || info.LinkTarget is not null;
    }

    private static (string? Account, string? Arn) ParseCallerIdentity(string body)
    {
        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('<'))
        {
            try
            {
                var doc = XDocument.Parse(body, LoadOptions.None);
                var account = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Account")?.Value.Trim();
                var arn = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Arn")?.Value.Trim();
                return (string.IsNullOrEmpty(account) ? null : account, string.IsNullOrEmpty(arn) ? null : arn);
            }
            catch
            {
                return (null, null);
            }
        }
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(body, new() { AllowDuplicateProperties = false, MaxDepth = 6 });
                var root = json.RootElement;
                var account = root.TryGetProperty("Account", out var acc) ? acc.GetString() :
                    root.TryGetProperty("account", out acc) ? acc.GetString() : null;
                var arn = root.TryGetProperty("Arn", out var a) ? a.GetString() :
                    root.TryGetProperty("arn", out a) ? a.GetString() : null;
                return (account, arn);
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }
        return (null, null);
    }

    private static string? ParseAwsErrorCode(string body)
    {
        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('<'))
        {
            try
            {
                var doc = XDocument.Parse(body, LoadOptions.None);
                return doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Code")?.Value.Trim();
            }
            catch
            {
                return null;
            }
        }
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(body, new() { AllowDuplicateProperties = false, MaxDepth = 4 });
                var root = json.RootElement;
                if (root.TryGetProperty("code", out var c) || root.TryGetProperty("Code", out c))
                    return c.GetString();
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return null;
    }

    private static bool IsModelActive(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body, new() { AllowDuplicateProperties = false, MaxDepth = 8 });
            if (json.RootElement.TryGetProperty("modelDetails", out var details) &&
                details.TryGetProperty("modelLifecycle", out var lifecycle) &&
                lifecycle.TryGetProperty("status", out var status))
                return string.Equals(status.GetString(), "ACTIVE", StringComparison.OrdinalIgnoreCase);
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsChinaPartition(string? region) =>
        region is not null && region.StartsWith("cn-", StringComparison.OrdinalIgnoreCase);

    internal static bool IsValidAccountId(string? accountId) =>
        accountId is { Length: 12 } && accountId.All(char.IsAsciiDigit);

    private static bool IsValidModelIdentifier(string? value) =>
        value is { Length: >= 3 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' or '_');

    private static string? ExtractRoleName(string? arn)
    {
        if (string.IsNullOrWhiteSpace(arn) || !arn.StartsWith("arn:aws:sts::", StringComparison.Ordinal))
            return null;
        var rest = arn["arn:aws:sts::".Length..];
        var marker = ":assumed-role/";
        var idx = rest.IndexOf(marker, StringComparison.Ordinal);
        if (idx != 12 || !rest[..12].All(char.IsAsciiDigit))
            return null;
        var parts = rest[(idx + marker.Length)..].Split('/');
        return parts.Length == 2 && parts.All(p => p is { Length: > 0 and <= 64 }) ? parts[0] : null;
    }

    private static BedrockActionGuidance ReadOnlyBaselineGuidance() =>
        new(BedrockActionScope.ReadOnlyReadiness,
            "Readiness verification is strictly read-only and never mutates AWS IAM policies or dispatches inference.",
            "Read-only sts:GetCallerIdentity and bedrock:GetFoundationModel verification.",
            RequiresMfaOrReauth: false,
            MutatesAwsIam: false);

    private static BedrockActionGuidance OperatorReauthGuidance() =>
        new(BedrockActionScope.ScopedOperatorReauth,
            "Refresh short-lived AWS STS credentials using an official MFA-backed AWS auth flow and stage atomic renewal.",
            "Run `aws sso login` or `aws sts assume-role` with MFA to obtain a new short-lived session token, then stage bedrock-sender.json for atomic activation.",
            RequiresMfaOrReauth: true,
            MutatesAwsIam: false);

    private static string RedactSecrets(string value, List<string> secrets)
    {
        var result = value;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
                result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        }
        return result;
    }

    private static BedrockActionGuidance RedactGuidance(BedrockActionGuidance item, List<string> secrets) =>
        item with
        {
            Summary = RedactSecrets(item.Summary, secrets),
            OfficialAwsFlow = RedactSecrets(item.OfficialAwsFlow, secrets)
        };
}
