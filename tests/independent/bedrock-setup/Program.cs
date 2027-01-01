using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using static FixtureConstants;

(string Name, Func<Task> Run)[] cases =
[
    (nameof(SigV4SignsStsGetCallerIdentityPostRequest), SigV4SignsStsGetCallerIdentityPostRequest),
    (nameof(SigV4SignsBedrockControlPlaneGetAndPostRequests), SigV4SignsBedrockControlPlaneGetAndPostRequests),
    (nameof(AccountAndRegionMatchPassesReadiness), AccountAndRegionMatchPassesReadiness),
    (nameof(AccountMismatchFailsClosedWithActionableGuidance), AccountMismatchFailsClosedWithActionableGuidance),
    (nameof(RegionMismatchAndChinaPartitionFailClosed), RegionMismatchAndChinaPartitionFailClosed),
    (nameof(EligibleModelWithLocalAccountingPassesAndUnsupportedModelFailsClosed), EligibleModelWithLocalAccountingPassesAndUnsupportedModelFailsClosed),
    (nameof(MissingLocalTokenOrCostBoundFailsClosed), MissingLocalTokenOrCostBoundFailsClosed),
    (nameof(ObsoleteCountTokensConfigAndLegacyCounterFileRejected), ObsoleteCountTokensConfigAndLegacyCounterFileRejected),
    (nameof(MissingOrDeniedSenderRoleFailsClosed), MissingOrDeniedSenderRoleFailsClosed),
    (nameof(ReconcilerKeyEqualityAndUnsafePosixPermissionsFailClosed), ReconcilerKeyEqualityAndUnsafePosixPermissionsFailClosed),
    (nameof(ShortLivedSessionProactiveExpiryDetectionAndExpiredRevokedRefusal), ShortLivedSessionProactiveExpiryDetectionAndExpiredRevokedRefusal),
    (nameof(GuidanceDistinguishesReadOnlyReadinessFromScopedAdminActionsAndMfaHandoff), GuidanceDistinguishesReadOnlyReadinessFromScopedAdminActionsAndMfaHandoff),
    (nameof(AtomicBedrockCredentialRenewalActivationAndFenceSafety), AtomicBedrockCredentialRenewalActivationAndFenceSafety),
    (nameof(ReadinessApiDeniesForeignUserAndUnauthorizedWorkspace), ReadinessApiDeniesForeignUserAndUnauthorizedWorkspace),
    (nameof(ZeroCredentialSecretDisclosureAndZeroUnapprovedMutationsOrDispatches), ZeroCredentialSecretDisclosureAndZeroUnapprovedMutationsOrDispatches),
    (nameof(LocalFirstNonAwsProvidersPreservedWhenBedrockFailsOrUnconfigured), LocalFirstNonAwsProvidersPreservedWhenBedrockFailsOrUnconfigured),
    (nameof(AdapterFlowsCustodyInvalidAndCostBoundMissingThroughProviderReadiness), AdapterFlowsCustodyInvalidAndCostBoundMissingThroughProviderReadiness),
    (nameof(AdapterAppliesExactTimeExpiresAtUtcAndNullMeansUnknown), AdapterAppliesExactTimeExpiresAtUtcAndNullMeansUnknown),
    (nameof(SnapshotInvalidatedWhenCredentialVersionRouteAccountOrRegionChanges), SnapshotInvalidatedWhenCredentialVersionRouteAccountOrRegionChanges),
    (nameof(LiveProviderRunRemainsPendingAfterStsAndModelChecks), LiveProviderRunRemainsPendingAfterStsAndModelChecks),
    (nameof(HttpRoutesEnforce401_403_404ParityRenewalAndAuthorityRecheck), HttpRoutesEnforce401_403_404ParityRenewalAndAuthorityRecheck),
    (nameof(SharedProviderReadinessRedactsAllBedrockSecretsAccountsEndpointsAndAmounts), SharedProviderReadinessRedactsAllBedrockSecretsAccountsEndpointsAndAmounts),
    (nameof(CachedVerifiedSnapshotDoesNotOverrideCurrentCustodyFailure), CachedVerifiedSnapshotDoesNotOverrideCurrentCustodyFailure),
    (nameof(EarlierCurrentExpiryPreservedOverLaterCachedExpiry), EarlierCurrentExpiryPreservedOverLaterCachedExpiry),
    (nameof(SameModelRouteChangeInvalidatesSnapshot), SameModelRouteChangeInvalidatesSnapshot),
    (nameof(BindingChangeDuringAsyncEvaluationDiscardsStaleSnapshot), BindingChangeDuringAsyncEvaluationDiscardsStaleSnapshot),
    (nameof(LongerRouteDeadlineComputesExactExpiresAtUtcAndStaleBoundary), LongerRouteDeadlineComputesExactExpiresAtUtcAndStaleBoundary),
    (nameof(HttpBedrockReadinessFlowsRedactedThroughSharedProviderReadiness), HttpBedrockReadinessFlowsRedactedThroughSharedProviderReadiness),
    (nameof(HttpStsRejectionWithFutureExpiryMapsToUnavailableNotStale), HttpStsRejectionWithFutureExpiryMapsToUnavailableNotStale),
    (nameof(RenewalProducesRealDedicatedSenderConfigurationAndRejectsExtraStagedFields), RenewalProducesRealDedicatedSenderConfigurationAndRejectsExtraStagedFields),
    (nameof(ReadinessFailsClosedOnWithdrawnPendingFenceOrConfigDigestMismatch), ReadinessFailsClosedOnWithdrawnPendingFenceOrConfigDigestMismatch),
    (nameof(AdapterMapsAccountMismatchAndUnsupportedModelToUnavailable), AdapterMapsAccountMismatchAndUnsupportedModelToUnavailable),
    (nameof(PersistedSnapshotsAreIsolatedPerWorkspace), PersistedSnapshotsAreIsolatedPerWorkspace),
    (nameof(UpstreamOutagesReturnUpstreamUnavailableNotUnsupportedModelOrRevoked), UpstreamOutagesReturnUpstreamUnavailableNotUnsupportedModelOrRevoked),
    (nameof(CachedExpiredSnapshotDoesNotOverrideLiveCustodyFailure), CachedExpiredSnapshotDoesNotOverrideLiveCustodyFailure),
    (nameof(SessionTokenBoundary4096Accepted4097RejectedPreservingActiveFiles), SessionTokenBoundary4096Accepted4097RejectedPreservingActiveFiles),
    (nameof(MissingConfigurationAndExtraCredentialVersionFailClosedBeforeUpstream), MissingConfigurationAndExtraCredentialVersionFailClosedBeforeUpstream),
    (nameof(HttpModelOutage429And503CarryUnavailableThroughSharedReadinessAndRecover), HttpModelOutage429And503CarryUnavailableThroughSharedReadinessAndRecover),
    (nameof(LiveCustodyFailureWithPastAndExactBoundaryExpiryStaysUnavailable), LiveCustodyFailureWithPastAndExactBoundaryExpiryStaysUnavailable),
    (nameof(Pass1WiringTests.BedrockHostConfigurationLoadsPinnedAndEnvAndFailsClosedOnInvalidOrPartial), Pass1WiringTests.BedrockHostConfigurationLoadsPinnedAndEnvAndFailsClosedOnInvalidOrPartial),
    (nameof(Pass1WiringTests.ManagementHostWiringEndToEndLoopbackReadinessPreflightStageRenewAndDemotedMember404), Pass1WiringTests.ManagementHostWiringEndToEndLoopbackReadinessPreflightStageRenewAndDemotedMember404),
    (nameof(Pass1WiringTests.ReadinessAgreesWithSenderOnAccountRoleAndConfigDrift), Pass1WiringTests.ReadinessAgreesWithSenderOnAccountRoleAndConfigDrift),
    (nameof(Pass1WiringTests.ReadinessAgreesWithSenderOnPermitLedgerOverlapAndInodeSwap), Pass1WiringTests.ReadinessAgreesWithSenderOnPermitLedgerOverlapAndInodeSwap),
    (nameof(Pass1WiringTests.ReadinessAgreesWithSenderOnAuthorityKeysAndPosixSymlinkCustody), Pass1WiringTests.ReadinessAgreesWithSenderOnAuthorityKeysAndPosixSymlinkCustody),
    (nameof(Pass1WiringTests.DedicatedProviderSenderRefusesDispatchWhenBedrockPendingFencePresent), Pass1WiringTests.DedicatedProviderSenderRefusesDispatchWhenBedrockPendingFencePresent),
    (nameof(Pass1WiringTests.StagingDirectoryObsoleteCounterAndRemainingTtlWithinMaxCallDurationFailClosed), Pass1WiringTests.StagingDirectoryObsoleteCounterAndRemainingTtlWithinMaxCallDurationFailClosed),
    (nameof(Pass1WiringTests.StageEndpointRejectsStaticAkiaKeysOversizedTokensAndLeaksZeroSecrets), Pass1WiringTests.StageEndpointRejectsStaticAkiaKeysOversizedTokensAndLeaksZeroSecrets),
    (nameof(Pass1WiringTests.RenewalRequalificationReadinessAndStubDispatchSucceedEndToEnd), Pass1WiringTests.RenewalRequalificationReadinessAndStubDispatchSucceedEndToEnd),
    (nameof(Pass1WiringTests.TwoUidSenderBoundaryEnforcesControlBearerIsolationAndZeroWorkerCustodyAccess), Pass1WiringTests.TwoUidSenderBoundaryEnforcesControlBearerIsolationAndZeroWorkerCustodyAccess),
    (nameof(Pass1WiringTests.MaxRequestBodySizeZeroAllowsValidPreflightStageRenewAndRejectsOversizedWith413), Pass1WiringTests.MaxRequestBodySizeZeroAllowsValidPreflightStageRenewAndRejectsOversizedWith413),
    (nameof(Pass1WiringTests.SeparateQualifierRequalificationAndAtomicSenderApplyEnforceRoleAndNoPartialWrites), Pass1WiringTests.SeparateQualifierRequalificationAndAtomicSenderApplyEnforceRoleAndNoPartialWrites),
    (nameof(Pass1WiringTests.ConsolePortalAllowsDirectNavigationToAdminBedrockSetupPage), Pass1WiringTests.ConsolePortalAllowsDirectNavigationToAdminBedrockSetupPage),
    (nameof(Pass1WiringTests.InitialQualificationApplyAndReceiverLoadEnforceStsExpiryCapAndFailClosedOnMissingExpiry), Pass1WiringTests.InitialQualificationApplyAndReceiverLoadEnforceStsExpiryCapAndFailClosedOnMissingExpiry),
    (nameof(Pass1WiringTests.RequalificationAndApplyEnforceStsCapWithAndWithoutStsExpiresAtFlag), Pass1WiringTests.RequalificationAndApplyEnforceStsCapWithAndWithoutStsExpiresAtFlag),
    (nameof(Pass1WiringTests.MissingStsOrQualificationExpiryFailsClosedAcrossRequalifyApplyAndReadiness), Pass1WiringTests.MissingStsOrQualificationExpiryFailsClosedAcrossRequalifyApplyAndReadiness),
    (nameof(Pass1WiringTests.ReadinessApiAndSenderControlComputeEffectiveExpiryMinOfQualificationAndSts), Pass1WiringTests.ReadinessApiAndSenderControlComputeEffectiveExpiryMinOfQualificationAndSts),
    (nameof(Pass1WiringTests.RequalificationCliRunAppliesValidStsExpiresAtFlag), Pass1WiringTests.RequalificationCliRunAppliesValidStsExpiresAtFlag),
];

var failed = 0;
foreach (var test in cases)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {test.Name}: {error.GetType().Name}: {error.Message}");
    }
}

Console.WriteLine($"Bedrock setup readiness checks: {cases.Length - failed} passed, {failed} failed, 0 skipped.");
return failed == 0 ? 0 : 1;

static async Task SigV4SignsStsGetCallerIdentityPostRequest()
{
    var now = new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero);
    var credential = new AwsSigningCredential(SentinelAccessKeyId, SentinelSecretKey, SentinelSessionToken, now.AddHours(1));
    AssertTrue(!credential.ToString().Contains(SentinelAccessKeyId, StringComparison.Ordinal), "Credential ToString leaked access key.");
    AssertTrue(!credential.ToString().Contains(SentinelSecretKey, StringComparison.Ordinal), "Credential ToString leaked secret key.");
    AssertTrue(!credential.ToString().Contains(SentinelSessionToken, StringComparison.Ordinal), "Credential ToString leaked session token.");

    using var request = AwsSigV4Signer.CreateStsGetCallerIdentityRequest(ValidRegion, credential, now);
    AssertEqual(HttpMethod.Post, request.Method, "STS GetCallerIdentity must use POST.");
    AssertEqual(new Uri($"https://sts.{ValidRegion}.amazonaws.com/"), request.RequestUri, "Unexpected STS endpoint.");
    var body = await request.Content!.ReadAsByteArrayAsync();
    AssertEqual("Action=GetCallerIdentity&Version=2011-06-15", Encoding.UTF8.GetString(body), "Unexpected STS form payload.");
    AssertEqual(SentinelSessionToken, request.Headers.GetValues("x-amz-security-token").Single(), "Missing session token header.");
    AssertEqual("20261226T180000Z", request.Headers.GetValues("x-amz-date").Single(), "Unexpected x-amz-date header.");
    AssertEqual($"sts.{ValidRegion}.amazonaws.com", request.Headers.GetValues("host").Single(), "Unexpected host header.");

    var expectedAuth = ComputeExpectedAuthorization(HttpMethod.Post, request.RequestUri!, body, ValidRegion, "sts", credential, now);
    AssertEqual(expectedAuth, request.Headers.GetValues("Authorization").Single(), "STS SigV4 Authorization header mismatch.");
}

static async Task SigV4SignsBedrockControlPlaneGetAndPostRequests()
{
    var now = new DateTimeOffset(2026, 12, 26, 18, 5, 0, TimeSpan.Zero);
    var credential = new AwsSigningCredential(SentinelAccessKeyId, SentinelSecretKey, SentinelSessionToken, now.AddHours(1));

    var getUri = new Uri($"https://bedrock.{ValidRegion}.amazonaws.com/foundation-models?byOutputModality=TEXT&byProvider=Qwen");
    using var getRequest = AwsSigV4Signer.CreateBedrockControlPlaneRequest(HttpMethod.Get, getUri, ReadOnlySpan<byte>.Empty, ValidRegion, credential, now);
    AssertEqual(HttpMethod.Get, getRequest.Method, "Control-plane GET method mismatch.");
    var expectedGetAuth = ComputeExpectedAuthorization(HttpMethod.Get, getUri, [], ValidRegion, "bedrock", credential, now);
    AssertEqual(expectedGetAuth, getRequest.Headers.GetValues("Authorization").Single(), "Bedrock GET SigV4 mismatch.");

    var postUri = new Uri($"https://bedrock.{ValidRegion}.amazonaws.com/model-invocation-logging-configuration");
    var postBody = Encoding.UTF8.GetBytes("""{"dryRun":true}""");
    using var postRequest = AwsSigV4Signer.CreateBedrockControlPlaneRequest(HttpMethod.Post, postUri, postBody, ValidRegion, credential, now);
    AssertEqual(HttpMethod.Post, postRequest.Method, "Control-plane POST method mismatch.");
    AssertTrue((await postRequest.Content!.ReadAsByteArrayAsync()).SequenceEqual(postBody), "POST body bytes changed.");
    var expectedPostAuth = ComputeExpectedAuthorization(HttpMethod.Post, postUri, postBody, ValidRegion, "bedrock", credential, now);
    AssertEqual(expectedPostAuth, postRequest.Headers.GetValues("Authorization").Single(), "Bedrock POST SigV4 mismatch.");
}

static async Task AccountAndRegionMatchPassesReadiness()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());
    var handler = new RecordingAwsHandler(clock.GetUtcNow());
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
    var request = fixture.CreateValidRequest(clock.GetUtcNow());

    var report = await evaluator.EvaluateAsync(request);

    AssertEqual(BedrockSetupState.Ready, report.State, "Expected Ready state for valid account, region, model, accounting, and custody.");
    AssertEqual(BedrockSessionState.Active, report.SessionState, "Expected Active session state.");
    AssertEqual(ValidAccountId, report.VerifiedAccountId, "Verified account ID mismatch.");
    AssertEqual(ValidRegion, report.VerifiedRegion, "Verified region mismatch.");
    AssertEqual(SupportedModelId, report.VerifiedModelId, "Verified model ID mismatch.");
    AssertTrue(report.RemainingSessionTtl == TimeSpan.FromHours(1), "Expected 1h remaining TTL.");
    AssertTrue(report.LocalAccountingVerified, "Local accounting must be verified.");
    AssertTrue(report.CustodyVerified, "Custody separation must be verified.");
    AssertTrue(!report.ObsoleteCounterConfigDetected, "Unexpected obsolete counter flag.");
    AssertTrue(report.NonAwsProvidersUnaffected, "Non-AWS providers must remain unaffected.");
    AssertEqual(0, report.Findings.Count, "Expected zero findings on valid setup.");
}

static async Task AccountMismatchFailsClosedWithActionableGuidance()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());
    var handler = new RecordingAwsHandler(clock.GetUtcNow())
    {
        CallerAccountId = ForeignAccountId,
        CallerArn = $"arn:aws:sts::{ForeignAccountId}:assumed-role/confluxor-bedrock-sender/session-1"
    };
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);

    var report = await evaluator.EvaluateAsync(fixture.CreateValidRequest(clock.GetUtcNow()));

    AssertEqual(BedrockSetupState.NotReady, report.State, "Account mismatch must fail closed.");
    AssertTrue(report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.AccountMismatch && f.Guidance is not null),
        "Expected AccountMismatch finding with actionable guidance.");
}

static async Task RegionMismatchAndChinaPartitionFailClosed()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());

    var cnHandler = new RecordingAwsHandler(clock.GetUtcNow());
    var cnEvaluator = new BedrockSetupReadinessEvaluator(clock, _ => cnHandler);
    var cnBase = fixture.CreateValidRequest(clock.GetUtcNow());
    var cnRequest = cnBase with
    {
        ExpectedRegion = ChinaRegion,
        Model = cnBase.Model with { Region = ChinaRegion }
    };
    var cnReport = await cnEvaluator.EvaluateAsync(cnRequest);
    AssertEqual(BedrockSetupState.NotReady, cnReport.State, "cn-* partition must fail closed.");
    AssertTrue(cnReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsupportedRegionPartition),
        "Expected UnsupportedRegionPartition finding for cn-north-1.");
    AssertTrue(!cnHandler.Requests.Any(r => r.Uri.Host.Contains(".cn-", StringComparison.Ordinal)),
        "Must not send outbound requests to cn-* endpoints.");

    var mismatchHandler = new RecordingAwsHandler(clock.GetUtcNow());
    var mismatchEvaluator = new BedrockSetupReadinessEvaluator(clock, _ => mismatchHandler);
    var mismatchBase = fixture.CreateValidRequest(clock.GetUtcNow());
    var mismatchRequest = mismatchBase with
    {
        ExpectedRegion = ValidRegion,
        Model = mismatchBase.Model with { Region = OtherRegion }
    };
    var mismatchReport = await mismatchEvaluator.EvaluateAsync(mismatchRequest);
    AssertEqual(BedrockSetupState.NotReady, mismatchReport.State, "Region mismatch must fail closed.");
    AssertTrue(mismatchReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.RegionMismatch),
        "Expected RegionMismatch finding.");
}

static async Task EligibleModelWithLocalAccountingPassesAndUnsupportedModelFailsClosed()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());

    var okEvaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
    var okReport = await okEvaluator.EvaluateAsync(fixture.CreateValidRequest(clock.GetUtcNow()));
    AssertEqual(BedrockSetupState.Ready, okReport.State, "Supported local-accounting model should pass.");

    var badHandler = new RecordingAwsHandler(clock.GetUtcNow())
    {
        ModelStatusCode = HttpStatusCode.NotFound,
        ModelLifecycleStatus = "LEGACY"
    };
    var badEvaluator = new BedrockSetupReadinessEvaluator(clock, _ => badHandler);
    var badBase = fixture.CreateValidRequest(clock.GetUtcNow());
    var badRequest = badBase with
    {
        Model = badBase.Model with { ModelId = "unsupported.vendor-model-x" }
    };
    var badReport = await badEvaluator.EvaluateAsync(badRequest);
    AssertEqual(BedrockSetupState.NotReady, badReport.State, "Unsupported model must fail closed.");
    AssertTrue(badReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsupportedModel),
        "Expected UnsupportedModel finding.");
}

static async Task MissingLocalTokenOrCostBoundFailsClosed()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
    var valid = fixture.CreateValidRequest(clock.GetUtcNow());

    var noLocalAccounting = await evaluator.EvaluateAsync(valid with
    {
        Model = valid.Model with { LocalInputAccounting = null }
    });
    AssertEqual(BedrockSetupState.NotReady, noLocalAccounting.State, "Missing local accounting bound must fail closed.");
    AssertTrue(!noLocalAccounting.LocalAccountingVerified, "LocalAccountingVerified must be false.");
    AssertTrue(noLocalAccounting.Findings.Any(f => f.Code == BedrockReadinessFailureCode.MissingLocalAccountingBound),
        "Expected MissingLocalAccountingBound finding.");

    var noTariff = await evaluator.EvaluateAsync(valid with
    {
        Model = valid.Model with { Tariff = null }
    });
    AssertEqual(BedrockSetupState.NotReady, noTariff.State, "Missing cost tariff must fail closed.");
    AssertTrue(noTariff.Findings.Any(f => f.Code == BedrockReadinessFailureCode.MissingCostBound),
        "Expected MissingCostBound finding.");

    var expiredTariff = await evaluator.EvaluateAsync(valid with
    {
        Model = valid.Model with { Tariff = valid.Model.Tariff! with { ExpiresAt = clock.GetUtcNow().AddMinutes(-5) } }
    });
    AssertEqual(BedrockSetupState.NotReady, expiredTariff.State, "Expired cost tariff must fail closed.");
    AssertTrue(expiredTariff.Findings.Any(f => f.Code == BedrockReadinessFailureCode.MissingCostBound),
        "Expected MissingCostBound finding for expired tariff.");
}

static async Task ObsoleteCountTokensConfigAndLegacyCounterFileRejected()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
    var valid = fixture.CreateValidRequest(clock.GetUtcNow());

    var requireCountReport = await evaluator.EvaluateAsync(valid with
    {
        Model = valid.Model with { RequireInputTokenCount = true }
    });
    AssertTrue(requireCountReport.ObsoleteCounterConfigDetected, "RequireInputTokenCount must flag obsolete counter config.");
    AssertTrue(requireCountReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration &&
        f.Message.Contains("38", StringComparison.Ordinal)), "Expected ObsoleteCountTokensConfiguration referencing #38.");

    var legacyRoleReport = await evaluator.EvaluateAsync(valid with
    {
        Custody = valid.Custody with { LegacyCounterRoleArn = LegacyCounterRoleArn }
    });
    AssertTrue(legacyRoleReport.ObsoleteCounterConfigDetected, "Legacy counter role ARN must be rejected.");
    AssertTrue(legacyRoleReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration),
        "Expected ObsoleteCountTokensConfiguration for legacy counter role.");

    fixture.WritePrivateFile(fixture.SenderDirectory, "bedrock-counter.json", """{"accessKeyId":"OLD","secretAccessKey":"OLD"}""");
    var legacyFileReport = await evaluator.EvaluateAsync(valid);
    AssertEqual(BedrockSetupState.NotReady, legacyFileReport.State, "Legacy bedrock-counter.json must fail closed.");
    AssertTrue(legacyFileReport.ObsoleteCounterConfigDetected, "Legacy bedrock-counter.json must be flagged.");
    AssertTrue(legacyFileReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration),
        "Expected ObsoleteCountTokensConfiguration for bedrock-counter.json.");
}

static async Task MissingOrDeniedSenderRoleFailsClosed()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));

    using (var missingFixture = new BedrockFixtureDirectory(clock.GetUtcNow(), writeSenderCredential: false))
    {
        var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
        var report = await evaluator.EvaluateAsync(missingFixture.CreateValidRequest(clock.GetUtcNow()));
        AssertEqual(BedrockSetupState.NotReady, report.State, "Missing sender credential must fail closed.");
        AssertEqual(BedrockSessionState.Missing, report.SessionState, "Expected Missing session state.");
        AssertTrue(report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SenderRoleMissingOrDenied),
            "Expected SenderRoleMissingOrDenied when sender credential file is absent.");
    }

    using (var deniedFixture = new BedrockFixtureDirectory(clock.GetUtcNow()))
    {
        var handler = new RecordingAwsHandler(clock.GetUtcNow())
        {
            StsStatusCode = HttpStatusCode.Forbidden,
            StsErrorCode = "AccessDenied"
        };
        var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
        var report = await evaluator.EvaluateAsync(deniedFixture.CreateValidRequest(clock.GetUtcNow()));
        AssertEqual(BedrockSetupState.NotReady, report.State, "Denied sender role must fail closed.");
        AssertTrue(report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SenderRoleMissingOrDenied),
            "Expected SenderRoleMissingOrDenied on STS AccessDenied.");
    }
}

static async Task ReconcilerKeyEqualityAndUnsafePosixPermissionsFailClosed()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));

    using (var sameKeyFixture = new BedrockFixtureDirectory(clock.GetUtcNow()))
    {
        var valid = sameKeyFixture.CreateValidRequest(clock.GetUtcNow());
        var report = await evaluator.EvaluateAsync(valid with
        {
            Custody = valid.Custody with { ReconcilerPublicKeyPath = valid.Custody.PermitAuthorityKeyPath }
        });
        AssertEqual(BedrockSetupState.NotReady, report.State, "Shared reconciler/permit authority key must fail closed.");
        AssertTrue(!report.CustodyVerified, "CustodyVerified must be false.");
        AssertTrue(report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority),
            "Expected ReconcilerKeySharesPermitAuthority finding.");
    }

    using (var sameRoleFixture = new BedrockFixtureDirectory(clock.GetUtcNow()))
    {
        var valid = sameRoleFixture.CreateValidRequest(clock.GetUtcNow());
        var report = await evaluator.EvaluateAsync(valid with
        {
            Custody = valid.Custody with { ExpectedReconcilerRoleArn = SenderRoleArn }
        });
        AssertEqual(BedrockSetupState.NotReady, report.State, "Identical sender and reconciler role ARNs must fail closed.");
        AssertTrue(report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.CustodyTrustSeparationInvalid),
            "Expected CustodyTrustSeparationInvalid finding.");
    }

    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
    {
        using var unsafeFixture = new BedrockFixtureDirectory(clock.GetUtcNow());
        var senderFile = Path.Combine(unsafeFixture.SenderDirectory, "bedrock-sender.json");
        File.SetUnixFileMode(senderFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var fileReport = await evaluator.EvaluateAsync(unsafeFixture.CreateValidRequest(clock.GetUtcNow()));
        AssertEqual(BedrockSetupState.NotReady, fileReport.State, "World-readable credential file must fail closed.");
        AssertTrue(fileReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions),
            "Expected UnsafeCustodyPermissions for 0644 credential file.");

        File.SetUnixFileMode(senderFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetUnixFileMode(unsafeFixture.SenderDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        var dirReport = await evaluator.EvaluateAsync(unsafeFixture.CreateValidRequest(clock.GetUtcNow()));
        AssertTrue(dirReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions),
            "Expected UnsafeCustodyPermissions for 0755 custody directory.");

        File.SetUnixFileMode(unsafeFixture.SenderDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var target = senderFile + ".target";
        File.Move(senderFile, target);
        File.CreateSymbolicLink(senderFile, target);
        var linkReport = await evaluator.EvaluateAsync(unsafeFixture.CreateValidRequest(clock.GetUtcNow()));
        AssertTrue(linkReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions),
            "Expected UnsafeCustodyPermissions for symlinked credential file.");
    }
}

