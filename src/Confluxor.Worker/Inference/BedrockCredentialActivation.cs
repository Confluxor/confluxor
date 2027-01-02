using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

public sealed record BedrockCredentialRenewalRequest(
    string SenderDirectory,
    string StagingDirectory,
    string PermitLedgerDirectory,
    string ExpectedConfigurationSha256,
    string ExpectedAccountId,
    string ExpectedSenderRoleArn);

public sealed record BedrockCredentialStageRequest(
    string StagingDirectory,
    string AccessKeyId,
    string SecretAccessKey,
    string SessionToken,
    DateTimeOffset ExpirationUtc,
    string? SenderDirectory = null,
    string? PermitLedgerDirectory = null);

public sealed record BedrockCredentialStageResult(
    bool Staged,
    DateTimeOffset? StagedExpirationUtc,
    string? CurrentConfigurationSha256,
    BedrockReadinessFailureCode FailureCode,
    string? Message);

public sealed record BedrockCredentialRenewalResult(
    bool Activated,
    string? NextConfigurationSha256,
    DateTimeOffset? NewExpirationUtc,
    BedrockReadinessFailureCode FailureCode,
    string? Message);

/// <summary>Performs atomic, pending-fenced activation and staging of short-lived Bedrock sender credentials.</summary>
public static class BedrockCredentialActivation
{
    public const string PendingFile = "bedrock-activation-pending.json";
    public const int MaximumSessionTokenLength = 4096;
    private const int MaximumDocumentBytes = 16384;
    private static readonly TimeSpan MinimumRenewalSafetyMargin = TimeSpan.FromSeconds(30);

