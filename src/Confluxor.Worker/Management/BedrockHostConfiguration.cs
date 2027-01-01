using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Management;

/// <summary>Host-owned AWS Bedrock setup configuration loaded from a pinned JSON file or explicit environment variables.</summary>
public sealed class BedrockHostConfiguration
{
    public const string SetupFileVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_SETUP_FILE";
    public const string SetupPinVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_SETUP_SHA256";
    public const string SenderDirectoryVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_SENDER_DIR";
    public const string StagingDirectoryVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_STAGING_DIR";
    public const string PermitLedgerDirectoryVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_PERMIT_LEDGER_DIR";
    public const string AccountIdVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_ACCOUNT_ID";
    public const string SenderRoleArnVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_SENDER_ROLE_ARN";
    public const string ReconcilerRoleArnVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_RECONCILER_ROLE_ARN";
    public const string PermitKeyFileVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_PERMIT_KEY_FILE";
    public const string ReconcilerKeyFileVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_RECONCILER_KEY_FILE";
    public const string RenewalWindowSecondsVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_RENEWAL_WINDOW_SECONDS";
    public const string ControlEndpointVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_ENDPOINT";
    public const string ControlCertSha256Variable = "CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_CERT_SHA256";
    public const string ControlCaFileVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_CA_FILE";
    public const string ControlTokenFileVariable = "CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_TOKEN_FILE";

    private const int MaximumDocumentBytes = 16384;
    private const int MinRenewalWindowSeconds = 60;
    private const int MaxRenewalWindowSeconds = 43200;

    private static readonly string[] DefaultEligibleRegions =
    [
        "us-east-1",
        "us-west-2",
        "eu-west-1",
        "eu-west-2",
        "eu-central-1",
        "ap-northeast-1"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 5
    };

    private sealed record SetupFileDocument(
        string ExpectedAccountId,
        string ExpectedSenderRoleArn,
        string ExpectedReconcilerRoleArn,
        string? SenderDirectory = null,
        string? StagingDirectory = null,
        string? PermitLedgerDirectory = null,
        string? PermitAuthorityKeyPath = null,
        string? ReconcilerPublicKeyPath = null,
        string? SenderControlEndpoint = null,
        string? SenderControlCertificateSha256 = null,
        string? SenderControlRootCaPath = null,
        string? SenderControlTokenPath = null,
        int? ProactiveRenewalWindowSeconds = null,
        string[]? EligibleRegions = null,
        BedrockEligibleModelInfo[]? EligibleModels = null);

    public bool IsSenderRouted => SenderControlEndpoint is not null;
    public string SenderDirectory { get; }
    public string StagingDirectory { get; }
    public string PermitLedgerDirectory { get; }
    public string ExpectedAccountId { get; }
    public string ExpectedSenderRoleArn { get; }
    public string ExpectedReconcilerRoleArn { get; }
    public string PermitAuthorityKeyPath { get; }
    public string ReconcilerPublicKeyPath { get; }
    public Uri? SenderControlEndpoint { get; }
    public string? SenderControlCertificateSha256 { get; }
    public string? SenderControlRootCaPath { get; }
    public string? SenderControlTokenPath { get; }
    public TimeSpan? ProactiveRenewalWindow { get; }
    public IReadOnlyList<string> EligibleRegions { get; }
    public IReadOnlyList<BedrockEligibleModelInfo> EligibleModels { get; }