static async Task ShortLivedSessionProactiveExpiryDetectionAndExpiredRevokedRefusal()
{
    var start = new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow(), sessionTtl: TimeSpan.FromMinutes(8));
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
    var request = fixture.CreateValidRequest(clock.GetUtcNow()) with { ProactiveRenewalWindow = TimeSpan.FromMinutes(15) };

    var expiring = await evaluator.EvaluateAsync(request);
    AssertEqual(BedrockSetupState.ExpiringSoon, expiring.State, "8m TTL inside 15m window must report ExpiringSoon.");
    AssertEqual(BedrockSessionState.ExpiringSoon, expiring.SessionState, "Expected ExpiringSoon session state.");
    AssertEqual(TimeSpan.FromMinutes(8), expiring.RemainingSessionTtl, "Expected exact 8m remaining TTL.");

    clock.Advance(TimeSpan.FromMinutes(10));
    var expired = await evaluator.EvaluateAsync(request);
    AssertEqual(BedrockSetupState.NotReady, expired.State, "Expired session must fail closed.");
    AssertEqual(BedrockSessionState.Expired, expired.SessionState, "Expected Expired session state.");
    AssertTrue(expired.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SessionExpired),
        "Expected SessionExpired finding.");

    var revokedClock = new FakeTimeProvider(start);
    using var revokedFixture = new BedrockFixtureDirectory(revokedClock.GetUtcNow(), sessionTtl: TimeSpan.FromHours(1));
    var revokedHandler = new RecordingAwsHandler(revokedClock.GetUtcNow())
    {
        StsStatusCode = HttpStatusCode.Forbidden,
        StsErrorCode = "ExpiredToken"
    };
    var revokedEvaluator = new BedrockSetupReadinessEvaluator(revokedClock, _ => revokedHandler);
    var revoked = await revokedEvaluator.EvaluateAsync(revokedFixture.CreateValidRequest(revokedClock.GetUtcNow()));
    AssertEqual(BedrockSetupState.NotReady, revoked.State, "Revoked/expired STS token must fail closed.");
    AssertEqual(BedrockSessionState.RevokedOrDenied, revoked.SessionState, "Expected RevokedOrDenied session state.");
    AssertTrue(revoked.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SessionRevokedOrDenied),
        "Expected SessionRevokedOrDenied finding.");
}

static async Task GuidanceDistinguishesReadOnlyReadinessFromScopedAdminActionsAndMfaHandoff()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow(), sessionTtl: TimeSpan.FromMinutes(5));
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
    var request = fixture.CreateValidRequest(clock.GetUtcNow()) with { ProactiveRenewalWindow = TimeSpan.FromMinutes(15) };

    var report = await evaluator.EvaluateAsync(request);

    AssertTrue(report.Guidance.Any(g => g.Scope == BedrockActionScope.ReadOnlyReadiness && !g.MutatesAwsIam),
        "Expected read-only readiness guidance without IAM mutation.");
    var reauth = report.Guidance.FirstOrDefault(g =>
        g.Scope is BedrockActionScope.ScopedOperatorReauth or BedrockActionScope.ScopedAdminRenewal &&
        g.RequiresMfaOrReauth);
    AssertTrue(reauth is not null, "Expected scoped operator/admin MFA reauth guidance.");
    AssertTrue(!reauth!.MutatesAwsIam, "Guidance must not perform or require automatic IAM mutation.");
    AssertTrue(reauth.OfficialAwsFlow.Contains("aws sso login", StringComparison.OrdinalIgnoreCase) ||
        reauth.OfficialAwsFlow.Contains("aws sts assume-role", StringComparison.OrdinalIgnoreCase),
        "Guidance must reference official AWS auth/MFA handoff flow.");
    AssertTrue(!report.Guidance.Any(g => g.OfficialAwsFlow.Contains("AWS_SECRET_ACCESS_KEY", StringComparison.OrdinalIgnoreCase)),
        "Guidance must never ask for static IAM secret keys.");
}

static Task AtomicBedrockCredentialRenewalActivationAndFenceSafety()
{
    var now = new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    using var fixture = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromMinutes(5));
    var configPath = Path.Combine(fixture.SenderDirectory, "configuration.json");
    var initialConfigDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(configPath)));
    var newExpiry = now.AddHours(2);
    fixture.StageRenewal(newExpiry, "ASIA_NEW_KEY_ID_1234", "NEW_SECRET_VALUE_5678", "NEW_SESSION_TOKEN_9999");

    // Stale expected digest must fail without modifying active files.
    var stale = BedrockCredentialActivation.Activate(new(
        fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
        new string('0', 64), ValidAccountId, SenderRoleArn), clock);
    AssertTrue(!stale.Activated, "Stale expected configuration SHA-256 must be refused.");
    AssertEqual(initialConfigDigest, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(configPath))),
        "Stale refusal must not mutate active configuration.json.");

    // Expired staged credential must fail without activating.
    fixture.StageRenewal(now.AddMinutes(-10), "ASIA_EXP_KEY_1234", "EXP_SECRET_5678", "EXP_TOKEN_9999");
    var expired = BedrockCredentialActivation.Activate(new(
        fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
        initialConfigDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(!expired.Activated, "Expired staged credential must be refused.");
    AssertEqual(BedrockReadinessFailureCode.SessionExpired, expired.FailureCode, "Expected SessionExpired on expired staged credential.");

    // Restore valid staged renewal and verify withdrawn marker refusal.
    fixture.StageRenewal(newExpiry, "ASIA_NEW_KEY_ID_1234", "NEW_SECRET_VALUE_5678", "NEW_SESSION_TOKEN_9999");
    fixture.WritePrivateFile(fixture.SenderDirectory, "withdrawn", "withdrawn");
    var withdrawn = BedrockCredentialActivation.Activate(new(
        fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
        initialConfigDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(!withdrawn.Activated, "Withdrawn sender must refuse credential activation.");
    File.Delete(Path.Combine(fixture.SenderDirectory, "withdrawn"));

    // Valid activation must update configuration.json, bedrock-sender.json, and clear pending fence.
    var activated = BedrockCredentialActivation.Activate(new(
        fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
        initialConfigDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(activated.Activated, "Expected atomic activation to succeed.");
    AssertTrue(!string.IsNullOrEmpty(activated.NextConfigurationSha256) &&
        activated.NextConfigurationSha256 != initialConfigDigest, "Expected updated configuration digest.");
    AssertEqual(newExpiry, activated.NewExpirationUtc, "Expected new expiration UTC.");
    AssertTrue(!File.Exists(Path.Combine(fixture.SenderDirectory, BedrockCredentialActivation.PendingFile)),
        "Pending fence file must be removed after atomic activation.");

    // Conflicting pending fence must fail closed.
    fixture.WritePrivateFile(fixture.SenderDirectory, BedrockCredentialActivation.PendingFile,
        """{"priorConfiguration":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","nextConfiguration":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"}""");
    var conflict = BedrockCredentialActivation.Activate(new(
        fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
        activated.NextConfigurationSha256!, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(!conflict.Activated, "Conflicting pending fence must be refused.");
    return Task.CompletedTask;
}

static async Task ReadinessApiDeniesForeignUserAndUnauthorizedWorkspace()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());
    var handler = new RecordingAwsHandler(clock.GetUtcNow());
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
    var workspaceA = Guid.NewGuid();
    var workspaceB = Guid.NewGuid();
    var authorizedUser = Guid.NewGuid();
    var endpoint = new BedrockReadinessEndpoint(
        evaluator,
        ws => ws == workspaceA ? fixture.CreateValidRequest(clock.GetUtcNow()) : null,
        (principal, ws) => principal == authorizedUser && ws == workspaceA);

    var anonymous = await endpoint.GetReadinessAsync(null, workspaceA);
    AssertEqual(BedrockReadinessAccessStatus.Unauthorized, anonymous.Status, "Null caller must receive 401.");
    AssertTrue(anonymous.Report is null, "401 must not return a report.");

    var missingScope = await endpoint.GetReadinessAsync(
        new(authorizedUser, workspaceA, new HashSet<string>(StringComparer.Ordinal), true), workspaceA);
    AssertEqual(BedrockReadinessAccessStatus.Forbidden, missingScope.Status, "Caller missing read scope must receive 403.");
    AssertTrue(missingScope.Report is null, "403 must not return a report.");

    var crossWorkspace = await endpoint.GetReadinessAsync(
        new(authorizedUser, workspaceA, new HashSet<string>(StringComparer.Ordinal) { BedrockReadinessEndpoint.ReadScope }, true), workspaceB);
    AssertEqual(BedrockReadinessAccessStatus.NotFound, crossWorkspace.Status, "Cross-workspace caller must receive 404 (matching #47 parity).");
    AssertTrue(crossWorkspace.Report is null, "Cross-workspace denial must not return a report.");

    var foreignUser = await endpoint.GetReadinessAsync(
        new(Guid.NewGuid(), workspaceA, new HashSet<string>(StringComparer.Ordinal) { BedrockReadinessEndpoint.ReadScope }, false), workspaceA);
    AssertEqual(BedrockReadinessAccessStatus.NotFound, foreignUser.Status, "Foreign unverified user must receive 404 (matching #47 parity).");
    AssertEqual(0, handler.Requests.Count, "Unauthorized calls must trigger zero outbound AWS requests.");

    var allowed = await endpoint.GetReadinessAsync(
        new(authorizedUser, workspaceA, new HashSet<string>(StringComparer.Ordinal) { BedrockReadinessEndpoint.ReadScope }, true), workspaceA);
    AssertEqual(BedrockReadinessAccessStatus.Ok, allowed.Status, "Authorized workspace member must receive 200.");
    AssertTrue(allowed.Report is { State: BedrockSetupState.Ready }, "Authorized response must contain Ready report.");
}

static async Task ZeroCredentialSecretDisclosureAndZeroUnapprovedMutationsOrDispatches()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow());
    var handler = new RecordingAwsHandler(clock.GetUtcNow())
    {
        StsStatusCode = HttpStatusCode.Forbidden,
        StsErrorCode = "AccessDenied",
        StsErrorMessage = $"Denied for {SentinelAccessKeyId} / {SentinelSecretKey} / {SentinelSessionToken}"
    };
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
    var workspace = Guid.NewGuid();
    var user = Guid.NewGuid();
    var endpoint = new BedrockReadinessEndpoint(
        evaluator,
        ws => ws == workspace ? fixture.CreateValidRequest(clock.GetUtcNow()) : null,
        (p, ws) => p == user && ws == workspace);

    var response = await endpoint.GetReadinessAsync(
        new(user, workspace, new HashSet<string>(StringComparer.Ordinal) { BedrockReadinessEndpoint.ReadScope }, true), workspace);
    var json = BedrockReadinessEndpoint.SerializeSanitizedJson(response);

    foreach (var secret in new[] { SentinelAccessKeyId, SentinelSecretKey, SentinelSessionToken })
    {
        AssertTrue(!json.Contains(secret, StringComparison.Ordinal), "Sanitized API JSON leaked credential material.");
        AssertTrue(!response.Report!.Findings.Any(f => f.Message.Contains(secret, StringComparison.Ordinal)),
            "Readiness finding leaked credential material.");
        AssertTrue(!response.Report.Guidance.Any(g => g.Summary.Contains(secret, StringComparison.Ordinal) ||
            g.OfficialAwsFlow.Contains(secret, StringComparison.Ordinal)), "Guidance leaked credential material.");
    }

    AssertTrue(!handler.Requests.Any(r =>
        r.Uri.Host.Contains("iam.amazonaws.com", StringComparison.OrdinalIgnoreCase) ||
        r.Body.Contains("CreateRole", StringComparison.OrdinalIgnoreCase) ||
        r.Body.Contains("PutRolePolicy", StringComparison.OrdinalIgnoreCase) ||
        r.Body.Contains("AttachRolePolicy", StringComparison.OrdinalIgnoreCase)),
        "Readiness check must never perform IAM mutations.");
    AssertTrue(!handler.Requests.Any(r =>
        r.Uri.Host.Contains("bedrock-runtime.", StringComparison.OrdinalIgnoreCase) ||
        r.Uri.AbsolutePath.Contains("/converse", StringComparison.OrdinalIgnoreCase) ||
        r.Uri.AbsolutePath.Contains("/invoke", StringComparison.OrdinalIgnoreCase)),
        "Readiness check must never dispatch inference.");
}

static async Task LocalFirstNonAwsProvidersPreservedWhenBedrockFailsOrUnconfigured()
{
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero));
    await using var registry = new ProviderRegistry();
    var localCapabilities = new ProviderCapabilities(
        "local-ollama-fixture",
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
            .Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unsupported,
        CapabilitySupport.Unsupported,
        CapabilitySupport.Supported,
        CapabilitySupport.Unknown,
        CapabilitySupport.Unsupported,
        ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty)
    {
        Funding = ExecutionFunding.Local,
        InferenceLocation = InferenceLocation.InsideDeployment
    };
    registry.Register(localCapabilities, enabled: true, _ => throw new NotImplementedException("Registry probe only."));

    using var fixture = new BedrockFixtureDirectory(clock.GetUtcNow(), writeSenderCredential: false);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(clock.GetUtcNow()));
    var disabledRequest = fixture.CreateValidRequest(clock.GetUtcNow()) with { BedrockEnabled = false };
    var disabledReport = await evaluator.EvaluateAsync(disabledRequest);
    AssertEqual(BedrockSetupState.NotConfigured, disabledReport.State, "Disabled Bedrock must report NotConfigured.");
    AssertTrue(disabledReport.NonAwsProvidersUnaffected, "Non-AWS providers must remain unaffected when Bedrock is disabled.");

    var failedReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(clock.GetUtcNow()));
    AssertEqual(BedrockSetupState.NotReady, failedReport.State, "Missing Bedrock credential must report NotReady.");
    AssertTrue(failedReport.NonAwsProvidersUnaffected, "Non-AWS providers must remain unaffected when Bedrock fails.");
    AssertTrue(registry.ListEnabled().Any(p => p.Capabilities.ProviderId == "local-ollama-fixture" &&
        p.Capabilities.Funding == ExecutionFunding.Local), "Local-first provider must remain enabled.");
}

static async Task AdapterFlowsCustodyInvalidAndCostBoundMissingThroughProviderReadiness()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null, TimeSpan.FromSeconds(30));
    var awsHandler = new RecordingAwsHandler(start);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => awsHandler);

    // Legacy CountTokens / bedrock-counter.json => custody-configuration-invalid
    fixture.WritePrivateFile(fixture.SenderDirectory, "bedrock-counter.json", """{"accessKeyId":"OLD","secretAccessKey":"OLD"}""");
    var valid = fixture.CreateValidRequest(start);
    var obsoleteReport = await evaluator.EvaluateAsync(valid);
    store.Record("bedrock-fixture", binding, obsoleteReport);

    var requestCountBefore = awsHandler.Requests.Count;
    var sharedObsolete = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: start.AddHours(1),
        persistedEvidence: store, now: start);
    AssertEqual(requestCountBefore, awsHandler.Requests.Count, "#47 read must make zero outbound AWS calls.");
    AssertEqual("unavailable", sharedObsolete.Status, "Obsolete custody config must make shared status unavailable.");
    var custodyCheck = sharedObsolete.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("unavailable", custodyCheck.Status, "Expected credential-custody unavailable.");
    AssertEqual("custody-configuration-invalid", custodyCheck.Reason, "Expected custody-configuration-invalid reason.");

    // Missing #38 local input/cost bound => registration: cost-bound-missing
    File.Delete(Path.Combine(fixture.SenderDirectory, "bedrock-counter.json"));
    var missingBoundReport = await evaluator.EvaluateAsync(valid with { Model = valid.Model with { LocalInputAccounting = null } });
    store.Record("bedrock-fixture", binding, missingBoundReport);
    var sharedMissingBound = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: start.AddHours(1),
        persistedEvidence: store, now: start);
    AssertEqual("unavailable", sharedMissingBound.Status, "Missing local bound must make shared status unavailable.");
    var regCheck = sharedMissingBound.Checks.Single(c => c.Check == "registration");
    AssertEqual("unavailable", regCheck.Status, "Expected registration unavailable.");
    AssertEqual("cost-bound-missing", regCheck.Reason, "Expected cost-bound-missing reason.");
}

static async Task AdapterAppliesExactTimeExpiresAtUtcAndNullMeansUnknown()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var margin = TimeSpan.FromMinutes(2);
    var sessionTtl = TimeSpan.FromMinutes(10);
    var expectedLastUsable = start + sessionTtl - margin; // exact #49 last usable time
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: sessionTtl);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null, margin);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var report = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start));
    store.Record("bedrock-fixture", binding, report);

    // 1 tick before exact last usable time => verified
    var before = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: start + sessionTtl,
        persistedEvidence: store, now: expectedLastUsable.AddTicks(-1));
    var beforeCustody = before.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("verified", beforeCustody.Status, "Before last usable time, credential-custody must remain verified.");
    AssertEqual(expectedLastUsable, beforeCustody.ExpiresAtUtc, "ExpiresAtUtc must equal last usable time (expiration - refusal margin).");

    // At exact last usable time => stale (no extra margin in #47)
    var atExpiry = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: start + sessionTtl,
        persistedEvidence: store, now: expectedLastUsable);
    var staleCustody = atExpiry.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("stale", staleCustody.Status, "At exact expiresAtUtc, #47 must flip to stale.");
    AssertEqual("credential-expired", staleCustody.Reason, "Expected credential-expired reason.");

    // Null expiresAtUtc => unknown, never unlimited
    var nullTtlReport = report with { RemainingSessionTtl = null, ExpiresAtUtc = null };
    store.Record("bedrock-fixture", binding, nullTtlReport);
    var unknownExpiry = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: null,
        persistedEvidence: store, now: start.AddDays(30));
    AssertTrue(unknownExpiry.Checks.Single(c => c.Check == "credential-custody").ExpiresAtUtc is null,
        "Null expiresAtUtc must remain null (unknown, never unlimited).");
}

static async Task SnapshotInvalidatedWhenCredentialVersionRouteAccountOrRegionChanges()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var original = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    BedrockSnapshotBinding current = original;
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? current : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var invalidReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start) with
    {
        Model = fixture.CreateValidRequest(start).Model with { LocalInputAccounting = null }
    });

    foreach (var (name, mutated) in new[]
    {
        ("credentialVersion", original with { CredentialVersion = "cred-v2" }),
        ("route", original with { Route = "other.model-v2" }),
        ("account", original with { AccountId = ForeignAccountId }),
        ("region", original with { Region = OtherRegion }),
    })
    {
        current = original;
        store.Record("bedrock-fixture", original, invalidReport);
        AssertTrue(store.ReadPersistedChecks("bedrock-fixture", start).Count > 0, $"Snapshot should be present before {name} change.");
        current = mutated;
        AssertEqual(0, store.ReadPersistedChecks("bedrock-fixture", start).Count, $"Changing {name} must invalidate persisted snapshot.");
    }
}

static async Task LiveProviderRunRemainsPendingAfterStsAndModelChecks()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var readyReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start));
    AssertEqual(BedrockSetupState.Ready, readyReport.State, "STS and model checks should pass locally.");
    store.Record("bedrock-fixture", binding, readyReport);

    var shared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: start.AddHours(1),
        persistedEvidence: store, now: start);
    AssertEqual("live-qualification-pending", shared.Status, "External provider must never become verified from STS/model checks.");
    var liveCheck = shared.Checks.Single(c => c.Check == "live-provider-run");
    AssertEqual("live-qualification-pending", liveCheck.Status, "live-provider-run must stay live-qualification-pending.");
    AssertEqual("external-run-required", liveCheck.Reason, "Expected external-run-required reason.");
}

static async Task HttpRoutesEnforce401_403_404ParityRenewalAndAuthorityRecheck()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: TimeSpan.FromMinutes(10));
    var workspace = Guid.NewGuid();
    var foreignWorkspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var authorityCurrent = true;
    var configPath = Path.Combine(fixture.SenderDirectory, "configuration.json");
    var initialDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(configPath)));
    fixture.StageRenewal(start.AddHours(2), "ASIA_RENEW_KEY_9999", "SECRET_RENEW_VALUE_9999", "SESSION_TOKEN_RENEW_9999");

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? fixture.CreateValidRequest(start) : null,
        (ws, req) => ws == workspace ? BedrockCredentialActivation.Activate(req with
        {
            SenderDirectory = fixture.SenderDirectory,
            StagingDirectory = fixture.StagingDirectory,
            PermitLedgerDirectory = fixture.LedgerDirectory,
            ExpectedAccountId = ValidAccountId,
            ExpectedSenderRoleArn = SenderRoleArn
        }, clock) : new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Unauthorized workspace."),
        evaluator, store, "bedrock-fixture", _ => binding,
        _ => CryptoEvidence.VerifiedClassical, clock,
        authorityStillCurrent: () => authorityCurrent,
        mapSharedProviderReadiness: true,
        sharedWorkspace: workspace,
        sharedAdmin: admin);
    await app.StartAsync();
    try
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        async Task<(int Status, string Body, bool NoStore)> Send(HttpMethod method, string path, string? token, object? body = null)
        {
            using var req = new HttpRequestMessage(method, path);
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var res = await http.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(), res.Headers.CacheControl?.NoStore == true);
        }

        var readPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness";
        var foreignReadPath = $"/api/v1/configuration/workspaces/{foreignWorkspace:D}/providers/bedrock/readiness";
        var renewPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/renew";
        var renewPayload = new { expectedConfigurationSha256 = initialDigest };

        AssertEqual(401, (await Send(HttpMethod.Get, readPath, null)).Status, "GET readiness without token must return 401.");
        AssertEqual(403, (await Send(HttpMethod.Get, readPath, "limited")).Status, "GET readiness without scope must return 403.");
        AssertEqual(404, (await Send(HttpMethod.Get, foreignReadPath, "admin")).Status, "GET readiness for foreign workspace must return 404.");
        AssertEqual(404, (await Send(HttpMethod.Get, readPath, "outsider")).Status, "GET readiness for ungranted member must return 404.");

        var okRead = await Send(HttpMethod.Get, readPath, "admin");
        AssertEqual(200, okRead.Status, "GET readiness for authorized admin must return 200.");
        AssertTrue(okRead.NoStore, "GET readiness must send Cache-Control: no-store.");
        AssertTrue(!okRead.Body.Contains(SentinelSecretKey, StringComparison.Ordinal), "GET readiness must not leak secret key.");
        AssertTrue(store.ReadPersistedChecks(workspace, "bedrock-fixture", start).Count > 0, "GET readiness must persist snapshot for #47.");

        AssertEqual(401, (await Send(HttpMethod.Post, renewPath, null, renewPayload)).Status, "POST renew without token must return 401.");
        AssertEqual(403, (await Send(HttpMethod.Post, renewPath, "limited", renewPayload)).Status, "POST renew without scope must return 403.");
        AssertEqual(404, (await Send(HttpMethod.Post, renewPath, "outsider", renewPayload)).Status, "POST renew for outsider must return 404.");

        var okRenew = await Send(HttpMethod.Post, renewPath, "admin", renewPayload);
        AssertEqual(200, okRenew.Status, "POST renew for authorized admin must return 200.");
        AssertTrue(okRenew.NoStore, "POST renew must send Cache-Control: no-store.");
        AssertTrue(!okRenew.Body.Contains("SECRET_RENEW_VALUE_9999", StringComparison.Ordinal), "POST renew must not leak staged secret.");
        AssertEqual(0, store.ReadPersistedChecks(workspace, "bedrock-fixture", start).Count, "POST renew must invalidate stale persisted snapshot.");

        authorityCurrent = false;
        AssertEqual(404, (await Send(HttpMethod.Get, readPath, "admin")).Status, "Withdrawn authority must suppress readiness response.");
    }
    finally
    {
        await app.StopAsync();
    }
}

static async Task SharedProviderReadinessRedactsAllBedrockSecretsAccountsEndpointsAndAmounts()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var report = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start));
    store.Record("bedrock-fixture", binding, report);

    var shared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: start.AddHours(1),
        persistedEvidence: store, now: start);
    var json = JsonSerializer.Serialize(shared);
    foreach (var sensitive in new[]
    {
        ValidAccountId,
        SenderRoleArn,
        ReconcilerRoleArn,
        "bedrock-runtime.us-east-1.amazonaws.com",
        SentinelAccessKeyId,
        SentinelSecretKey,
        SentinelSessionToken,
        "0.50",
        "1.50"
    })
    {
        AssertTrue(!json.Contains(sensitive, StringComparison.OrdinalIgnoreCase),
            $"Shared #47 readiness response leaked sensitive value '{sensitive}'.");
    }
}

static async Task CachedVerifiedSnapshotDoesNotOverrideCurrentCustodyFailure()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var readyReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start));
    AssertEqual(BedrockSetupState.Ready, readyReport.State, "Expected Ready Bedrock report before caching.");
    store.Record("bedrock-fixture", binding, readyReport);

    var shared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: false, credentialExpiresAtUtc: start.AddHours(1),
        persistedEvidence: store, now: start, credentialFailed: true);

    AssertEqual("unavailable", shared.Status, "Current custody failure must keep provider unavailable even with cached verified snapshot.");
    var custody = shared.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("unavailable", custody.Status, "Cached verified check must not override CredentialState.Failed.");
    AssertEqual("custody-check-failed", custody.Reason, "Expected custody-check-failed reason.");
}

static async Task EarlierCurrentExpiryPreservedOverLaterCachedExpiry()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: TimeSpan.FromHours(1));
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var readyReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start));
    store.Record("bedrock-fixture", binding, readyReport);

    var earlierCurrentExpiry = start.AddMinutes(10);
    var before = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: earlierCurrentExpiry,
        persistedEvidence: store, now: start);
    var beforeCustody = before.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("verified", beforeCustody.Status, "Expected verified before earlier current expiry.");
    AssertEqual(earlierCurrentExpiry, beforeCustody.ExpiresAtUtc, "Earlier current expiresAtUtc must not be replaced by later cached expiry.");

    var atExpiry = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: earlierCurrentExpiry,
        persistedEvidence: store, now: earlierCurrentExpiry);
    var staleCustody = atExpiry.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("stale", staleCustody.Status, "Provider must flip stale at the earlier current expiry.");
    AssertEqual("credential-expired", staleCustody.Reason, "Expected credential-expired reason.");
    AssertEqual(earlierCurrentExpiry, staleCustody.ExpiresAtUtc, "Expected earlier current expiresAtUtc on stale check.");
}

static async Task SameModelRouteChangeInvalidatesSnapshot()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var original = new BedrockSnapshotBinding(
        "cred-v1",
        SupportedModelId,
        ValidAccountId,
        ValidRegion,
        Endpoint: $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse",
        Protocol: "bedrock-converse-2023-09-30",
        RouteFingerprint: new string('a', 64),
        MaxCallDuration: TimeSpan.FromSeconds(30));
    BedrockSnapshotBinding current = original;
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? current : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));
    var readyReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(start));

    foreach (var (name, mutated) in new[]
    {
        ("endpoint", original with { Endpoint = "https://gateway-b.internal/v1/dedicated-metered" }),
        ("protocol", original with { Protocol = "bedrock-converse-alternate" }),
        ("routeFingerprint", original with { RouteFingerprint = new string('b', 64) }),
        ("maxCallDuration", original with { MaxCallDuration = TimeSpan.FromSeconds(120) }),
    })
    {
        current = original;
        store.Record("bedrock-fixture", original, readyReport);
        AssertTrue(store.ReadPersistedChecks("bedrock-fixture", start).Count > 0, $"Snapshot should be present before {name} change.");
        current = mutated;
        AssertEqual(0, store.ReadPersistedChecks("bedrock-fixture", start).Count, $"Same-model {name} change must invalidate persisted snapshot.");
    }
}

static async Task BindingChangeDuringAsyncEvaluationDiscardsStaleSnapshot()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");

    var initialBinding = new BedrockSnapshotBinding(
        "cred-v1",
        SupportedModelId,
        ValidAccountId,
        ValidRegion,
        Endpoint: $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse",
        Protocol: "bedrock-converse-2023-09-30",
        RouteFingerprint: new string('a', 64),
        MaxCallDuration: TimeSpan.FromSeconds(30));
    var rotatedBinding = initialBinding with { RouteFingerprint = new string('d', 64) };
    var currentBinding = initialBinding;

    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? currentBinding : null);
    var awsHandler = new RecordingAwsHandler(start)
    {
        OnRequest = uri =>
        {
            if (uri.Host.StartsWith("sts.", StringComparison.OrdinalIgnoreCase))
                currentBinding = rotatedBinding;
        }
    };
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => awsHandler);

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? fixture.CreateValidRequest(start) : null,
        renewalExecutor: null,
        evaluator, store, "bedrock-fixture", p => p == "bedrock-fixture" ? currentBinding : null,
        _ => CryptoEvidence.VerifiedClassical, clock);
    await app.StartAsync();
    try
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness");
        req.Headers.Authorization = new("Bearer", "admin");
        using var res = await http.SendAsync(req);
        AssertEqual(200, (int)res.StatusCode, "Expected 200 OK from readiness endpoint.");
        AssertEqual(rotatedBinding, currentBinding, "Expected binding mutation during async evaluation.");
        AssertEqual(0, store.ReadPersistedChecks("bedrock-fixture", start).Count,
            "Snapshot evaluated under an older binding must be discarded when binding changes mid-evaluation.");
    }
    finally
    {
        await app.StopAsync();
    }
}

