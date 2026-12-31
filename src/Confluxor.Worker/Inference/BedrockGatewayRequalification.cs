using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

public sealed record BedrockGatewayRequalificationRequest(
    string SenderDirectory,
    string QualificationSigningKeyPath,
    string PriorQualificationPath,
    string OutputQualificationPath,
    string ExpectedPriorConfigurationSha256,
    string ExpectedNextConfigurationSha256,
    TimeSpan? ValidityWindow = null,
    bool UpdateReceiverSettings = false);

public sealed record BedrockGatewayRequalificationResult(
    bool Requalified,
    string? PreviousEvidenceDigest,
    string? NextEvidenceDigest,
    string? PreviousConfigurationSha256,
    string? NextConfigurationSha256,
    string? NextReviewedRuntimeVersion,
    string? NextReceiverSettingsSha256,
    DateTimeOffset? StatusExpiresAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    BedrockReadinessFailureCode FailureCode,
    string? Message);

/// <summary>Re-signs a v6 dedicated-metered-v1 qualification after credential renewal without changing non-credential bindings.</summary>
public static class BedrockGatewayRequalification
{
    private const int MaximumDocumentBytes = 32768;
    private const int MaximumConfigurationBytes = 16384;
    private const int MaximumKeyBytes = 4096;
    private static readonly TimeSpan MinimumValidityWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumValidityWindow = TimeSpan.FromDays(30);
    private static readonly TimeSpan DefaultValidityWindow = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions CliJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static BedrockGatewayRequalificationResult Requalify(
        BedrockGatewayRequalificationRequest request, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(clock);

        if (OperatingSystem.IsWindows())
            return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Bedrock gateway requalification requires Linux or macOS private storage.");

        return RequalifyPosix(request, clock);
    }

    [UnsupportedOSPlatform("windows")]
    private static BedrockGatewayRequalificationResult RequalifyPosix(
        BedrockGatewayRequalificationRequest request, TimeProvider clock)
    {
        if (!IsNormalizedAbsolutePath(request.SenderDirectory) ||
            !IsNormalizedAbsolutePath(request.QualificationSigningKeyPath) ||
            !IsNormalizedAbsolutePath(request.PriorQualificationPath) ||
            !IsNormalizedAbsolutePath(request.OutputQualificationPath))
            return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "All requalification paths must be normalized absolute paths.");