    private sealed record ActivationFence(
        string PriorConfiguration,
        string NextConfiguration,
        string? FencedConfiguration = null);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 4
    };

    public static BedrockCredentialStageResult Stage(BedrockCredentialStageRequest request, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(clock);

        if (OperatingSystem.IsWindows())
            return StageRefused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Atomic POSIX Bedrock credential staging requires Linux or macOS private storage.");

        if (!IsNormalizedAbsolutePath(request.StagingDirectory))
            return StageRefused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Staging directory must be an absolute normalized path.");

        if (request.SenderDirectory is not null && !IsNormalizedAbsolutePath(request.SenderDirectory))
            return StageRefused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Sender directory must be an absolute normalized path.");

        if (request.PermitLedgerDirectory is not null && !IsNormalizedAbsolutePath(request.PermitLedgerDirectory))
            return StageRefused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Permit ledger directory must be an absolute normalized path.");

        if ((request.SenderDirectory is not null &&
             PosixPrivateStorage.DirectoryTreesOverlap(request.StagingDirectory, request.SenderDirectory)) ||
            (request.PermitLedgerDirectory is not null &&
             PosixPrivateStorage.DirectoryTreesOverlap(request.StagingDirectory, request.PermitLedgerDirectory)) ||
            (request.SenderDirectory is not null && request.PermitLedgerDirectory is not null &&
             PosixPrivateStorage.DirectoryTreesOverlap(request.SenderDirectory, request.PermitLedgerDirectory)))
            return StageRefused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                "Sender, staging, and permit ledger directories must not overlap.");

        var validationFailure = ValidateStsCredential(
            request.AccessKeyId, request.SecretAccessKey, request.SessionToken, request.ExpirationUtc, clock.GetUtcNow());
        if (validationFailure is { } failure)
            return StageRefused(failure.Code, failure.Message);

        try
        {
            using var staging = PosixPrivateStorage.OpenDirectory(request.StagingDirectory, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(staging);

            var identities = new HashSet<string>(StringComparer.Ordinal) { PosixPrivateStorage.Identity(staging) };
            string? currentConfigurationSha256 = null;
            if (request.SenderDirectory is not null)
            {
                using var root = PosixPrivateStorage.OpenDirectory(request.SenderDirectory, requirePrivate: true);
                PosixPrivateStorage.RequireExclusiveAcl(root);
                if (!identities.Add(PosixPrivateStorage.Identity(root)))
                    return StageRefused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Sender, staging, and permit ledger directories must be distinct storage locations.");
                try
                {
                    using var configReceipt = PosixPrivateStorage.OpenReceipt(root, "configuration.json");
                    if (configReceipt is not null)
                    {
                        var configBytes = DedicatedProviderSender.Read(root, "configuration.json", MaximumDocumentBytes);
                        currentConfigurationSha256 = DedicatedProviderSender.Digest(configBytes);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    currentConfigurationSha256 = null;
                }
            }

            if (request.PermitLedgerDirectory is not null)
            {
                using var ledger = PosixPrivateStorage.OpenDirectory(request.PermitLedgerDirectory, requirePrivate: true);
                PosixPrivateStorage.RequireExclusiveAcl(ledger);
                if (!identities.Add(PosixPrivateStorage.Identity(ledger)))
                    return StageRefused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Sender, staging, and permit ledger directories must be distinct storage locations.");
            }

            if (!PosixPrivateStorage.IsSourcePathAbsent(staging, "bedrock-counter.json"))
                return StageRefused(BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration,
                    "Obsolete bedrock-counter.json detected in staging directory; superseded by #38 local token accounting.");

            var payload = new BedrockSignedTransport.Credential(
                request.AccessKeyId, request.SecretAccessKey, request.SessionToken, request.ExpirationUtc);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, QualifiedGateway.Json);
            if (bytes.Length is <= 0 or > MaximumDocumentBytes)
                return StageRefused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Staged Bedrock STS credential exceeds the maximum allowed document size.");

            PosixPrivateStorage.PublishReceipt(staging, "bedrock-sender.json", bytes);
            PosixPrivateStorage.Sync(staging);

            return new BedrockCredentialStageResult(
                Staged: true,
                StagedExpirationUtc: request.ExpirationUtc,
                CurrentConfigurationSha256: currentConfigurationSha256,
                FailureCode: BedrockReadinessFailureCode.None,
                Message: "Short-lived Bedrock STS credential staged atomically.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or JsonException or CryptographicException or ArgumentException)
        {
            return StageRefused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Bedrock sender credential staging was refused.");
        }
    }

    internal static (BedrockReadinessFailureCode Code, string Message)? ValidateStsCredential(
        string? accessKeyId, string? secretAccessKey, string? sessionToken, DateTimeOffset? expiration, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(accessKeyId))
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "Short-lived AWS STS access key ID is required.");
        if (accessKeyId.StartsWith("AKIA", StringComparison.Ordinal))
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "Static IAM access keys (AKIA*) are prohibited; provide short-lived STS credentials (ASIA*).");
        if (!accessKeyId.StartsWith("ASIA", StringComparison.Ordinal))
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "AWS access key ID must be a short-lived STS temporary key (ASIA*).");
        if (!GatewayInferenceProvider.ValidToken(accessKeyId) || !AwsSigV4Signer.IsSafeCredentialValue(accessKeyId, 128))
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "AWS STS access key ID is malformed.");
        if (string.IsNullOrEmpty(secretAccessKey) ||
            !GatewayInferenceProvider.ValidToken(secretAccessKey) ||
            !AwsSigV4Signer.IsSafeCredentialValue(secretAccessKey, 256))
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "AWS STS secret access key is missing or malformed.");
        if (string.IsNullOrEmpty(sessionToken) || sessionToken.Length > MaximumSessionTokenLength ||
            !GatewayInferenceProvider.ValidToken(sessionToken) ||
            !AwsSigV4Signer.IsSafeCredentialValue(sessionToken, MaximumSessionTokenLength))
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "AWS STS session token is missing, malformed, or exceeds the 4096-character limit.");
        if (expiration is not { } exp)
            return (BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "AWS STS credential expiration timestamp is required.");
        if (exp <= now.Add(MinimumRenewalSafetyMargin))
            return (BedrockReadinessFailureCode.SessionExpired,
                "Staged Bedrock STS credential is expired or within the activation safety margin.");
        return null;
    }

    public static BedrockCredentialRenewalResult Activate(BedrockCredentialRenewalRequest request, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(clock);

        if (OperatingSystem.IsWindows())
            return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Atomic POSIX Bedrock credential activation requires Linux or macOS private storage.");

        if (!IsNormalizedAbsolutePath(request.SenderDirectory) ||
            !IsNormalizedAbsolutePath(request.StagingDirectory) ||
            !IsNormalizedAbsolutePath(request.PermitLedgerDirectory))
            return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Sender, staging, and permit ledger directories must be absolute normalized paths.");

        if (PosixPrivateStorage.DirectoryTreesOverlap(request.SenderDirectory, request.StagingDirectory) ||
            PosixPrivateStorage.DirectoryTreesOverlap(request.SenderDirectory, request.PermitLedgerDirectory) ||
            PosixPrivateStorage.DirectoryTreesOverlap(request.StagingDirectory, request.PermitLedgerDirectory))
            return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                "Sender, staging, and permit ledger directories must not overlap.");

        if (!IsSha256Hex(request.ExpectedConfigurationSha256) ||
            !BedrockSetupReadinessEvaluator.IsValidAccountId(request.ExpectedAccountId) ||
            string.IsNullOrWhiteSpace(request.ExpectedSenderRoleArn))
            return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                "Renewal request contains an invalid configuration digest, account ID, or sender role ARN.");

        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(request.SenderDirectory, requirePrivate: true);
            using var staging = PosixPrivateStorage.OpenDirectory(request.StagingDirectory, requirePrivate: true);
            using var ledger = PosixPrivateStorage.OpenDirectory(request.PermitLedgerDirectory, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(root);
            PosixPrivateStorage.RequireExclusiveAcl(staging);
            PosixPrivateStorage.RequireExclusiveAcl(ledger);
            PosixPrivateStorage.Lock(ledger);

            if (new[]
                {
                    PosixPrivateStorage.Identity(root),
                    PosixPrivateStorage.Identity(staging),
                    PosixPrivateStorage.Identity(ledger)
                }.Distinct(StringComparer.Ordinal).Count() != 3)
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Sender, staging, and permit ledger directories must be distinct storage locations.");

            using var withdrawal = PosixPrivateStorage.OpenReceipt(root, "withdrawn");
            if (withdrawal is not null)
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Bedrock sender is withdrawn and refuses credential activation.");

            using var legacyRootCounter = PosixPrivateStorage.OpenReceipt(root, "bedrock-counter.json");
            using var legacyStagingCounter = PosixPrivateStorage.OpenReceipt(staging, "bedrock-counter.json");
            if (legacyRootCounter is not null || legacyStagingCounter is not null)
                return Refused(BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration,
                    "Obsolete bedrock-counter.json detected; superseded by #38 local token accounting.");

            var configBytes = DedicatedProviderSender.Read(root, "configuration.json", MaximumDocumentBytes);
            var currentDigest = DedicatedProviderSender.Digest(configBytes);

            var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json);
            if (config is null ||
                config.Version != 1 ||
                !config.RequireCommittedHandoff ||
                config.Counter is not null ||
                config.Route is not { Protocol: NativeInferenceRoute.Converse } route ||
                !AwsSigV4Signer.IsValidRegion(route.Region) ||
                route.LocalInputAccounting is null ||
                config.Tariff is not { } tariff ||
                !string.Equals(tariff.Account, request.ExpectedAccountId, StringComparison.Ordinal) ||
                !string.Equals(tariff.Region, route.Region, StringComparison.Ordinal) ||
                config.Sender is not { } senderBinding ||
                !string.Equals(senderBinding.AssumedRoleArn, request.ExpectedSenderRoleArn, StringComparison.Ordinal) ||
                !string.Equals(config.PermitLedgerDirectory, request.PermitLedgerDirectory, StringComparison.Ordinal) ||
                !string.Equals(config.PermitLedgerIdentity, PosixPrivateStorage.Identity(ledger), StringComparison.Ordinal))
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Sender configuration binding does not match the renewal request.");

            route.Validate();

            var stagedBytes = DedicatedProviderSender.Read(staging, "bedrock-sender.json", MaximumDocumentBytes);
            var stagedCred = JsonSerializer.Deserialize<BedrockSignedTransport.Credential>(stagedBytes, QualifiedGateway.Json);
            if (stagedCred is null)
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Staged bedrock-sender.json is malformed or missing a short-lived STS session token/expiration.");

            var stagedFailure = ValidateStsCredential(
                stagedCred.AccessKeyId, stagedCred.SecretAccessKey, stagedCred.SessionToken, stagedCred.Expiration, clock.GetUtcNow());
            if (stagedFailure is { } sf)
                return Refused(sf.Code, sf.Message);
            var expiration = stagedCred.Expiration!.Value;

            var nextConfig = config with
            {
                Sender = senderBinding with { CredentialSha256 = DedicatedProviderSender.Digest(stagedBytes) }
            };
            var nextConfigBytes = JsonSerializer.SerializeToUtf8Bytes(nextConfig, QualifiedGateway.Json);
            var nextConfigDigest = DedicatedProviderSender.Digest(nextConfigBytes);

            using var pending = PosixPrivateStorage.OpenReceipt(root, PendingFile);
            if (pending is null)
            {
                if (!string.Equals(currentDigest, request.ExpectedConfigurationSha256, StringComparison.OrdinalIgnoreCase))
                    return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Active configuration digest does not match expected prior configuration.");
            }
            else
            {
                var attemptBytes = DedicatedProviderSender.Read(root, PendingFile, 4096);
                var attempt = JsonSerializer.Deserialize<ActivationFence>(attemptBytes, JsonOptions);
                if (attempt is null ||
                    !string.Equals(attempt.PriorConfiguration, request.ExpectedConfigurationSha256, StringComparison.OrdinalIgnoreCase) ||
                    (!string.Equals(currentDigest, attempt.FencedConfiguration ?? attempt.PriorConfiguration, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(currentDigest, attempt.NextConfiguration, StringComparison.OrdinalIgnoreCase)))
                    return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Pending Bedrock activation fence conflicts with this renewal attempt.");
            }

            var fenceBytes = JsonSerializer.SerializeToUtf8Bytes(
                new ActivationFence(request.ExpectedConfigurationSha256, nextConfigDigest, currentDigest),
                JsonOptions);

            PosixPrivateStorage.Sync(staging);
            PosixPrivateStorage.PublishReceipt(root, PendingFile, fenceBytes);
            PosixPrivateStorage.Sync(root);
            PosixPrivateStorage.PublishReceipt(root, "bedrock-sender.json", stagedBytes);
            PosixPrivateStorage.PublishReceipt(root, "configuration.json", nextConfigBytes);
            PosixPrivateStorage.Sync(root);

            using var selectedRoot = PosixPrivateStorage.OpenDirectory(request.SenderDirectory, requirePrivate: true);
            using var selectedStaging = PosixPrivateStorage.OpenDirectory(request.StagingDirectory, requirePrivate: true);
            using var selectedLedger = PosixPrivateStorage.OpenDirectory(request.PermitLedgerDirectory, requirePrivate: true);
            if (PosixPrivateStorage.Identity(root) != PosixPrivateStorage.Identity(selectedRoot) ||
                PosixPrivateStorage.Identity(staging) != PosixPrivateStorage.Identity(selectedStaging) ||
                PosixPrivateStorage.Identity(ledger) != PosixPrivateStorage.Identity(selectedLedger))
                return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                    "Custody directory identity changed during atomic activation; pending fence retained.");

            PosixPrivateStorage.RemoveReceipt(root, PendingFile);
            PosixPrivateStorage.Sync(root);

            return new BedrockCredentialRenewalResult(
                Activated: true,
                NextConfigurationSha256: nextConfigDigest,
                NewExpirationUtc: expiration,
                FailureCode: BedrockReadinessFailureCode.None,
                Message: "Bedrock sender credentials activated atomically.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or JsonException or CryptographicException or ArgumentException)
        {
            return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Bedrock sender credential activation was refused.");
        }
    }

    private static BedrockCredentialStageResult StageRefused(BedrockReadinessFailureCode code, string message) =>
        new(Staged: false, StagedExpirationUtc: null, CurrentConfigurationSha256: null, FailureCode: code, Message: message);

    private static BedrockCredentialRenewalResult Refused(BedrockReadinessFailureCode code, string message) =>
        new(Activated: false, NextConfigurationSha256: null, NewExpirationUtc: null, FailureCode: code, Message: message);

    private static bool IsNormalizedAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) == path;

    private static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    /// <summary>Writes a real DedicatedProviderSender.Configuration fixture for external offline tests.</summary>
    public static string WriteSenderConfigurationForTesting(
        string senderDirectory,
        string permitLedgerDirectory,
        string accountId,
        string region,
        string modelId,
        string modelRevision,
        string priceVersion,
        string senderRoleArn,
        string senderCredentialSha256,
        string authorizationKeySha256,
        DateTimeOffset expiresAtUtc,
        bool requireCommittedHandoff = true,
        string? localAccountingMechanism = null)
    {
        var endpoint = $"https://bedrock-runtime.{region}.amazonaws.com/model/{modelId}/converse";
        var route = new NativeInferenceRoute(
            "bedrock-fixture",
            NativeInferenceRoute.Converse,
            modelId,
            "scoped-aws",
            4096,
            1024,
            TimeoutSeconds: PersonalBuildLimits.Compatibility.ExecutionSeconds,
            Region: region,
            Funding: "metered")
        {
            LocalInputAccounting = new LocalTokenQualification(
                localAccountingMechanism ?? LocalTokenAccounting.PrivateQwenWireBound,
                modelId,
                modelRevision,
                endpoint,
                authorizationKeySha256,
                expiresAtUtc,
                FramingTokens: 64),
            RequireInputTokenCount = false
        };
        var tariff = new ProviderPreventiveLimits.BedrockTariff(
            accountId,
            region,
            modelId,
            endpoint,
            priceVersion,
            "standard-in-region-text-only-all-in-usd-v1",
            0.50m,
            1.50m,
            0.01m,
            authorizationKeySha256,
            expiresAtUtc);
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("POSIX private storage is required.");
        string ledgerIdentity;
        using (var ledgerHandle = PosixPrivateStorage.OpenDirectory(permitLedgerDirectory, requirePrivate: true))
            ledgerIdentity = PosixPrivateStorage.Identity(ledgerHandle);
        var senderUid = PosixPrivateStorage.User;
        var workerUid = senderUid == uint.MaxValue ? 1u : senderUid + 1;
        var config = new DedicatedProviderSender.Configuration(
            Version: 1,
            SenderUid: senderUid,
            WorkerUid: workerUid,
            Route: route,
            AuthorizationKeySha256: authorizationKeySha256,
            InputTokens: 4096,
            ModelRevision: modelRevision,
            PriceVersion: priceVersion,
            EffectiveInput: null,
            Tariff: tariff,
            Sender: new DedicatedProviderSender.AwsIdentityBinding(senderRoleArn, senderCredentialSha256),
            PermitLedgerDirectory: permitLedgerDirectory,
            PermitLedgerIdentity: ledgerIdentity,
            RequireCommittedHandoff: requireCommittedHandoff);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, QualifiedGateway.Json);
        using var root = PosixPrivateStorage.OpenDirectory(senderDirectory, requirePrivate: true);
        PosixPrivateStorage.PublishReceipt(root, "configuration.json", bytes);
        return DedicatedProviderSender.Digest(bytes);
    }

    /// <summary>Verifies active configuration.json and bedrock-sender.json against DedicatedProviderSender's real strict parsers.</summary>
    public static bool VerifySenderConfigurationForTesting(string senderDirectory)
    {
        if (OperatingSystem.IsWindows())
            return false;
        using var root = PosixPrivateStorage.OpenDirectory(senderDirectory, requirePrivate: true);
        var configBytes = DedicatedProviderSender.Read(root, "configuration.json", MaximumDocumentBytes);
        var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json);
        if (config is null || config.Version != 1 || !config.RequireCommittedHandoff || config.Counter is not null || config.Sender is null)
            return false;
        config.Route.Validate();
        var credBytes = DedicatedProviderSender.Read(root, "bedrock-sender.json", MaximumDocumentBytes);
        if (!string.Equals(DedicatedProviderSender.Digest(credBytes), config.Sender.CredentialSha256, StringComparison.Ordinal))
            return false;
        var cred = JsonSerializer.Deserialize<BedrockSignedTransport.Credential>(credBytes, QualifiedGateway.Json);
        return cred is not null && cred.Expiration is not null;
    }
}