static async Task LongerRouteDeadlineComputesExactExpiresAtUtcAndStaleBoundary()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var sessionTtl = TimeSpan.FromMinutes(10);
    var maxCallDuration = TimeSpan.FromSeconds(120);
    var expiration = start + sessionTtl;
    var expectedLastUsable = expiration - maxCallDuration;

    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: sessionTtl);
    var baseRequest = fixture.CreateValidRequest(start);
    var request = baseRequest with { Model = baseRequest.Model with { MaxCallDuration = maxCallDuration } };
    var binding = new BedrockSnapshotBinding(
        "cred-v1",
        SupportedModelId,
        ValidAccountId,
        ValidRegion,
        Endpoint: $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse",
        Protocol: "bedrock-converse-2023-09-30",
        RouteFingerprint: new string('e', 64),
        MaxCallDuration: maxCallDuration);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(start));

    var report = await evaluator.EvaluateAsync(request);
    AssertEqual(expectedLastUsable, report.ExpiresAtUtc, "Report ExpiresAtUtc must equal expiration - maxCallDuration (120s).");
    store.Record("bedrock-fixture", binding, report);

    var before = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: expiration,
        persistedEvidence: store, now: expectedLastUsable.AddTicks(-1));
    var beforeCustody = before.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("verified", beforeCustody.Status, "Before expiration - 120s, credential-custody must remain verified.");
    AssertEqual(expectedLastUsable, beforeCustody.ExpiresAtUtc, "Expected ExpiresAtUtc == expiration - 120s.");

    var atBoundary = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, observedAtUtc: start,
        routeExpiresAtUtc: start.AddHours(2), statusExpiresAtUtc: start.AddHours(2),
        credentialVerified: true, credentialExpiresAtUtc: expiration,
        persistedEvidence: store, now: expectedLastUsable);
    var staleCustody = atBoundary.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("stale", staleCustody.Status, "At exact expiration - 120s, credential-custody must flip stale.");
    AssertEqual("credential-expired", staleCustody.Reason, "Expected credential-expired reason.");
    AssertEqual(expectedLastUsable, staleCustody.ExpiresAtUtc, "Expected ExpiresAtUtc == expiration - 120s.");
}

static async Task HttpStsRejectionWithFutureExpiryMapsToUnavailableNotStale()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var sessionTtl = TimeSpan.FromHours(1);
    var maxCallDuration = TimeSpan.FromSeconds(120);
    var expectedLastUsable = start + sessionTtl - maxCallDuration;

    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: sessionTtl);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");

    var binding = new BedrockSnapshotBinding(
        "cred-v1",
        SupportedModelId,
        ValidAccountId,
        ValidRegion,
        Endpoint: $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse",
        Protocol: "bedrock-converse-2023-09-30",
        RouteFingerprint: new string('f', 64),
        MaxCallDuration: maxCallDuration);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var awsHandler = new RecordingAwsHandler(start)
    {
        StsStatusCode = HttpStatusCode.Forbidden,
        StsErrorCode = "ExpiredToken"
    };
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => awsHandler);
    var baseRequest = fixture.CreateValidRequest(start);
    var bedrockRequest = baseRequest with { Model = baseRequest.Model with { MaxCallDuration = maxCallDuration } };

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? bedrockRequest : null,
        renewalExecutor: null,
        evaluator, store, "bedrock-fixture", p => p == "bedrock-fixture" ? binding : null,
        _ => CryptoEvidence.VerifiedClassical, clock,
        authorityStillCurrent: () => true,
        mapSharedProviderReadiness: true,
        sharedWorkspace: workspace,
        sharedAdmin: admin);
    await app.StartAsync();
    try
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        async Task<(int Status, string Body)> Send(string path)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Authorization = new("Bearer", "admin");
            using var res = await http.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }

        var bedrockRes = await Send($"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness");
        AssertEqual(200, bedrockRes.Status, "GET #49 with STS 403 rejection must return 200 readiness report.");
        var awsCallsAfterBedrock = awsHandler.Requests.Count;

        var sharedRes = await Send($"/api/v1/configuration/workspaces/{workspace:D}/providers/readiness");
        AssertEqual(200, sharedRes.Status, "GET #47 after STS 403 rejection must return 200.");
        AssertEqual(awsCallsAfterBedrock, awsHandler.Requests.Count, "GET #47 must stay passive with zero extra AWS calls.");

        using var doc = JsonDocument.Parse(sharedRes.Body);
        var observedAtUtc = doc.RootElement.GetProperty("observedAtUtc").GetDateTimeOffset();
        var provider = doc.RootElement.GetProperty("providers")[0];
        AssertEqual("unavailable", provider.GetProperty("status").GetString(),
            "STS rejection with future local expiry must keep provider unavailable.");
        var custody = provider.GetProperty("checks").EnumerateArray()
            .Single(c => c.GetProperty("check").GetString() == "credential-custody");
        AssertEqual("unavailable", custody.GetProperty("status").GetString(),
            "Immediate STS rejection must map to unavailable, not stale.");
        AssertEqual("custody-check-failed", custody.GetProperty("reason").GetString(),
            "Immediate STS rejection must report custody-check-failed.");
        var expiresAtUtc = custody.GetProperty("expiresAtUtc").GetDateTimeOffset();
        AssertEqual(expectedLastUsable, expiresAtUtc, "Last usable time should be preserved.");
        AssertTrue(expiresAtUtc > observedAtUtc, "Future expiresAtUtc must remain valid on unavailable refusal.");
    }
    finally
    {
        await app.StopAsync();
    }
}

static async Task HttpBedrockReadinessFlowsRedactedThroughSharedProviderReadiness()
{
    var start = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    var sessionTtl = TimeSpan.FromHours(1);
    var maxCallDuration = TimeSpan.FromSeconds(120);
    var expectedLastUsable = start + sessionTtl - maxCallDuration;

    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: sessionTtl);
    var workspace = Guid.NewGuid();
    var foreignWorkspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");

    var binding = new BedrockSnapshotBinding(
        "cred-v1",
        SupportedModelId,
        ValidAccountId,
        ValidRegion,
        Endpoint: $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse",
        Protocol: "bedrock-converse-2023-09-30",
        RouteFingerprint: new string('f', 64),
        MaxCallDuration: maxCallDuration);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    var awsHandler = new RecordingAwsHandler(start);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => awsHandler);
    var authorityCurrent = true;
    var baseRequest = fixture.CreateValidRequest(start);
    var bedrockRequest = baseRequest with { Model = baseRequest.Model with { MaxCallDuration = maxCallDuration } };

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? bedrockRequest : null,
        renewalExecutor: null,
        evaluator, store, "bedrock-fixture", p => p == "bedrock-fixture" ? binding : null,
        _ => CryptoEvidence.VerifiedClassical, clock,
        authorityStillCurrent: () => authorityCurrent,
        mapSharedProviderReadiness: true,
        sharedWorkspace: workspace,
        sharedAdmin: admin);
    await app.StartAsync();
    try
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        async Task<(int Status, string Body, bool NoStore)> Send(string path, string? token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            using var res = await http.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(), res.Headers.CacheControl?.NoStore == true);
        }

        var bedrockPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness";
        var sharedPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/readiness";
        var foreignSharedPath = $"/api/v1/configuration/workspaces/{foreignWorkspace:D}/providers/readiness";

        // Before #49 runs, #47 reports custody-not-verified.
        var beforeShared = await Send(sharedPath, "admin");
        AssertEqual(200, beforeShared.Status, "GET #47 shared readiness before #49 must return 200.");
        AssertTrue(beforeShared.NoStore, "GET #47 shared readiness must send Cache-Control: no-store.");
        using (var doc = JsonDocument.Parse(beforeShared.Body))
        {
            var custody = doc.RootElement.GetProperty("providers")[0].GetProperty("checks").EnumerateArray()
                .Single(c => c.GetProperty("check").GetString() == "credential-custody");
            AssertEqual("configured", custody.GetProperty("status").GetString(), "Before #49, custody must be configured.");
            AssertEqual("custody-not-verified", custody.GetProperty("reason").GetString(), "Before #49, expected custody-not-verified.");
        }

        // Run #49 Bedrock readiness over HTTP.
        var bedrockRes = await Send(bedrockPath, "admin");
        AssertEqual(200, bedrockRes.Status, "GET #49 bedrock readiness must return 200.");
        AssertTrue(bedrockRes.NoStore, "GET #49 bedrock readiness must send Cache-Control: no-store.");

        // Calling #47 over HTTP must make zero additional outbound AWS calls and flow redacted snapshot.
        var awsCountBefore = awsHandler.Requests.Count;
        var afterShared = await Send(sharedPath, "admin");
        AssertEqual(200, afterShared.Status, "GET #47 shared readiness after #49 must return 200.");
        AssertTrue(afterShared.NoStore, "GET #47 shared readiness must send Cache-Control: no-store.");
        AssertEqual(awsCountBefore, awsHandler.Requests.Count, "GET #47 shared readiness must make zero outbound AWS calls.");

        using (var doc = JsonDocument.Parse(afterShared.Body))
        {
            var provider = doc.RootElement.GetProperty("providers")[0];
            AssertEqual("bedrock-fixture", provider.GetProperty("provider").GetString(), "Expected bedrock-fixture provider ID.");
            AssertEqual(SupportedModelId, provider.GetProperty("model").GetString(), "Expected clean model ID.");
            AssertEqual("live-qualification-pending", provider.GetProperty("status").GetString(), "Expected live-qualification-pending status.");

            var checks = provider.GetProperty("checks").EnumerateArray().ToList();
            var custody = checks.Single(c => c.GetProperty("check").GetString() == "credential-custody");
            AssertEqual("verified", custody.GetProperty("status").GetString(), "Expected credential-custody verified after #49.");
            AssertEqual(JsonValueKind.Null, custody.GetProperty("reason").ValueKind, "Expected null reason for verified custody.");
            AssertEqual(expectedLastUsable, custody.GetProperty("expiresAtUtc").GetDateTimeOffset(), "Expected expiresAtUtc == expiration - 120s.");

            var live = checks.Single(c => c.GetProperty("check").GetString() == "live-provider-run");
            AssertEqual("live-qualification-pending", live.GetProperty("status").GetString(), "live-provider-run must remain live-qualification-pending.");
            AssertEqual("external-run-required", live.GetProperty("reason").GetString(), "Expected external-run-required reason.");
        }

        foreach (var sensitive in new[]
        {
            ValidAccountId,
            SenderRoleArn,
            ReconcilerRoleArn,
            "bedrock-runtime.us-east-1.amazonaws.com",
            SentinelAccessKeyId,
            SentinelSecretKey,
            SentinelSessionToken,
            "0.50",
            "1.50"
        })
        {
            AssertTrue(!afterShared.Body.Contains(sensitive, StringComparison.OrdinalIgnoreCase),
                $"HTTP #47 shared readiness response leaked sensitive value '{sensitive}'.");
        }

        AssertEqual(401, (await Send(sharedPath, null)).Status, "GET #47 without token must return 401.");
        AssertEqual(403, (await Send(sharedPath, "limited")).Status, "GET #47 without scope must return 403.");
        AssertEqual(404, (await Send(sharedPath, "outsider")).Status, "GET #47 for outsider must return 404.");
        AssertEqual(404, (await Send(foreignSharedPath, "admin")).Status, "GET #47 for foreign workspace must return 404.");

        authorityCurrent = false;
        AssertEqual(404, (await Send(sharedPath, "admin")).Status, "GET #47 after authority withdrawal must return 404.");
    }
    finally
    {
        await app.StopAsync();
    }
}

static string ComputeExpectedAuthorization(HttpMethod method, Uri uri, byte[] body, string region, string service,
    AwsSigningCredential identity, DateTimeOffset now)
{
    var date = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    var timestamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
    var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["host"] = uri.Authority,
        ["x-amz-date"] = timestamp
    };
    if (identity.SessionToken is not null)
        headers["x-amz-security-token"] = identity.SessionToken;
    var canonicalPath = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" :
        string.Join('/', uri.AbsolutePath.Split('/').Select(Uri.EscapeDataString));
    var canonicalQuery = string.Join('&', uri.Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(part =>
        {
            var idx = part.IndexOf('=');
            var key = idx >= 0 ? Uri.EscapeDataString(Uri.UnescapeDataString(part[..idx])) : Uri.EscapeDataString(Uri.UnescapeDataString(part));
            var value = idx >= 0 ? Uri.EscapeDataString(Uri.UnescapeDataString(part[(idx + 1)..])) : string.Empty;
            return (key, value);
        })
        .OrderBy(p => p.key, StringComparer.Ordinal)
        .ThenBy(p => p.value, StringComparer.Ordinal)
        .Select(p => $"{p.key}={p.value}"));
    var signedHeaders = string.Join(';', headers.Keys);
    var canonicalRequest = $"{method.Method}\n{canonicalPath}\n{canonicalQuery}\n" +
        string.Concat(headers.Select(h => $"{h.Key}:{h.Value}\n")) +
        $"\n{signedHeaders}\n{Convert.ToHexStringLower(SHA256.HashData(body))}";
    var scope = $"{date}/{region}/{service}/aws4_request";
    var stringToSign = $"AWS4-HMAC-SHA256\n{timestamp}\n{scope}\n" +
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));
    var key = Encoding.UTF8.GetBytes("AWS4" + identity.SecretAccessKey);
    try
    {
        foreach (var part in new[] { date, region, service, "aws4_request" })
        {
            var next = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
            CryptographicOperations.ZeroMemory(key);
            key = next;
        }
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(stringToSign)));
        return $"AWS4-HMAC-SHA256 Credential={identity.AccessKeyId}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";
    }
    finally { CryptographicOperations.ZeroMemory(key); }
}

static void AssertTrue(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void AssertEqual<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{message} Expected={expected}, Actual={actual}.");
}


Task RenewalProducesRealDedicatedSenderConfigurationAndRejectsExtraStagedFields()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    using var fixture = new BedrockFixtureDirectory(now);

    AssertTrue(BedrockCredentialActivation.VerifySenderConfigurationForTesting(fixture.SenderDirectory),
        "Initial fixture must pass DedicatedProviderSender strict configuration verification.");

    var configPath = Path.Combine(fixture.SenderDirectory, "configuration.json");
    var initialDigest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(configPath)));

    var badStagedJson = JsonSerializer.Serialize(new
    {
        version = 1,
        accessKeyId = "ASIAIOSFODNN7STAGED1",
        secretAccessKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYSTAGED1",
        sessionToken = "IQoJb3JpZ2luX2VjECstagedTokenValue1234567890",
        expiration = now.AddHours(2)
    });
    fixture.WritePrivateFile(fixture.StagingDirectory, "bedrock-sender.json", badStagedJson);
    var rejected = BedrockCredentialActivation.Activate(
        new(fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            initialDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(!rejected.Activated, "Staged credential with extra unmapped field must be rejected.");

    fixture.StageRenewal(now.AddHours(2),
        "ASIAIOSFODNN7STAGED2",
        "wJalrXUtnFEMI/K7MDENG/bPxRfiCYSTAGED2",
        "IQoJb3JpZ2luX2VjECstagedTokenValue9876543210");
    var activated = BedrockCredentialActivation.Activate(
        new(fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            initialDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(activated.Activated, $"Valid renewal should succeed: {activated.Message}");
    AssertTrue(BedrockCredentialActivation.VerifySenderConfigurationForTesting(fixture.SenderDirectory),
        "Activated configuration.json and bedrock-sender.json must parse cleanly under DedicatedProviderSender.");
    return Task.CompletedTask;
}

async Task ReadinessFailsClosedOnWithdrawnPendingFenceOrConfigDigestMismatch()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    var handler = new RecordingAwsHandler(now);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);

    using (var f1 = new BedrockFixtureDirectory(now))
    {
        f1.WritePrivateFile(f1.SenderDirectory, "withdrawn", "revoked");
        var r1 = await evaluator.EvaluateAsync(f1.CreateValidRequest(now));
        AssertEqual(BedrockSetupState.NotReady, r1.State, "Withdrawn sender must fail closed.");
        AssertTrue(!r1.CustodyVerified, "Withdrawn sender must not report custody verified.");
        AssertEqual(BedrockSessionState.RevokedOrDenied, r1.SessionState, "Withdrawn sender must report RevokedOrDenied.");
    }

    using (var f2 = new BedrockFixtureDirectory(now))
    {
        f2.WritePrivateFile(f2.SenderDirectory, BedrockCredentialActivation.PendingFile, "{}");
        var r2 = await evaluator.EvaluateAsync(f2.CreateValidRequest(now));
        AssertEqual(BedrockSetupState.NotReady, r2.State, "Pending activation fence must fail closed.");
        AssertTrue(!r2.CustodyVerified, "Pending activation fence must not report custody verified.");
    }

    using (var f3 = new BedrockFixtureDirectory(now))
    {
        var tampered = JsonSerializer.Serialize(new
        {
            accessKeyId = "ASIAIOSFODNN7TAMPER1",
            secretAccessKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYTAMPER1",
            sessionToken = "IQoJb3JpZ2luX2VjECtamperedTokenValue1234567890",
            expiration = now.AddHours(1)
        });
        f3.WritePrivateFile(f3.SenderDirectory, "bedrock-sender.json", tampered);
        var r3 = await evaluator.EvaluateAsync(f3.CreateValidRequest(now));
        AssertEqual(BedrockSetupState.NotReady, r3.State, "Mismatched credential digest must fail closed.");
        AssertTrue(!r3.CustodyVerified, "Mismatched credential digest must not report custody verified.");
    }
}

Task AdapterMapsAccountMismatchAndUnsupportedModelToUnavailable()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);

    var accountMismatchReport = new BedrockReadinessReport(
        BedrockSetupState.NotReady, BedrockSessionState.Active, "999999999999", ValidRegion, SupportedModelId,
        TimeSpan.FromMinutes(45), LocalAccountingVerified: true, CustodyVerified: true,
        ObsoleteCounterConfigDetected: false, NonAwsProvidersUnaffected: true,
        [new(BedrockReadinessFailureCode.AccountMismatch, "sts", "Account mismatch.")], [], now, now.AddMinutes(45));
    store.Record("bedrock-fixture", binding, accountMismatchReport);
    var sharedAcc = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, now, now.AddHours(2), now.AddHours(2),
        credentialVerified: false, credentialExpiresAtUtc: now.AddMinutes(45), store, now);
    AssertEqual("unavailable", sharedAcc.Status, "AccountMismatch must map to unavailable.");
    var accCustody = sharedAcc.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("unavailable", accCustody.Status, "AccountMismatch must set credential-custody unavailable.");
    AssertEqual("custody-configuration-invalid", accCustody.Reason, "AccountMismatch must set custody-configuration-invalid.");

    var unsupportedModelReport = new BedrockReadinessReport(
        BedrockSetupState.NotReady, BedrockSessionState.Active, ValidAccountId, ValidRegion, null,
        TimeSpan.FromMinutes(45), LocalAccountingVerified: true, CustodyVerified: true,
        ObsoleteCounterConfigDetected: false, NonAwsProvidersUnaffected: true,
        [new(BedrockReadinessFailureCode.UnsupportedModel, "bedrock-control-plane", "Model unsupported.")], [], now, now.AddMinutes(45));
    store.Record("bedrock-fixture", binding, unsupportedModelReport);
    var sharedModel = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, now, now.AddHours(2), now.AddHours(2),
        credentialVerified: false, credentialExpiresAtUtc: now.AddMinutes(45), store, now);
    AssertEqual("unavailable", sharedModel.Status, "UnsupportedModel must map to unavailable.");
    var regCheck = sharedModel.Checks.Single(c => c.Check == "registration");
    AssertEqual("unavailable", regCheck.Status, "UnsupportedModel must set registration unavailable.");
    AssertEqual("route-unavailable", regCheck.Reason, "UnsupportedModel must set route-unavailable.");
    return Task.CompletedTask;
}

Task PersistedSnapshotsAreIsolatedPerWorkspace()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var wsA = Guid.NewGuid();
    var wsB = Guid.NewGuid();
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);

    var readyReport = new BedrockReadinessReport(
        BedrockSetupState.Ready, BedrockSessionState.Active, ValidAccountId, ValidRegion, SupportedModelId,
        TimeSpan.FromMinutes(45), LocalAccountingVerified: true, CustodyVerified: true,
        ObsoleteCounterConfigDetected: false, NonAwsProvidersUnaffected: true, [], [], now, now.AddMinutes(45));

    store.Record(wsA, "bedrock-fixture", binding, readyReport);
    AssertTrue(store.ReadPersistedChecks(wsA, "bedrock-fixture", now).Count > 0, "Workspace A should see its snapshot.");
    AssertEqual(0, store.ReadPersistedChecks(wsB, "bedrock-fixture", now).Count, "Workspace B must not see Workspace A's snapshot.");

    store.Record(wsB, "bedrock-fixture", binding, readyReport);
    store.Invalidate(wsA, "bedrock-fixture");
    AssertEqual(0, store.ReadPersistedChecks(wsA, "bedrock-fixture", now).Count, "Workspace A snapshot should be invalidated.");
    AssertTrue(store.ReadPersistedChecks(wsB, "bedrock-fixture", now).Count > 0, "Invalidating Workspace A must not wipe Workspace B.");
    return Task.CompletedTask;
}

async Task UpstreamOutagesReturnUpstreamUnavailableNotUnsupportedModelOrRevoked()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    using var fixture = new BedrockFixtureDirectory(now);

    foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
    {
        var handler = new StatusStubAwsHandler(HttpStatusCode.OK, status);
        var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
        var report = await evaluator.EvaluateAsync(fixture.CreateValidRequest(now));
        AssertEqual(BedrockSetupState.NotReady, report.State, $"Model {status} must be NotReady.");
        AssertTrue(report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UpstreamVerificationUnavailable),
            $"Model {status} must report UpstreamVerificationUnavailable.");
        AssertTrue(!report.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsupportedModel),
            $"Model {status} must not report UnsupportedModel.");
    }

    var stsOutageHandler = new StatusStubAwsHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
    var stsEvaluator = new BedrockSetupReadinessEvaluator(clock, _ => stsOutageHandler);
    var stsReport = await stsEvaluator.EvaluateAsync(fixture.CreateValidRequest(now));
    AssertEqual(BedrockSetupState.NotReady, stsReport.State, "STS 503 must be NotReady.");
    AssertTrue(stsReport.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UpstreamVerificationUnavailable),
        "STS 503 must report UpstreamVerificationUnavailable.");
    AssertTrue(stsReport.SessionState != BedrockSessionState.RevokedOrDenied,
        "STS 503 outage must not mark session RevokedOrDenied.");
}

Task CachedExpiredSnapshotDoesNotOverrideLiveCustodyFailure()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);

    var expiredReport = new BedrockReadinessReport(
        BedrockSetupState.NotReady, BedrockSessionState.Expired, ValidAccountId, ValidRegion, SupportedModelId,
        TimeSpan.Zero, LocalAccountingVerified: true, CustodyVerified: true,
        ObsoleteCounterConfigDetected: false, NonAwsProvidersUnaffected: true,
        [new(BedrockReadinessFailureCode.SessionExpired, "sts", "Expired.")], [], now, now.AddMinutes(-5));
    store.Record("bedrock-fixture", binding, expiredReport);

    var shared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
        "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
        available: true, hasRoute: true, now, now.AddHours(2), now.AddHours(2),
        credentialVerified: false, credentialExpiresAtUtc: null, store, now, credentialFailed: true);

    var custody = shared.Checks.Single(c => c.Check == "credential-custody");
    AssertEqual("unavailable", custody.Status, "Live custody failure must remain unavailable, not be downgraded to stale.");
    AssertEqual("custody-check-failed", custody.Reason, "Live custody failure reason must be preserved.");
    return Task.CompletedTask;
}


async Task SessionTokenBoundary4096Accepted4097RejectedPreservingActiveFiles()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    using var fixture = new BedrockFixtureDirectory(now);

    var configPath = Path.Combine(fixture.SenderDirectory, "configuration.json");
    var credPath = Path.Combine(fixture.SenderDirectory, "bedrock-sender.json");
    var originalConfigBytes = File.ReadAllBytes(configPath);
    var originalCredBytes = File.ReadAllBytes(credPath);
    var initialDigest = Convert.ToHexString(SHA256.HashData(originalConfigBytes));

    // 4097-char ASCII token must be rejected by activation and preserve both active files unchanged.
    var token4097 = new string('A', 4097);
    fixture.StageRenewal(now.AddHours(2), "ASIAIOSFODNN7BOUND1", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYBOUND1", token4097);
    var rejected = BedrockCredentialActivation.Activate(
        new(fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            initialDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(!rejected.Activated, "4097-char session token must be rejected by activation.");
    AssertTrue(originalConfigBytes.SequenceEqual(File.ReadAllBytes(configPath)),
        "Rejected 4097-char activation must preserve active configuration.json.");
    AssertTrue(originalCredBytes.SequenceEqual(File.ReadAllBytes(credPath)),
        "Rejected 4097-char activation must preserve active bedrock-sender.json.");

    // 4096-char ASCII token must succeed in activation and readiness.
    var token4096 = new string('B', 4096);
    fixture.StageRenewal(now.AddHours(2), "ASIAIOSFODNN7BOUND2", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYBOUND2", token4096);
    var accepted = BedrockCredentialActivation.Activate(
        new(fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            initialDigest, ValidAccountId, SenderRoleArn), clock);
    AssertTrue(accepted.Activated, $"4096-char session token should activate: {accepted.Message}");
    AssertTrue(BedrockCredentialActivation.VerifySenderConfigurationForTesting(fixture.SenderDirectory),
        "4096-char activated files must pass strict sender verification.");

    var handler = new RecordingAwsHandler(now);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
    var readyReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(now));
    AssertEqual(BedrockSetupState.Ready, readyReport.State, "4096-char active session token must pass readiness.");

    // 4097-char active session token with matching digest must fail readiness before any upstream call.
    var cred4097Json = JsonSerializer.Serialize(new
    {
        accessKeyId = "ASIAIOSFODNN7BOUND3",
        secretAccessKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYBOUND3",
        sessionToken = token4097,
        expiration = now.AddHours(2)
    });
    var digest4097 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cred4097Json)));
    fixture.WritePrivateFile(fixture.SenderDirectory, "bedrock-sender.json", cred4097Json);
    BedrockCredentialActivation.WriteSenderConfigurationForTesting(
        fixture.SenderDirectory, fixture.LedgerDirectory, ValidAccountId, ValidRegion,
        SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn, digest4097, fixture.PermitAuthorityKeySha256, now.AddDays(1));
    var countBefore = handler.Requests.Count;
    var badReport = await evaluator.EvaluateAsync(fixture.CreateValidRequest(now));
    AssertEqual(BedrockSetupState.NotReady, badReport.State, "4097-char active session token must fail closed.");
    AssertEqual(countBefore, handler.Requests.Count, "4097-char active session token must fail before any upstream AWS call.");
}

