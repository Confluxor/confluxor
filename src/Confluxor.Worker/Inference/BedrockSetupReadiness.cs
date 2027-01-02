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

public sealed record BedrockEligibleModelInfo(
    string ModelId,
    string? ModelRevision,
    string Region,
    string LocalAccountingMechanism,
    bool LocalAccountingVerified);

public sealed record BedrockConfiguredTarget(
    string? AccountId,
    string? Region,
    string? ModelId,
    IReadOnlyList<string> EligibleRegions,
    IReadOnlyList<BedrockEligibleModelInfo> EligibleModels);

public sealed record BedrockStagedRenewalStatus(
    bool Present,
    bool Valid,
    DateTimeOffset? ExpiresAtUtc,
    BedrockReadinessFailureCode FailureCode,
    string? Message);

public sealed record BedrockCustodyInput(
    string SenderCustodyDirectory,
    string ExpectedSenderRoleArn,
    string ExpectedReconcilerRoleArn,
    string PermitAuthorityKeyPath,
    string ReconcilerPublicKeyPath,
    string? LegacyCounterRoleArn = null,
    string? PermitLedgerDirectory = null,
    string? StagingDirectory = null,
    string? ExpectedQualifiedConfigurationSha256 = null,
    string? ExpectedAuthorityKeySha256 = null,
    string? ExpectedReconcilerKeySha256 = null,
    DateTimeOffset? QualificationStatusExpiresAtUtc = null,
    bool RequireQualificationExpiry = false);