    private BedrockHostConfiguration(
        string senderDirectory,
        string stagingDirectory,
        string permitLedgerDirectory,
        string expectedAccountId,
        string expectedSenderRoleArn,
        string expectedReconcilerRoleArn,
        string permitAuthorityKeyPath,
        string reconcilerPublicKeyPath,
        Uri? senderControlEndpoint,
        string? senderControlCertificateSha256,
        string? senderControlRootCaPath,
        string? senderControlTokenPath,
        TimeSpan? proactiveRenewalWindow,
        IReadOnlyList<string> eligibleRegions,
        IReadOnlyList<BedrockEligibleModelInfo> eligibleModels)
    {
        SenderDirectory = senderDirectory;
        StagingDirectory = stagingDirectory;
        PermitLedgerDirectory = permitLedgerDirectory;
        ExpectedAccountId = expectedAccountId;
        ExpectedSenderRoleArn = expectedSenderRoleArn;
        ExpectedReconcilerRoleArn = expectedReconcilerRoleArn;
        PermitAuthorityKeyPath = permitAuthorityKeyPath;
        ReconcilerPublicKeyPath = reconcilerPublicKeyPath;
        SenderControlEndpoint = senderControlEndpoint;
        SenderControlCertificateSha256 = senderControlCertificateSha256;
        SenderControlRootCaPath = senderControlRootCaPath;
        SenderControlTokenPath = senderControlTokenPath;
        ProactiveRenewalWindow = proactiveRenewalWindow;
        EligibleRegions = eligibleRegions;
        EligibleModels = eligibleModels;
    }

    public static BedrockHostConfiguration? Read(Func<string, string?> getEnvironment)
    {
        ArgumentNullException.ThrowIfNull(getEnvironment);

        var file = getEnvironment(SetupFileVariable);
        var pin = getEnvironment(SetupPinVariable);
        var hasFileMode = file is not null || pin is not null;

        var envVars = new[]
        {
            getEnvironment(SenderDirectoryVariable),
            getEnvironment(StagingDirectoryVariable),
            getEnvironment(PermitLedgerDirectoryVariable),
            getEnvironment(AccountIdVariable),
            getEnvironment(SenderRoleArnVariable),
            getEnvironment(ReconcilerRoleArnVariable),
            getEnvironment(PermitKeyFileVariable),
            getEnvironment(ReconcilerKeyFileVariable),
            getEnvironment(RenewalWindowSecondsVariable),
            getEnvironment(ControlEndpointVariable),
            getEnvironment(ControlCertSha256Variable),
            getEnvironment(ControlCaFileVariable),
            getEnvironment(ControlTokenFileVariable)
        };
        var hasEnvMode = envVars.Any(v => v is not null);

        if (hasFileMode && hasEnvMode)
            throw new InvalidOperationException("Select a single Bedrock setup configuration source (pinned file or environment variables).");

        if (!hasFileMode && !hasEnvMode)
            return null;

        if (hasFileMode)
        {
            if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(pin))
                throw new InvalidOperationException("Bedrock setup configuration file requires both file path and SHA-256 pin.");
            return LoadFromPinnedFile(file, pin);
        }

        var controlEndpointRaw = getEnvironment(ControlEndpointVariable);
        var controlCertRaw = getEnvironment(ControlCertSha256Variable);
        var controlCaRaw = getEnvironment(ControlCaFileVariable);
        var controlTokenRaw = getEnvironment(ControlTokenFileVariable);
        var hasControlMode = controlEndpointRaw is not null || controlCertRaw is not null ||
            controlCaRaw is not null || controlTokenRaw is not null;

        var accountId = RequireEnv(getEnvironment, AccountIdVariable);
        var senderRoleArn = RequireEnv(getEnvironment, SenderRoleArnVariable);
        var reconcilerRoleArn = RequireEnv(getEnvironment, ReconcilerRoleArnVariable);

        int? renewalSeconds = null;
        if (getEnvironment(RenewalWindowSecondsVariable) is { } rawSeconds)
        {
            if (!int.TryParse(rawSeconds, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSeconds))
                throw new InvalidOperationException("Bedrock proactive renewal window seconds must be a positive integer.");
            renewalSeconds = parsedSeconds;
        }

        if (hasControlMode)
        {
            return CreateValidated(
                getEnvironment(SenderDirectoryVariable),
                getEnvironment(StagingDirectoryVariable),
                getEnvironment(PermitLedgerDirectoryVariable),
                accountId,
                senderRoleArn,
                reconcilerRoleArn,
                getEnvironment(PermitKeyFileVariable),
                getEnvironment(ReconcilerKeyFileVariable),
                RequireEnv(getEnvironment, ControlEndpointVariable),
                RequireEnv(getEnvironment, ControlCertSha256Variable),
                RequireEnv(getEnvironment, ControlCaFileVariable),
                RequireEnv(getEnvironment, ControlTokenFileVariable),
                renewalSeconds, eligibleRegions: null, eligibleModels: null);
        }