        if (!IsSha256Hex(request.ExpectedPriorConfigurationSha256) ||
            !IsSha256Hex(request.ExpectedNextConfigurationSha256) ||
            string.Equals(request.ExpectedPriorConfigurationSha256, request.ExpectedNextConfigurationSha256,
                StringComparison.OrdinalIgnoreCase))
            return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                "Expected prior and next configuration SHA-256 digests must be valid and distinct.");

        var validity = request.ValidityWindow ?? DefaultValidityWindow;
        if (validity < MinimumValidityWindow || validity > MaximumValidityWindow)
            return Refused(BedrockReadinessFailureCode.MissingCostBound,
                "Requalification validity window must be between 30 seconds and 30 days.");

        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(request.SenderDirectory, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(root);

            using var withdrawal = PosixPrivateStorage.OpenReceipt(root, "withdrawn");
            if (withdrawal is not null)
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Bedrock sender is withdrawn and refuses gateway requalification.");

            using var pendingFence = PosixPrivateStorage.OpenReceipt(root, BedrockCredentialActivation.PendingFile);
            if (pendingFence is not null)
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Pending Bedrock activation fence is present; finish or reconcile activation before requalification.");

            if (!PosixPrivateStorage.IsSourcePathAbsent(root, "bedrock-counter.json"))
                return Refused(BedrockReadinessFailureCode.ObsoleteCountTokensConfiguration,
                    "Obsolete bedrock-counter.json detected in sender custody directory.");

            var configBytes = DedicatedProviderSender.Read(root, "configuration.json", MaximumConfigurationBytes);
            var actualConfigSha = DedicatedProviderSender.Digest(configBytes);
            if (!string.Equals(actualConfigSha, request.ExpectedNextConfigurationSha256, StringComparison.OrdinalIgnoreCase))
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Active sender configuration.json SHA-256 does not match the expected next configuration digest.");

            var config = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configBytes, QualifiedGateway.Json);
            if (config is null ||
                config.Version != 1 ||
                !config.RequireCommittedHandoff ||
                config.Counter is not null ||
                config.Route is not { Protocol: NativeInferenceRoute.Converse, LocalInputAccounting: not null } route ||
                config.Tariff is null ||
                config.Sender is null ||
                !PersonalSenderInstallation.Allows(config, config.PersonalInstallation, request.SenderDirectory))
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Active sender configuration.json failed Bedrock contract or UID-separation validation.");

            route.Validate();

            var credBytes = DedicatedProviderSender.Read(root, "bedrock-sender.json", MaximumConfigurationBytes);
            if (!string.Equals(DedicatedProviderSender.Digest(credBytes), config.Sender.CredentialSha256, StringComparison.OrdinalIgnoreCase))
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Active bedrock-sender.json digest does not match configuration.json.");

            var cred = JsonSerializer.Deserialize<BedrockSignedTransport.Credential>(credBytes, QualifiedGateway.Json);
            if (cred is null)
                return Refused(BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                    "Active bedrock-sender.json is malformed.");

            var now = clock.GetUtcNow();
            var credFailure = BedrockCredentialActivation.ValidateStsCredential(
                cred.AccessKeyId, cred.SecretAccessKey, cred.SessionToken, cred.Expiration, now);
            if (credFailure is { } cf)
                return Refused(cf.Code, cf.Message);

            var authDer = DedicatedProviderSender.Read(root, "authorization.der", MaximumKeyBytes);
            if (!TryExportCanonicalP256Spki(authDer, out var authSpki) ||
                !string.Equals(DedicatedProviderSender.Digest(authSpki), config.AuthorizationKeySha256, StringComparison.OrdinalIgnoreCase))
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Sender authorization.der does not match AuthorizationKeySha256 in configuration.json.");

            var permitKeyBytes = DedicatedProviderSender.Read(root, "permit-authority.pkcs8", MaximumKeyBytes);
            try
            {
                using var permitSigner = ECDsa.Create();
                permitSigner.ImportPkcs8PrivateKey(permitKeyBytes, out var consumed);
                if (consumed != permitKeyBytes.Length ||
                    permitSigner.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                    !string.Equals(DedicatedProviderSender.Digest(permitSigner.ExportSubjectPublicKeyInfo()),
                        config.AuthorizationKeySha256, StringComparison.OrdinalIgnoreCase))
                    return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Sender permit-authority.pkcs8 does not match AuthorizationKeySha256 in configuration.json.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(permitKeyBytes);
            }

            var qualificationDer = DedicatedProviderSender.Read(root, "qualification.der", MaximumKeyBytes);
            if (!TryExportCanonicalP256Spki(qualificationDer, out var qualSpki))
                return Refused(BedrockReadinessFailureCode.ReconcilerCustodyInvalid,
                    "Sender qualification.der is not a valid P-256 ES256 public key.");

            if (CryptographicOperations.FixedTimeEquals(qualSpki, authSpki))
                return Refused(BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority,
                    "Qualification signing key must be distinct from the permit authority key.");

            byte[] priorBytes;
            using (var priorStream = PosixPrivateStorage.OpenDeploymentFile(request.PriorQualificationPath))
            {
                if (priorStream.Length is < 1 or > MaximumDocumentBytes)
                    return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Prior qualification file size is invalid.");
                priorBytes = new byte[(int)priorStream.Length];
                priorStream.ReadExactly(priorBytes);
                if (priorStream.ReadByte() != -1)
                    return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Prior qualification file changed while reading.");
            }

            QualifiedGateway priorGateway;
            try
            {
                priorGateway = QualifiedGateway.Load(priorBytes, qualSpki, clock, credentialEpoch: null,
                    retainExpiredMetadata: true);
            }
            catch (InvalidDataException)
            {
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Prior qualification failed signature or contract validation.");
            }

            var priorDoc = priorGateway.Evidence;
            if (priorDoc.Version != 6 ||
                !string.Equals(priorDoc.Contract, "dedicated-metered-v1", StringComparison.Ordinal) ||
                priorDoc.DedicatedMetered is not { } priorMetered ||
                !string.Equals(priorMetered.ConfigurationSha256, request.ExpectedPriorConfigurationSha256,
                    StringComparison.OrdinalIgnoreCase))
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Prior qualification does not match the expected v6 dedicated-metered-v1 configuration digest.");

            if (priorDoc.InstrumentPublicKey is { } instrumentKey &&
                TryExportCanonicalP256Spki(instrumentKey, out var instrumentSpki) &&
                CryptographicOperations.FixedTimeEquals(qualSpki, instrumentSpki))
                return Refused(BedrockReadinessFailureCode.ReconcilerKeySharesPermitAuthority,
                    "Qualification signing key must be distinct from the reconciler instrument key.");

            if (config.Route != priorDoc.Native ||
                config.Tariff != priorDoc.BedrockPricing ||
                !string.Equals(config.AuthorizationKeySha256, priorMetered.AuthorityKeySha256, StringComparison.OrdinalIgnoreCase) ||
                config.InputTokens != priorDoc.InputTokens ||
                !string.Equals(config.PriceVersion, priorDoc.PriceVersion, StringComparison.Ordinal) ||
                !string.Equals(config.TransportPolicy, priorDoc.TransportPolicy, StringComparison.Ordinal) ||
                !string.Equals(config.ModelRevision, priorDoc.ModelRevision, StringComparison.Ordinal))
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Active configuration changed non-credential bindings relative to the prior qualification.");

            if (now < priorDoc.VerifiedAt)
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Clock precedes the prior qualification timestamp.");

            var nextExpiresAt = priorDoc.ExpiresAt;
            if (nextExpiresAt <= now)
                return Refused(BedrockReadinessFailureCode.SessionExpired,
                    "Prior qualification envelope has expired; full re-assessment is required.");

            var candidateStatusExpiry = now + validity;
            var nextStatusExpiresAt = Min(
                candidateStatusExpiry,
                nextExpiresAt,
                config.Tariff.ExpiresAt,
                route.LocalInputAccounting.ExpiresAt,
                cred.Expiration!.Value);

            if (nextStatusExpiresAt < now.Add(MinimumValidityWindow))
                return Refused(BedrockReadinessFailureCode.SessionExpired,
                    "Effective requalification expiry window is within the 30-second safety margin.");

            var nextDoc = priorDoc with
            {
                VerifiedAt = now,
                StatusExpiresAt = nextStatusExpiresAt,
                ExpiresAt = nextExpiresAt,
                DedicatedMetered = priorMetered with { ConfigurationSha256 = actualConfigSha }
            };

            byte[] nextEnvelopeBytes;
            var signingParent = Path.GetDirectoryName(request.QualificationSigningKeyPath)!;
            var signingName = Path.GetFileName(request.QualificationSigningKeyPath);
            using (var keyDir = PosixPrivateStorage.OpenDirectory(signingParent, requirePrivate: false))
            {
                var signingKeyBytes = DedicatedProviderSender.Read(keyDir, signingName, MaximumKeyBytes);
                try
                {
                    using var signer = ECDsa.Create();
                    signer.ImportPkcs8PrivateKey(signingKeyBytes, out var consumed);
                    if (consumed != signingKeyBytes.Length ||
                        signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                        !CryptographicOperations.FixedTimeEquals(signer.ExportSubjectPublicKeyInfo(), qualSpki))
                        return Refused(BedrockReadinessFailureCode.ReconcilerCustodyInvalid,
                            "Qualification signing private key does not match sender qualification.der.");

                    var nextPayload = JsonSerializer.SerializeToUtf8Bytes(nextDoc, QualifiedGateway.Json);
                    var signature = signer.SignData(nextPayload, HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                    nextEnvelopeBytes = JsonSerializer.SerializeToUtf8Bytes(
                        new QualifiedGateway.Envelope(1, "ES256", nextPayload, signature), QualifiedGateway.Json);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(signingKeyBytes);
                }
            }

            QualifiedGateway nextGateway;
            try
            {
                nextGateway = QualifiedGateway.Load(nextEnvelopeBytes, qualSpki, clock, credentialEpoch: null);
            }
            catch (InvalidDataException)
            {
                return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                    "Re-signed qualification failed self-verification.");
            }

            var outputParent = Path.GetDirectoryName(request.OutputQualificationPath)!;
            var outputName = Path.GetFileName(request.OutputQualificationPath);
            if (string.Equals(outputParent, request.SenderDirectory, StringComparison.Ordinal))
            {
                PosixPrivateStorage.PublishReceipt(root, outputName, nextEnvelopeBytes);
                PosixPrivateStorage.Sync(root);
            }
            else
            {
                using var outDir = PosixPrivateStorage.OpenDirectory(outputParent, requirePrivate: false);
                PosixPrivateStorage.PublishReceipt(outDir, outputName, nextEnvelopeBytes);
                PosixPrivateStorage.Sync(outDir);
            }

            string? nextReceiverSettingsSha = null;
            if (request.UpdateReceiverSettings)
            {
                var settingsBytes = DedicatedProviderSender.Read(root, "native-receiver.json", 8192);
                var settings = JsonSerializer.Deserialize<DedicatedSubscriptionNativeHost.Settings>(
                    settingsBytes, QualifiedGateway.Json);
                if (settings is null ||
                    settings.Version != 2 ||
                    settings.MeteredWorkspace is null ||
                    !string.Equals(settings.QualificationKeySha256, DedicatedProviderSender.Digest(qualSpki),
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(settings.ListenerCertificateSha256, nextDoc.CertificateSha256,
                        StringComparison.OrdinalIgnoreCase))
                    return Refused(BedrockReadinessFailureCode.CustodyTrustSeparationInvalid,
                        "Sender native-receiver.json does not match the requalified v2 metered gateway.");

                var nextSettings = settings with
                {
                    ReviewedRuntimeVersion = nextGateway.ReviewedRuntimeVersion!,
                    MinimumVerifiedAt = nextGateway.VerifiedAt
                };
                var nextSettingsBytes = JsonSerializer.SerializeToUtf8Bytes(nextSettings, QualifiedGateway.Json);
                PosixPrivateStorage.PublishReceipt(root, "native-receiver.json", nextSettingsBytes);
                PosixPrivateStorage.Sync(root);
                nextReceiverSettingsSha = DedicatedProviderSender.Digest(nextSettingsBytes);
            }

            return new BedrockGatewayRequalificationResult(
                Requalified: true,
                PreviousEvidenceDigest: priorGateway.EvidenceDigest,
                NextEvidenceDigest: nextGateway.EvidenceDigest,
                PreviousConfigurationSha256: request.ExpectedPriorConfigurationSha256.ToUpperInvariant(),
                NextConfigurationSha256: actualConfigSha,
                NextReviewedRuntimeVersion: nextGateway.ReviewedRuntimeVersion,
                NextReceiverSettingsSha256: nextReceiverSettingsSha,
                StatusExpiresAtUtc: nextGateway.StatusExpiresAt,
                ExpiresAtUtc: nextGateway.ExpiresAt,
                FailureCode: BedrockReadinessFailureCode.None,
                Message: "Bedrock gateway qualification re-signed atomically for the renewed configuration.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or JsonException or CryptographicException or ArgumentException)
        {
            return Refused(BedrockReadinessFailureCode.UnsafeCustodyPermissions,
                "Bedrock gateway requalification was refused.");
        }
    }

    internal static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Bedrock gateway requalification requires supported POSIX storage.");
            return 2;
        }

        if (args.Length < 6)
        {
            Console.Error.WriteLine("Usage: provider-requalify-bedrock-gateway SENDER_DIR SIGNING_KEY_PKCS8 PRIOR_QUAL_JSON OUTPUT_QUAL_JSON EXPECTED_PRIOR_CONFIG_SHA256 EXPECTED_NEXT_CONFIG_SHA256 [--validity-seconds N] [--update-receiver-settings]");
            return 2;
        }

        TimeSpan? validity = null;
        bool updateReceiverSettings = false;
        for (int i = 6; i < args.Length; i++)
        {
            if (args[i] == "--update-receiver-settings")
            {
                updateReceiverSettings = true;
            }
            else if (args[i] == "--validity-seconds" && i + 1 < args.Length &&
                     int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            {
                validity = TimeSpan.FromSeconds(seconds);
                i++;
            }
            else
            {
                Console.Error.WriteLine("Unsupported requalification option.");
                return 2;
            }
        }

        var result = Requalify(new BedrockGatewayRequalificationRequest(
            SenderDirectory: args[0],
            QualificationSigningKeyPath: args[1],
            PriorQualificationPath: args[2],
            OutputQualificationPath: args[3],
            ExpectedPriorConfigurationSha256: args[4],
            ExpectedNextConfigurationSha256: args[5],
            ValidityWindow: validity,
            UpdateReceiverSettings: updateReceiverSettings), TimeProvider.System);

        Console.WriteLine(JsonSerializer.Serialize(result, CliJsonOptions));
        return result.Requalified ? 0 : 1;
    }

    internal static int RunStageCli(string senderDir, string stagingDir, string ledgerDir)
    {
        if (OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Bedrock sender staging requires supported POSIX storage.");
            return 2;
        }

        try
        {
            using var stdin = Console.OpenStandardInput();
            var buffer = new byte[8193];
            var read = stdin.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (read is <= 0 or > 8192)
            {
                Console.Error.WriteLine("Bedrock sender staging input size is invalid.");
                return 2;
            }

            using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(buffer, 0, read), new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 3
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return 2;

            var accessKeyId = root.GetProperty("accessKeyId").GetString() ?? string.Empty;
            var secretAccessKey = root.GetProperty("secretAccessKey").GetString() ?? string.Empty;
            var sessionToken = root.GetProperty("sessionToken").GetString() ?? string.Empty;
            var expirationUtc = root.GetProperty("expirationUtc").GetDateTimeOffset();

            var result = BedrockCredentialActivation.Stage(new BedrockCredentialStageRequest(
                StagingDirectory: stagingDir,
                AccessKeyId: accessKeyId,
                SecretAccessKey: secretAccessKey,
                SessionToken: sessionToken,
                ExpirationUtc: expirationUtc,
                SenderDirectory: senderDir,
                PermitLedgerDirectory: ledgerDir), TimeProvider.System);

            Console.WriteLine(BedrockReadinessEndpoint.SerializeSanitizedStageJson(
                result, accessKeyId, secretAccessKey, sessionToken));
            return result.Staged ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or JsonException or KeyNotFoundException or
            FormatException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Bedrock sender staging was refused.");
            return 1;
        }
    }

    internal static int RunActivateCli(
        string senderDir, string stagingDir, string ledgerDir,
        string expectedConfigSha, string accountId, string senderRoleArn)
    {
        if (OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Bedrock sender activation requires supported POSIX storage.");
            return 2;
        }

        var result = BedrockCredentialActivation.Activate(new BedrockCredentialRenewalRequest(
            SenderDirectory: senderDir,
            StagingDirectory: stagingDir,
            PermitLedgerDirectory: ledgerDir,
            ExpectedConfigurationSha256: expectedConfigSha,
            ExpectedAccountId: accountId,
            ExpectedSenderRoleArn: senderRoleArn), TimeProvider.System);

        Console.WriteLine(BedrockReadinessEndpoint.SerializeSanitizedRenewalJson(result));
        return result.Activated ? 0 : 1;
    }

    private static bool TryExportCanonicalP256Spki(byte[] der, out byte[] spki)
    {
        spki = [];
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(der, out var consumed);
            if (consumed != der.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                return false;
            spki = key.ExportSubjectPublicKeyInfo();
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static DateTimeOffset Min(params DateTimeOffset[] values)
    {
        var result = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] < result)
                result = values[i];
        }
        return result;
    }

    private static bool IsNormalizedAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), path, StringComparison.Ordinal);

    private static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static BedrockGatewayRequalificationResult Refused(BedrockReadinessFailureCode code, string message) =>
        new(false, null, null, null, null, null, null, null, null, code, message);
}