async Task MissingConfigurationAndExtraCredentialVersionFailClosedBeforeUpstream()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);

    // 1. Missing configuration.json fails closed before any upstream AWS call.
    using (var f1 = new BedrockFixtureDirectory(now))
    {
        File.Delete(Path.Combine(f1.SenderDirectory, "configuration.json"));
        var handler1 = new RecordingAwsHandler(now);
        var eval1 = new BedrockSetupReadinessEvaluator(clock, _ => handler1);
        var report1 = await eval1.EvaluateAsync(f1.CreateValidRequest(now));
        AssertEqual(BedrockSetupState.NotReady, report1.State, "Missing configuration.json must fail closed.");
        AssertTrue(!report1.CustodyVerified, "Missing configuration.json must not report custody verified.");
        AssertEqual(0, handler1.Requests.Count, "Missing configuration.json must fail before any upstream AWS request.");
    }

    // 2. Active bedrock-sender.json with extra Version field and matching configuration.json digest fails closed before upstream.
    using (var f2 = new BedrockFixtureDirectory(now))
    {
        var extraFieldCred = JsonSerializer.Serialize(new
        {
            Version = 1,
            accessKeyId = SentinelAccessKeyId,
            secretAccessKey = SentinelSecretKey,
            sessionToken = SentinelSessionToken,
            expiration = now.AddHours(1)
        });
        var matchingDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(extraFieldCred)));
        f2.WritePrivateFile(f2.SenderDirectory, "bedrock-sender.json", extraFieldCred);
        BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            f2.SenderDirectory, f2.LedgerDirectory, ValidAccountId, ValidRegion,
            SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn, matchingDigest, f2.PermitAuthorityKeySha256, now.AddDays(1));

        var handler2 = new RecordingAwsHandler(now);
        var eval2 = new BedrockSetupReadinessEvaluator(clock, _ => handler2);
        var report2 = await eval2.EvaluateAsync(f2.CreateValidRequest(now));
        AssertEqual(BedrockSetupState.NotReady, report2.State, "Extra Version field in active bedrock-sender.json must fail closed.");
        AssertTrue(!report2.CustodyVerified, "Extra Version field must not report custody verified.");
        AssertEqual(0, handler2.Requests.Count, "Extra Version field must fail before any upstream AWS request.");
    }
}

async Task HttpModelOutage429And503CarryUnavailableThroughSharedReadinessAndRecover()
{
    var start = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: TimeSpan.FromHours(1));
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);

    var currentModelStatus = HttpStatusCode.TooManyRequests;
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new StatusStubAwsHandler(HttpStatusCode.OK, currentModelStatus));
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");
    var bedrockRequest = fixture.CreateValidRequest(start);

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    var bedrockPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness";
    var sharedPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/readiness";

    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? bedrockRequest : null,
        renewalExecutor: null,
        evaluator, store, "bedrock-fixture", p => p == "bedrock-fixture" ? binding : null,
        _ => CryptoEvidence.VerifiedClassical, clock,
        authorityStillCurrent: () => true,
        mapSharedProviderReadiness: true,
        sharedWorkspace: workspace,
        sharedAdmin: admin);

    await app.StartAsync();
    try
    {
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(address) };

        async Task<JsonDocument> GetJson(string path)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "admin");
            using var res = await http.SendAsync(req);
            AssertEqual(200, (int)res.StatusCode, $"Expected 200 for {path}.");
            return JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        }

        // 1. Both 429 and 503 model outages must propagate as unavailable / route-unavailable through #47.
        foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
        {
            currentModelStatus = status;
            using var bedrockDoc = await GetJson(bedrockPath);
            AssertEqual("notReady", bedrockDoc.RootElement.GetProperty("report").GetProperty("state").GetString(),
                $"Model {status} must report notReady on #49.");

            using var sharedDoc = await GetJson(sharedPath);
            var provider = sharedDoc.RootElement.GetProperty("providers")[0];
            AssertEqual("unavailable", provider.GetProperty("status").GetString(),
                $"Model {status} must report unavailable on #47, never live-qualification-pending.");
            var reg = provider.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("check").GetString() == "registration");
            AssertEqual("unavailable", reg.GetProperty("status").GetString(), $"Model {status} must mark registration unavailable.");
            AssertEqual("route-unavailable", reg.GetProperty("reason").GetString(), $"Model {status} must use route-unavailable.");
        }

        // 2. Recovery after a successful retry restores #47 to live-qualification-pending.
        currentModelStatus = HttpStatusCode.OK;
        using var recoveredBedrock = await GetJson(bedrockPath);
        AssertEqual("ready", recoveredBedrock.RootElement.GetProperty("report").GetProperty("state").GetString(),
            "Successful retry must report ready on #49.");
        using var recoveredShared = await GetJson(sharedPath);
        var recoveredProvider = recoveredShared.RootElement.GetProperty("providers")[0];
        AssertEqual("live-qualification-pending", recoveredProvider.GetProperty("status").GetString(),
            "Successful retry must restore #47 to live-qualification-pending.");
    }
    finally
    {
        await app.StopAsync();
    }
}

Task LiveCustodyFailureWithPastAndExactBoundaryExpiryStaysUnavailable()
{
    var now = new DateTimeOffset(2026, 12, 30, 2, 0, 0, TimeSpan.Zero);
    var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
    var emptyStore = new BedrockPersistedReadinessStore(_ => null);
    var cachedExpiredStore = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
    cachedExpiredStore.Record("bedrock-fixture", binding, new BedrockReadinessReport(
        BedrockSetupState.NotReady, BedrockSessionState.Expired, ValidAccountId, ValidRegion, SupportedModelId,
        TimeSpan.Zero, LocalAccountingVerified: true, CustodyVerified: true,
        ObsoleteCounterConfigDetected: false, NonAwsProvidersUnaffected: true,
        [new(BedrockReadinessFailureCode.SessionExpired, "sts", "Expired.")], [], now, now.AddMinutes(-5)));

    foreach (var (label, expiry) in new[] { ("past", now.AddMinutes(-5)), ("exact-boundary", now) })
    {
        foreach (var (storeLabel, store) in new[] { ("without-cache", emptyStore), ("with-cached-expired", cachedExpiredStore) })
        {
            var shared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
                "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
                available: true, hasRoute: true, now, now.AddHours(2), now.AddHours(2),
                credentialVerified: false, credentialExpiresAtUtc: expiry, store, now, credentialFailed: true);

            AssertEqual("unavailable", shared.Status, $"Failed credential ({label}, {storeLabel}) must be unavailable.");
            var custody = shared.Checks.Single(c => c.Check == "credential-custody");
            AssertEqual("unavailable", custody.Status, $"Failed credential ({label}, {storeLabel}) must keep credential-custody unavailable.");
            AssertEqual("custody-check-failed", custody.Reason, $"Failed credential ({label}, {storeLabel}) must preserve custody-check-failed.");
        }
    }

    return Task.CompletedTask;
}

static class FixtureConstants
{
    public const string ValidAccountId = "123456789012";
    public const string ForeignAccountId = "999999999999";
    public const string ValidRegion = "us-east-1";
    public const string OtherRegion = "us-west-2";
    public const string ChinaRegion = "cn-north-1";
    public const string SupportedModelId = "qwen.qwen3-coder-next";
    public const string SupportedModelRevision = "qwen3-coder-next-2026-01";
    public const string PriceVersion = "bedrock-qwen-v1";
    public const string ValidDigest = "1111111111111111111111111111111111111111111111111111111111111111";
    public const string SenderRoleArn = "arn:aws:sts::123456789012:assumed-role/confluxor-bedrock-sender/session-1";
    public const string ReconcilerRoleArn = "arn:aws:sts::123456789012:assumed-role/confluxor-bedrock-reconciler/session-1";
    public const string LegacyCounterRoleArn = "arn:aws:sts::123456789012:assumed-role/confluxor-bedrock-counter/session-1";
    public const string SentinelAccessKeyId = "ASIA_SENTINEL_KEY_ID_9999";
    public const string SentinelSecretKey = "SECRET_SENTINEL_ACCESS_KEY_XYZ987";
    public const string SentinelSessionToken = "SESSION_TOKEN_SENTINEL_FwoGZXIvYXdz_SECRET";
}

sealed class TestIssuer(Guid admin, TimeProvider clock) : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly Guid outsider = Guid.NewGuid();
    public string Issuer => "bedrock-p2-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer ? new(subject == "outsider" ? outsider : admin, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        if (token is not ("admin" or "limited" or "outsider")) return null;
        ImmutableArray<string> scopes = ["workspace:read", "workspace:admin"];
        if (token != "limited") scopes = scopes.Add("platform:workspace-providers:manage");
        var at = clock.GetUtcNow().AddSeconds(-1);
        return new(Issuer, token, "management", scopes, at, at, at.AddMinutes(5), CryptoEvidence.VerifiedClassical);
    }
}

sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan delta) => now += delta;
}

sealed record RecordedRequest(HttpMethod Method, Uri Uri, string Body, string? Authorization);

sealed class RecordingAwsHandler(DateTimeOffset now) : HttpMessageHandler
{
    public List<RecordedRequest> Requests { get; } = [];
    public string CallerAccountId { get; init; } = ValidAccountId;
    public string CallerArn { get; init; } = SenderRoleArn;
    public HttpStatusCode StsStatusCode { get; init; } = HttpStatusCode.OK;
    public string? StsErrorCode { get; init; }
    public string? StsErrorMessage { get; init; }
    public HttpStatusCode ModelStatusCode { get; init; } = HttpStatusCode.OK;
    public string ModelLifecycleStatus { get; init; } = "ACTIVE";
    public Action<Uri>? OnRequest { get; init; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var auth = request.Headers.TryGetValues("Authorization", out var values) ? values.FirstOrDefault() : null;
        Requests.Add(new(request.Method, request.RequestUri!, body, auth));
        OnRequest?.Invoke(request.RequestUri!);

        if (request.RequestUri!.Host.StartsWith("sts.", StringComparison.OrdinalIgnoreCase))
        {
            if (StsStatusCode != HttpStatusCode.OK)
            {
                var err = $"""<ErrorResponse><Error><Code>{StsErrorCode ?? "AccessDenied"}</Code><Message>{StsErrorMessage ?? "Denied"}</Message></Error></ErrorResponse>""";
                return new(StsStatusCode) { Content = new StringContent(err, Encoding.UTF8, "text/xml") };
            }
            var xml = $"""<GetCallerIdentityResponse xmlns="https://sts.amazonaws.com/doc/2011-06-15/"><GetCallerIdentityResult><Arn>{CallerArn}</Arn><UserId>AROAFIXTURE:session-1</UserId><Account>{CallerAccountId}</Account></GetCallerIdentityResult></GetCallerIdentityResponse>""";
            return new(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") };
        }

        if (request.RequestUri.Host.StartsWith("bedrock.", StringComparison.OrdinalIgnoreCase))
        {
            if (ModelStatusCode != HttpStatusCode.OK)
                return new(ModelStatusCode) { Content = new StringContent("""{"message":"model not found"}""", Encoding.UTF8, "application/json") };
            var json = JsonSerializer.Serialize(new
            {
                modelDetails = new
                {
                    modelId = SupportedModelId,
                    modelLifecycle = new { status = ModelLifecycleStatus },
                    evaluatedAt = now
                }
            });
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        return new(HttpStatusCode.Forbidden) { Content = new StringContent("Unexpected endpoint.", Encoding.UTF8, "text/plain") };
    }
}

sealed class BedrockFixtureDirectory : IDisposable
{
    public string Root { get; }
    public string SenderDirectory { get; }
    public string StagingDirectory { get; }
    public string LedgerDirectory { get; }
    public string PermitAuthorityKeyPath { get; }
    public string ReconcilerPublicKeyPath { get; }
    public string PermitAuthorityKeySha256 { get; }
    public string ReconcilerPublicKeySha256 { get; }
    public byte[] PermitAuthorityPublicKeyBytes { get; }
    public byte[] PermitAuthorityPrivateKeyBytes { get; }
    public byte[] ReconcilerPublicKeyBytes { get; }
    public string InitialConfigurationSha256 { get; }

    public BedrockFixtureDirectory(DateTimeOffset now, bool writeSenderCredential = true, TimeSpan? sessionTtl = null,
        string? localAccountingMechanism = null)
    {
        Root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", "confluxor-bedrock-v1008-" + Guid.NewGuid().ToString("N"));
        SenderDirectory = Path.Combine(Root, "sender");
        StagingDirectory = Path.Combine(Root, "staging");
        LedgerDirectory = Path.Combine(Root, "ledger");
        PermitAuthorityKeyPath = Path.Combine(Root, "permit-authority.der");
        ReconcilerPublicKeyPath = Path.Combine(Root, "reconciler-public.der");

        CreatePrivateDirectory(Root);
        CreatePrivateDirectory(SenderDirectory);
        CreatePrivateDirectory(StagingDirectory);
        CreatePrivateDirectory(LedgerDirectory);

        using var permitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var reconcilerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        PermitAuthorityPublicKeyBytes = permitKey.ExportSubjectPublicKeyInfo();
        PermitAuthorityPrivateKeyBytes = permitKey.ExportPkcs8PrivateKey();
        ReconcilerPublicKeyBytes = reconcilerKey.ExportSubjectPublicKeyInfo();
        PermitAuthorityKeySha256 = Convert.ToHexString(SHA256.HashData(PermitAuthorityPublicKeyBytes));
        ReconcilerPublicKeySha256 = Convert.ToHexString(SHA256.HashData(ReconcilerPublicKeyBytes));

        WritePrivateBytes(PermitAuthorityKeyPath, PermitAuthorityPublicKeyBytes);
        WritePrivateBytes(ReconcilerPublicKeyPath, ReconcilerPublicKeyBytes);
        WritePrivateBytes(Path.Combine(SenderDirectory, "authorization.der"), PermitAuthorityPublicKeyBytes);
        WritePrivateBytes(Path.Combine(SenderDirectory, "permit-authority.pkcs8"), PermitAuthorityPrivateKeyBytes);
        WritePrivateBytes(Path.Combine(SenderDirectory, "handoff-token.sha256"), SHA256.HashData(Encoding.UTF8.GetBytes("synthetic-handoff-token")));

        var expiry = now + (sessionTtl ?? TimeSpan.FromHours(1));
        var credJson = JsonSerializer.Serialize(new
        {
            accessKeyId = SentinelAccessKeyId,
            secretAccessKey = SentinelSecretKey,
            sessionToken = SentinelSessionToken,
            expiration = expiry
        });
        var credDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credJson)));
        if (writeSenderCredential)
            WritePrivateFile(SenderDirectory, "bedrock-sender.json", credJson);

        InitialConfigurationSha256 = BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            SenderDirectory,
            LedgerDirectory,
            ValidAccountId,
            ValidRegion,
            SupportedModelId,
            SupportedModelRevision,
            PriceVersion,
            SenderRoleArn,
            credDigest,
            PermitAuthorityKeySha256,
            now.AddDays(1),
            localAccountingMechanism: localAccountingMechanism);
    }

    public BedrockReadinessRequest CreateValidRequest(DateTimeOffset now)
    {
        var endpoint = $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse";
        var localAccounting = new LocalTokenQualification(
            "private-qwen-converse-wire-utf8-bound-v1",
            SupportedModelId,
            SupportedModelRevision,
            endpoint,
            PermitAuthorityKeySha256,
            now.AddDays(1),
            FramingTokens: 64);
        var tariff = new BedrockTariffInput(
            ValidAccountId,
            ValidRegion,
            SupportedModelId,
            endpoint,
            PriceVersion,
            "standard-in-region-text-only-all-in-usd-v1",
            0.50m,
            1.50m,
            0.01m,
            PermitAuthorityKeySha256,
            now.AddDays(1));
        var model = new BedrockModelSelectionInput(
            SupportedModelId,
            SupportedModelRevision,
            ValidRegion,
            InputBytes: 4096,
            InputTokens: 4096,
            OutputTokens: 1024,
            PriceVersion: PriceVersion,
            MaximumUsd: 0.50m,
            LocalInputAccounting: localAccounting,
            Tariff: tariff,
            RequireInputTokenCount: false);
        var custody = new BedrockCustodyInput(
            SenderDirectory,
            SenderRoleArn,
            ReconcilerRoleArn,
            PermitAuthorityKeyPath,
            ReconcilerPublicKeyPath,
            LegacyCounterRoleArn: null,
            PermitLedgerDirectory: LedgerDirectory,
            StagingDirectory: StagingDirectory);
        return new(ValidAccountId, ValidRegion, model, custody, ProactiveRenewalWindow: TimeSpan.FromMinutes(15), BedrockEnabled: true);
    }

    public void StageRenewal(DateTimeOffset expiry, string accessKeyId, string secretAccessKey, string sessionToken)
    {
        var json = JsonSerializer.Serialize(new
        {
            accessKeyId,
            secretAccessKey,
            sessionToken,
            expiration = expiry
        });
        WritePrivateFile(StagingDirectory, "bedrock-sender.json", json);
    }

    public void WritePrivateFile(string directory, string name, string content) =>
        WritePrivateBytes(Path.Combine(directory, name), Encoding.UTF8.GetBytes(content));

    private static void WritePrivateBytes(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch { }
    }
}

sealed class StatusStubAwsHandler(HttpStatusCode stsStatus, HttpStatusCode modelStatus) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
        if (uri.Contains("/foundation-models/", StringComparison.Ordinal))
        {
            var body = modelStatus == HttpStatusCode.OK
                ? "{\"modelDetails\":{\"modelLifecycle\":{\"status\":\"ACTIVE\"}}}"
                : "{\"message\":\"Service temporarily unavailable\"}";
            return Task.FromResult(new HttpResponseMessage(modelStatus)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }

        var stsBody = stsStatus == HttpStatusCode.OK
            ? $"<GetCallerIdentityResponse xmlns=\"https://sts.amazonaws.com/doc/2011-06-15/\"><GetCallerIdentityResult><Account>{ValidAccountId}</Account><Arn>{SenderRoleArn}</Arn></GetCallerIdentityResult></GetCallerIdentityResponse>"
            : "<ErrorResponse><Error><Code>ServiceUnavailable</Code></Error></ErrorResponse>";
        return Task.FromResult(new HttpResponseMessage(stsStatus)
        {
            Content = new StringContent(stsBody, Encoding.UTF8, "application/xml")
        });
    }
}

sealed class TestBedrockPolicyStorage(Func<Guid, Guid, bool> isMember) : IWorkspaceProviderPolicies
{
    public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(
        Guid workspace, Guid actor, Func<bool> current, CancellationToken token) =>
        Task.FromResult<WorkspaceProviderPolicyResult>(isMember(actor, workspace) && current() ? new(200, null) : new(404));

    public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(
        Guid workspace, Guid actor, Guid deployment, string grantRevision, string installationRevision,
        ImmutableArray<string> installationProviders, WorkspaceProviderChange change,
        Func<bool> current, CancellationToken token) =>
        throw new InvalidOperationException("Not used in read-only/renewal tests.");
}

static class Pass1WiringTests
{
    internal static QualifiedGateway BuildQualifiedGateway(BedrockFixtureDirectory fixture, DateTimeOffset now,
        string? accountOverride = null, string? configDigestOverride = null, byte[]? instrumentKeyOverride = null)
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signerSpki = signer.ExportSubjectPublicKeyInfo();
        var endpoint = $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse";
        var native = new NativeInferenceRoute(
            "bedrock-fixture",
            NativeInferenceRoute.Converse,
            SupportedModelId,
            "scoped-aws",
            InputBytes: 4096,
            OutputTokens: 1024,
            TimeoutSeconds: 30,
            Region: ValidRegion,
            Funding: "metered")
        {
            LocalInputAccounting = new LocalTokenQualification(
                "private-qwen-converse-wire-utf8-bound-v1",
                SupportedModelId,
                SupportedModelRevision,
                endpoint,
                fixture.PermitAuthorityKeySha256,
                now.AddDays(1),
                FramingTokens: 64),
            RequireInputTokenCount = false
        };
        var tariff = new ProviderPreventiveLimits.BedrockTariff(
            accountOverride ?? ValidAccountId,
            ValidRegion,
            SupportedModelId,
            endpoint,
            PriceVersion,
            "standard-in-region-text-only-all-in-usd-v1",
            0.50m,
            1.50m,
            0.01m,
            fixture.PermitAuthorityKeySha256,
            now.AddDays(1));
        var doc = new QualifiedGateway.Document(
            Version: 6,
            Contract: "dedicated-metered-v1",
            Provider: "bedrock-fixture",
            Model: SupportedModelId,
            Funding: "metered",
            Endpoint: "https://localhost/v1/dedicated-metered",
            CertificateSha256: new string('A', 64),
            Recipient: "bedrock-fixture",
            Location: "outside",
            Enforcement: "bounded-charge-v1",
            Healthy: true,
            ModelReady: true,
            AssessmentSha256: new string('B', 64),
            LocalMemoryMiB: null,
            MaximumConcurrent: 2,
            PriceVersion: PriceVersion,
            Currency: "USD",
            MaximumUsd: 0.50m,
            PrepaidBalanceUsd: null,
            InputBytes: 4096,
            InputTokens: 4096,
            OutputTokens: 1024,
            OutputBytes: 4096,
            VerifiedAt: now.AddMinutes(-5),
            StatusExpiresAt: now.AddHours(2),
            ExpiresAt: now.AddDays(1),
            Observations:
            [
                new("fix-1", "v1", now.AddMinutes(-10), 120, 128, true),
                new("fix-2", "v1", now.AddMinutes(-9), 140, 256, true)
            ],
            Entitlement: null,
            TlsRootDer: null,
            Native: native,
            InstrumentPublicKey: instrumentKeyOverride ?? fixture.ReconcilerPublicKeyBytes,
            ModelRevision: SupportedModelRevision,
            TransportPolicy: "tls13")
        {
            BedrockPricing = tariff,
            DedicatedMetered = new(
                configDigestOverride ?? fixture.InitialConfigurationSha256,
                fixture.PermitAuthorityKeySha256,
                fixture.PermitAuthorityPublicKeyBytes)
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
        var signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", payload, signature), QualifiedGateway.Json);
        return QualifiedGateway.Load(envelope, signerSpki, new FakeTimeProvider(now), null);
    }