        var senderDir = RequireEnv(getEnvironment, SenderDirectoryVariable);
        var stagingDir = RequireEnv(getEnvironment, StagingDirectoryVariable);
        var ledgerDir = RequireEnv(getEnvironment, PermitLedgerDirectoryVariable);
        var permitKeyPath = RequireEnv(getEnvironment, PermitKeyFileVariable);
        var reconcilerKeyPath = RequireEnv(getEnvironment, ReconcilerKeyFileVariable);

        return CreateValidated(
            senderDir, stagingDir, ledgerDir, accountId,
            senderRoleArn, reconcilerRoleArn, permitKeyPath, reconcilerKeyPath,
            senderControlEndpoint: null, senderControlCertificateSha256: null,
            senderControlRootCaPath: null, senderControlTokenPath: null,
            renewalSeconds, eligibleRegions: null, eligibleModels: null);
    }

    private static BedrockHostConfiguration LoadFromPinnedFile(string path, string pin)
    {
        if (!IsNormalizedAbsolutePath(path))
            throw new InvalidOperationException("Bedrock setup configuration file must be a normalized absolute path.");
        if (pin.Length != 64 || !pin.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Bedrock setup configuration SHA-256 pin must be exactly 64 hexadecimal characters.");

        byte[] bytes;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                using var stream = PosixPrivateStorage.OpenDeploymentFile(path);
                if (stream.Length is < 1 or > MaximumDocumentBytes)
                    throw new InvalidOperationException("Bedrock setup configuration file size is invalid.");
                bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1)
                    throw new InvalidOperationException("Bedrock setup configuration file changed while reading.");
            }
            else
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.LinkTarget is not null || info.Length is < 1 or > MaximumDocumentBytes)
                    throw new InvalidOperationException("Bedrock setup configuration file is missing, symlinked, or invalid size.");
                bytes = File.ReadAllBytes(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new InvalidOperationException("Bedrock setup configuration file could not be read securely.", error);
        }

        var actualDigest = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(actualDigest, pin, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bedrock setup configuration file digest does not match its pinned SHA-256.");

        SetupFileDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<SetupFileDocument>(bytes, JsonOptions);
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException("Bedrock setup configuration file contains invalid JSON.", error);
        }

        if (doc is null)
            throw new InvalidOperationException("Bedrock setup configuration file is empty.");

        return CreateValidated(
            doc.SenderDirectory, doc.StagingDirectory, doc.PermitLedgerDirectory, doc.ExpectedAccountId,
            doc.ExpectedSenderRoleArn, doc.ExpectedReconcilerRoleArn,
            doc.PermitAuthorityKeyPath, doc.ReconcilerPublicKeyPath,
            doc.SenderControlEndpoint, doc.SenderControlCertificateSha256,
            doc.SenderControlRootCaPath, doc.SenderControlTokenPath,
            doc.ProactiveRenewalWindowSeconds, doc.EligibleRegions, doc.EligibleModels);
    }

    private static BedrockHostConfiguration CreateValidated(
        string? senderDirectory,
        string? stagingDirectory,
        string? permitLedgerDirectory,
        string expectedAccountId,
        string expectedSenderRoleArn,
        string expectedReconcilerRoleArn,
        string? permitAuthorityKeyPath,
        string? reconcilerPublicKeyPath,
        string? senderControlEndpoint,
        string? senderControlCertificateSha256,
        string? senderControlRootCaPath,
        string? senderControlTokenPath,
        int? proactiveRenewalWindowSeconds,
        string[]? eligibleRegions,
        BedrockEligibleModelInfo[]? eligibleModels)
    {
        var hasControlAny = senderControlEndpoint is not null || senderControlCertificateSha256 is not null ||
            senderControlRootCaPath is not null || senderControlTokenPath is not null;
        var hasLocalDirsAny = senderDirectory is not null || stagingDirectory is not null || permitLedgerDirectory is not null;

        if (hasControlAny && hasLocalDirsAny)
            throw new InvalidOperationException("Sender-routed Bedrock mode must not specify local sender, staging, or permit ledger directories.");

        Uri? controlUri = null;
        string? controlCertPin = null;
        if (hasControlAny)
        {
            if (string.IsNullOrWhiteSpace(senderControlEndpoint) ||
                string.IsNullOrWhiteSpace(senderControlCertificateSha256) ||
                string.IsNullOrWhiteSpace(senderControlRootCaPath) ||
                string.IsNullOrWhiteSpace(senderControlTokenPath))
                throw new InvalidOperationException("Sender-routed Bedrock mode requires endpoint, certificate SHA-256, root CA path, and token path.");

            if (!Uri.TryCreate(senderControlEndpoint, UriKind.Absolute, out controlUri) ||
                controlUri.Scheme != Uri.UriSchemeHttps ||
                controlUri.IdnHost != "localhost" ||
                controlUri.AbsolutePath != "/" ||
                !string.IsNullOrEmpty(controlUri.Query) ||
                !string.IsNullOrEmpty(controlUri.Fragment) ||
                !string.IsNullOrEmpty(controlUri.UserInfo))
                throw new InvalidOperationException("Bedrock sender control endpoint must be https://localhost:<port>/ with no path or query.");

            if (senderControlCertificateSha256.Length != 64 || !senderControlCertificateSha256.All(char.IsAsciiHexDigit))
                throw new InvalidOperationException("Bedrock sender control certificate SHA-256 must be exactly 64 hexadecimal characters.");
            controlCertPin = senderControlCertificateSha256.ToUpperInvariant();

            if (!IsNormalizedAbsolutePath(senderControlRootCaPath) || !IsNormalizedAbsolutePath(senderControlTokenPath))
                throw new InvalidOperationException("Bedrock sender control CA and token paths must be normalized absolute paths.");

            if ((permitAuthorityKeyPath is not null && !IsNormalizedAbsolutePath(permitAuthorityKeyPath)) ||
                (reconcilerPublicKeyPath is not null && !IsNormalizedAbsolutePath(reconcilerPublicKeyPath)))
                throw new InvalidOperationException("Optional Bedrock public key paths must be normalized absolute paths.");
        }
        else
        {
            if (!IsNormalizedAbsolutePath(senderDirectory) ||
                !IsNormalizedAbsolutePath(stagingDirectory) ||
                !IsNormalizedAbsolutePath(permitLedgerDirectory) ||
                !IsNormalizedAbsolutePath(permitAuthorityKeyPath) ||
                !IsNormalizedAbsolutePath(reconcilerPublicKeyPath))
                throw new InvalidOperationException("All Bedrock host configuration paths must be normalized absolute paths.");

            if (DirectoriesOverlap(senderDirectory!, stagingDirectory!) ||
                DirectoriesOverlap(senderDirectory!, permitLedgerDirectory!) ||
                DirectoriesOverlap(stagingDirectory!, permitLedgerDirectory!))
                throw new InvalidOperationException("Bedrock sender, staging, and permit ledger directories must not overlap.");
        }

        if (!BedrockSetupReadinessEvaluator.IsValidAccountId(expectedAccountId))
            throw new InvalidOperationException("Bedrock expected AWS account ID must be exactly 12 ASCII digits.");

        var senderRole = BedrockSetupReadinessEvaluator.ExtractRoleNameForAccount(expectedSenderRoleArn, expectedAccountId);
        var reconcilerRole = BedrockSetupReadinessEvaluator.ExtractRoleNameForAccount(expectedReconcilerRoleArn, expectedAccountId);
        if (senderRole is null || reconcilerRole is null)
            throw new InvalidOperationException("Bedrock sender and reconciler role ARNs must be valid STS assumed-role ARNs in the expected AWS account.");
        if (string.Equals(expectedSenderRoleArn, expectedReconcilerRoleArn, StringComparison.Ordinal) ||
            string.Equals(senderRole, reconcilerRole, StringComparison.Ordinal))
            throw new InvalidOperationException("Bedrock sender and reconciler must use distinct IAM assumed roles.");

        TimeSpan? renewalWindow = null;
        if (proactiveRenewalWindowSeconds is { } seconds)
        {
            if (seconds is < MinRenewalWindowSeconds or > MaxRenewalWindowSeconds)
                throw new InvalidOperationException($"Bedrock proactive renewal window must be between {MinRenewalWindowSeconds} and {MaxRenewalWindowSeconds} seconds.");
            renewalWindow = TimeSpan.FromSeconds(seconds);
        }

        IReadOnlyList<string> regions;
        if (eligibleRegions is null or { Length: 0 })
        {
            regions = DefaultEligibleRegions;
        }
        else
        {
            foreach (var region in eligibleRegions)
            {
                if (!AwsSigV4Signer.IsValidRegion(region))
                    throw new InvalidOperationException("Bedrock eligible regions must be valid non-cn-* commercial AWS regions.");
            }
            regions = eligibleRegions.Distinct(StringComparer.Ordinal).ToArray();
        }

        IReadOnlyList<BedrockEligibleModelInfo> models = [];
        if (eligibleModels is { Length: > 0 })
        {
            foreach (var model in eligibleModels)
            {
                if (model is null || string.IsNullOrWhiteSpace(model.ModelId) || !AwsSigV4Signer.IsValidRegion(model.Region))
                    throw new InvalidOperationException("Bedrock eligible model entries must include a valid model ID and non-cn-* region.");
            }
            models = eligibleModels.ToArray();
        }

        return new BedrockHostConfiguration(
            senderDirectory ?? string.Empty,
            stagingDirectory ?? string.Empty,
            permitLedgerDirectory ?? string.Empty,
            expectedAccountId, expectedSenderRoleArn, expectedReconcilerRoleArn,
            permitAuthorityKeyPath ?? string.Empty,
            reconcilerPublicKeyPath ?? string.Empty,
            controlUri, controlCertPin, senderControlRootCaPath, senderControlTokenPath,
            renewalWindow, regions, models);
    }

    public BedrockSenderControlClient CreateSenderControlClient(Func<HttpMessageHandler>? transportFactoryOverride = null)
    {
        if (!IsSenderRouted ||
            SenderControlEndpoint is null ||
            SenderControlCertificateSha256 is null ||
            SenderControlRootCaPath is null ||
            SenderControlTokenPath is null)
            throw new InvalidOperationException("Bedrock host configuration is not in sender-routed mode.");

        return new BedrockSenderControlClient(
            SenderControlEndpoint, SenderControlCertificateSha256,
            SenderControlRootCaPath, SenderControlTokenPath, transportFactoryOverride,
            ExpectedAccountId, ExpectedSenderRoleArn);
    }

    public void ValidateAgainstGateway(QualifiedGateway? gateway)
    {
        if (gateway?.Evidence.Native is not { Protocol: NativeInferenceRoute.Converse })
            return;

        if (gateway.Evidence.BedrockPricing is { } pricing &&
            !string.Equals(pricing.Account, ExpectedAccountId, StringComparison.Ordinal))
            throw new InvalidOperationException("Bedrock host expected account ID does not match the qualified gateway tariff account.");

        if (IsSenderRouted)
        {
            if (SenderControlEndpoint!.IdnHost != gateway.Endpoint.IdnHost ||
                SenderControlEndpoint.Port != gateway.Endpoint.Port)
                throw new InvalidOperationException("Bedrock sender control endpoint does not match the qualified gateway host and port.");

            if (!string.Equals(SenderControlCertificateSha256, gateway.Evidence.CertificateSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Bedrock sender control certificate pin does not match the qualified gateway certificate.");
        }

        if (gateway.Evidence.DedicatedMetered is { } metered && !string.IsNullOrEmpty(PermitAuthorityKeyPath))
        {
            var permitSpki = ReadPrivatePublicKeySpki(PermitAuthorityKeyPath, "permit authority");
            var actualDigest = Convert.ToHexString(SHA256.HashData(permitSpki));
            if (!string.Equals(actualDigest, metered.AuthorityKeySha256, StringComparison.OrdinalIgnoreCase) ||
                !CryptographicOperations.FixedTimeEquals(permitSpki, metered.AuthorityPublicKey))
                throw new InvalidOperationException("Bedrock host permit authority key does not match the pinned qualified gateway authority key.");
        }

        if (gateway.Evidence.InstrumentPublicKey is { } instrumentKey && !string.IsNullOrEmpty(ReconcilerPublicKeyPath))
        {
            var reconcilerSpki = ReadPrivatePublicKeySpki(ReconcilerPublicKeyPath, "reconciler");
            var expectedDigest = Convert.ToHexString(SHA256.HashData(instrumentKey));
            var actualDigest = Convert.ToHexString(SHA256.HashData(reconcilerSpki));
            if (!string.Equals(actualDigest, expectedDigest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Bedrock host reconciler public key does not match the pinned qualified gateway instrument key.");
        }
    }

    public string? ReadActiveConfigurationSha256()
    {
        if (IsSenderRouted || OperatingSystem.IsWindows())
            return null;
        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(SenderDirectory, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(root);
            using var receipt = PosixPrivateStorage.OpenReceipt(root, "configuration.json");
            if (receipt is null)
                return null;
            var bytes = DedicatedProviderSender.Read(root, "configuration.json", MaximumDocumentBytes);
            return DedicatedProviderSender.Digest(bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    public BedrockConfiguredTarget BuildConfiguredTarget(QualifiedGateway? gateway)
    {
        var native = gateway?.Evidence.Native is { Protocol: NativeInferenceRoute.Converse } n ? n : null;
        var models = new List<BedrockEligibleModelInfo>(EligibleModels);
        if (native is not null &&
            !models.Any(m => string.Equals(m.ModelId, native.Model, StringComparison.Ordinal) &&
                             string.Equals(m.Region, native.Region, StringComparison.Ordinal)))
        {
            models.Insert(0, new BedrockEligibleModelInfo(
                native.Model,
                gateway!.Evidence.ModelRevision,
                native.Region ?? string.Empty,
                native.LocalInputAccounting?.Mechanism ?? "missing",
                native.LocalInputAccounting is not null));
        }
        return new BedrockConfiguredTarget(
            ExpectedAccountId,
            native?.Region,
            native?.Model,
            EligibleRegions,
            models);
    }

    public BedrockReadinessRequest? CreateReadinessRequest(
        QualifiedGateway? gateway,
        string? overrideAccountId = null,
        string? overrideRegion = null,
        string? overrideModelId = null)
    {
        var isPreflight = overrideAccountId is not null || overrideRegion is not null || overrideModelId is not null;
        var native = gateway?.Evidence.Native is { Protocol: NativeInferenceRoute.Converse } n ? n : null;
        if (native is null && !isPreflight)
            return null;

        var accountId = overrideAccountId ?? ExpectedAccountId;
        var region = overrideRegion ?? native?.Region ?? string.Empty;
        var modelId = overrideModelId ?? native?.Model ?? string.Empty;

        BedrockTariffInput? tariff = null;
        if (gateway?.Evidence.BedrockPricing is { } p)
        {
            tariff = new BedrockTariffInput(
                p.Account, p.Region, p.Model, p.Endpoint, p.PriceVersion,
                p.Contract, p.InputUsdPerMillion, p.OutputUsdPerMillion,
                p.OtherMaximumUsd, p.SourceSha256, p.ExpiresAt);
        }

        var model = new BedrockModelSelectionInput(
            ModelId: modelId,
            ModelRevision: gateway?.Evidence.ModelRevision,
            Region: region,
            InputBytes: native?.InputBytes ?? 4096,
            InputTokens: gateway?.InputTokens ?? 4096,
            OutputTokens: native?.OutputTokens ?? 1024,
            PriceVersion: gateway?.PriceVersion ?? string.Empty,
            MaximumUsd: gateway?.MaximumUsd ?? 0m,
            LocalInputAccounting: native?.LocalInputAccounting,
            Tariff: tariff,
            RequireInputTokenCount: native?.RequireInputTokenCount ?? false,
            MaxCallDuration: native is not null ? TimeSpan.FromSeconds(native.TimeoutSeconds) : null);

        var custody = new BedrockCustodyInput(
            SenderCustodyDirectory: SenderDirectory,
            ExpectedSenderRoleArn: ExpectedSenderRoleArn,
            ExpectedReconcilerRoleArn: ExpectedReconcilerRoleArn,
            PermitAuthorityKeyPath: PermitAuthorityKeyPath,
            ReconcilerPublicKeyPath: ReconcilerPublicKeyPath,
            LegacyCounterRoleArn: null,
            PermitLedgerDirectory: PermitLedgerDirectory,
            StagingDirectory: StagingDirectory,
            ExpectedQualifiedConfigurationSha256: gateway?.Evidence.DedicatedMetered?.ConfigurationSha256,
            ExpectedAuthorityKeySha256: gateway?.Evidence.DedicatedMetered?.AuthorityKeySha256,
            ExpectedReconcilerKeySha256: gateway?.Evidence.InstrumentPublicKey is { } instrKey
                ? Convert.ToHexString(SHA256.HashData(instrKey))
                : null,
            QualificationStatusExpiresAtUtc: gateway?.StatusExpiresAt,
            RequireQualificationExpiry: gateway?.Evidence.DedicatedMetered is not null);

        return new BedrockReadinessRequest(
            accountId,
            region,
            model,
            custody,
            ProactiveRenewalWindow,
            BedrockEnabled: true,
            ConfiguredTarget: BuildConfiguredTarget(gateway));
    }

    public BedrockCredentialRenewalRequest CreateRenewalRequest(string expectedConfigurationSha256) =>
        new(SenderDirectory, StagingDirectory, PermitLedgerDirectory,
            expectedConfigurationSha256, ExpectedAccountId, ExpectedSenderRoleArn);

    public BedrockCredentialStageRequest CreateStageRequest(
        string accessKeyId,
        string secretAccessKey,
        string sessionToken,
        DateTimeOffset expirationUtc) =>
        new(StagingDirectory, accessKeyId, secretAccessKey, sessionToken,
            expirationUtc, SenderDirectory, PermitLedgerDirectory);

    private static byte[] ReadPrivatePublicKeySpki(string path, string label)
    {
        try
        {
            byte[] bytes;
            if (!OperatingSystem.IsWindows())
            {
                var parent = Path.GetDirectoryName(path)
                    ?? throw new InvalidOperationException($"Bedrock host {label} key path has no parent directory.");
                using var parentHandle = PosixPrivateStorage.OpenDirectory(parent, requirePrivate: false);
                using var fileHandle = PosixPrivateStorage.OpenReceipt(parentHandle, Path.GetFileName(path))
                    ?? throw new InvalidOperationException($"Bedrock host {label} key file is missing.");
                PosixPrivateStorage.RequireExclusiveAcl(fileHandle);
                using var stream = new FileStream(fileHandle, FileAccess.Read);
                if (stream.Length is <= 0 or > 4096)
                    throw new InvalidOperationException($"Bedrock host {label} key file size is invalid.");
                bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1)
                    throw new InvalidOperationException($"Bedrock host {label} key file changed while reading.");
            }
            else
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.LinkTarget is not null || info.Length is <= 0 or > 4096)
                    throw new InvalidOperationException($"Bedrock host {label} key file is missing, symlinked, or invalid size.");
                bytes = File.ReadAllBytes(path);
            }

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(bytes, out var consumed);
            if (consumed != bytes.Length || ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new InvalidOperationException($"Bedrock host {label} key must be a valid P-256 ES256 SubjectPublicKeyInfo file.");
            return ecdsa.ExportSubjectPublicKeyInfo();
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new InvalidOperationException($"Bedrock host {label} key file could not be validated securely.", error);
        }
    }

    private static string RequireEnv(Func<string, string?> getEnvironment, string name)
    {
        var value = getEnvironment(name);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Incomplete Bedrock environment configuration: missing {name}.");
        return value;
    }

    private static bool IsNormalizedAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), path, StringComparison.Ordinal);

    private static bool DirectoriesOverlap(string first, string second)
    {
        if (!OperatingSystem.IsWindows())
            return PosixPrivateStorage.DirectoryTreesOverlap(first, second);
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            b.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