public sealed record BedrockReadinessRequest(
    string ExpectedAccountId,
    string ExpectedRegion,
    BedrockModelSelectionInput Model,
    BedrockCustodyInput Custody,
    TimeSpan? ProactiveRenewalWindow = null,
    bool BedrockEnabled = true,
    BedrockConfiguredTarget? ConfiguredTarget = null);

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
    DateTimeOffset? ExpiresAtUtc = null,
    string? CurrentConfigurationSha256 = null,
    string? QualifiedConfigurationSha256 = null,
    BedrockConfiguredTarget? ConfiguredTarget = null,
    BedrockStagedRenewalStatus? StagedRenewal = null,
    DateTimeOffset? StsExpiresAtUtc = null,
    DateTimeOffset? QualificationExpiresAtUtc = null,
    DateTimeOffset? EffectiveExpiresAtUtc = null);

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

        var maxCallDuration = request.Model.MaxCallDuration ?? DefaultSenderDeadlineWindow;
        if (maxCallDuration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(request), "Route maxCallDuration cannot be negative.");

        bool localAccountingOk = EvaluateLocalAccountingAndCost(request, now, AddFinding);

        var (custodyStaticOk, permitKeySpki, reconcilerKeySpki) =
            EvaluateCustodySeparation(request.Custody, request.ExpectedAccountId, AddFinding);

        var (sessionState, credential, remainingTtl, stsExpiresAtUtc, currentConfigSha256, configObsoleteCounter) = LoadSenderCredential(
            request, permitKeySpki, reconcilerKeySpki, maxCallDuration, now, secretsToRedact, AddFinding);

        var (qualificationExpiresAtUtc, qualificationFilePresent) = ResolveQualificationExpiry(request.Custody, clock, AddFinding);
        bool qualificationExpected = request.Custody.RequireQualificationExpiry ||
            !string.IsNullOrEmpty(request.Custody.ExpectedQualifiedConfigurationSha256) ||
            qualificationFilePresent;
        if (qualificationExpected && qualificationExpiresAtUtc is null &&
            !findings.Any(f => f.Component == "qualification" && f.Code == BedrockReadinessFailureCode.CustodyTrustSeparationInvalid))
        {
            AddFinding(
                BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                "qualification",
                "Qualified Bedrock gateway is missing a verified qualification expiry timestamp.",
                OperatorReauthGuidance());
        }

        obsoleteCounterConfigDetected |= configObsoleteCounter;
        var stagedRenewal = InspectStagingDirectory(request.Custody, now, AddFinding, out bool stagingObsoleteCounter);
        obsoleteCounterConfigDetected |= stagingObsoleteCounter;
        bool localAccountingVerified = localAccountingOk && !obsoleteCounterConfigDetected;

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

        DateTimeOffset? effectiveExpiresAtUtc;
        if (stsExpiresAtUtc is not { } stsExp)
        {
            effectiveExpiresAtUtc = null;
        }
        else if (qualificationExpected && qualificationExpiresAtUtc is null)
        {
            effectiveExpiresAtUtc = null;
        }
        else if (qualificationExpiresAtUtc is { } qualExp)
        {
            effectiveExpiresAtUtc = qualExp < stsExp ? qualExp : stsExp;
            if (qualExp > stsExp)
            {
                AddFinding(
                    BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "qualification",
                    "Bedrock gateway qualification status expiry exceeds the active AWS STS session expiration; dispatch is blocked until re-qualified with --sts-expires-at at or before the STS session expiry.",
                    new(BedrockActionScope.ScopedAdminRenewal,
                        "Re-qualify the signed Bedrock gateway qualification with --sts-expires-at at or before the active AWS STS session expiration.",
                        "Run `Confluxor.Worker provider-requalify-bedrock-gateway` with `--sts-expires-at` at or before the active STS session expiration, then run `Confluxor.Worker provider-apply-bedrock-qualification` under the sender account.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false));
            }
        }
        else
        {
            effectiveExpiresAtUtc = stsExp;
        }

        var effectiveRemainingTtl = effectiveExpiresAtUtc is { } eff ? eff - now : (TimeSpan?)null;
        var renewalWindow = request.ProactiveRenewalWindow ?? DefaultProactiveRenewalWindow;
        if (effectiveRemainingTtl is { } effTtl && effTtl <= maxCallDuration)
        {
            if (!findings.Any(f => f.Code == BedrockReadinessFailureCode.SessionExpired))
            {
                AddFinding(BedrockReadinessFailureCode.SessionExpired, "qualification",
                    effTtl <= TimeSpan.Zero
                        ? "Effective Bedrock qualification/STS expiry has elapsed."
                        : "Effective Bedrock qualification/STS remaining lifetime is insufficient for a bounded call.",
                    OperatorReauthGuidance());
            }
            if (sessionState is not (BedrockSessionState.Missing or BedrockSessionState.RevokedOrDenied))
                sessionState = BedrockSessionState.Expired;
        }
        else if (sessionState == BedrockSessionState.Active && effectiveRemainingTtl is { } activeEffTtl && activeEffTtl <= renewalWindow)
        {
            sessionState = BedrockSessionState.ExpiringSoon;
            guidance.Add(OperatorReauthGuidance());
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
            !localAccountingVerified || !custodyVerified || obsoleteCounterConfigDetected ||
            effectiveExpiresAtUtc is null)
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

        var lastUsableAtUtc = effectiveExpiresAtUtc is { } effForUsable
            ? effForUsable - maxCallDuration
            : (DateTimeOffset?)null;

        var redactedStaged = stagedRenewal is null ? null : stagedRenewal with
        {
            Message = stagedRenewal.Message is null ? null : RedactSecrets(stagedRenewal.Message, secretsToRedact)
        };

        return new BedrockReadinessReport(
            state,
            sessionState,
            verifiedAccountId,
            verifiedRegion,
            verifiedModelId,
            effectiveRemainingTtl,
            localAccountingVerified,
            custodyVerified,
            obsoleteCounterConfigDetected,
            NonAwsProvidersUnaffected: true,
            redactedFindings,
            redactedGuidance,
            now,
            lastUsableAtUtc,
            currentConfigSha256,
            request.Custody.ExpectedQualifiedConfigurationSha256,
            request.ConfiguredTarget,
            redactedStaged,
            stsExpiresAtUtc,
            qualificationExpiresAtUtc,
            effectiveExpiresAtUtc);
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

    private static (bool Ok, byte[]? PermitKeySpki, byte[]? ReconcilerKeySpki) EvaluateCustodySeparation(
        BedrockCustodyInput custody,
        string expectedAccountId,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        bool ok = true;
        string? senderRoleAccount = ExtractRoleAccount(custody.ExpectedSenderRoleArn);
        string? reconcilerRoleAccount = ExtractRoleAccount(custody.ExpectedReconcilerRoleArn);
        string? senderRole = IsValidAccountId(expectedAccountId)
            ? ExtractRoleNameForAccount(custody.ExpectedSenderRoleArn, expectedAccountId)
            : ExtractRoleName(custody.ExpectedSenderRoleArn);
        string? reconcilerRole = IsValidAccountId(expectedAccountId)
            ? ExtractRoleNameForAccount(custody.ExpectedReconcilerRoleArn, expectedAccountId)
            : ExtractRoleName(custody.ExpectedReconcilerRoleArn);

        if (IsValidAccountId(expectedAccountId) &&
            ((senderRoleAccount is not null && !string.Equals(senderRoleAccount, expectedAccountId, StringComparison.Ordinal)) ||
             (reconcilerRoleAccount is not null && !string.Equals(reconcilerRoleAccount, expectedAccountId, StringComparison.Ordinal))))
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.AccountMismatch,
                "custody",
                "Expected sender or reconciler assumed-role ARN belongs to a different AWS account than expected.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Bind both sender and reconciler assumed-role ARNs to the expected 12-digit AWS account.",
                    "Update the configured role ARNs to match the workspace AWS account and re-evaluate readiness.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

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

        if (custody.ExpectedReconcilerKeySha256 is { Length: > 0 } expectedReconcilerPin &&
            reconcilerKey is not null &&
            !string.Equals(DedicatedProviderSender.Digest(reconcilerKey), expectedReconcilerPin, StringComparison.OrdinalIgnoreCase))
        {
            ok = false;
            addFinding(
                BedrockReadinessFailureCode.ReconcilerCustodyInvalid,
                "custody",
                "Reconciler public key digest does not match the pinned gateway instrument key.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Align the reconciler public key file with the pinned gateway instrument key.",
                    "Restore the matching reconciler ES256 public key and re-evaluate readiness.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        return (ok, permitKey, reconcilerKey);
    }

    private static (DateTimeOffset? QualificationExpiresAtUtc, bool QualificationFilePresent) ResolveQualificationExpiry(
        BedrockCustodyInput custody,
        TimeProvider clock,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        if (custody.QualificationStatusExpiresAtUtc is { } explicitExpiry)
            return (explicitExpiry, true);

        if (OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(custody.SenderCustodyDirectory) ||
            !Path.IsPathFullyQualified(custody.SenderCustodyDirectory))
            return (null, false);

        var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(custody.SenderCustodyDirectory));
        if (!Directory.Exists(normalizedDir))
            return (null, false);

        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(normalizedDir, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(root);
            using var qualReceipt = PosixPrivateStorage.OpenReceipt(root, "qualification.json");
            if (qualReceipt is null)
                return (null, false);

            try
            {
                var qualBytes = DedicatedProviderSender.Read(root, "qualification.json", 32768);
                var qualDerBytes = DedicatedProviderSender.Read(root, "qualification.der", 4096);
                var gateway = QualifiedGateway.Load(qualBytes, qualDerBytes, clock, credentialEpoch: null,
                    personalReceiver: false, retainExpiredMetadata: true);
                return (gateway.StatusExpiresAt, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                JsonException or CryptographicException)
            {
                addFinding(
                    BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "qualification",
                    "Installed qualification.json could not be verified for its expiry timestamp.",
                    OperatorReauthGuidance());
                return (null, true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, false);
        }
    }

    private static (BedrockSessionState State, AwsSigningCredential? Credential, TimeSpan? RemainingTtl,
        DateTimeOffset? StsExpiresAtUtc, string? CurrentConfigSha256, bool ObsoleteCounterDetected) LoadSenderCredential(
        BedrockReadinessRequest request,
        byte[]? permitKeySpki,
        byte[]? reconcilerKeySpki,
        TimeSpan maxCallDuration,
        DateTimeOffset now,
        List<string> secretsToRedact,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding)
    {
        var directory = request.Custody.SenderCustodyDirectory;
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Sender custody directory must be an absolute path.", OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null, null, null, false);
        }

        var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Directory.Exists(normalizedDir))
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Sender custody directory is missing.", OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null, null, null, false);
        }

        var credentialPath = Path.Combine(normalizedDir, "bedrock-sender.json");
        var linkInfo = new FileInfo(credentialPath);
        bool fileOrLinkExists = linkInfo.Exists || linkInfo.LinkTarget is not null;
        string? currentConfigSha256 = null;
        bool obsoleteCounterDetected = false;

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
                    return (BedrockSessionState.RevokedOrDenied, null, null, null, null, false);
                }

                using var pendingFence = PosixPrivateStorage.OpenReceipt(root, BedrockCredentialActivation.PendingFile);
                if (pendingFence is not null)
                {
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Pending Bedrock credential activation fence is present; sender custody is incomplete.",
                        OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null, null, null, false);
                }

                if (!PosixPrivateStorage.IsSourcePathAbsent(root, "bedrock-counter.json"))
                {
                    obsoleteCounterDetected = true;
                    addFinding(BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration, "accounting",
                        "Obsolete bedrock-counter.json detected in sender custody directory; superseded by #38 local token accounting.",
                        new(BedrockActionScope.ScopedAdminRenewal,
                            "Remove obsolete bedrock-counter.json from sender custody directory.",
                            "Switch to local token accounting bounds per #38 and remove obsolete counter-role artifacts.",
                            RequiresMfaOrReauth: false,
                            MutatesAwsIam: false));
                }

                if (!fileOrLinkExists)
                {
                    addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                        "Active Bedrock sender credential (bedrock-sender.json) is missing.", OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null, null, null, obsoleteCounterDetected);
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
                    return (BedrockSessionState.Missing, null, null, null, null, obsoleteCounterDetected);
                }

                using var receipt = PosixPrivateStorage.OpenReceipt(root, "bedrock-sender.json");
                if (receipt is null)
                {
                    addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                        "Active Bedrock sender credential (bedrock-sender.json) is missing.", OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null, null, null, obsoleteCounterDetected);
                }

                PosixPrivateStorage.RequireExclusiveAcl(receipt);
                var bytes = DedicatedProviderSender.Read(root, "bedrock-sender.json", 16384);

                using var configReceipt = PosixPrivateStorage.OpenReceipt(root, "configuration.json");
                if (configReceipt is null)
                {
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Active sender configuration.json is missing.",
                        OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null, null, null, obsoleteCounterDetected);
                }

                DedicatedProviderSender.Configuration? config;
                try
                {
                    var configBytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
                    currentConfigSha256 = DedicatedProviderSender.Digest(configBytes);
                    config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json);
                }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    config = null;
                }

                var expectedDigest = config?.Sender?.CredentialSha256;
                if (config is null || currentConfigSha256 is null || string.IsNullOrEmpty(expectedDigest) ||
                    !string.Equals(expectedDigest, DedicatedProviderSender.Digest(bytes), StringComparison.Ordinal))
                {
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Active bedrock-sender.json digest does not match sender configuration.json.",
                        OperatorReauthGuidance());
                    return (BedrockSessionState.Missing, null, null, null, currentConfigSha256, obsoleteCounterDetected);
                }

                bool configOk = ValidateSenderConfigurationAgreement(
                    root, normalizedDir, config, currentConfigSha256, request, permitKeySpki, reconcilerKeySpki,
                    addFinding, ref obsoleteCounterDetected);

                if (!configOk || obsoleteCounterDetected)
                    return (BedrockSessionState.Missing, null, null, null, currentConfigSha256, obsoleteCounterDetected);

                var parsed = ParseCredentialBytes(bytes, maxCallDuration, now, secretsToRedact, addFinding);
                return (parsed.State, parsed.Credential, parsed.RemainingTtl, parsed.StsExpiresAtUtc, currentConfigSha256, obsoleteCounterDetected);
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
                return (BedrockSessionState.Missing, null, null, null, currentConfigSha256, obsoleteCounterDetected);
            }
        }

        if (!fileOrLinkExists)
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Active Bedrock sender credential (bedrock-sender.json) is missing.", OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null, null, null, obsoleteCounterDetected);
        }

        if (linkInfo.LinkTarget is not null)
        {
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                "Sender credential file must not be a symlink.", null);
            return (BedrockSessionState.Missing, null, null, null, null, obsoleteCounterDetected);
        }

        var winParsed = ParseCredentialBytes(File.ReadAllBytes(credentialPath), maxCallDuration, now, secretsToRedact, addFinding);
        return (winParsed.State, winParsed.Credential, winParsed.RemainingTtl, winParsed.StsExpiresAtUtc, currentConfigSha256, obsoleteCounterDetected);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool ValidateSenderConfigurationAgreement(
        Microsoft.Win32.SafeHandles.SafeFileHandle senderRoot,
        string normalizedSenderDir,
        DedicatedProviderSender.Configuration config,
        string currentConfigSha256,
        BedrockReadinessRequest request,
        byte[]? permitKeySpki,
        byte[]? reconcilerKeySpki,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding,
        ref bool obsoleteCounterDetected)
    {
        bool ok = true;

        if (config.Version != 1)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Active sender configuration version is unsupported (expected version 1).",
                OperatorReauthGuidance());
        }

        if (config.Counter is not null || config.Route.RequireInputTokenCount)
        {
            ok = false;
            obsoleteCounterDetected = true;
            addFinding(BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration, "accounting",
                "Active sender configuration.json enables obsolete CountTokens or counter-role settings.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Remove Counter and RequireInputTokenCount from active sender configuration.json.",
                    "Switch to local token accounting bounds per #38 and regenerate configuration.json.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        if (config.Route.Protocol != NativeInferenceRoute.Converse)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Active sender configuration route protocol must be bedrock-converse-2023-09-30.",
                OperatorReauthGuidance());
        }
        else
        {
            try
            {
                config.Route.Validate();
            }
            catch (InvalidDataException)
            {
                ok = false;
                addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                    "Active sender configuration route failed validation.",
                    OperatorReauthGuidance());
            }
        }

        if (config.Route.LocalInputAccounting is null)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.MissingLocalAccountingBound, "accounting",
                "Active sender configuration.json is missing local input token accounting qualification per #38.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Configure local input token accounting qualification in sender configuration.json.",
                    "Re-enroll the Bedrock sender configuration with #38 local token accounting.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        if (!string.Equals(config.Route.Region, request.ExpectedRegion, StringComparison.Ordinal))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.RegionMismatch, "region",
                "Active sender configuration region does not match the expected AWS region.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Align active sender configuration region with the expected Bedrock region.",
                    "Re-run readiness verification after aligning regional configuration.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        if (!string.Equals(config.Route.Model, request.Model.ModelId, StringComparison.Ordinal))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.UnsupportedModel, "model",
                "Active sender configuration model does not match the selected model ID.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Align active sender configuration model with the selected model.",
                    "Verify model selection and active sender configuration.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        if (config.Tariff is null ||
            !string.Equals(config.Tariff.Account, request.ExpectedAccountId, StringComparison.Ordinal))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.AccountMismatch, "account",
                "Active sender configuration tariff account does not match the expected AWS account.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Align active sender tariff account with the expected 12-digit AWS account.",
                    "Verify the target account ID using `aws sts assume-role` or `aws sso login`.",
                    RequiresMfaOrReauth: true,
                    MutatesAwsIam: false));
        }

        if (config.Sender is null ||
            !string.Equals(config.Sender.AssumedRoleArn, request.Custody.ExpectedSenderRoleArn, StringComparison.Ordinal) ||
            ExtractRoleNameForAccount(config.Sender.AssumedRoleArn, request.ExpectedAccountId) is null)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Active sender configuration assumed-role ARN does not match the expected sender role for this account.",
                OperatorReauthGuidance());
        }

        if (config.TransportPolicy is not ("tls13" or "hybrid-required"))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Active sender configuration transport policy must be tls13 or hybrid-required.",
                OperatorReauthGuidance());
        }

        if (!config.RequireCommittedHandoff)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Active sender configuration must enforce RequireCommittedHandoff.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Enable RequireCommittedHandoff in active sender configuration.json.",
                    "Re-enroll sender configuration with committed handoff enabled.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        try
        {
            if (!PersonalSenderInstallation.Allows(config, config.PersonalInstallation, normalizedSenderDir))
            {
                ok = false;
                addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                    "Active sender configuration UID separation or personal installation binding is invalid.",
                    new(BedrockActionScope.ScopedAdminRenewal,
                        "Ensure SenderUid matches the sender account and differs from WorkerUid.",
                        "Repair sender/worker UID separation in configuration.json.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                "Sender installation custody check failed due to unsafe permissions or missing files.",
                OperatorReauthGuidance());
        }

        // Permit ledger agreement (path match, non-overlap, 0700 exclusive ACL, exact inode identity).
        var configuredLedger = config.PermitLedgerDirectory;
        var expectedLedger = request.Custody.PermitLedgerDirectory;
        if (string.IsNullOrWhiteSpace(configuredLedger) ||
            string.IsNullOrWhiteSpace(config.PermitLedgerIdentity) ||
            !Path.IsPathFullyQualified(configuredLedger) ||
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredLedger)) != configuredLedger)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "permit-ledger",
                "Active sender configuration is missing a valid normalized permit ledger directory or identity.",
                OperatorReauthGuidance());
        }
        else if (expectedLedger is not null &&
                 (!Path.IsPathFullyQualified(expectedLedger) ||
                  !string.Equals(configuredLedger, Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedLedger)), StringComparison.Ordinal)))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "permit-ledger",
                "Active sender permit ledger directory does not match the host-configured permit ledger directory.",
                OperatorReauthGuidance());
        }
        else if (PosixPrivateStorage.DirectoryTreesOverlap(normalizedSenderDir, configuredLedger))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "permit-ledger",
                "Permit ledger directory must not overlap with the sender custody directory.",
                OperatorReauthGuidance());
        }
        else
        {
            try
            {
                using var ledger = PosixPrivateStorage.OpenDirectory(configuredLedger, requirePrivate: true);
                PosixPrivateStorage.RequireExclusiveAcl(ledger);
                var ledgerIdentity = PosixPrivateStorage.Identity(ledger);
                if (ledgerIdentity == PosixPrivateStorage.Identity(senderRoot) ||
                    !string.Equals(ledgerIdentity, config.PermitLedgerIdentity, StringComparison.Ordinal))
                {
                    ok = false;
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "permit-ledger",
                        "Permit ledger directory identity does not match the pinned identity in configuration.json.",
                        OperatorReauthGuidance());
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ok = false;
                addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "permit-ledger",
                    "Permit ledger directory is missing or has unsafe POSIX permissions (expected 0700 owner-only).",
                    new(BedrockActionScope.ScopedAdminRenewal,
                        "Ensure permit ledger directory exists with chmod 0700 and matches configuration.json.",
                        "Repair permit ledger directory custody and re-evaluate readiness.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false));
            }
        }

        // Signing / authority keys and handoff token inside SenderDirectory.
        byte[]? authDerSpki = null;
        try
        {
            var authDer = DedicatedProviderSender.Read(senderRoot, "authorization.der", 4096);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(authDer, out var consumed);
            if (consumed != authDer.Length ||
                verifier.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                !string.Equals(DedicatedProviderSender.Digest(authDer), config.AuthorizationKeySha256, StringComparison.OrdinalIgnoreCase))
            {
                ok = false;
                addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                    "Sender authorization.der is invalid or does not match AuthorizationKeySha256 in configuration.json.",
                    OperatorReauthGuidance());
            }
            else
            {
                authDerSpki = verifier.ExportSubjectPublicKeyInfo();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                "Sender authorization.der is missing, unreadable, or has unsafe POSIX permissions.",
                OperatorReauthGuidance());
        }

        if (permitKeySpki is not null &&
            !string.Equals(DedicatedProviderSender.Digest(permitKeySpki), config.AuthorizationKeySha256, StringComparison.OrdinalIgnoreCase))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Permit authority public key path does not match AuthorizationKeySha256 in active sender configuration.json.",
                OperatorReauthGuidance());
        }

        if (authDerSpki is not null && reconcilerKeySpki is not null &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(authDerSpki), SHA256.HashData(reconcilerKeySpki)))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority, "custody",
                "Reconciler public key must be distinct from sender authorization.der.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Rotate the reconciler verification key to a separate P-256 key pair.",
                    "Install distinct permit-authority and reconciler ES256 public keys.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        try
        {
            var pkcs8 = DedicatedProviderSender.Read(senderRoot, "permit-authority.pkcs8", 4096);
            try
            {
                using var signer = ECDsa.Create();
                signer.ImportPkcs8PrivateKey(pkcs8, out var consumed);
                if (consumed != pkcs8.Length ||
                    signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                    !string.Equals(DedicatedProviderSender.Digest(signer.ExportSubjectPublicKeyInfo()), config.AuthorizationKeySha256, StringComparison.OrdinalIgnoreCase))
                {
                    ok = false;
                    addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                        "Sender permit-authority.pkcs8 is invalid or does not match AuthorizationKeySha256 in configuration.json.",
                        OperatorReauthGuidance());
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs8);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                "Sender permit-authority.pkcs8 is missing, unreadable, or has unsafe POSIX permissions.",
                OperatorReauthGuidance());
        }

        try
        {
            var handoffToken = DedicatedProviderSender.Read(senderRoot, "handoff-token.sha256", 32);
            if (handoffToken.Length != 32)
            {
                ok = false;
                addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                    "Sender handoff-token.sha256 must be exactly 32 bytes.",
                    OperatorReauthGuidance());
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "custody",
                "Sender handoff-token.sha256 is missing, unreadable, or has unsafe POSIX permissions.",
                OperatorReauthGuidance());
        }

        if (request.Custody.ExpectedAuthorityKeySha256 is { Length: > 0 } expectedAuthorityPin &&
            !string.Equals(config.AuthorizationKeySha256, expectedAuthorityPin, StringComparison.OrdinalIgnoreCase))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Active sender AuthorizationKeySha256 does not match the pinned gateway permit authority key.",
                OperatorReauthGuidance());
        }

        if (request.Custody.ExpectedQualifiedConfigurationSha256 is { Length: > 0 } qualifiedPin &&
            !string.Equals(currentConfigSha256, qualifiedPin, StringComparison.OrdinalIgnoreCase))
        {
            ok = false;
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "custody",
                "Active sender configuration.json SHA-256 differs from the pinned qualified gateway configuration digest.",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Re-qualify the signed gateway qualification for the rotated sender configuration.json.",
                    "Run `Confluxor.Worker provider-requalify-bedrock-gateway` under the separate qualifier account using only non-secret inputs, then run `Confluxor.Worker provider-apply-bedrock-qualification` under the sender account, update database enrollment/receiver pins, and reload the receiver and Worker.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
        }

        return ok;
    }

    private static BedrockStagedRenewalStatus? InspectStagingDirectory(
        BedrockCustodyInput custody,
        DateTimeOffset now,
        Action<BedrockReadinessFailureCode, string, string, BedrockActionGuidance?> addFinding,
        out bool obsoleteCounterDetected)
    {
        obsoleteCounterDetected = false;
        var stagingDir = custody.StagingDirectory;
        if (string.IsNullOrWhiteSpace(stagingDir))
            return null;

        if (!Path.IsPathFullyQualified(stagingDir) ||
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDir)) != stagingDir)
        {
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "staging",
                "Staging directory must be an absolute normalized path.",
                OperatorReauthGuidance());
            return new(false, false, null, BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Staging directory must be an absolute normalized path.");
        }

        if (OperatingSystem.IsWindows())
            return null;

        var normalizedSender = !string.IsNullOrWhiteSpace(custody.SenderCustodyDirectory) &&
            Path.IsPathFullyQualified(custody.SenderCustodyDirectory)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(custody.SenderCustodyDirectory))
            : null;
        var normalizedLedger = !string.IsNullOrWhiteSpace(custody.PermitLedgerDirectory) &&
            Path.IsPathFullyQualified(custody.PermitLedgerDirectory)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(custody.PermitLedgerDirectory))
            : null;

        if ((normalizedSender is not null && PosixPrivateStorage.DirectoryTreesOverlap(stagingDir, normalizedSender)) ||
            (normalizedLedger is not null && PosixPrivateStorage.DirectoryTreesOverlap(stagingDir, normalizedLedger)))
        {
            addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "staging",
                "Staging directory must not overlap with sender custody or permit ledger directories.",
                OperatorReauthGuidance());
            return new(false, false, null, BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                "Staging directory overlaps sender custody or permit ledger directory.");
        }

        try
        {
            using var staging = PosixPrivateStorage.OpenDirectory(stagingDir, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(staging);

            if (normalizedSender is not null && Directory.Exists(normalizedSender))
            {
                try
                {
                    using var senderHandle = PosixPrivateStorage.OpenDirectory(normalizedSender, requirePrivate: true);
                    if (PosixPrivateStorage.Identity(staging) == PosixPrivateStorage.Identity(senderHandle))
                    {
                        addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "staging",
                            "Staging directory must be distinct from the sender custody directory.",
                            OperatorReauthGuidance());
                        return new(false, false, null, BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                            "Staging directory matches sender custody directory identity.");
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Sender custody issues are reported by LoadSenderCredential.
                }
            }

            if (normalizedLedger is not null && Directory.Exists(normalizedLedger))
            {
                try
                {
                    using var ledgerHandle = PosixPrivateStorage.OpenDirectory(normalizedLedger, requirePrivate: true);
                    if (PosixPrivateStorage.Identity(staging) == PosixPrivateStorage.Identity(ledgerHandle))
                    {
                        addFinding(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid, "staging",
                            "Staging directory must be distinct from the permit ledger directory.",
                            OperatorReauthGuidance());
                        return new(false, false, null, BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                            "Staging directory matches permit ledger directory identity.");
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Ledger issues are reported by ValidateSenderConfigurationAgreement.
                }
            }

            if (!PosixPrivateStorage.IsSourcePathAbsent(staging, "bedrock-counter.json"))
            {
                obsoleteCounterDetected = true;
                addFinding(BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration, "staging",
                    "Obsolete bedrock-counter.json detected in staging directory; superseded by #38 local token accounting.",
                    new(BedrockActionScope.ScopedAdminRenewal,
                        "Remove obsolete bedrock-counter.json from staging directory.",
                        "Remove legacy counter credentials before staging renewal.",
                        RequiresMfaOrReauth: false,
                        MutatesAwsIam: false));
                return new(false, false, null, BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration,
                    "Obsolete bedrock-counter.json detected in staging directory.");
            }

            using var stagedFile = PosixPrivateStorage.OpenReceipt(staging, "bedrock-sender.json");
            if (stagedFile is null)
            {
                return new(Present: false, Valid: false, ExpiresAtUtc: null,
                    FailureCode: BedrockReadinessFailureCode.None, Message: "No staged renewal credential present.");
            }

            PosixPrivateStorage.RequireExclusiveAcl(stagedFile);
            var stagedBytes = DedicatedProviderSender.Read(staging, "bedrock-sender.json", 16384);
            BedrockSignedTransport.Credential? stagedCred;
            try
            {
                stagedCred = JsonSerializer.Deserialize<BedrockSignedTransport.Credential>(stagedBytes, QualifiedGateway.Json);
            }
            catch (JsonException)
            {
                return new(Present: true, Valid: false, ExpiresAtUtc: null,
                    FailureCode: BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    Message: "Staged bedrock-sender.json is malformed.");
            }

            if (stagedCred is null)
            {
                return new(Present: true, Valid: false, ExpiresAtUtc: null,
                    FailureCode: BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    Message: "Staged bedrock-sender.json is malformed.");
            }

            var validation = BedrockCredentialActivation.ValidateStsCredential(
                stagedCred.AccessKeyId, stagedCred.SecretAccessKey, stagedCred.SessionToken, stagedCred.Expiration, now);
            if (validation is { } invalid)
            {
                return new(Present: true, Valid: false, ExpiresAtUtc: stagedCred.Expiration,
                    FailureCode: invalid.Code, Message: invalid.Message);
            }

            return new(Present: true, Valid: true, ExpiresAtUtc: stagedCred.Expiration,
                FailureCode: BedrockReadinessFailureCode.None, Message: "Staged short-lived STS credential is valid and ready for activation.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            addFinding(BedrockReadinessFailureCode.UnsafeCustodyPermissions, "staging",
                "Staging directory or staged credential has unsafe POSIX permissions (expected 0700 directory and 0600 regular file).",
                new(BedrockActionScope.ScopedAdminRenewal,
                    "Restrict staging directory to chmod 0700 and bedrock-sender.json to chmod 0600.",
                    "Repair owner-only POSIX permissions on the staging directory and re-run readiness verification.",
                    RequiresMfaOrReauth: false,
                    MutatesAwsIam: false));
            return new(Present: false, Valid: false, ExpiresAtUtc: null,
                FailureCode: BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                Message: "Staging directory is missing or has unsafe POSIX permissions.");
        }
    }

    private static (BedrockSessionState State, AwsSigningCredential? Credential, TimeSpan? RemainingTtl, DateTimeOffset? StsExpiresAtUtc) ParseCredentialBytes(
        byte[] bytes,
        TimeSpan maxCallDuration,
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
            parsed.SessionToken is not { } sessionToken ||
            !GatewayInferenceProvider.ValidToken(sessionToken) ||
            sessionToken.Length > BedrockCredentialActivation.MaximumSessionTokenLength ||
            !AwsSigV4Signer.IsSafeCredentialValue(parsed.AccessKeyId, 128) ||
            !AwsSigV4Signer.IsSafeCredentialValue(parsed.SecretAccessKey, 256) ||
            parsed.Expiration is not { } expiration)
        {
            addFinding(BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "custody",
                "Bedrock sender credential file is malformed or missing a short-lived STS session token/expiration.",
                OperatorReauthGuidance());
            return (BedrockSessionState.Missing, null, null, null);
        }

        var signingCredential = new AwsSigningCredential(
            parsed.AccessKeyId, parsed.SecretAccessKey, parsed.SessionToken, expiration);

        secretsToRedact.Add(signingCredential.AccessKeyId);
        secretsToRedact.Add(signingCredential.SecretAccessKey);
        if (signingCredential.SessionToken is not null)
            secretsToRedact.Add(signingCredential.SessionToken);

        var remaining = expiration - now;
        if (remaining <= maxCallDuration)
        {
            addFinding(BedrockReadinessFailureCode.SessionExpired, "session",
                remaining <= TimeSpan.Zero
                    ? "Short-lived AWS STS sender session has expired."
                    : "Short-lived AWS STS sender session has insufficient remaining lifetime for a bounded call.",
                OperatorReauthGuidance());
            return (BedrockSessionState.Expired, null, remaining, expiration);
        }

        return (BedrockSessionState.Active, signingCredential, remaining, expiration);
    }

    private static (byte[]? Spki, bool Unsafe) LoadPublicKeySpki(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return (null, false);
        var normalized = Path.GetFullPath(path);
        if (!string.Equals(normalized, path, StringComparison.Ordinal))
            return (null, true);

        byte[] bytes;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var parent = Path.GetDirectoryName(normalized);
                var fileName = Path.GetFileName(normalized);
                if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(fileName))
                    return (null, false);

                using var parentHandle = PosixPrivateStorage.OpenDirectory(parent, requirePrivate: false);
                using var fileHandle = PosixPrivateStorage.OpenReceipt(parentHandle, fileName);
                if (fileHandle is null)
                    return (null, false);
                PosixPrivateStorage.RequireExclusiveAcl(fileHandle);
                using var stream = new FileStream(fileHandle, FileAccess.Read);
                if (stream.Length is <= 0 or > 4096)
                    return (null, false);
                bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1)
                    return (null, false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Distinguish a genuinely absent file/directory (with no symlink ancestors) from unsafe custody/symlinks.
                if (!HasSymlinkInPath(normalized) && !File.Exists(normalized))
                    return (null, false);
                return (null, true);
            }
        }
        else
        {
            var info = new FileInfo(normalized);
            if (!info.Exists && info.LinkTarget is null)
                return (null, false);
            if (info.LinkTarget is not null)
                return (null, true);
            try
            {
                bytes = File.ReadAllBytes(normalized);
                if (bytes.Length is <= 0 or > 4096)
                    return (null, false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return (null, false);
            }
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(bytes, out var consumed);
            if (consumed != bytes.Length || ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                return (null, false);
            return (ecdsa.ExportSubjectPublicKeyInfo(), false);
        }
        catch (CryptographicException)
        {
            return (null, false);
        }
    }

    private static bool HasSymlinkInPath(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                var attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // Keep walking upward to detect symlinked ancestors.
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return true;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                break;
            current = parent;
        }
        return false;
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

    internal static string? ExtractRoleAccount(string? arn)
    {
        if (string.IsNullOrWhiteSpace(arn) || !arn.StartsWith("arn:aws:sts::", StringComparison.Ordinal))
            return null;
        var rest = arn["arn:aws:sts::".Length..];
        const string marker = ":assumed-role/";
        var idx = rest.IndexOf(marker, StringComparison.Ordinal);
        return idx == 12 && rest[..12].All(char.IsAsciiDigit) ? rest[..12] : null;
    }

    internal static string? ExtractRoleNameForAccount(string? arn, string expectedAccountId)
    {
        if (!IsValidAccountId(expectedAccountId) || string.IsNullOrWhiteSpace(arn))
            return null;
        var prefix = $"arn:aws:sts::{expectedAccountId}:assumed-role/";
        if (!arn.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var parts = arn[prefix.Length..].Split('/');
        return parts.Length == 2 && parts.All(part => part is { Length: > 0 and <= 64 } &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '@' or '+' or '=' or ','))
            ? parts[0] : null;
    }

    internal static string? ExtractRoleName(string? arn) =>
        ExtractRoleAccount(arn) is { } account ? ExtractRoleNameForAccount(arn, account) : null;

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