    internal static void ExpectThrows<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {message}");
    }

    internal static Task BedrockHostConfigurationLoadsPinnedAndEnvAndFailsClosedOnInvalidOrPartial()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    using var fixture = new BedrockFixtureDirectory(now);

    // 1. Unconfigured returns null cleanly (non-AWS providers unaffected).
    if (BedrockHostConfiguration.Read(_ => null) is not null)
        throw new InvalidOperationException("Unconfigured Bedrock host setup must return null.");

    // 2. Pinned JSON file loads cleanly and validates against QualifiedGateway.
    var setupJson = JsonSerializer.Serialize(new
    {
        senderDirectory = fixture.SenderDirectory,
        stagingDirectory = fixture.StagingDirectory,
        permitLedgerDirectory = fixture.LedgerDirectory,
        expectedAccountId = ValidAccountId,
        expectedSenderRoleArn = SenderRoleArn,
        expectedReconcilerRoleArn = ReconcilerRoleArn,
        permitAuthorityKeyPath = fixture.PermitAuthorityKeyPath,
        reconcilerPublicKeyPath = fixture.ReconcilerPublicKeyPath,
        proactiveRenewalWindowSeconds = 900,
        eligibleRegions = new[] { "us-east-1", "us-west-2" }
    });
    var setupPath = Path.Combine(fixture.Root, "bedrock-setup.json");
    fixture.WritePrivateFile(fixture.Root, "bedrock-setup.json", setupJson);
    var setupPin = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(setupJson)));

    var fromFile = BedrockHostConfiguration.Read(name => name switch
    {
        BedrockHostConfiguration.SetupFileVariable => setupPath,
        BedrockHostConfiguration.SetupPinVariable => setupPin,
        _ => null
    }) ?? throw new InvalidOperationException("Pinned BedrockHostConfiguration must load.");
    if (fromFile.ExpectedAccountId != ValidAccountId || fromFile.ProactiveRenewalWindow != TimeSpan.FromMinutes(15))
        throw new InvalidOperationException("Loaded BedrockHostConfiguration fields mismatch.");

    var matchingGateway = Pass1WiringTests.BuildQualifiedGateway(fixture, now);
    fromFile.ValidateAgainstGateway(matchingGateway);

    // Cross-check failure on mismatched account & reconciler key.
    var wrongAccountGateway = Pass1WiringTests.BuildQualifiedGateway(fixture, now, accountOverride: ForeignAccountId);
    Pass1WiringTests.ExpectThrows<InvalidOperationException>(
        () => fromFile.ValidateAgainstGateway(wrongAccountGateway),
        "Mismatched gateway tariff account must fail closed.");

    using var foreignKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var wrongKeyGateway = Pass1WiringTests.BuildQualifiedGateway(fixture, now, instrumentKeyOverride: foreignKey.ExportSubjectPublicKeyInfo());
    Pass1WiringTests.ExpectThrows<InvalidOperationException>(
        () => fromFile.ValidateAgainstGateway(wrongKeyGateway),
        "Mismatched gateway instrument/reconciler key must fail closed.");

    // 3. Wrong SHA-256 pin or missing pin fails closed.
    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(name => name switch
    {
        BedrockHostConfiguration.SetupFileVariable => setupPath,
        BedrockHostConfiguration.SetupPinVariable => new string('0', 64),
        _ => null
    }), "Wrong pin must fail closed.");
    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(name => name switch
    {
        BedrockHostConfiguration.SetupFileVariable => setupPath,
        _ => null
    }), "Missing pin must fail closed.");

    // 4. Env mode loads cleanly; partial env fails closed; mixing file+env fails closed.
    var envMap = new Dictionary<string, string>
    {
        [BedrockHostConfiguration.SenderDirectoryVariable] = fixture.SenderDirectory,
        [BedrockHostConfiguration.StagingDirectoryVariable] = fixture.StagingDirectory,
        [BedrockHostConfiguration.PermitLedgerDirectoryVariable] = fixture.LedgerDirectory,
        [BedrockHostConfiguration.AccountIdVariable] = ValidAccountId,
        [BedrockHostConfiguration.SenderRoleArnVariable] = SenderRoleArn,
        [BedrockHostConfiguration.ReconcilerRoleArnVariable] = ReconcilerRoleArn,
        [BedrockHostConfiguration.PermitKeyFileVariable] = fixture.PermitAuthorityKeyPath,
        [BedrockHostConfiguration.ReconcilerKeyFileVariable] = fixture.ReconcilerPublicKeyPath
    };
    var fromEnv = BedrockHostConfiguration.Read(n => envMap.GetValueOrDefault(n));
    if (fromEnv is null || fromEnv.SenderDirectory != fixture.SenderDirectory)
        throw new InvalidOperationException("Complete env configuration must load.");

    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(n =>
        n == BedrockHostConfiguration.AccountIdVariable ? null : envMap.GetValueOrDefault(n)),
        "Partial env configuration must fail closed.");

    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(n => n switch
    {
        BedrockHostConfiguration.SetupFileVariable => setupPath,
        BedrockHostConfiguration.SetupPinVariable => setupPin,
        _ => envMap.GetValueOrDefault(n)
    }), "Mixing file and env modes must fail closed.");

    // 5. Overlapping directories, relative paths, and foreign-account role ARNs fail closed.
    var overlappingJson = JsonSerializer.Serialize(new
    {
        senderDirectory = fixture.SenderDirectory,
        stagingDirectory = Path.Combine(fixture.SenderDirectory, "nested-staging"),
        permitLedgerDirectory = fixture.LedgerDirectory,
        expectedAccountId = ValidAccountId,
        expectedSenderRoleArn = SenderRoleArn,
        expectedReconcilerRoleArn = ReconcilerRoleArn,
        permitAuthorityKeyPath = fixture.PermitAuthorityKeyPath,
        reconcilerPublicKeyPath = fixture.ReconcilerPublicKeyPath
    });
    fixture.WritePrivateFile(fixture.Root, "overlap.json", overlappingJson);
    var overlapPin = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(overlappingJson)));
    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(n => n switch
    {
        BedrockHostConfiguration.SetupFileVariable => Path.Combine(fixture.Root, "overlap.json"),
        BedrockHostConfiguration.SetupPinVariable => overlapPin,
        _ => null
    }), "Overlapping directories must fail closed.");

    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(n =>
        n == BedrockHostConfiguration.SenderDirectoryVariable ? "relative/sender" : envMap.GetValueOrDefault(n)),
        "Relative path must fail closed.");

    Pass1WiringTests.ExpectThrows<InvalidOperationException>(() => BedrockHostConfiguration.Read(n =>
        n == BedrockHostConfiguration.ReconcilerRoleArnVariable
            ? $"arn:aws:sts::{ForeignAccountId}:assumed-role/reconciler/s1"
            : envMap.GetValueOrDefault(n)),
        "Foreign-account reconciler role ARN must fail closed.");

    return Task.CompletedTask;
}

    internal static async Task ManagementHostWiringEndToEndLoopbackReadinessPreflightStageRenewAndDemotedMember404()
{
    var start = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(start);
    using var fixture = new BedrockFixtureDirectory(start, sessionTtl: TimeSpan.FromMinutes(10));
    var gateway = Pass1WiringTests.BuildQualifiedGateway(fixture, start);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var isDbMember = true;
    var policyStorage = new TestBedrockPolicyStorage((p, ws) => p == admin && ws == workspace && isDbMember);

    var env = new Dictionary<string, string>
    {
        [BedrockHostConfiguration.SenderDirectoryVariable] = fixture.SenderDirectory,
        [BedrockHostConfiguration.StagingDirectoryVariable] = fixture.StagingDirectory,
        [BedrockHostConfiguration.PermitLedgerDirectoryVariable] = fixture.LedgerDirectory,
        [BedrockHostConfiguration.AccountIdVariable] = ValidAccountId,
        [BedrockHostConfiguration.SenderRoleArnVariable] = SenderRoleArn,
        [BedrockHostConfiguration.ReconcilerRoleArnVariable] = ReconcilerRoleArn,
        [BedrockHostConfiguration.PermitKeyFileVariable] = fixture.PermitAuthorityKeyPath,
        [BedrockHostConfiguration.ReconcilerKeyFileVariable] = fixture.ReconcilerPublicKeyPath
    };
    var hostConfig = BedrockHostConfiguration.Read(n => env.GetValueOrDefault(n))!;
    hostConfig.ValidateAgainstGateway(gateway);

    BedrockSnapshotBinding Binding(string provider) =>
        new(hostConfig.ReadActiveConfigurationSha256() ?? string.Empty, SupportedModelId, ValidAccountId, ValidRegion);
    var store = new BedrockPersistedReadinessStore(Binding);
    var handler = new RecordingAwsHandler(start);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? hostConfig.CreateReadinessRequest(gateway) : null,
        (ws, req) => ws == workspace
            ? BedrockCredentialActivation.Activate(hostConfig.CreateRenewalRequest(req.ExpectedConfigurationSha256), clock)
            : new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Unauthorized workspace."),
        evaluator, store, "bedrock-fixture", Binding,
        _ => CryptoEvidence.VerifiedClassical, clock,
        preflightRequestResolver: (ws, acc, reg, mod) => ws == workspace
            ? hostConfig.CreateReadinessRequest(gateway, acc, reg, mod)
            : null,
        stageExecutor: (ws, req) => ws == workspace
            ? BedrockCredentialActivation.Stage(hostConfig.CreateStageRequest(
                req.AccessKeyId, req.SecretAccessKey, req.SessionToken, req.ExpirationUtc), clock)
            : new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Unauthorized workspace."),
        renewalRequestFactory: (ws, expectedSha) => ws == workspace ? hostConfig.CreateRenewalRequest(expectedSha) : null,
        policyStorage: policyStorage);
    await app.StartAsync();
    try
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        async Task<(int Status, string Body, bool NoStore)> Send(HttpMethod method, string path, string? token, object? body = null)
        {
            using var req = new HttpRequestMessage(method, path);
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var res = await http.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(), res.Headers.CacheControl?.NoStore == true);
        }

        var basePath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock";
        var readRes = await Send(HttpMethod.Get, basePath + "/readiness", "admin");
        if (readRes.Status != 200 || !readRes.NoStore)
            throw new InvalidOperationException($"Expected 200 no-store from readiness, got {readRes.Status}.");
        using (var doc = JsonDocument.Parse(readRes.Body))
        {
            var rep = doc.RootElement.GetProperty("report");
            if (rep.GetProperty("currentConfigurationSha256").GetString() != fixture.InitialConfigurationSha256 ||
                rep.GetProperty("qualifiedConfigurationSha256").GetString() != fixture.InitialConfigurationSha256 ||
                rep.GetProperty("configuredTarget").GetProperty("eligibleRegions").GetArrayLength() == 0)
                throw new InvalidOperationException("Readiness must surface current/qualified SHA-256 and configuredTarget.");
        }
        if (store.ReadPersistedChecks(workspace, "bedrock-fixture", start).Count == 0)
            throw new InvalidOperationException("Readiness must populate #47 snapshot.");

        // Preflight blocks cn-* and does NOT overwrite the active #47 snapshot.
        var preflightCountBefore = handler.Requests.Count;
        var cnPreflight = await Send(HttpMethod.Post, basePath + "/preflight", "admin",
            new { accountId = ValidAccountId, region = ChinaRegion, modelId = SupportedModelId });
        if (cnPreflight.Status != 200 || !cnPreflight.NoStore || !cnPreflight.Body.Contains("unsupportedRegionPartition", StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected cn-* preflight to fail closed cleanly: {cnPreflight.Status} {cnPreflight.Body}");
        if (handler.Requests.Count != preflightCountBefore)
            throw new InvalidOperationException("cn-* preflight must not contact AWS.");
        if (store.ReadPersistedChecks(workspace, "bedrock-fixture", start).Count == 0)
            throw new InvalidOperationException("Preflight must not wipe active #47 snapshot.");

        // Stage short-lived STS credential atomically.
        const string newAccess = "ASIA_LOOPBACK_STAGE_99";
        const string newSecret = "LOOPBACK_STAGE_SECRET_VALUE_99";
        const string newToken = "LOOPBACK_STAGE_SESSION_TOKEN_99";
        var stageRes = await Send(HttpMethod.Post, basePath + "/stage", "admin",
            new { accessKeyId = newAccess, secretAccessKey = newSecret, sessionToken = newToken, expirationUtc = start.AddHours(2) });
        if (stageRes.Status != 200 || !stageRes.NoStore ||
            stageRes.Body.Contains(newAccess, StringComparison.Ordinal) ||
            stageRes.Body.Contains(newSecret, StringComparison.Ordinal) ||
            stageRes.Body.Contains(newToken, StringComparison.Ordinal))
            throw new InvalidOperationException($"Stage failed or leaked secrets: {stageRes.Status}");

        // Renew using host-owned paths and confirm #47 snapshot invalidation.
        var renewRes = await Send(HttpMethod.Post, basePath + "/renew", "admin",
            new { expectedConfigurationSha256 = fixture.InitialConfigurationSha256 });
        if (renewRes.Status != 200 || !renewRes.Body.Contains("\"activated\":true", StringComparison.Ordinal))
            throw new InvalidOperationException($"Renew failed: {renewRes.Status} {renewRes.Body}");
        if (store.ReadPersistedChecks(workspace, "bedrock-fixture", start).Count != 0)
            throw new InvalidOperationException("Renew must invalidate #47 snapshot.");

        // Re-record and confirm out-of-band configuration.json rotation invalidates #47 snapshot via BedrockBinding.
        store.Record(workspace, "bedrock-fixture", Binding("bedrock-fixture"),
            (await evaluator.EvaluateAsync(hostConfig.CreateReadinessRequest(gateway)!)));
        var rotatedCred = JsonSerializer.Serialize(new
        {
            accessKeyId = "ASIA_OUT_OF_BAND_01",
            secretAccessKey = "OUT_OF_BAND_SECRET_01",
            sessionToken = "OUT_OF_BAND_TOKEN_01",
            expiration = start.AddHours(3)
        });
        fixture.WritePrivateFile(fixture.SenderDirectory, "bedrock-sender.json", rotatedCred);
        BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            fixture.SenderDirectory, fixture.LedgerDirectory, ValidAccountId, ValidRegion,
            SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rotatedCred))),
            fixture.PermitAuthorityKeySha256, start.AddDays(1));
        if (store.ReadPersistedChecks(workspace, "bedrock-fixture", start).Count != 0)
            throw new InvalidOperationException("Out-of-band configuration.json rotation must invalidate #47 snapshot.");

        // Demoted workspace member gets 404 on ALL 4 routes BEFORE STS/staging/renewal runs.
        isDbMember = false;
        var stsBeforeDemoted = handler.Requests.Count;
        if ((await Send(HttpMethod.Get, basePath + "/readiness", "admin")).Status != 404 ||
            (await Send(HttpMethod.Post, basePath + "/preflight", "admin",
                new { accountId = ValidAccountId, region = ValidRegion, modelId = SupportedModelId })).Status != 404 ||
            (await Send(HttpMethod.Post, basePath + "/stage", "admin",
                new { accessKeyId = "ASIA_DEMOTED_01", secretAccessKey = "DEMOTED_SECRET_01", sessionToken = "DEMOTED_TOKEN_01", expirationUtc = start.AddHours(2) })).Status != 404 ||
            (await Send(HttpMethod.Post, basePath + "/renew", "admin",
                new { expectedConfigurationSha256 = fixture.InitialConfigurationSha256 })).Status != 404)
            throw new InvalidOperationException("Demoted DB member must receive 404 on all Bedrock endpoints.");
        if (handler.Requests.Count != stsBeforeDemoted)
            throw new InvalidOperationException("Demoted DB member must be blocked before STS calls.");
    }
    finally
    {
        await app.StopAsync();
    }
}

    internal static async Task ReadinessAgreesWithSenderOnAccountRoleAndConfigDrift()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    var handler = new RecordingAwsHandler(now);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);

    // 1. Foreign-account reconciler role ARN.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var req = f.CreateValidRequest(now);
        var rep = await evaluator.EvaluateAsync(req with
        {
            Custody = req.Custody with { ExpectedReconcilerRoleArn = $"arn:aws:sts::{ForeignAccountId}:assumed-role/reconciler/s1" }
        });
        if (rep.State != BedrockSetupState.NotReady || !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.AccountMismatch))
            throw new InvalidOperationException("Foreign-account reconciler role ARN must fail closed with AccountMismatch.");
    }

    // 2. config.Tariff.Account mismatch fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var credBytes = File.ReadAllBytes(Path.Combine(f.SenderDirectory, "bedrock-sender.json"));
        BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            f.SenderDirectory, f.LedgerDirectory, ForeignAccountId, ValidRegion,
            SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn,
            Convert.ToHexString(SHA256.HashData(credBytes)), f.PermitAuthorityKeySha256, now.AddDays(1));
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.AccountMismatch))
            throw new InvalidOperationException("config.Tariff.Account mismatch must fail closed before STS.");
    }

    // 3. RequireCommittedHandoff == false fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var credBytes = File.ReadAllBytes(Path.Combine(f.SenderDirectory, "bedrock-sender.json"));
        BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            f.SenderDirectory, f.LedgerDirectory, ValidAccountId, ValidRegion,
            SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn,
            Convert.ToHexString(SHA256.HashData(credBytes)), f.PermitAuthorityKeySha256, now.AddDays(1),
            requireCommittedHandoff: false);
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before)
            throw new InvalidOperationException("RequireCommittedHandoff=false must fail closed before STS.");
    }

    // 4. Missing handoff-token.sha256 fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        File.Delete(Path.Combine(f.SenderDirectory, "handoff-token.sha256"));
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before)
            throw new InvalidOperationException("Missing handoff-token.sha256 must fail closed before STS.");
    }

    // 5. Same SenderUid == WorkerUid fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var configPath = Path.Combine(f.SenderDirectory, "configuration.json");
        var cfg = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(File.ReadAllBytes(configPath), QualifiedGateway.Json)!;
        var badBytes = JsonSerializer.SerializeToUtf8Bytes(cfg with { WorkerUid = cfg.SenderUid }, QualifiedGateway.Json);
        File.WriteAllBytes(configPath, badBytes);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before)
            throw new InvalidOperationException("Same SenderUid/WorkerUid must fail closed before STS.");
    }

    // 6. config.Counter != null fails closed as ObsoleteCountTokensConfiguration.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var configPath = Path.Combine(f.SenderDirectory, "configuration.json");
        var cfg = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(File.ReadAllBytes(configPath), QualifiedGateway.Json)!;
        var badBytes = JsonSerializer.SerializeToUtf8Bytes(
            cfg with { Counter = new DedicatedProviderSender.AwsIdentityBinding(LegacyCounterRoleArn, new string('C', 64)) },
            QualifiedGateway.Json);
        File.WriteAllBytes(configPath, badBytes);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || !rep.ObsoleteCounterConfigDetected ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration))
            throw new InvalidOperationException("config.Counter must trigger ObsoleteCountTokensConfiguration.");
    }

    // 7. ExpectedQualifiedConfigurationSha256 drift surfaced and fails closed.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var req = f.CreateValidRequest(now);
        var driftPin = new string('F', 64);
        var rep = await evaluator.EvaluateAsync(req with
        {
            Custody = req.Custody with { ExpectedQualifiedConfigurationSha256 = driftPin }
        });
        if (rep.State != BedrockSetupState.NotReady ||
            rep.CurrentConfigurationSha256 != f.InitialConfigurationSha256 ||
            rep.QualifiedConfigurationSha256 != driftPin)
            throw new InvalidOperationException("Configuration digest drift must fail closed and surface both digests.");
    }
}

    internal static async Task ReadinessAgreesWithSenderOnPermitLedgerOverlapAndInodeSwap()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    var handler = new RecordingAwsHandler(now);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);

    // 1. Overlapping permit ledger directory fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var nested = Path.Combine(f.SenderDirectory, "ledger");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Directory.CreateDirectory(nested, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(nested);
        var credBytes = File.ReadAllBytes(Path.Combine(f.SenderDirectory, "bedrock-sender.json"));
        BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            f.SenderDirectory, nested, ValidAccountId, ValidRegion,
            SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn,
            Convert.ToHexString(SHA256.HashData(credBytes)), f.PermitAuthorityKeySha256, now.AddDays(1));
        var before = handler.Requests.Count;
        var req = f.CreateValidRequest(now);
        var rep = await evaluator.EvaluateAsync(req with { Custody = req.Custody with { PermitLedgerDirectory = nested } });
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before)
            throw new InvalidOperationException("Overlapping permit ledger must fail closed before STS.");
    }

    // 2. Non-0700 permit ledger directory fails closed.
    using (var f = new BedrockFixtureDirectory(now))
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(f.LedgerDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions))
            throw new InvalidOperationException("World/group-readable permit ledger must fail closed.");
    }

    // 3. Replaced / inode-swapped permit ledger directory fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var moved = f.LedgerDirectory + ".old";
        Directory.Move(f.LedgerDirectory, moved);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Directory.CreateDirectory(f.LedgerDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(f.LedgerDirectory);
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.CustodyTrustSeparationInvalid))
            throw new InvalidOperationException("Inode-swapped permit ledger must fail closed before STS.");
    }
}

    internal static async Task ReadinessAgreesWithSenderOnAuthorityKeysAndPosixSymlinkCustody()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    var handler = new RecordingAwsHandler(now);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);

    // 1. Missing authorization.der fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        File.Delete(Path.Combine(f.SenderDirectory, "authorization.der"));
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before)
            throw new InvalidOperationException("Missing authorization.der must fail closed before STS.");
    }

    // 2. Missing permit-authority.pkcs8 fails closed before STS.
    using (var f = new BedrockFixtureDirectory(now))
    {
        File.Delete(Path.Combine(f.SenderDirectory, "permit-authority.pkcs8"));
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || handler.Requests.Count != before)
            throw new InvalidOperationException("Missing permit-authority.pkcs8 must fail closed before STS.");
    }

    // 3. Mismatched PermitAuthorityKeyPath vs config.AuthorizationKeySha256 fails closed.
    using (var f = new BedrockFixtureDirectory(now))
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var otherPath = Path.Combine(f.Root, "other-authority.der");
        File.WriteAllBytes(otherPath, other.ExportSubjectPublicKeyInfo());
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(otherPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var req = f.CreateValidRequest(now);
        var rep = await evaluator.EvaluateAsync(req with { Custody = req.Custody with { PermitAuthorityKeyPath = otherPath } });
        if (rep.State != BedrockSetupState.NotReady ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.CustodyTrustSeparationInvalid))
            throw new InvalidOperationException("Mismatched permit authority key path must fail closed.");
    }

    // 4. Symlinked ancestor directory on key path fails closed as UnsafeCustodyPermissions.
    using (var f = new BedrockFixtureDirectory(now))
    {
        var realDir = Path.Combine(f.Root, "real-keys");
        var linkDir = Path.Combine(f.Root, "link-keys");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Directory.CreateDirectory(realDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(realDir);
        File.Copy(f.PermitAuthorityKeyPath, Path.Combine(realDir, "key.der"));
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(Path.Combine(realDir, "key.der"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Directory.CreateSymbolicLink(linkDir, realDir);
        var req = f.CreateValidRequest(now);
        var rep = await evaluator.EvaluateAsync(req with
        {
            Custody = req.Custody with { PermitAuthorityKeyPath = Path.Combine(linkDir, "key.der") }
        });
        if (rep.State != BedrockSetupState.NotReady ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions))
            throw new InvalidOperationException("Symlinked ancestor on key path must fail closed with UnsafeCustodyPermissions.");
    }

    // 5. Executable 0700 key file rejected by PosixPrivateStorage (must be exact 0600).
    using (var f = new BedrockFixtureDirectory(now))
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(f.ReconcilerPublicKeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions))
            throw new InvalidOperationException("0700 key file must fail closed with UnsafeCustodyPermissions.");
    }
}

    internal static async Task DedicatedProviderSenderRefusesDispatchWhenBedrockPendingFencePresent()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
    using var fixture = new BedrockFixtureDirectory(now, localAccountingMechanism: mechanism);
    var pendingPath = Path.Combine(fixture.SenderDirectory, BedrockCredentialActivation.PendingFile);

    var prompt = "synthetic prompt";
    var endpoint = $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse";
    var upstreamBody = JsonSerializer.SerializeToUtf8Bytes(new
    {
        messages = new[] { new { role = "user", content = new[] { new { text = prompt } } } },
        inferenceConfig = new { maxTokens = 1024 }
    });
    var localInputUpperBound = Encoding.UTF8.GetByteCount(prompt) + 64;
    using var signer = ECDsa.Create();
    signer.ImportPkcs8PrivateKey(fixture.PermitAuthorityPrivateKeyBytes, out _);

    byte[] BuildEnvelope(Guid dispatchId)
    {
        var binding = new ProviderDispatchBinding(
            Workspace: Guid.NewGuid(), Principal: Guid.NewGuid(), Job: Guid.NewGuid(), Dispatch: dispatchId,
            WorkRevision: "rev-1", Provider: "bedrock-fixture", Model: SupportedModelId,
            Funding: ExecutionFunding.MeteredMonetary, LeaseEpoch: 1, Qualification: new string('A', 64),
            ReservationDigest: new string('B', 64), FundingAuthority: new string('C', 64));
        var scope = new ScheduledProviderScope(binding.Dispatch, binding.Workspace, binding.Principal, binding.Job, "task-1", binding.WorkRevision);
        var permit = new DedicatedProviderSender.Permit(
            Version: 1, Operation: "exclusive-provider-send-v1", Scope: scope,
            ConfigurationSha256: fixture.InitialConfigurationSha256,
            Endpoint: endpoint, Model: SupportedModelId, Prompt: prompt,
            RequestSha256: DedicatedProviderSender.Digest(upstreamBody),
            InputTokens: 4096, OutputTokens: 1024, PriceVersion: PriceVersion,
            ReservedUsd: 0.02m, Issued: now.AddSeconds(-1), Deadline: now.AddSeconds(25), DispatchBinding: binding)
        {
            LocalInputUpperBound = localInputUpperBound
        };
        var permitBytes = JsonSerializer.SerializeToUtf8Bytes(permit, QualifiedGateway.Json);
        var sig = signer.SignData(permitBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", permitBytes, sig), QualifiedGateway.Json);
    }

    var outboundCalls = 0;
    var sender = new DedicatedProviderSender(fixture.SenderDirectory, clock, (_, _) => new StubConverseJsonHandler());

    // Step 1: unfenced positive control before creating the pending fence.
    var unfenced = await sender.ExecuteAsync(new MemoryStream(BuildEnvelope(Guid.NewGuid())), CancellationToken.None,
        committedLaunch: (start, ct) => { outboundCalls++; return start(ct); });
    if (unfenced.Status != ExecutionStatus.Succeeded || outboundCalls != 1)
        throw new InvalidOperationException($"Unfenced DedicatedProviderSender dispatch must succeed before fencing. Status={unfenced.Status}, calls={outboundCalls}.");

    // Step 2: create pending fence and dispatch with a fresh dispatch ID.
    fixture.WritePrivateFile(fixture.SenderDirectory, BedrockCredentialActivation.PendingFile, "{}");
    var fenced = await sender.ExecuteAsync(new MemoryStream(BuildEnvelope(Guid.NewGuid())), CancellationToken.None,
        committedLaunch: (start, ct) => { outboundCalls++; return start(ct); });
    if (fenced.Status != ExecutionStatus.PolicyUnavailable || outboundCalls != 1)
        throw new InvalidOperationException($"Pending fence must block DedicatedProviderSender dispatch with zero additional calls. Status={fenced.Status}, calls={outboundCalls}.");
    _ = pendingPath;
}

