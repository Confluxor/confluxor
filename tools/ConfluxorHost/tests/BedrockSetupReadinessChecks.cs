#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Worker/Confluxor.Worker.csproj

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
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
    AssertEqual(BedrockReadinessAccessStatus.Forbidden, crossWorkspace.Status, "Cross-workspace caller must receive 403.");
    AssertTrue(crossWorkspace.Report is null, "Cross-workspace denial must not return a report.");

    var foreignUser = await endpoint.GetReadinessAsync(
        new(Guid.NewGuid(), workspaceA, new HashSet<string>(StringComparer.Ordinal) { BedrockReadinessEndpoint.ReadScope }, false), workspaceA);
    AssertEqual(BedrockReadinessAccessStatus.Forbidden, foreignUser.Status, "Foreign unverified user must receive 403.");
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

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var auth = request.Headers.TryGetValues("Authorization", out var values) ? values.FirstOrDefault() : null;
        Requests.Add(new(request.Method, request.RequestUri!, body, auth));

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

    public BedrockFixtureDirectory(DateTimeOffset now, bool writeSenderCredential = true, TimeSpan? sessionTtl = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "confluxor-bedrock-v1008-" + Guid.NewGuid().ToString("N"));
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
        WritePrivateBytes(PermitAuthorityKeyPath, permitKey.ExportSubjectPublicKeyInfo());
        WritePrivateBytes(ReconcilerPublicKeyPath, reconcilerKey.ExportSubjectPublicKeyInfo());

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

        var configJson = JsonSerializer.Serialize(new
        {
            version = 1,
            accountId = ValidAccountId,
            region = ValidRegion,
            model = SupportedModelId,
            senderRoleArn = SenderRoleArn,
            senderCredentialSha256 = credDigest,
            permitLedgerDirectory = LedgerDirectory,
            localAccounting = true
        });
        WritePrivateFile(SenderDirectory, "configuration.json", configJson);
    }

    public BedrockReadinessRequest CreateValidRequest(DateTimeOffset now)
    {
        var endpoint = $"https://bedrock-runtime.{ValidRegion}.amazonaws.com/model/{SupportedModelId}/converse";
        var localAccounting = new LocalTokenQualification(
            "private-qwen-converse-wire-utf8-bound-v1",
            SupportedModelId,
            SupportedModelRevision,
            endpoint,
            ValidDigest,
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
            ValidDigest,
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
            ReconcilerPublicKeyPath);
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
