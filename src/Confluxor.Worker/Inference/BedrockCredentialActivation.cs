using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

public sealed record BedrockCredentialRenewalRequest(
    string SenderDirectory,
    string StagingDirectory,
    string PermitLedgerDirectory,
    string ExpectedConfigurationSha256,
    string ExpectedAccountId,
    string ExpectedSenderRoleArn);

public sealed record BedrockCredentialRenewalResult(
    bool Activated,
    string? NextConfigurationSha256,
    DateTimeOffset? NewExpirationUtc,
    BedrockReadinessFailureCode FailureCode,
    string? Message);

/// <summary>Performs atomic, pending-fenced activation of renewed short-lived Bedrock sender credentials.</summary>
public static class BedrockCredentialActivation
{
    public const string PendingFile = "bedrock-activation-pending.json";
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

            if (JsonNode.Parse(configBytes) is not JsonObject configObj)
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Sender configuration.json must be a JSON object.");

            if (configObj["version"]?.GetValue<int>() != 1 ||
                !string.Equals(configObj["accountId"]?.GetValue<string>(), request.ExpectedAccountId, StringComparison.Ordinal) ||
                !string.Equals(configObj["senderRoleArn"]?.GetValue<string>(), request.ExpectedSenderRoleArn, StringComparison.Ordinal) ||
                !string.Equals(configObj["permitLedgerDirectory"]?.GetValue<string>(), request.PermitLedgerDirectory, StringComparison.Ordinal) ||
                configObj["localAccounting"]?.GetValue<bool>() != true ||
                !AwsSigV4Signer.IsValidRegion(configObj["region"]?.GetValue<string>()))
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Sender configuration binding does not match the renewal request.");

            var stagedBytes = DedicatedProviderSender.Read(staging, "bedrock-sender.json", MaximumDocumentBytes);
            var stagedCred = JsonSerializer.Deserialize<AwsSigningCredential>(stagedBytes, JsonOptions);
            if (stagedCred is null ||
                !AwsSigV4Signer.IsSafeCredentialValue(stagedCred.AccessKeyId, 128) ||
                !AwsSigV4Signer.IsSafeCredentialValue(stagedCred.SecretAccessKey, 256) ||
                !AwsSigV4Signer.IsSafeCredentialValue(stagedCred.SessionToken, 8192) ||
                stagedCred.Expiration is not { } expiration)
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Staged bedrock-sender.json is malformed or missing a short-lived STS session token/expiration.");

            if (expiration <= clock.GetUtcNow().Add(MinimumRenewalSafetyMargin))
                return Refused(BedrockReadinessFailureCode.SessionExpired,
                    "Staged Bedrock STS credential is expired or within the activation safety margin.");

            configObj["senderCredentialSha256"] = DedicatedProviderSender.Digest(stagedBytes);
            var nextConfigBytes = JsonSerializer.SerializeToUtf8Bytes(configObj);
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

    private static BedrockCredentialRenewalResult Refused(BedrockReadinessFailureCode code, string message) =>
        new(Activated: false, NextConfigurationSha256: null, NewExpirationUtc: null, FailureCode: code, Message: message);

    private static bool IsNormalizedAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) == path;

    private static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