private sealed class StubConverseJsonHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        const string json = """{"usage":{"inputTokens":42,"outputTokens":12,"totalTokens":54},"stopReason":"end_turn","output":{"message":{"role":"assistant","content":[{"text":"ok"}]}}}""";
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        response.Headers.Add("x-amzn-requestid", Guid.NewGuid().ToString("D"));
        return Task.FromResult(response);
    }
}

    internal static async Task StagingDirectoryObsoleteCounterAndRemainingTtlWithinMaxCallDurationFailClosed()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    var handler = new RecordingAwsHandler(now);
    var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => handler);

    // 1. StagingDirectory/bedrock-counter.json triggers ObsoleteCountTokensConfiguration.
    using (var f = new BedrockFixtureDirectory(now))
    {
        f.WritePrivateFile(f.StagingDirectory, "bedrock-counter.json", "{}");
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || !rep.ObsoleteCounterConfigDetected ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration))
            throw new InvalidOperationException("Staging bedrock-counter.json must fail closed.");
    }

    // 2. Remaining TTL inside (0, maxCallDuration] (20s <= 30s) marks Expired with zero STS calls and #47 stale.
    using (var f = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromSeconds(20)))
    {
        var before = handler.Requests.Count;
        var rep = await evaluator.EvaluateAsync(f.CreateValidRequest(now));
        if (rep.State != BedrockSetupState.NotReady || rep.SessionState != BedrockSessionState.Expired ||
            !rep.Findings.Any(x => x.Code == BedrockReadinessFailureCode.SessionExpired) ||
            handler.Requests.Count != before)
            throw new InvalidOperationException("Remaining TTL <= maxCallDuration must fail closed as Expired without STS calls.");

        var binding = new BedrockSnapshotBinding("cred-v1", SupportedModelId, ValidAccountId, ValidRegion);
        var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
        store.Record("bedrock-fixture", binding, rep);
        var shared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
            "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
            available: true, hasRoute: true, observedAtUtc: now,
            routeExpiresAtUtc: now.AddHours(2), statusExpiresAtUtc: now.AddHours(2),
            credentialVerified: true, credentialExpiresAtUtc: now.AddSeconds(20),
            persistedEvidence: store, now: now);
        if (shared.Checks.Single(c => c.Check == "credential-custody").Status != "stale")
            throw new InvalidOperationException("Remaining TTL <= maxCallDuration must project #47 credential-custody as stale.");
    }
}

    internal static async Task StageEndpointRejectsStaticAkiaKeysOversizedTokensAndLeaksZeroSecrets()
{
    var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    var clock = new FakeTimeProvider(now);
    using var fixture = new BedrockFixtureDirectory(now);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var issuers = new TestIssuer(admin, clock);
    var identity = new ManagementIdentity(
        new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
        [issuers], "management");

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    BedrockReadinessEndpoint.MapRoutesForTesting(
        app, identity,
        (principal, ws) => principal == admin && ws == workspace,
        ws => ws == workspace ? fixture.CreateValidRequest(now) : null,
        renewalExecutor: null,
        new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(now)),
        snapshotStore: null, "bedrock-fixture", _ => null,
        _ => CryptoEvidence.VerifiedClassical, clock,
        stageExecutor: (ws, req) => ws == workspace
            ? BedrockCredentialActivation.Stage(req with
            {
                StagingDirectory = fixture.StagingDirectory,
                SenderDirectory = fixture.SenderDirectory,
                PermitLedgerDirectory = fixture.LedgerDirectory
            }, clock)
            : new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Unauthorized."));
    await app.StartAsync();
    try
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        var stagePath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/stage";
        async Task<(int Status, string Body)> PostRaw(string json)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, stagePath)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new("Bearer", "admin");
            using var res = await http.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }

        const string akiaKey = "AKIA_STATIC_PROHIBITED_1";
        const string secKey = "ARBITRARY_TEST_SECRET_VALUE_987654";
        const string tok = "ARBITRARY_TEST_SESSION_TOKEN_123456";
        var akia = await PostRaw(JsonSerializer.Serialize(new
        {
            accessKeyId = akiaKey, secretAccessKey = secKey, sessionToken = tok, expirationUtc = now.AddHours(2)
        }));
        if (akia.Status != 400 || akia.Body.Contains(akiaKey) || akia.Body.Contains(secKey) || akia.Body.Contains(tok))
            throw new InvalidOperationException($"AKIA* key must return 400 with zero secrets. Status={akia.Status}");

        var oversized = await PostRaw(JsonSerializer.Serialize(new
        {
            accessKeyId = "ASIA_OVERSIZED_KEY_01", secretAccessKey = secKey, sessionToken = new string('T', 4097), expirationUtc = now.AddHours(2)
        }));
        if (oversized.Status != 400 || oversized.Body.Contains(secKey))
            throw new InvalidOperationException($"4097-char token must return 400. Status={oversized.Status}");

        var expired = await PostRaw(JsonSerializer.Serialize(new
        {
            accessKeyId = "ASIA_EXPIRED_KEY_01", secretAccessKey = secKey, sessionToken = tok, expirationUtc = now.AddSeconds(10)
        }));
        if (expired.Status != 409 || expired.Body.Contains(secKey))
            throw new InvalidOperationException($"Expired/within-margin credential must return 409. Status={expired.Status}");

        var extraField = await PostRaw(JsonSerializer.Serialize(new
        {
            accessKeyId = "ASIA_EXTRA_KEY_01", secretAccessKey = secKey, sessionToken = tok, expirationUtc = now.AddHours(2), extra = true
        }));
        if (extraField.Status != 400)
            throw new InvalidOperationException($"Extra JSON field must return 400. Status={extraField.Status}");

        var tooLarge = await PostRaw(new string(' ', 8200));
        if (tooLarge.Status != 413)
            throw new InvalidOperationException($"Oversized >8KiB body must return 413. Status={tooLarge.Status}");
    }
    finally
    {
        await app.StopAsync();
    }
}

    internal static async Task RenewalRequalificationReadinessAndStubDispatchSucceedEndToEnd()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var qualPublicSpki = qualSigner.ExportSubjectPublicKeyInfo();
        var qualPrivatePkcs8 = qualSigner.ExportPkcs8PrivateKey();

        var workerDir = Path.Combine(fixture.Root, "worker-only");
        var qualAuthDir = Path.Combine(fixture.Root, "qual-authority");
        Directory.CreateDirectory(workerDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(qualAuthDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var certRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", tlsKey, HashAlgorithmName.SHA256);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        certRequest.CertificateExtensions.Add(san.Build());
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true));
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.DigitalSignature |
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyCertSign, true));
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        using var leaf = certRequest.CreateSelfSigned(now.AddMinutes(-2), now.AddHours(2));
        var certPin = Convert.ToHexString(SHA256.HashData(leaf.RawData));
        var leafPem = leaf.ExportCertificatePem();
        var leafKeyPem = tlsKey.ExportPkcs8PrivateKeyPem();

        var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();

        var workspace = Guid.NewGuid();
        var deployment = Guid.NewGuid();
        var authorityEpoch = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var handoffToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("synthetic-handoff-token-e2e")));
        var controlToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("synthetic-control-token-e2e")));

        var configBytes = File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json"));
        var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json)!;
        var receiverEndpoint = $"https://localhost:{port}{DedicatedMeteredHandoff.Path}";
        var doc = new QualifiedGateway.Document(
            6, "dedicated-metered-v1", "bedrock-fixture", SupportedModelId, "metered",
            receiverEndpoint, certPin, "e2e-recipient", "outside", "bounded-charge-v1", true, true,
            new string('A', 64), null, 1, PriceVersion, "USD", 0.025m, null,
            config.Route.InputBytes, config.InputTokens, config.Route.OutputTokens, 4096,
            now, now.AddMinutes(30), now.AddHours(1),
            [new("direct", "v1", now, 10, 50, true), new("denial", "v1", now, 10, 50, true)],
            TlsRootDer: leaf.RawData, Native: config.Route,
            InstrumentPublicKey: fixture.ReconcilerPublicKeyBytes,
            ModelRevision: SupportedModelRevision, TransportPolicy: "tls13")
        {
            BedrockPricing = config.Tariff,
            DedicatedMetered = new(fixture.InitialConfigurationSha256, config.AuthorizationKeySha256, fixture.PermitAuthorityPublicKeyBytes)
        };
        var docPayload = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
        var qualEnvelope = JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", docPayload,
                qualSigner.SignData(docPayload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            QualifiedGateway.Json);
        var initialGateway = QualifiedGateway.Load(qualEnvelope, qualPublicSpki, clock, credentialEpoch: null);

        var leafPemBytes = Encoding.ASCII.GetBytes(leafPem);
        var dbRootPin = Convert.ToHexString(SHA256.HashData(leafPemBytes));
        var settings = new DedicatedSubscriptionNativeHost.Settings(
            Version: 2, Port: port, Deployment: deployment,
            QualificationKeySha256: Convert.ToHexString(SHA256.HashData(qualPublicSpki)),
            ReviewedRuntimeVersion: initialGateway.ReviewedRuntimeVersion!,
            ListenerCertificateSha256: certPin, MinimumVerifiedAt: now,
            DatabaseHost: "127.0.0.1", DatabasePort: 5432, Database: "confluxor_test",
            DatabaseUsername: "confluxor_sender", DatabaseRootSha256: dbRootPin, AuthorityEpoch: authorityEpoch)
        {
            MeteredWorkspace = workspace,
            BedrockControl = new BedrockSenderControlSettings(
                fixture.StagingDirectory, ReconcilerRoleArn, fixture.ReconcilerPublicKeyPath,
                ProactiveRenewalWindowSeconds: 900,
                ReconcilerPublicKeySha256: fixture.ReconcilerPublicKeySha256)
        };

        void WriteMode(string dir, string name, byte[] data)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, data);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        WriteMode(fixture.SenderDirectory, "qualification.json", qualEnvelope);
        WriteMode(fixture.SenderDirectory, "qualification.der", qualPublicSpki);
        WriteMode(fixture.SenderDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoffToken)));
        WriteMode(fixture.SenderDirectory, BedrockSenderControl.ControlTokenHashFile, SHA256.HashData(Encoding.ASCII.GetBytes(controlToken)));
        WriteMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(leafKeyPem));
        WriteMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(fixture.SenderDirectory, "database-password", Encoding.ASCII.GetBytes("synthetic-db-password"));
        WriteMode(fixture.SenderDirectory, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));

        var workerCaPath = Path.Combine(workerDir, "listener-ca.pem");
        var workerTokenPath = Path.Combine(workerDir, "control.token");
        WriteMode(workerDir, "listener-ca.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(workerDir, "control.token", Encoding.ASCII.GetBytes(controlToken));
        var qualKeyPath = Path.Combine(qualAuthDir, "qualification-signing.pkcs8");
        WriteMode(qualAuthDir, "qualification-signing.pkcs8", qualPrivatePkcs8);

        var env = new Dictionary<string, string?>
        {
            [BedrockHostConfiguration.ControlEndpointVariable] = $"https://localhost:{port}/",
            [BedrockHostConfiguration.ControlCertSha256Variable] = certPin,
            [BedrockHostConfiguration.ControlCaFileVariable] = workerCaPath,
            [BedrockHostConfiguration.ControlTokenFileVariable] = workerTokenPath,
            [BedrockHostConfiguration.AccountIdVariable] = ValidAccountId,
            [BedrockHostConfiguration.SenderRoleArnVariable] = SenderRoleArn,
            [BedrockHostConfiguration.ReconcilerRoleArnVariable] = ReconcilerRoleArn,
            [BedrockHostConfiguration.RenewalWindowSecondsVariable] = "900"
        };
        var hostConfig = BedrockHostConfiguration.Read(k => env.GetValueOrDefault(k))
            ?? throw new InvalidOperationException("Expected sender-routed BedrockHostConfiguration.");
        hostConfig.ValidateAgainstGateway(initialGateway);
        if (!hostConfig.IsSenderRouted || !string.IsNullOrEmpty(hostConfig.SenderDirectory) || hostConfig.ReadActiveConfigurationSha256() is not null)
            throw new InvalidOperationException("Sender-routed host config must not hold or open SenderDirectory.");

        var controlClient = hostConfig.CreateSenderControlClient();
        var converseCalls = 0;
        var awsHandler = new RecordingAwsHandler(now);
        var converseHandler = new CountingConverseStubHandler(() => Interlocked.Increment(ref converseCalls));

        Task<Task<HttpResponseMessage>?> BeginStub(ProviderDispatchBinding b, string task, string promptSha,
            decimal maxUsd, string priceVer, DateTimeOffset deadline, Func<CancellationToken, Task<HttpResponseMessage>> begin, CancellationToken ct) =>
            Task.FromResult<Task<HttpResponseMessage>?>(begin(ct));

        var issuers = new TestIssuer(admin, clock);
        var identity = new ManagementIdentity(
            new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
            [issuers], "management");

        var workerBuilder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        workerBuilder.Services.AddRouting();
        workerBuilder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        await using var workerApp = workerBuilder.Build();
        BedrockReadinessEndpoint.MapRoutesForTesting(
            workerApp, identity, (p, ws) => p == admin && ws == workspace,
            _ => null, renewalExecutor: null,
            new BedrockSetupReadinessEvaluator(clock, _ => awsHandler),
            snapshotStore: null, "bedrock-fixture", _ => null,
            _ => CryptoEvidence.VerifiedClassical, clock,
            asyncReadinessEvaluator: (ws, ct) => ws == workspace
                ? controlClient.EvaluateReadinessAsync(cancellationToken: ct).ContinueWith<BedrockReadinessReport?>(t => t.GetAwaiter().GetResult(), ct)
                : Task.FromResult<BedrockReadinessReport?>(null),
            asyncStageExecutor: (ws, req, ct) => ws == workspace
                ? controlClient.StageAsync(req, ct)
                : Task.FromResult(new BedrockCredentialStageResult(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Denied.")),
            asyncRenewalExecutor: (ws, req, ct) => ws == workspace
                ? controlClient.RenewAsync(req.ExpectedConfigurationSha256, ct)
                : Task.FromResult(new BedrockCredentialRenewalResult(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Denied.")));
        await workerApp.StartAsync();
        using var workerHttp = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new(workerApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        var readinessPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness";
        var stagePath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/stage";
        var renewPath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/renew";

        async Task<(int Status, string Body)> WorkerGet(string path)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Authorization = new("Bearer", "admin");
            using var res = await workerHttp.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        async Task<(int Status, string Body)> WorkerPost(string path, object body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new("Bearer", "admin");
            using var res = await workerHttp.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }

        DedicatedSubscriptionNativeHost.Selection? sel1 = null;
        WebApplication? senderApp1 = null;
        DedicatedSubscriptionNativeHost.Selection? sel2 = null;
        WebApplication? senderApp2 = null;
        try
        {
            sel1 = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true);
            var loaded1 = sel1.LoadQualification();
            sel1.RequirePrivateFiles(loaded1);
            senderApp1 = DedicatedSubscriptionNativeHost.BuildMetered(sel1, BeginStub,
                fixtureTransport: (_, _) => converseHandler,
                bedrockControlTransport: _ => awsHandler);
            await senderApp1.StartAsync();

            // 1. Initial readiness is ready with C_old == C_old.
            var r1 = await WorkerGet(readinessPath);
            using var r1Doc = JsonDocument.Parse(r1.Body);
            var r1Report = r1Doc.RootElement.GetProperty("report");
            if (r1.Status != 200 || r1Report.GetProperty("state").GetString() != "ready" ||
                r1Report.GetProperty("currentConfigurationSha256").GetString() != fixture.InitialConfigurationSha256 ||
                r1Report.GetProperty("qualifiedConfigurationSha256").GetString() != fixture.InitialConfigurationSha256)
                throw new InvalidOperationException($"Expected initial ready report. Status={r1.Status}, body={r1.Body}");

            // 2. Stage fresh STS credentials via Worker -> Sender control route.
            const string nextAccess = "ASIA_RENEWED_KEY_ID_0001";
            const string nextSecret = "RENEWED_SECRET_KEY_VALUE_0001";
            const string nextToken = "RENEWED_SESSION_TOKEN_VALUE_0001";
            var st = await WorkerPost(stagePath, new
            {
                accessKeyId = nextAccess, secretAccessKey = nextSecret,
                sessionToken = nextToken, expirationUtc = now.AddMinutes(50)
            });
            if (st.Status != 200 || st.Body.Contains(nextAccess) || st.Body.Contains(nextSecret) || st.Body.Contains(nextToken))
                throw new InvalidOperationException($"Stage via sender control failed or leaked secret. Status={st.Status}");

            // 3. Renew via Worker -> Sender control route.
            var rn = await WorkerPost(renewPath, new { expectedConfigurationSha256 = fixture.InitialConfigurationSha256 });
            using var rnDoc = JsonDocument.Parse(rn.Body);
            var nextConfigSha = rnDoc.RootElement.GetProperty("nextConfigurationSha256").GetString()!;
            if (rn.Status != 200 || !rnDoc.RootElement.GetProperty("activated").GetBoolean() ||
                string.IsNullOrEmpty(nextConfigSha) || nextConfigSha == fixture.InitialConfigurationSha256)
                throw new InvalidOperationException($"Renew via sender control failed. Status={rn.Status}, body={rn.Body}");

            // 4. Immediately post-renewal (before requalification): readiness is notReady with drift & guidance; dispatch fails closed.
            var r2 = await WorkerGet(readinessPath);
            using var r2Doc = JsonDocument.Parse(r2.Body);
            var r2Report = r2Doc.RootElement.GetProperty("report");
            if (r2.Status != 200 || r2Report.GetProperty("state").GetString() != "notReady" ||
                r2Report.GetProperty("currentConfigurationSha256").GetString() != nextConfigSha ||
                r2Report.GetProperty("qualifiedConfigurationSha256").GetString() != fixture.InitialConfigurationSha256 ||
                !r2.Body.Contains("provider-requalify-bedrock-gateway", StringComparison.Ordinal))
                throw new InvalidOperationException($"Post-renewal readiness must surface drift and requalification guidance. Body={r2.Body}");

            async Task<DedicatedMeteredHandoff.Receipt?> TryDispatchAsync(QualifiedGateway gw)
            {
                var dispBinding = new ProviderDispatchBinding(
                    workspace, admin, Guid.NewGuid(), Guid.NewGuid(), 1,
                    gw.Route.ProviderId, gw.Route.Model, ExecutionFunding.MeteredMonetary,
                    gw.EvidenceDigest, gw.EvidenceDigest, "rev-e2e", new string('B', 64));
                var scope = new ScheduledProviderScope(dispBinding.Dispatch, workspace, admin, dispBinding.Job, "task-e2e", "rev-e2e");
                var req = ExecutionRequest.ForPureInference("hello bedrock", gw.Route.Model, TimeSpan.FromSeconds(20)) with
                {
                    AuthorityExpiresAt = now.AddSeconds(25)
                };
                typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(req, scope);
                typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.DurableProviderDispatch))!.SetValue(req, dispBinding);
                var authz = new MonetaryRouteAuthorisation(
                    workspace, admin, scope.WorkId, "task-e2e", "rev-e2e", gw.Route,
                    ExecutionFunding.MeteredMonetary, gw.PriceVersion, new(0.02m, "USD"), now.AddSeconds(-1), now.AddSeconds(25));
                var limit = new MonetaryInvocationLimit(scope.Dispatch, authz, gw.EvidenceDigest);
                var permit = await DedicatedMeteredHandoff.CreatePermitAsync(gw, req, limit, now.AddSeconds(-1), now.AddSeconds(20), CancellationToken.None)
                    ?? throw new InvalidOperationException("Failed to create metered permit.");
                return await DedicatedMeteredHandoff.SendAsync(gw, req, permit, handoffToken,
                    () => GatewayInferenceProvider.CreatePinnedTransport(gw, null), CancellationToken.None);
            }

            var preRequalReceipt = await TryDispatchAsync(initialGateway);
            if (preRequalReceipt is not null || converseCalls != 0)
                throw new InvalidOperationException($"Dispatch before requalification must fail closed. Receipt={preRequalReceipt?.Status}, calls={converseCalls}.");

            // 5. Export ONLY non-secret files to the separate qualifier directory (zero SenderDirectory, bedrock-sender.json, or permit-authority.pkcs8 access).
            var qualPath = Path.Combine(fixture.SenderDirectory, "qualification.json");
            var qualConfigCopy = Path.Combine(qualAuthDir, "configuration-copy.json");
            var qualDerCopy = Path.Combine(qualAuthDir, "qualification.der");
            var qualPriorCopy = Path.Combine(qualAuthDir, "prior-qualification.json");
            var qualOutPath = Path.Combine(qualAuthDir, "requalified-qualification.json");
            WriteMode(qualAuthDir, "configuration-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));
            WriteMode(qualAuthDir, "qualification.der", qualPublicSpki);
            WriteMode(qualAuthDir, "prior-qualification.json", File.ReadAllBytes(qualPath));

            var badPrior = BedrockGatewayRequalification.Requalify(new(
                qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
                new string('0', 64), nextConfigSha, SenderRoleArn,
                StagedSessionExpiresAtUtc: now.AddMinutes(50), ValidityWindow: TimeSpan.FromMinutes(20)), clock);
            if (badPrior.Requalified)
                throw new InvalidOperationException("Requalification with wrong prior digest must fail closed.");

            var badRole = BedrockGatewayRequalification.Requalify(new(
                qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
                fixture.InitialConfigurationSha256, nextConfigSha, ReconcilerRoleArn,
                StagedSessionExpiresAtUtc: now.AddMinutes(50), ValidityWindow: TimeSpan.FromMinutes(20)), clock);
            if (badRole.Requalified)
                throw new InvalidOperationException("Requalification with mismatched ExpectedSenderRoleArn must fail closed.");

            // 6. Qualifier-account step succeeds using only non-secret inputs.
            var requal = BedrockGatewayRequalification.Requalify(new(
                qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
                fixture.InitialConfigurationSha256, nextConfigSha, SenderRoleArn,
                StagedSessionExpiresAtUtc: now.AddMinutes(50), ValidityWindow: TimeSpan.FromMinutes(20)), clock);
            if (!requal.Requalified || requal.NextConfigurationSha256 != nextConfigSha ||
                requal.NextEvidenceDigest == requal.PreviousEvidenceDigest)
                throw new InvalidOperationException($"Qualifier requalification failed. Code={requal.FailureCode}, Msg={requal.Message}");

            // Pending fence must block sender-account apply.
            var pendingPath = Path.Combine(fixture.SenderDirectory, BedrockCredentialActivation.PendingFile);
            fixture.WritePrivateFile(fixture.SenderDirectory, BedrockCredentialActivation.PendingFile, "{}");
            var pendingApply = BedrockGatewayRequalification.Apply(new(
                fixture.SenderDirectory, qualOutPath, UpdateReceiverSettings: true), clock);
            File.Delete(pendingPath);
            if (pendingApply.Applied)
                throw new InvalidOperationException("Apply with pending fence must fail closed.");

            // Sender-account apply succeeds and updates native-receiver.json atomically.
            var applied = BedrockGatewayRequalification.Apply(new(
                fixture.SenderDirectory, qualOutPath, UpdateReceiverSettings: true), clock);
            if (!applied.Applied || applied.ActiveConfigurationSha256 != nextConfigSha ||
                applied.NextEvidenceDigest != requal.NextEvidenceDigest ||
                string.IsNullOrEmpty(applied.NextReceiverSettingsSha256))
                throw new InvalidOperationException($"Sender qualification apply failed. Code={applied.FailureCode}, Msg={applied.Message}");

            // 7. Reload sender listener with requalified qualification.json (C_new).
            await senderApp1.StopAsync();
            await senderApp1.DisposeAsync();
            senderApp1 = null;
            sel1.Dispose();
            sel1 = null;

            sel2 = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true);
            var loaded2 = sel2.LoadQualification();
            sel2.RequirePrivateFiles(loaded2);
            hostConfig.ValidateAgainstGateway(loaded2);
            senderApp2 = DedicatedSubscriptionNativeHost.BuildMetered(sel2, BeginStub,
                fixtureTransport: (_, _) => converseHandler,
                bedrockControlTransport: _ => awsHandler);
            await senderApp2.StartAsync();

            var r3 = await WorkerGet(readinessPath);
            using var r3Doc = JsonDocument.Parse(r3.Body);
            var r3Report = r3Doc.RootElement.GetProperty("report");
            if (r3.Status != 200 || r3Report.GetProperty("state").GetString() != "ready" ||
                r3Report.GetProperty("currentConfigurationSha256").GetString() != nextConfigSha ||
                r3Report.GetProperty("qualifiedConfigurationSha256").GetString() != nextConfigSha ||
                r3Report.GetProperty("findings").GetArrayLength() != 0)
                throw new InvalidOperationException($"Post-requalification readiness must be ready. Status={r3.Status}, body={r3.Body}");

            var postRequalReceipt = await TryDispatchAsync(loaded2);
            if (postRequalReceipt is not { Status: ExecutionStatus.Succeeded, Usage: { InputTokens: 42, OutputTokens: 12 }, ProviderRequest: { } reqId } ||
                reqId == Guid.Empty || converseCalls != 1)
                throw new InvalidOperationException($"Post-requalification stub dispatch must succeed. Status={postRequalReceipt?.Status}, calls={converseCalls}.");
        }
        finally
        {
            if (senderApp1 is not null) { await senderApp1.StopAsync(); await senderApp1.DisposeAsync(); }
            sel1?.Dispose();
            if (senderApp2 is not null) { await senderApp2.StopAsync(); await senderApp2.DisposeAsync(); }
            sel2?.Dispose();
            await workerApp.StopAsync();
        }
    }

    internal static async Task TwoUidSenderBoundaryEnforcesControlBearerIsolationAndZeroWorkerCustodyAccess()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var qualPublicSpki = qualSigner.ExportSubjectPublicKeyInfo();

        var workerDir = Path.Combine(fixture.Root, "worker-boundary");
        Directory.CreateDirectory(workerDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var certRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", tlsKey, HashAlgorithmName.SHA256);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        certRequest.CertificateExtensions.Add(san.Build());
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true));
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.DigitalSignature |
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyCertSign, true));
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        using var leaf = certRequest.CreateSelfSigned(now.AddMinutes(-2), now.AddHours(2));
        var certPin = Convert.ToHexString(SHA256.HashData(leaf.RawData));
        var leafPem = leaf.ExportCertificatePem();
        var leafKeyPem = tlsKey.ExportPkcs8PrivateKeyPem();

        var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();

        var handoffToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("boundary-handoff-token")));
        var controlToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("boundary-control-token")));
        var workerCaPath = Path.Combine(workerDir, "ca.pem");
        var workerControlTokenPath = Path.Combine(workerDir, "control.token");
        var workerHandoffTokenPath = Path.Combine(workerDir, "handoff.token");

        void WriteMode(string dir, string name, byte[] data)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, data);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        WriteMode(workerDir, "ca.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(workerDir, "control.token", Encoding.ASCII.GetBytes(controlToken));
        WriteMode(workerDir, "handoff.token", Encoding.ASCII.GetBytes(handoffToken));

        // 1. BedrockHostConfiguration rejects mixing sender-routed mode with local custody dirs, non-localhost endpoints, and partial control vars.
        void ExpectConfigError(Dictionary<string, string?> values, string label)
        {
            try { _ = BedrockHostConfiguration.Read(k => values.GetValueOrDefault(k)); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Expected BedrockHostConfiguration failure: " + label);
        }

        var validControlEnv = new Dictionary<string, string?>
        {
            [BedrockHostConfiguration.ControlEndpointVariable] = $"https://localhost:{port}/",
            [BedrockHostConfiguration.ControlCertSha256Variable] = certPin,
            [BedrockHostConfiguration.ControlCaFileVariable] = workerCaPath,
            [BedrockHostConfiguration.ControlTokenFileVariable] = workerControlTokenPath,
            [BedrockHostConfiguration.AccountIdVariable] = ValidAccountId,
            [BedrockHostConfiguration.SenderRoleArnVariable] = SenderRoleArn,
            [BedrockHostConfiguration.ReconcilerRoleArnVariable] = ReconcilerRoleArn
        };
        ExpectConfigError(new(validControlEnv) { [BedrockHostConfiguration.SenderDirectoryVariable] = fixture.SenderDirectory }, "mixed sender dir");
        ExpectConfigError(new(validControlEnv) { [BedrockHostConfiguration.ControlEndpointVariable] = "https://example.com:8443/" }, "non-localhost endpoint");
        var missingToken = new Dictionary<string, string?>(validControlEnv);
        missingToken.Remove(BedrockHostConfiguration.ControlTokenFileVariable);
        ExpectConfigError(missingToken, "partial control env");

        var configBytes = File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json"));
        var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json)!;
        var doc = new QualifiedGateway.Document(
            6, "dedicated-metered-v1", "bedrock-fixture", SupportedModelId, "metered",
            $"https://localhost:{port}{DedicatedMeteredHandoff.Path}",
            certPin, "boundary-recipient", "outside", "bounded-charge-v1", true, true,
            new string('A', 64), null, 1, PriceVersion, "USD", 0.025m, null,
            config.Route.InputBytes, config.InputTokens, config.Route.OutputTokens, 4096,
            now, now.AddMinutes(30), now.AddHours(1),
            [new("direct", "v1", now, 10, 50, true), new("denial", "v1", now, 10, 50, true)],
            TlsRootDer: leaf.RawData, Native: config.Route,
            InstrumentPublicKey: fixture.ReconcilerPublicKeyBytes,
            ModelRevision: SupportedModelRevision, TransportPolicy: "tls13")
        {
            BedrockPricing = config.Tariff,
            DedicatedMetered = new(fixture.InitialConfigurationSha256, config.AuthorizationKeySha256, fixture.PermitAuthorityPublicKeyBytes)
        };
        var docPayload = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
        var qualEnvelope = JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", docPayload,
                qualSigner.SignData(docPayload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            QualifiedGateway.Json);
        var gateway = QualifiedGateway.Load(qualEnvelope, qualPublicSpki, clock, credentialEpoch: null);

        var wrongPortEnv = new Dictionary<string, string?>(validControlEnv)
        {
            [BedrockHostConfiguration.ControlEndpointVariable] = $"https://localhost:{port + 1}/"
        };
        var wrongPortConfig = BedrockHostConfiguration.Read(k => wrongPortEnv.GetValueOrDefault(k))!;
        var rejectedMismatch = false;
        try { wrongPortConfig.ValidateAgainstGateway(gateway); }
        catch (InvalidOperationException) { rejectedMismatch = true; }
        if (!rejectedMismatch)
            throw new InvalidOperationException("ValidateAgainstGateway must reject mismatched control endpoint port.");

        var dbRootPin = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(leafPem)));
        var settings = new DedicatedSubscriptionNativeHost.Settings(
            Version: 2, Port: port, Deployment: Guid.NewGuid(),
            QualificationKeySha256: Convert.ToHexString(SHA256.HashData(qualPublicSpki)),
            ReviewedRuntimeVersion: gateway.ReviewedRuntimeVersion!,
            ListenerCertificateSha256: certPin, MinimumVerifiedAt: now,
            DatabaseHost: "127.0.0.1", DatabasePort: 5432, Database: "confluxor_test",
            DatabaseUsername: "confluxor_sender", DatabaseRootSha256: dbRootPin, AuthorityEpoch: Guid.NewGuid())
        {
            MeteredWorkspace = Guid.NewGuid(),
            BedrockControl = new BedrockSenderControlSettings(
                fixture.StagingDirectory, ReconcilerRoleArn, fixture.ReconcilerPublicKeyPath,
                ReconcilerPublicKeySha256: fixture.ReconcilerPublicKeySha256)
        };
        WriteMode(fixture.SenderDirectory, "qualification.json", qualEnvelope);
        WriteMode(fixture.SenderDirectory, "qualification.der", qualPublicSpki);
        WriteMode(fixture.SenderDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoffToken)));
        var controlHashPath = Path.Combine(fixture.SenderDirectory, BedrockSenderControl.ControlTokenHashFile);
        WriteMode(fixture.SenderDirectory, BedrockSenderControl.ControlTokenHashFile, SHA256.HashData(Encoding.ASCII.GetBytes(controlToken)));
        WriteMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(leafKeyPem));
        WriteMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(fixture.SenderDirectory, "database-password", Encoding.ASCII.GetBytes("synthetic-db-password"));
        WriteMode(fixture.SenderDirectory, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));

        using var sel = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true);
        var loaded = sel.LoadQualification();
        sel.RequirePrivateFiles(loaded);
        await using var senderApp = DedicatedSubscriptionNativeHost.BuildMetered(
            sel, (_, _, _, _, _, _, _, _) => Task.FromResult<Task<HttpResponseMessage>?>(null),
            bedrockControlTransport: _ => new RecordingAwsHandler(now));
        await senderApp.StartAsync();
        try
        {
            // 2. handoff-token rejected (403) on /bedrock/* control route.
            var wrongTokenClient = new BedrockSenderControlClient(
                new Uri($"https://localhost:{port}/"), certPin, workerCaPath, workerHandoffTokenPath);
            var handoffRejectedOnControl = false;
            try { await wrongTokenClient.EvaluateReadinessAsync(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 403", StringComparison.Ordinal))
            { handoffRejectedOnControl = true; }
            if (!handoffRejectedOnControl)
                throw new InvalidOperationException("handoff-token must be rejected with HTTP 403 on /bedrock/* control routes.");

            // 3. control-token rejected (403) on /v1/dedicated-metered dispatch route.
            using var directClient = new HttpClient(GatewayInferenceProvider.CreatePinnedTransport(gateway, null));
            using var dispatchReq = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            dispatchReq.Headers.Authorization = new("Bearer", controlToken);
            using var dispatchRes = await directClient.SendAsync(dispatchReq);
            if (dispatchRes.StatusCode != HttpStatusCode.Forbidden)
                throw new InvalidOperationException($"control-token must be rejected with 403 on dispatch route. Got {(int)dispatchRes.StatusCode}.");

            // 4. Wrong TLS leaf certificate pin fails closed.
            var wrongPinClient = new BedrockSenderControlClient(
                new Uri($"https://localhost:{port}/"), new string('F', 64), workerCaPath, workerControlTokenPath);
            var pinRejected = false;
            try { await wrongPinClient.EvaluateReadinessAsync(); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Security.Authentication.AuthenticationException)
            { pinRejected = true; }
            if (!pinRejected)
                throw new InvalidOperationException("Sender control client must fail closed on mismatched TLS leaf pin.");

            // 5. Valid control-token succeeds even though Worker config holds zero sender directory paths.
            var validClient = new BedrockSenderControlClient(
                new Uri($"https://localhost:{port}/"), certPin, workerCaPath, workerControlTokenPath);
            var okReport = await validClient.EvaluateReadinessAsync();
            if (okReport.State != BedrockSetupState.Ready)
                throw new InvalidOperationException($"Valid control client must succeed with Ready. Got {okReport.State}.");

            // 6. Removing control-token.sha256 causes /bedrock/* to fail closed with HTTP 403.
            File.Delete(controlHashPath);
            var missingHashRejected = false;
            try { await validClient.EvaluateReadinessAsync(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 403", StringComparison.Ordinal))
            { missingHashRejected = true; }
            if (!missingHashRejected)
                throw new InvalidOperationException("Missing control-token.sha256 must fail closed with HTTP 403.");

            // 7. Direct-mode evaluator rejects non-0700 private custody directory (simulating failed direct Worker read).
            var nonPrivateDir = Path.Combine(fixture.Root, "non-private-sender");
            Directory.CreateDirectory(nonPrivateDir);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(nonPrivateDir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            WriteMode(nonPrivateDir, "bedrock-sender.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "bedrock-sender.json")));
            var directEvaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(now));
            var baseReq = fixture.CreateValidRequest(now);
            var directRep = await directEvaluator.EvaluateAsync(baseReq with
            {
                Custody = baseReq.Custody with { SenderCustodyDirectory = nonPrivateDir }
            });
            if (directRep.State != BedrockSetupState.NotReady ||
                !directRep.Findings.Any(f => f.Code == BedrockReadinessFailureCode.UnsafeCustodyPermissions))
                throw new InvalidOperationException("Direct-mode Worker must fail closed on non-private sender custody directory.");
        }
        finally
        {
            await senderApp.StopAsync();
        }
    }

    private sealed class CountingConverseStubHandler(Action onCall) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onCall();
            const string json = """{"usage":{"inputTokens":42,"outputTokens":12,"totalTokens":54},"stopReason":"end_turn","output":{"message":{"role":"assistant","content":[{"text":"ok"}]}}}""";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            response.Headers.Add("x-amzn-requestid", Guid.NewGuid().ToString("D"));
            return Task.FromResult(response);
        }
    }

    internal static async Task MaxRequestBodySizeZeroAllowsValidPreflightStageRenewAndRejectsOversizedWith413()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        using var fixture = new BedrockFixtureDirectory(now);
        var workspace = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var issuers = new TestIssuer(admin, clock);
        var identity = new ManagementIdentity(
            new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
            [issuers], "management");

        var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        BedrockReadinessEndpoint.MapRoutesForTesting(
            app, identity,
            (principal, ws) => principal == admin && ws == workspace,
            ws => ws == workspace ? fixture.CreateValidRequest(now) : null,
            renewalExecutor: (ws, req) => ws == workspace
                ? BedrockCredentialActivation.Activate(req, clock)
                : new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Unauthorized."),
            new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(now)),
            snapshotStore: null, "bedrock-fixture", _ => null,
            _ => CryptoEvidence.VerifiedClassical, clock,
            stageExecutor: (ws, req) => ws == workspace
                ? BedrockCredentialActivation.Stage(req with
                {
                    StagingDirectory = fixture.StagingDirectory,
                    SenderDirectory = fixture.SenderDirectory,
                    PermitLedgerDirectory = fixture.LedgerDirectory
                }, clock)
                : new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied, "Unauthorized."),
            renewalRequestFactory: (ws, sha) => ws == workspace
                ? new(fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory, sha, ValidAccountId, SenderRoleArn)
                : null);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            var basePath = $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock";
            async Task<int> PostRaw(string suffix, string json)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, basePath + suffix)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new("Bearer", "admin");
                using var res = await http.SendAsync(req);
                return (int)res.StatusCode;
            }

            if (await PostRaw("/preflight", JsonSerializer.Serialize(new { accountId = ValidAccountId, region = ValidRegion, modelId = SupportedModelId })) != 200)
                throw new InvalidOperationException("Valid /preflight POST must succeed under MaxRequestBodySize = 0.");
            if (await PostRaw("/stage", JsonSerializer.Serialize(new { accessKeyId = "ASIA_LIMIT_TEST_KEY_1", secretAccessKey = "SECRET_VALUE_LIMIT_TEST_1", sessionToken = "TOKEN_VALUE_LIMIT_TEST_1", expirationUtc = now.AddHours(2) })) != 200)
                throw new InvalidOperationException("Valid /stage POST must succeed under MaxRequestBodySize = 0.");
            if (await PostRaw("/renew", JsonSerializer.Serialize(new { expectedConfigurationSha256 = fixture.InitialConfigurationSha256 })) != 200)
                throw new InvalidOperationException("Valid /renew POST must succeed under MaxRequestBodySize = 0.");

            if (await PostRaw("/preflight", new string(' ', 4097)) != 413)
                throw new InvalidOperationException("Oversized /preflight POST (>4096B) must return 413.");
            if (await PostRaw("/stage", new string(' ', 8193)) != 413)
                throw new InvalidOperationException("Oversized /stage POST (>8192B) must return 413.");
            if (await PostRaw("/renew", new string(' ', 1025)) != 413)
                throw new InvalidOperationException("Oversized /renew POST (>1024B) must return 413.");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    internal static async Task SeparateQualifierRequalificationAndAtomicSenderApplyEnforceRoleAndNoPartialWrites()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var qualPublicSpki = qualSigner.ExportSubjectPublicKeyInfo();
        var qualPrivatePkcs8 = qualSigner.ExportPkcs8PrivateKey();

        var qualDir = Path.Combine(fixture.Root, "separate-qualifier");
        var workerDir = Path.Combine(fixture.Root, "separate-worker");
        Directory.CreateDirectory(qualDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(workerDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        void WriteMode(string dir, string name, byte[] data)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, data);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var certRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", tlsKey, HashAlgorithmName.SHA256);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        certRequest.CertificateExtensions.Add(san.Build());
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true));
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.DigitalSignature |
            System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyCertSign, true));
        certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        using var leaf = certRequest.CreateSelfSigned(now.AddMinutes(-2), now.AddHours(2));
        var certPin = Convert.ToHexString(SHA256.HashData(leaf.RawData));
        var leafPem = leaf.ExportCertificatePem();
        var leafKeyPem = tlsKey.ExportPkcs8PrivateKeyPem();
        var dbRootPin = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(leafPem)));

        var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();

        var configBytes = File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json"));
        var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json)!;
        var doc = new QualifiedGateway.Document(
            6, "dedicated-metered-v1", "bedrock-fixture", SupportedModelId, "metered",
            $"https://localhost:{port}{DedicatedMeteredHandoff.Path}",
            certPin, "sep-recipient", "outside", "bounded-charge-v1", true, true,
            new string('A', 64), null, 1, PriceVersion, "USD", 0.025m, null,
            config.Route.InputBytes, config.InputTokens, config.Route.OutputTokens, 4096,
            now, now.AddMinutes(30), now.AddHours(1),
            [new("direct", "v1", now, 10, 50, true), new("denial", "v1", now, 10, 50, true)],
            TlsRootDer: leaf.RawData, Native: config.Route,
            InstrumentPublicKey: fixture.ReconcilerPublicKeyBytes,
            ModelRevision: SupportedModelRevision, TransportPolicy: "tls13")
        {
            BedrockPricing = config.Tariff,
            DedicatedMetered = new(fixture.InitialConfigurationSha256, config.AuthorizationKeySha256, fixture.PermitAuthorityPublicKeyBytes)
        };
        var docPayload = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
        var priorQualBytes = JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", docPayload,
                qualSigner.SignData(docPayload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            QualifiedGateway.Json);
        var initialGateway = QualifiedGateway.Load(priorQualBytes, qualPublicSpki, clock, credentialEpoch: null);

        var handoffToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("sep-handoff-token")));
        var controlToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("sep-control-token")));
        var settings = new DedicatedSubscriptionNativeHost.Settings(
            Version: 2, Port: port, Deployment: Guid.NewGuid(),
            QualificationKeySha256: Convert.ToHexString(SHA256.HashData(qualPublicSpki)),
            ReviewedRuntimeVersion: initialGateway.ReviewedRuntimeVersion!,
            ListenerCertificateSha256: certPin, MinimumVerifiedAt: now,
            DatabaseHost: "127.0.0.1", DatabasePort: 5432, Database: "confluxor_test",
            DatabaseUsername: "confluxor_sender", DatabaseRootSha256: dbRootPin, AuthorityEpoch: Guid.NewGuid())
        {
            MeteredWorkspace = Guid.NewGuid(),
            BedrockControl = new BedrockSenderControlSettings(
                fixture.StagingDirectory, ReconcilerRoleArn, fixture.ReconcilerPublicKeyPath,
                ReconcilerPublicKeySha256: fixture.ReconcilerPublicKeySha256)
        };

        WriteMode(fixture.SenderDirectory, "qualification.json", priorQualBytes);
        WriteMode(fixture.SenderDirectory, "qualification.der", qualPublicSpki);
        WriteMode(fixture.SenderDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoffToken)));
        WriteMode(fixture.SenderDirectory, BedrockSenderControl.ControlTokenHashFile, SHA256.HashData(Encoding.ASCII.GetBytes(controlToken)));
        WriteMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(leafKeyPem));
        WriteMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(fixture.SenderDirectory, "database-password", Encoding.ASCII.GetBytes("synthetic-db-password"));
        WriteMode(fixture.SenderDirectory, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));

        // 1. Sender-routed mode with mismatched ExpectedSenderRoleArn MUST report NotReady (not Ready).
        var workerCaPath = Path.Combine(workerDir, "ca.pem");
        var workerTokenPath = Path.Combine(workerDir, "control.token");
        WriteMode(workerDir, "ca.pem", Encoding.ASCII.GetBytes(leafPem));
        WriteMode(workerDir, "control.token", Encoding.ASCII.GetBytes(controlToken));
        using (var sel = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true))
        {
            var loaded = sel.LoadQualification();
            sel.RequirePrivateFiles(loaded);
            await using var senderApp = DedicatedSubscriptionNativeHost.BuildMetered(
                sel, (_, _, _, _, _, _, _, _) => Task.FromResult<Task<HttpResponseMessage>?>(null),
                bedrockControlTransport: _ => new RecordingAwsHandler(now));
            await senderApp.StartAsync();
            try
            {
                const string wrongSenderRoleArn = "arn:aws:sts::123456789012:assumed-role/wrong-sender-role/session-1";
                var mismatchedClient = new BedrockSenderControlClient(
                    new Uri($"https://localhost:{port}/"), certPin, workerCaPath, workerTokenPath,
                    expectedAccountId: ValidAccountId, expectedSenderRoleArn: wrongSenderRoleArn);
                var rep = await mismatchedClient.EvaluateReadinessAsync();
                if (rep.State != BedrockSetupState.NotReady ||
                    !rep.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SenderRoleMissingOrDenied))
                    throw new InvalidOperationException($"Sender-routed mismatched ExpectedSenderRoleArn must return NotReady/SenderRoleMissingOrDenied. State={rep.State}.");
            }
            finally
            {
                await senderApp.StopAsync();
            }
        }

        // 2. Rotate sender credentials so configuration.json changes from C_old to C_new.
        fixture.StageRenewal(now.AddMinutes(50), "ASIA_SEP_QUAL_KEY_1", "SECRET_SEP_QUAL_1", "TOKEN_SEP_QUAL_1");
        var renewed = BedrockCredentialActivation.Activate(new(
            fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            fixture.InitialConfigurationSha256, ValidAccountId, SenderRoleArn), clock);
        if (!renewed.Activated || string.IsNullOrEmpty(renewed.NextConfigurationSha256))
            throw new InvalidOperationException("Fixture renewal failed.");

        // 3. Separate qualifier directory has zero sender secrets (no bedrock-sender.json or permit-authority.pkcs8).
        var qualConfigCopy = Path.Combine(qualDir, "config-copy.json");
        var qualDerCopy = Path.Combine(qualDir, "qualification.der");
        var qualKeyPath = Path.Combine(qualDir, "qualification-signing.pkcs8");
        var qualPriorCopy = Path.Combine(qualDir, "prior-qualification.json");
        var qualOutPath = Path.Combine(qualDir, "new-qualification.json");
        WriteMode(qualDir, "config-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));
        WriteMode(qualDir, "qualification.der", qualPublicSpki);
        WriteMode(qualDir, "qualification-signing.pkcs8", qualPrivatePkcs8);
        WriteMode(qualDir, "prior-qualification.json", priorQualBytes);

        // Changed sender role ARN refused by qualifier.
        var roleRefused = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, renewed.NextConfigurationSha256,
            "arn:aws:sts::123456789012:assumed-role/other-role/s1",
            now.AddMinutes(50), TimeSpan.FromMinutes(20)), clock);
        if (roleRefused.Requalified)
            throw new InvalidOperationException("Qualifier must refuse mismatched ExpectedSenderRoleArn.");

        // Valid qualifier requalification succeeds without accessing SenderDirectory.
        var requal = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, renewed.NextConfigurationSha256,
            SenderRoleArn, now.AddMinutes(50), TimeSpan.FromMinutes(20)), clock);
        if (!requal.Requalified)
            throw new InvalidOperationException($"Separate qualifier requalification failed: {requal.FailureCode} {requal.Message}");

        // 4. Corrupt native-receiver.json (wrong ListenerCertificateSha256) and prove Apply leaves qualification.json byte-for-byte unchanged.
        var activeQualPath = Path.Combine(fixture.SenderDirectory, "qualification.json");
        var originalQualBytes = File.ReadAllBytes(activeQualPath);
        WriteMode(fixture.SenderDirectory, "native-receiver.json",
            JsonSerializer.SerializeToUtf8Bytes(settings with { ListenerCertificateSha256 = new string('0', 64) }, QualifiedGateway.Json));

        var failedApplyNew = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, qualOutPath, UpdateReceiverSettings: true), clock);
        if (failedApplyNew.Applied || !File.ReadAllBytes(activeQualPath).AsSpan().SequenceEqual(originalQualBytes))
            throw new InvalidOperationException("Refused Apply (new file) must leave qualification.json byte-for-byte unchanged.");

        // Also verify same-path input == output leaves qualification.json byte-for-byte unchanged.
        var failedApplyInPlace = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, activeQualPath, UpdateReceiverSettings: true), clock);
        if (failedApplyInPlace.Applied || !File.ReadAllBytes(activeQualPath).AsSpan().SequenceEqual(originalQualBytes))
            throw new InvalidOperationException("Refused Apply (same path) must leave qualification.json byte-for-byte unchanged.");
    }

    internal static async Task ConsolePortalAllowsDirectNavigationToAdminBedrockSetupPage()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        using var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var certRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=127.0.0.1", tlsKey, HashAlgorithmName.SHA256);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        certRequest.CertificateExtensions.Add(san.Build());
        using var leaf = certRequest.CreateSelfSigned(now.AddMinutes(-2), now.AddHours(1));
        var certPem = leaf.ExportCertificatePem();
        var keyPem = tlsKey.ExportPkcs8PrivateKeyPem();
        using var serverCert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(certPem, keyPem);

        var root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", "confluxor-console-bedrock-" + Guid.NewGuid().ToString("N"));
        var assets = Path.Combine(root, "assets");
        Directory.CreateDirectory(assets, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var indexHtml = "<!doctype html><html><body>bedrock-console</body></html>"u8.ToArray();
            var indexPath = Path.Combine(root, "index.html");
            var assetPath = Path.Combine(assets, "app-12345678.js");
            File.WriteAllBytes(indexPath, indexHtml);
            File.WriteAllBytes(assetPath, "console.log('ok');"u8.ToArray());
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(indexPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(assetPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            var origin = $"https://127.0.0.1:{port}";
            var portal = new ConsolePortal(root, registrationPath: null, origin, configuredPublicOrigin: null);

            var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
            builder.Services.AddRouting();
            builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, port, l => l.UseHttps(serverCert)));
            await using var app = builder.Build();
            portal.Map(app);
            await app.StartAsync();
            try
            {
                using var handler = new HttpClientHandler
                {
                    UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.GetCertHashString() == serverCert.GetCertHashString()
                };
                using var client = new HttpClient(handler) { BaseAddress = new Uri(origin) };
                var ws = Guid.NewGuid();
                using var ok = await client.GetAsync($"/console/admin/{ws:D}/bedrock-setup");
                var body = await ok.Content.ReadAsByteArrayAsync();
                if (ok.StatusCode != HttpStatusCode.OK ||
                    ok.Content.Headers.ContentType?.MediaType != "text/html" ||
                    !body.AsSpan().SequenceEqual(indexHtml))
                    throw new InvalidOperationException($"GET /console/admin/{{ws}}/bedrock-setup must return 200 index.html. Status={(int)ok.StatusCode}.");

                using var missing = await client.GetAsync($"/console/admin/{ws:D}/nonexistent-page");
                if (missing.StatusCode != HttpStatusCode.NotFound)
                    throw new InvalidOperationException($"Unknown admin page must return 404. Status={(int)missing.StatusCode}.");
            }
            finally
            {
                await app.StopAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static (byte[] Envelope, byte[] PublicSpki, byte[] PrivatePkcs8, DedicatedSubscriptionNativeHost.Settings Settings, string CertPin, int Port, string LeafPem, string LeafKeyPem)
        CreateSignedMeteredReceiverArtifacts(
            BedrockFixtureDirectory fixture,
            DateTimeOffset now,
            DateTimeOffset statusExpiresAt,
            DateTimeOffset envelopeExpiresAt,
            string? configShaOverride = null,
            ECDsa? signerOverride = null)
    {
        var ownSigner = signerOverride is null ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        var qualSigner = signerOverride ?? ownSigner!;
        using var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            var qualPublicSpki = qualSigner.ExportSubjectPublicKeyInfo();
            var qualPrivatePkcs8 = qualSigner.ExportPkcs8PrivateKey();

            var certRequest = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", tlsKey, HashAlgorithmName.SHA256);
            var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            certRequest.CertificateExtensions.Add(san.Build());
            certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true));
            certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
                System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.DigitalSignature |
                System.Security.Cryptography.X509Certificates.X509KeyUsageFlags.KeyCertSign, true));
            certRequest.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
            using var leaf = certRequest.CreateSelfSigned(now.AddMinutes(-2), now.AddHours(4));
            var certPin = Convert.ToHexString(SHA256.HashData(leaf.RawData));
            var leafPem = leaf.ExportCertificatePem();
            var leafKeyPem = tlsKey.ExportPkcs8PrivateKeyPem();
            var dbRootPin = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(leafPem)));

            var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();

            var configBytes = File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json"));
            var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json)!;
            var doc = new QualifiedGateway.Document(
                6, "dedicated-metered-v1", "bedrock-fixture", SupportedModelId, "metered",
                $"https://localhost:{port}{DedicatedMeteredHandoff.Path}",
                certPin, "sts-cap-recipient", "outside", "bounded-charge-v1", true, true,
                new string('A', 64), null, 1, PriceVersion, "USD", 0.025m, null,
                config.Route.InputBytes, config.InputTokens, config.Route.OutputTokens, 4096,
                now, statusExpiresAt, envelopeExpiresAt,
                [new("direct", "v1", now, 10, 50, true), new("denial", "v1", now, 10, 50, true)],
                TlsRootDer: leaf.RawData, Native: config.Route,
                InstrumentPublicKey: fixture.ReconcilerPublicKeyBytes,
                ModelRevision: SupportedModelRevision, TransportPolicy: "tls13")
            {
                BedrockPricing = config.Tariff,
                DedicatedMetered = new(configShaOverride ?? fixture.InitialConfigurationSha256, config.AuthorizationKeySha256, fixture.PermitAuthorityPublicKeyBytes)
            };
            var docPayload = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
            var envelope = JsonSerializer.SerializeToUtf8Bytes(
                new QualifiedGateway.Envelope(1, "ES256", docPayload,
                    qualSigner.SignData(docPayload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
                QualifiedGateway.Json);
            var clock = new FakeTimeProvider(now);
            var loaded = QualifiedGateway.Load(envelope, qualPublicSpki, clock, credentialEpoch: null, retainExpiredMetadata: true);
            var settings = new DedicatedSubscriptionNativeHost.Settings(
                Version: 2, Port: port, Deployment: Guid.NewGuid(),
                QualificationKeySha256: Convert.ToHexString(SHA256.HashData(qualPublicSpki)),
                ReviewedRuntimeVersion: loaded.ReviewedRuntimeVersion!,
                ListenerCertificateSha256: certPin, MinimumVerifiedAt: now,
                DatabaseHost: "127.0.0.1", DatabasePort: 5432, Database: "confluxor_test",
                DatabaseUsername: "confluxor_sender", DatabaseRootSha256: dbRootPin, AuthorityEpoch: Guid.NewGuid())
            {
                MeteredWorkspace = Guid.NewGuid(),
                BedrockControl = new BedrockSenderControlSettings(
                    fixture.StagingDirectory, ReconcilerRoleArn, fixture.ReconcilerPublicKeyPath,
                    ReconcilerPublicKeySha256: fixture.ReconcilerPublicKeySha256)
            };
            return (envelope, qualPublicSpki, qualPrivatePkcs8, settings, certPin, port, leafPem, leafKeyPem);
        }
        finally
        {
            ownSigner?.Dispose();
        }
    }

    private static void WritePrivateBytesMode(string dir, string name, byte[] data)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static string RewriteActiveSenderCredential(
        BedrockFixtureDirectory fixture, DateTimeOffset now, DateTimeOffset? expiration, string mechanism)
    {
        var credJson = expiration is { } exp
            ? JsonSerializer.Serialize(new
            {
                accessKeyId = SentinelAccessKeyId,
                secretAccessKey = SentinelSecretKey,
                sessionToken = SentinelSessionToken,
                expiration = exp
            })
            : JsonSerializer.Serialize(new
            {
                accessKeyId = SentinelAccessKeyId,
                secretAccessKey = SentinelSecretKey,
                sessionToken = SentinelSessionToken
            });
        fixture.WritePrivateFile(fixture.SenderDirectory, "bedrock-sender.json", credJson);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credJson)));
        return BedrockCredentialActivation.WriteSenderConfigurationForTesting(
            fixture.SenderDirectory, fixture.LedgerDirectory, ValidAccountId, ValidRegion,
            SupportedModelId, SupportedModelRevision, PriceVersion, SenderRoleArn,
            digest, fixture.PermitAuthorityKeySha256, now.AddDays(1),
            localAccountingMechanism: mechanism);
    }

    internal static Task InitialQualificationApplyAndReceiverLoadEnforceStsExpiryCapAndFailClosedOnMissingExpiry()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromMinutes(30), localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var stagingQualDir = Path.Combine(fixture.Root, "initial-qual-staging");
        Directory.CreateDirectory(stagingQualDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var activeQualPath = Path.Combine(fixture.SenderDirectory, "qualification.json");

        // Prepare valid receiver artifacts & qualification exceeding STS expiry (45m > 30m).
        var overCap = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(45), envelopeExpiresAt: now.AddHours(2), signerOverride: qualSigner);
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.der", overCap.PublicSpki);
        WritePrivateBytesMode(fixture.SenderDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes("init-handoff-token")));
        WritePrivateBytesMode(fixture.SenderDirectory, BedrockSenderControl.ControlTokenHashFile, SHA256.HashData(Encoding.ASCII.GetBytes("init-control-token")));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(overCap.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(overCap.LeafKeyPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(overCap.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-password", Encoding.ASCII.GetBytes("synthetic-db-password"));
        WritePrivateBytesMode(fixture.SenderDirectory, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(overCap.Settings, QualifiedGateway.Json));

        var overCapPath = Path.Combine(stagingQualDir, "initial-over-cap.json");
        WritePrivateBytesMode(stagingQualDir, "initial-over-cap.json", overCap.Envelope);

        // 1. Fresh SenderDirectory (no prior qualification.json): Apply refuses StatusExpiresAt > stsExpiration with zero writes.
        var refusedOverCap = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, overCapPath, UpdateReceiverSettings: true), clock);
        if (refusedOverCap.Applied || refusedOverCap.FailureCode != BedrockReadinessFailureCode.SessionExpired ||
            File.Exists(activeQualPath))
            throw new InvalidOperationException($"Initial Apply exceeding STS expiry must fail closed with zero writes. Code={refusedOverCap.FailureCode}");

        // 2. Missing STS Expiration in bedrock-sender.json: Apply refuses even when qualification StatusExpiresAt is short (20m).
        var missingExpConfigSha = RewriteActiveSenderCredential(fixture, now, expiration: null, mechanism);
        var shortQualMissingSts = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(20), envelopeExpiresAt: now.AddHours(2),
            configShaOverride: missingExpConfigSha, signerOverride: qualSigner);
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(shortQualMissingSts.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(shortQualMissingSts.LeafKeyPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(shortQualMissingSts.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "native-receiver.json",
            JsonSerializer.SerializeToUtf8Bytes(shortQualMissingSts.Settings, QualifiedGateway.Json));
        var shortQualPath = Path.Combine(stagingQualDir, "initial-short.json");
        WritePrivateBytesMode(stagingQualDir, "initial-short.json", shortQualMissingSts.Envelope);

        var refusedMissingSts = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, shortQualPath, UpdateReceiverSettings: true), clock);
        if (refusedMissingSts.Applied || refusedMissingSts.FailureCode != BedrockReadinessFailureCode.SenderRoleMissingOrDenied ||
            File.Exists(activeQualPath))
            throw new InvalidOperationException($"Initial Apply with missing STS expiry must fail closed with zero writes. Code={refusedMissingSts.FailureCode}");

        // Also confirm Selection.LoadQualification() refuses missing STS expiration.
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.json", shortQualMissingSts.Envelope);
        using (var selMissingSts = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true))
        {
            ExpectThrows<InvalidDataException>(() => selMissingSts.LoadQualification(),
                "LoadQualification must fail closed when active bedrock-sender.json omits Expiration.");
        }
        File.Delete(activeQualPath);

        // 3. Restore active STS Expiration (30m) and apply a valid qualification (25m <= 30m).
        var restoredConfigSha = RewriteActiveSenderCredential(fixture, now, expiration: now.AddMinutes(30), mechanism);
        var validQual = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(25), envelopeExpiresAt: now.AddHours(2),
            configShaOverride: restoredConfigSha, signerOverride: qualSigner);
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(validQual.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(validQual.LeafKeyPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(validQual.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "native-receiver.json",
            JsonSerializer.SerializeToUtf8Bytes(validQual.Settings, QualifiedGateway.Json));
        var validQualPath = Path.Combine(stagingQualDir, "initial-valid.json");
        WritePrivateBytesMode(stagingQualDir, "initial-valid.json", validQual.Envelope);

        var appliedValid = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, validQualPath, UpdateReceiverSettings: true), clock);
        if (!appliedValid.Applied || appliedValid.StatusExpiresAtUtc != now.AddMinutes(25))
            throw new InvalidOperationException($"Valid initial Apply must succeed. Code={appliedValid.FailureCode}, Msg={appliedValid.Message}");

        using (var selValid = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true))
        {
            var loaded = selValid.LoadQualification();
            if (loaded.StatusExpiresAt != now.AddMinutes(25))
                throw new InvalidOperationException("LoadQualification must accept qualification capped at or before STS expiry.");
        }

        // 4. Direct qualification.json replacement with StatusExpiresAt > stsExpiration (45m > 30m) must fail LoadQualification()
        //    while LoadQualification(allowExpiredCatalogue: true) stays readable for metadata/readiness reporting.
        var overCapRestored = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(45), envelopeExpiresAt: now.AddHours(2),
            configShaOverride: restoredConfigSha, signerOverride: qualSigner);
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(overCapRestored.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(overCapRestored.LeafKeyPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(overCapRestored.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "native-receiver.json",
            JsonSerializer.SerializeToUtf8Bytes(overCapRestored.Settings, QualifiedGateway.Json));
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.json", overCapRestored.Envelope);
        using (var selOverCap = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true))
        {
            ExpectThrows<InvalidDataException>(() => selOverCap.LoadQualification(),
                "LoadQualification must reject qualification whose StatusExpiresAt exceeds active STS Expiration.");
            var meta = selOverCap.LoadQualification(allowExpiredCatalogue: true);
            if (meta.StatusExpiresAt != now.AddMinutes(45))
                throw new InvalidOperationException("allowExpiredCatalogue metadata load should remain available for readiness diagnostics.");
        }
        return Task.CompletedTask;
    }

    internal static Task RequalificationAndApplyEnforceStsCapWithAndWithoutStsExpiresAtFlag()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromMinutes(30), localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var qualDir = Path.Combine(fixture.Root, "requal-cap-qualifier");
        Directory.CreateDirectory(qualDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // Prior qualification has StatusExpiresAt = now + 20m, envelope ExpiresAt = now + 2h.
        var initial = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(20), envelopeExpiresAt: now.AddHours(2), signerOverride: qualSigner);
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.json", initial.Envelope);
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.der", initial.PublicSpki);
        WritePrivateBytesMode(fixture.SenderDirectory, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(initial.Settings, QualifiedGateway.Json));

        var qualDerCopy = Path.Combine(qualDir, "qualification.der");
        var qualKeyPath = Path.Combine(qualDir, "qualification-signing.pkcs8");
        var qualPriorCopy = Path.Combine(qualDir, "prior-qualification.json");
        var qualConfigCopy = Path.Combine(qualDir, "config-copy.json");
        var qualOutPath = Path.Combine(qualDir, "new-qualification.json");
        WritePrivateBytesMode(qualDir, "qualification.der", initial.PublicSpki);
        WritePrivateBytesMode(qualDir, "qualification-signing.pkcs8", initial.PrivatePkcs8);
        WritePrivateBytesMode(qualDir, "prior-qualification.json", initial.Envelope);

        // Rotate STS credentials to expire at now + 30m (produces new configuration SHA-256).
        fixture.StageRenewal(now.AddMinutes(30), "ASIA_REQUAL_CAP_KEY_1", "SECRET_REQUAL_CAP_1", "TOKEN_REQUAL_CAP_1");
        var renewed = BedrockCredentialActivation.Activate(new(
            fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            fixture.InitialConfigurationSha256, ValidAccountId, SenderRoleArn), clock);
        if (!renewed.Activated || renewed.NextConfigurationSha256 is null)
            throw new InvalidOperationException("Fixture renewal failed.");
        WritePrivateBytesMode(qualDir, "config-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));

        // 1. With --sts-expires-at (now + 25m) < ValidityWindow (now + 50m): capped at now + 25m.
        var cappedWithFlag = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, renewed.NextConfigurationSha256, SenderRoleArn,
            StagedSessionExpiresAtUtc: now.AddMinutes(25), ValidityWindow: TimeSpan.FromMinutes(50)), clock);
        if (!cappedWithFlag.Requalified || cappedWithFlag.StatusExpiresAtUtc != now.AddMinutes(25))
            throw new InvalidOperationException($"Requalify with --sts-expires-at must cap to 25m. Got {cappedWithFlag.StatusExpiresAtUtc}.");

        // 2. With --sts-expires-at (now + 50m) > active STS (now + 30m): Apply MUST refuse with zero partial writes.
        var activeQualPath = Path.Combine(fixture.SenderDirectory, "qualification.json");
        var beforeApplyBytes = File.ReadAllBytes(activeQualPath);
        var overStsWithFlag = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, renewed.NextConfigurationSha256, SenderRoleArn,
            StagedSessionExpiresAtUtc: now.AddMinutes(50), ValidityWindow: TimeSpan.FromMinutes(50)), clock);
        if (!overStsWithFlag.Requalified || overStsWithFlag.StatusExpiresAtUtc != now.AddMinutes(50))
            throw new InvalidOperationException("Qualifier-side requalify with explicit 50m STS flag should sign at 50m.");
        var refusedOverApply = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, qualOutPath, UpdateReceiverSettings: true), clock);
        if (refusedOverApply.Applied || refusedOverApply.FailureCode != BedrockReadinessFailureCode.SessionExpired ||
            !File.ReadAllBytes(activeQualPath).AsSpan().SequenceEqual(beforeApplyBytes))
            throw new InvalidOperationException($"Apply must refuse StatusExpiresAt > active STS with zero partial writes. Code={refusedOverApply.FailureCode}");

        // 3. Without --sts-expires-at (null): MUST cap at prior StatusExpiresAt (now + 20m), NOT extend to ValidityWindow (50m).
        var cappedWithoutFlag = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, renewed.NextConfigurationSha256, SenderRoleArn,
            StagedSessionExpiresAtUtc: null, ValidityWindow: TimeSpan.FromMinutes(50)), clock);
        if (!cappedWithoutFlag.Requalified || cappedWithoutFlag.StatusExpiresAtUtc != now.AddMinutes(20))
            throw new InvalidOperationException($"Requalify without --sts-expires-at must cap to prior StatusExpiresAt (20m), never extend. Got {cappedWithoutFlag.StatusExpiresAtUtc}.");

        // 4. Active STS (15m) < prior StatusExpiresAt (20m): Apply refuses requalification produced without flag (zero partial writes).
        fixture.StageRenewal(now.AddMinutes(15), "ASIA_REQUAL_CAP_KEY_2", "SECRET_REQUAL_CAP_2", "TOKEN_REQUAL_CAP_2");
        var shorterRenew = BedrockCredentialActivation.Activate(new(
            fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            renewed.NextConfigurationSha256, ValidAccountId, SenderRoleArn), clock);
        if (!shorterRenew.Activated || shorterRenew.NextConfigurationSha256 is null)
            throw new InvalidOperationException("Second fixture renewal failed.");
        WritePrivateBytesMode(qualDir, "config-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));
        var shorterRequal = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, shorterRenew.NextConfigurationSha256, SenderRoleArn,
            StagedSessionExpiresAtUtc: null, ValidityWindow: TimeSpan.FromMinutes(50)), clock);
        if (!shorterRequal.Requalified || shorterRequal.StatusExpiresAtUtc != now.AddMinutes(20))
            throw new InvalidOperationException("Expected prior StatusExpiresAt cap of 20m.");
        var refusedShorterApply = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, qualOutPath, UpdateReceiverSettings: true), clock);
        if (refusedShorterApply.Applied || refusedShorterApply.FailureCode != BedrockReadinessFailureCode.SessionExpired ||
            !File.ReadAllBytes(activeQualPath).AsSpan().SequenceEqual(beforeApplyBytes))
            throw new InvalidOperationException("Apply must refuse requalification (20m) exceeding shorter active STS (15m) with zero partial writes.");

        // 5. Active STS (25m) >= prior StatusExpiresAt (20m): Apply succeeds.
        fixture.StageRenewal(now.AddMinutes(25), "ASIA_REQUAL_CAP_KEY_3", "SECRET_REQUAL_CAP_3", "TOKEN_REQUAL_CAP_3");
        var okRenew = BedrockCredentialActivation.Activate(new(
            fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            shorterRenew.NextConfigurationSha256, ValidAccountId, SenderRoleArn), clock);
        if (!okRenew.Activated || okRenew.NextConfigurationSha256 is null)
            throw new InvalidOperationException("Third fixture renewal failed.");
        WritePrivateBytesMode(qualDir, "config-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));
        var okRequal = BedrockGatewayRequalification.Requalify(new(
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, okRenew.NextConfigurationSha256, SenderRoleArn,
            StagedSessionExpiresAtUtc: null, ValidityWindow: TimeSpan.FromMinutes(50)), clock);
        var okApply = BedrockGatewayRequalification.Apply(new(
            fixture.SenderDirectory, qualOutPath, UpdateReceiverSettings: true), clock);
        if (!okApply.Applied || okApply.StatusExpiresAtUtc != now.AddMinutes(20))
            throw new InvalidOperationException($"Expected Apply to succeed at 20m <= 25m STS. Code={okApply.FailureCode}, Msg={okApply.Message}");

        // 6. CLI argument parser rejects duplicate and malformed --sts-expires-at / --validity-seconds flags.
        string[] baseArgs = [
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, okRenew.NextConfigurationSha256, SenderRoleArn
        ];
        if (BedrockGatewayRequalification.Run([.. baseArgs, "--sts-expires-at", "not-a-timestamp"]) != 2)
            throw new InvalidOperationException("CLI must reject malformed --sts-expires-at with exit code 2.");
        if (BedrockGatewayRequalification.Run([.. baseArgs, "--sts-expires-at", now.AddMinutes(10).ToString("O"), "--sts-expires-at", now.AddMinutes(20).ToString("O")]) != 2)
            throw new InvalidOperationException("CLI must reject duplicate --sts-expires-at with exit code 2.");
        if (BedrockGatewayRequalification.Run([.. baseArgs, "--validity-seconds", "120", "--validity-seconds", "240"]) != 2)
            throw new InvalidOperationException("CLI must reject duplicate --validity-seconds with exit code 2.");
        return Task.CompletedTask;
    }

    internal static async Task MissingStsOrQualificationExpiryFailsClosedAcrossRequalifyApplyAndReadiness()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromHours(1), localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var qualDir = Path.Combine(fixture.Root, "missing-exp-qualifier");
        Directory.CreateDirectory(qualDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // 1. Expired prior StatusExpiresAt (now - 5m) + omitted --sts-expires-at MUST fail closed with SessionExpired.
        var expiredPriorClock = new FakeTimeProvider(now.AddMinutes(-20));
        var expiredPrior = CreateSignedMeteredReceiverArtifacts(
            fixture, now.AddMinutes(-20), statusExpiresAt: now.AddMinutes(-5), envelopeExpiresAt: now.AddHours(2), signerOverride: qualSigner);
        _ = expiredPriorClock;
        WritePrivateBytesMode(qualDir, "qualification.der", expiredPrior.PublicSpki);
        WritePrivateBytesMode(qualDir, "qualification-signing.pkcs8", expiredPrior.PrivatePkcs8);
        WritePrivateBytesMode(qualDir, "prior-qualification.json", expiredPrior.Envelope);

        fixture.StageRenewal(now.AddHours(1), "ASIA_MISSING_EXP_KEY_1", "SECRET_MISSING_EXP_1", "TOKEN_MISSING_EXP_1");
        var renewed = BedrockCredentialActivation.Activate(new(
            fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            fixture.InitialConfigurationSha256, ValidAccountId, SenderRoleArn), clock);
        WritePrivateBytesMode(qualDir, "config-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));

        var qualOutPath = Path.Combine(qualDir, "out.json");
        var refusedExpiredPrior = BedrockGatewayRequalification.Requalify(new(
            Path.Combine(qualDir, "config-copy.json"),
            Path.Combine(qualDir, "qualification.der"),
            Path.Combine(qualDir, "qualification-signing.pkcs8"),
            Path.Combine(qualDir, "prior-qualification.json"),
            qualOutPath,
            fixture.InitialConfigurationSha256,
            renewed.NextConfigurationSha256!,
            SenderRoleArn,
            StagedSessionExpiresAtUtc: null,
            ValidityWindow: TimeSpan.FromMinutes(20)), clock);
        if (refusedExpiredPrior.Requalified || refusedExpiredPrior.FailureCode != BedrockReadinessFailureCode.SessionExpired)
            throw new InvalidOperationException($"Expired prior StatusExpiresAt without --sts-expires-at must fail closed. Code={refusedExpiredPrior.FailureCode}");

        // 2. --sts-expires-at inside 30-second safety margin MUST fail closed with SessionExpired.
        var refusedSafetyMargin = BedrockGatewayRequalification.Requalify(new(
            Path.Combine(qualDir, "config-copy.json"),
            Path.Combine(qualDir, "qualification.der"),
            Path.Combine(qualDir, "qualification-signing.pkcs8"),
            Path.Combine(qualDir, "prior-qualification.json"),
            qualOutPath,
            fixture.InitialConfigurationSha256,
            renewed.NextConfigurationSha256!,
            SenderRoleArn,
            StagedSessionExpiresAtUtc: now.AddSeconds(10),
            ValidityWindow: TimeSpan.FromMinutes(20)), clock);
        if (refusedSafetyMargin.Requalified || refusedSafetyMargin.FailureCode != BedrockReadinessFailureCode.SessionExpired)
            throw new InvalidOperationException($"--sts-expires-at inside 30s safety margin must fail closed. Code={refusedSafetyMargin.FailureCode}");

        // 3. Readiness fails closed on missing STS Expiration (never falls back to QualificationStatusExpiresAtUtc).
        var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(now));
        RewriteActiveSenderCredential(fixture, now, expiration: null, mechanism);
        var baseReq = fixture.CreateValidRequest(now);
        var missingStsReport = await evaluator.EvaluateAsync(baseReq with
        {
            Custody = baseReq.Custody with
            {
                QualificationStatusExpiresAtUtc = now.AddHours(2),
                RequireQualificationExpiry = true
            }
        });
        if (missingStsReport.State != BedrockSetupState.NotReady ||
            missingStsReport.SessionState != BedrockSessionState.Missing ||
            missingStsReport.StsExpiresAtUtc is not null ||
            missingStsReport.EffectiveExpiresAtUtc is not null ||
            missingStsReport.ExpiresAtUtc is not null)
            throw new InvalidOperationException("Missing STS expiration must fail closed with null EffectiveExpiresAtUtc and ExpiresAtUtc.");

        // 4. Persisted readiness store also fails closed when STS expiry is missing and qualification expiry is present.
        var binding = new BedrockSnapshotBinding("cred-missing", SupportedModelId, ValidAccountId, ValidRegion);
        var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
        store.Record("bedrock-fixture", binding, missingStsReport);
        var persistedChecks = store.ReadPersistedChecks("bedrock-fixture", now);
        if (persistedChecks.Any(c => c.Check == "credential-custody" && c.ExpiresAtUtc is not null))
            throw new InvalidOperationException("Persisted readiness store must fail closed with null ExpiresAtUtc when STS expiry is missing.");

        // 5. Readiness fails closed when RequireQualificationExpiry=true and qualification expiry is missing.
        RewriteActiveSenderCredential(fixture, now, expiration: now.AddHours(1), mechanism);
        var missingQualReport = await evaluator.EvaluateAsync(baseReq with
        {
            Custody = baseReq.Custody with
            {
                QualificationStatusExpiresAtUtc = null,
                RequireQualificationExpiry = true
            }
        });
        if (missingQualReport.State != BedrockSetupState.NotReady ||
            missingQualReport.EffectiveExpiresAtUtc is not null ||
            missingQualReport.ExpiresAtUtc is not null ||
            !missingQualReport.Findings.Any(f => f.Component == "qualification"))
            throw new InvalidOperationException("Missing required qualification expiry must fail closed with finding on component 'qualification'.");

        // 6. Readiness fails closed when qualification.json exists on disk but is corrupt/unverifiable.
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.json", Encoding.UTF8.GetBytes("{corrupt"));
        var corruptQualReport = await evaluator.EvaluateAsync(baseReq);
        if (corruptQualReport.State != BedrockSetupState.NotReady ||
            corruptQualReport.EffectiveExpiresAtUtc is not null ||
            corruptQualReport.ExpiresAtUtc is not null ||
            !corruptQualReport.Findings.Any(f => f.Component == "qualification"))
            throw new InvalidOperationException("Corrupt qualification.json on disk must fail closed.");
    }

    internal static async Task ReadinessApiAndSenderControlComputeEffectiveExpiryMinOfQualificationAndSts()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromMinutes(20), localAccountingMechanism: mechanism);
        var evaluator = new BedrockSetupReadinessEvaluator(clock, _ => new RecordingAwsHandler(now));
        var baseReq = fixture.CreateValidRequest(now) with { ProactiveRenewalWindow = TimeSpan.FromMinutes(15) };
        var maxCall = TimeSpan.FromSeconds(PersonalBuildLimits.Compatibility.ExecutionSeconds);

        // Case A: stsExpiry (20m) < qualificationExpiry (60m) => NotReady + qualification finding, effective = stsExpiry (20m).
        var reqStsEarlier = baseReq with
        {
            Custody = baseReq.Custody with
            {
                QualificationStatusExpiresAtUtc = now.AddMinutes(60),
                RequireQualificationExpiry = true
            }
        };
        var repA = await evaluator.EvaluateAsync(reqStsEarlier);
        if (repA.State != BedrockSetupState.NotReady ||
            repA.CustodyVerified ||
            !repA.Findings.Any(f => f.Code == BedrockReadinessFailureCode.CustodyTrustSeparationInvalid &&
                f.Component == "qualification" &&
                f.Message.Contains("exceeds", StringComparison.OrdinalIgnoreCase)) ||
            repA.StsExpiresAtUtc != now.AddMinutes(20) ||
            repA.QualificationExpiresAtUtc != now.AddMinutes(60) ||
            repA.EffectiveExpiresAtUtc != now.AddMinutes(20) ||
            repA.ExpiresAtUtc != now.AddMinutes(20) - maxCall)
            throw new InvalidOperationException($"Case A mismatch: state={repA.State}, custody={repA.CustodyVerified}, sts={repA.StsExpiresAtUtc}, qual={repA.QualificationExpiresAtUtc}, eff={repA.EffectiveExpiresAtUtc}, usable={repA.ExpiresAtUtc}, findings={string.Join(",", repA.Findings.Select(f => $"{f.Component}:{f.Code}"))}.");

        // Persisted readiness and shared provider readiness must block dispatch consistently when qual > sts.
        var overCapBinding = new BedrockSnapshotBinding("cred-overcap", SupportedModelId, ValidAccountId, ValidRegion, MaxCallDuration: maxCall);
        var overCapStore = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? overCapBinding : null);
        overCapStore.Record("bedrock-fixture", overCapBinding, repA);
        var overCapPersisted = overCapStore.ReadPersistedChecks("bedrock-fixture", now).Single(c => c.Check == "credential-custody");
        if (overCapPersisted.Status != ProviderReadinessApi.Unavailable ||
            overCapPersisted.Reason != "custody-configuration-invalid" ||
            overCapPersisted.ExpiresAtUtc != now.AddMinutes(20) - maxCall)
            throw new InvalidOperationException($"Case A persisted custody mismatch: status={overCapPersisted.Status}, reason={overCapPersisted.Reason}, exp={overCapPersisted.ExpiresAtUtc}.");
        var overCapShared = BedrockReadinessEndpoint.EvaluateSharedReadiness(
            "bedrock-fixture", SupportedModelId, ExecutionFunding.MeteredMonetary,
            available: true, hasRoute: true, observedAtUtc: now,
            routeExpiresAtUtc: now.AddHours(2), statusExpiresAtUtc: now.AddMinutes(60),
            credentialVerified: true, credentialExpiresAtUtc: now.AddMinutes(20),
            persistedEvidence: overCapStore, now: now);
        if (overCapShared.Status != ProviderReadinessApi.Unavailable)
            throw new InvalidOperationException($"Case A shared readiness must be Unavailable when qual > sts. Got {overCapShared.Status}.");

        // Case B: qualificationExpiry (10m) < stsExpiry (60m) => effective = qualificationExpiry (10m), ExpiringSoon.
        var activeConfigSha = RewriteActiveSenderCredential(fixture, now, expiration: now.AddMinutes(60), mechanism);
        var reqQualEarlier = baseReq with
        {
            Custody = baseReq.Custody with
            {
                QualificationStatusExpiresAtUtc = now.AddMinutes(10),
                RequireQualificationExpiry = true
            }
        };
        var repB = await evaluator.EvaluateAsync(reqQualEarlier);
        if (repB.State != BedrockSetupState.ExpiringSoon ||
            repB.SessionState != BedrockSessionState.ExpiringSoon ||
            repB.EffectiveExpiresAtUtc != now.AddMinutes(10) ||
            repB.ExpiresAtUtc != now.AddMinutes(10) - maxCall ||
            repB.RemainingSessionTtl != TimeSpan.FromMinutes(10))
            throw new InvalidOperationException($"Case B mismatch: state={repB.State}, session={repB.SessionState}, eff={repB.EffectiveExpiresAtUtc}, ttl={repB.RemainingSessionTtl}.");

        // Persisted store must also cap by effective expiry (10m - 30s), not STS expiry (60m - 30s).
        var binding = new BedrockSnapshotBinding("cred-eff", SupportedModelId, ValidAccountId, ValidRegion, MaxCallDuration: maxCall);
        var store = new BedrockPersistedReadinessStore(p => p == "bedrock-fixture" ? binding : null);
        store.Record("bedrock-fixture", binding, repB);
        var persistedCustody = store.ReadPersistedChecks("bedrock-fixture", now).Single(c => c.Check == "credential-custody");
        if (persistedCustody.ExpiresAtUtc != now.AddMinutes(10) - maxCall)
            throw new InvalidOperationException($"Persisted custody expiry must equal min(qual, sts) - maxCall. Got {persistedCustody.ExpiresAtUtc}.");

        // Case C: qualificationExpiry (20s) <= maxCallDuration (30s) while STS is 60m => Expired / NotReady.
        var reqQualExpired = baseReq with
        {
            Custody = baseReq.Custody with
            {
                QualificationStatusExpiresAtUtc = now.AddSeconds(20),
                RequireQualificationExpiry = true
            }
        };
        var repC = await evaluator.EvaluateAsync(reqQualExpired);
        if (repC.State != BedrockSetupState.NotReady ||
            repC.SessionState != BedrockSessionState.Expired ||
            repC.EffectiveExpiresAtUtc != now.AddSeconds(20) ||
            !repC.Findings.Any(f => f.Code == BedrockReadinessFailureCode.SessionExpired))
            throw new InvalidOperationException($"Case C mismatch: state={repC.State}, session={repC.SessionState}, eff={repC.EffectiveExpiresAtUtc}.");

        // HTTP /providers/bedrock/readiness JSON exposes stsExpiresAtUtc, qualificationExpiresAtUtc, effectiveExpiresAtUtc.
        var workspace = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var issuers = new TestIssuer(admin, clock);
        var identity = new ManagementIdentity(
            new(issuers, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), clock),
            [issuers], "management");
        var apiBuilder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        apiBuilder.Services.AddRouting();
        apiBuilder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 0).UseUrls("http://127.0.0.1:0");
        await using var apiApp = apiBuilder.Build();
        BedrockReadinessEndpoint.MapRoutesForTesting(
            apiApp, identity,
            (principal, ws) => principal == admin && ws == workspace,
            ws => ws == workspace ? reqQualEarlier : null,
            renewalExecutor: null, evaluator, snapshotStore: null, "bedrock-fixture", _ => null,
            _ => CryptoEvidence.VerifiedClassical, clock);
        await apiApp.StartAsync();
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new(apiApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/configuration/workspaces/{workspace:D}/providers/bedrock/readiness");
            req.Headers.Authorization = new("Bearer", "admin");
            using var res = await http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement.GetProperty("report");
            if (res.StatusCode != HttpStatusCode.OK ||
                r.GetProperty("stsExpiresAtUtc").GetDateTimeOffset() != now.AddMinutes(60) ||
                r.GetProperty("qualificationExpiresAtUtc").GetDateTimeOffset() != now.AddMinutes(10) ||
                r.GetProperty("effectiveExpiresAtUtc").GetDateTimeOffset() != now.AddMinutes(10))
                throw new InvalidOperationException($"HTTP readiness effective expiry fields mismatch. Body={body}");
        }
        finally
        {
            await apiApp.StopAsync();
        }

        // Sender-routed BedrockSenderControl loopback receiver computes effective = min(qual 10m, sts 60m) = 10m.
        var senderArtifacts = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(10), envelopeExpiresAt: now.AddHours(2),
            configShaOverride: activeConfigSha);
        var workerDir = Path.Combine(fixture.Root, "eff-worker");
        Directory.CreateDirectory(workerDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var controlToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("eff-control-token")));
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.json", senderArtifacts.Envelope);
        WritePrivateBytesMode(fixture.SenderDirectory, "qualification.der", senderArtifacts.PublicSpki);
        WritePrivateBytesMode(fixture.SenderDirectory, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes("eff-handoff-token")));
        WritePrivateBytesMode(fixture.SenderDirectory, BedrockSenderControl.ControlTokenHashFile, SHA256.HashData(Encoding.ASCII.GetBytes(controlToken)));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.pem", Encoding.ASCII.GetBytes(senderArtifacts.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "listener.key", Encoding.ASCII.GetBytes(senderArtifacts.LeafKeyPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-ca.pem", Encoding.ASCII.GetBytes(senderArtifacts.LeafPem));
        WritePrivateBytesMode(fixture.SenderDirectory, "database-password", Encoding.ASCII.GetBytes("synthetic-db-password"));
        WritePrivateBytesMode(fixture.SenderDirectory, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(senderArtifacts.Settings, QualifiedGateway.Json));
        WritePrivateBytesMode(workerDir, "ca.pem", Encoding.ASCII.GetBytes(senderArtifacts.LeafPem));
        WritePrivateBytesMode(workerDir, "control.token", Encoding.ASCII.GetBytes(controlToken));

        using var sel = new DedicatedSubscriptionNativeHost.Selection(fixture.SenderDirectory, clock, metered: true);
        var loaded = sel.LoadQualification();
        sel.RequirePrivateFiles(loaded);
        await using var senderApp = DedicatedSubscriptionNativeHost.BuildMetered(
            sel, (_, _, _, _, _, _, _, _) => Task.FromResult<Task<HttpResponseMessage>?>(null),
            bedrockControlTransport: _ => new RecordingAwsHandler(now));
        await senderApp.StartAsync();
        try
        {
            var client = new BedrockSenderControlClient(
                new Uri($"https://localhost:{senderArtifacts.Port}/"), senderArtifacts.CertPin,
                Path.Combine(workerDir, "ca.pem"), Path.Combine(workerDir, "control.token"),
                expectedAccountId: ValidAccountId, expectedSenderRoleArn: SenderRoleArn);
            var controlReport = await client.EvaluateReadinessAsync();
            if (controlReport.StsExpiresAtUtc != now.AddMinutes(60) ||
                controlReport.QualificationExpiresAtUtc != now.AddMinutes(10) ||
                controlReport.EffectiveExpiresAtUtc != now.AddMinutes(10) ||
                controlReport.State != BedrockSetupState.ExpiringSoon)
                throw new InvalidOperationException($"Sender control report mismatch: state={controlReport.State}, sts={controlReport.StsExpiresAtUtc}, qual={controlReport.QualificationExpiresAtUtc}, eff={controlReport.EffectiveExpiresAtUtc}.");
        }
        finally
        {
            await senderApp.StopAsync();
        }
    }

    internal static Task RequalificationCliRunAppliesValidStsExpiresAtFlag()
    {
        var now = new DateTimeOffset(DateTimeOffset.UtcNow.AddMinutes(-1).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        const string mechanism = "exact-utf8-byte-partition-with-bounded-framing-v1";
        using var fixture = new BedrockFixtureDirectory(now, sessionTtl: TimeSpan.FromHours(1), localAccountingMechanism: mechanism);
        using var qualSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var qualDir = Path.Combine(fixture.Root, "cli-sts-flag-qualifier");
        Directory.CreateDirectory(qualDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // Prior qualification StatusExpiresAt (45m) and requested validity (50m) are both later than --sts-expires-at (20m).
        var initial = CreateSignedMeteredReceiverArtifacts(
            fixture, now, statusExpiresAt: now.AddMinutes(45), envelopeExpiresAt: now.AddHours(2), signerOverride: qualSigner);
        var qualDerCopy = Path.Combine(qualDir, "qualification.der");
        var qualKeyPath = Path.Combine(qualDir, "qualification-signing.pkcs8");
        var qualPriorCopy = Path.Combine(qualDir, "prior-qualification.json");
        var qualConfigCopy = Path.Combine(qualDir, "config-copy.json");
        var qualOutPath = Path.Combine(qualDir, "new-qualification.json");
        WritePrivateBytesMode(qualDir, "qualification.der", initial.PublicSpki);
        WritePrivateBytesMode(qualDir, "qualification-signing.pkcs8", initial.PrivatePkcs8);
        WritePrivateBytesMode(qualDir, "prior-qualification.json", initial.Envelope);

        fixture.StageRenewal(now.AddHours(1), "ASIA_CLI_STS_FLAG_KEY_1", "SECRET_CLI_STS_FLAG_1", "TOKEN_CLI_STS_FLAG_1");
        var renewed = BedrockCredentialActivation.Activate(new(
            fixture.SenderDirectory, fixture.StagingDirectory, fixture.LedgerDirectory,
            fixture.InitialConfigurationSha256, ValidAccountId, SenderRoleArn), clock);
        if (!renewed.Activated || renewed.NextConfigurationSha256 is null)
            throw new InvalidOperationException("Fixture renewal failed for CLI --sts-expires-at check.");
        WritePrivateBytesMode(qualDir, "config-copy.json", File.ReadAllBytes(Path.Combine(fixture.SenderDirectory, "configuration.json")));

        var expectedStsExpiry = now.AddMinutes(20);
        string[] cliArgs = [
            qualConfigCopy, qualDerCopy, qualKeyPath, qualPriorCopy, qualOutPath,
            fixture.InitialConfigurationSha256, renewed.NextConfigurationSha256, SenderRoleArn,
            "--validity-seconds", "3000",
            "--sts-expires-at", expectedStsExpiry.ToString("O")
        ];

        var originalOut = Console.Out;
        string cliStdout;
        int exitCode;
        using (var captured = new StringWriter())
        {
            Console.SetOut(captured);
            try
            {
                exitCode = BedrockGatewayRequalification.Run(cliArgs);
            }
            finally
            {
                Console.SetOut(originalOut);
            }
            cliStdout = captured.ToString();
        }

        if (exitCode != 0)
            throw new InvalidOperationException($"CLI Run with valid --sts-expires-at exited {exitCode}. Output={cliStdout}");
        if (!File.Exists(qualOutPath))
            throw new InvalidOperationException("CLI Run did not write the requalified output file.");

        using var cliDoc = JsonDocument.Parse(cliStdout);
        if (!cliDoc.RootElement.GetProperty("requalified").GetBoolean() ||
            cliDoc.RootElement.GetProperty("statusExpiresAtUtc").GetDateTimeOffset() != expectedStsExpiry)
            throw new InvalidOperationException($"CLI Run output mismatch. Expected statusExpiresAtUtc={expectedStsExpiry:O}, stdout={cliStdout}");

        var loaded = QualifiedGateway.Load(File.ReadAllBytes(qualOutPath), initial.PublicSpki, TimeProvider.System, credentialEpoch: null);
        if (loaded.StatusExpiresAt != expectedStsExpiry)
            throw new InvalidOperationException($"Output qualification StatusExpiresAt mismatch. Expected {expectedStsExpiry:O}, got {loaded.StatusExpiresAt:O}.");

        return Task.CompletedTask;
    }
}
