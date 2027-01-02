using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Inference;

public sealed record BedrockSenderControlSettings(
    string StagingDirectory,
    string ExpectedReconcilerRoleArn,
    string ReconcilerPublicKeyPath,
    int? ProactiveRenewalWindowSeconds = null,
    string? ReconcilerPublicKeySha256 = null);

/// <summary>Authenticated loopback control routes executing Bedrock setup operations strictly under SenderUid.</summary>
public static class BedrockSenderControl
{
    public const string ControlTokenHashFile = "control-token.sha256";
    public const string ReadinessPath = "/v1/dedicated-metered/bedrock/readiness";
    public const string PreflightPath = "/v1/dedicated-metered/bedrock/preflight";
    public const string StagePath = "/v1/dedicated-metered/bedrock/stage";
    public const string RenewPath = "/v1/dedicated-metered/bedrock/renew";

    internal const int MaxReadinessBodyBytes = 4096;
    internal const int MaxPreflightBodyBytes = 4096;
    internal const int MaxStageBodyBytes = 8192;
    internal const int MaxRenewBodyBytes = 1024;
    internal const int MaxReadinessResponseBytes = 131072;
    internal const int MaxMutationResponseBytes = 16384;

    internal sealed record ControlReadinessRequest(
        string? ExpectedAccountId = null,
        string? ExpectedRegion = null,
        string? ExpectedModelId = null,
        string? ExpectedSenderRoleArn = null);

    internal sealed record ControlPreflightRequest(
        string AccountId,
        string Region,
        string ModelId,
        string? ExpectedSenderRoleArn = null);

    internal sealed record ControlStageRequest(
        string AccessKeyId,
        string SecretAccessKey,
        string SessionToken,
        DateTimeOffset ExpirationUtc);

    internal sealed record ControlRenewRequest(
        string ExpectedConfigurationSha256);

    internal static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 6,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

[UnsupportedOSPlatform("windows")]
internal sealed class BedrockSenderControlAuthority(
    DedicatedSubscriptionNativeHost.Selection state,
    TimeProvider clock,
    Func<Uri, HttpMessageHandler>? awsTransportFactory = null)
{
    private const int MaximumConfigBytes = 16384;

    internal async Task<IResult> HandleAsync(HttpContext context, string operation)
    {
        context.Response.Headers.CacheControl = "no-store";
        var request = context.Request;
        try
        {
            if (request.Host.Value != state.Endpoint.Authority || request.QueryString.HasValue)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            if (state.MacSocket is not null)
            {
                if (context.Connection.RemoteIpAddress is not null || context.Connection.LocalIpAddress is not null)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                request.Scheme = "https";
            }
            else if (!request.IsHttps || !IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (state.Configuration.BedrockControl is not { } control || state.Configuration.MeteredWorkspace is null)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var maxBytes = operation switch
            {
                "readiness" => BedrockSenderControl.MaxReadinessBodyBytes,
                "preflight" => BedrockSenderControl.MaxPreflightBodyBytes,
                "stage" => BedrockSenderControl.MaxStageBodyBytes,
                "renew" => BedrockSenderControl.MaxRenewBodyBytes,
                _ => 0
            };
            if (maxBytes == 0 ||
                request.ContentLength > maxBytes ||
                !MediaTypeHeaderValue.TryParse(request.ContentType, out var content) ||
                content.MediaType != "application/json" ||
                request.Headers.ContentEncoding.Count != 0 ||
                !AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var authorization) ||
                authorization.Scheme != "Bearer" ||
                !GatewayInferenceProvider.ValidToken(authorization.Parameter))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            if (!state.CurrentDirectoryCheck())
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

            using var root = PosixPrivateStorage.OpenDirectory(state.Directory, requirePrivate: true);
            PosixPrivateStorage.RequireExclusiveAcl(root);

            byte[] expectedControlHash;
            byte[] handoffHash;
            try
            {
                expectedControlHash = DedicatedProviderSender.Read(root, BedrockSenderControl.ControlTokenHashFile, 32);
                handoffHash = DedicatedProviderSender.Read(root, "handoff-token.sha256", 32);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (expectedControlHash.Length != 32 ||
                handoffHash.Length != 32 ||
                CryptographicOperations.FixedTimeEquals(expectedControlHash, handoffHash))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var presentedHash = SHA256.HashData(Encoding.ASCII.GetBytes(authorization.Parameter!));
            if (!CryptographicOperations.FixedTimeEquals(expectedControlHash, presentedHash))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            return operation switch
            {
                "readiness" => await HandleReadinessAsync(root, control, request, preflight: false, context.RequestAborted),
                "preflight" => await HandleReadinessAsync(root, control, request, preflight: true, context.RequestAborted),
                "stage" => await HandleStageAsync(root, control, request, context.RequestAborted),
                "renew" => await HandleRenewAsync(root, control, request, context.RequestAborted),
                _ => Results.StatusCode(StatusCodes.Status403Forbidden)
            };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or CryptographicException or InvalidOperationException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task<IResult> HandleReadinessAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle root,
        BedrockSenderControlSettings control,
        HttpRequest request,
        bool preflight,
        CancellationToken ct)
    {
        string? overrideAccount = null;
        string? overrideRegion = null;
        string? overrideModel = null;
        string? overrideSenderRoleArn = null;

        if (preflight)
        {
            var body = await ReadJsonAsync<BedrockSenderControl.ControlPreflightRequest>(
                request.Body, BedrockSenderControl.MaxPreflightBodyBytes, ct);
            if (body is null ||
                string.IsNullOrWhiteSpace(body.AccountId) ||
                string.IsNullOrWhiteSpace(body.Region) ||
                string.IsNullOrWhiteSpace(body.ModelId))
                return Results.BadRequest();
            overrideAccount = body.AccountId;
            overrideRegion = body.Region;
            overrideModel = body.ModelId;
            overrideSenderRoleArn = body.ExpectedSenderRoleArn;
        }
        else
        {
            var body = await ReadJsonAsync<BedrockSenderControl.ControlReadinessRequest>(
                request.Body, BedrockSenderControl.MaxReadinessBodyBytes, ct);
            if (body is null)
                return Results.BadRequest();
            overrideAccount = body.ExpectedAccountId;
            overrideRegion = body.ExpectedRegion;
            overrideModel = body.ExpectedModelId;
            overrideSenderRoleArn = body.ExpectedSenderRoleArn;
        }

        // Read metadata without failing on configuration.json drift so /readiness surfaces requalification state.
        var qualifiedMeta = state.TryLoadQualificationMetadata();
        var config = TryReadConfiguration(root);
        var native = qualifiedMeta?.Evidence.Native is { Protocol: NativeInferenceRoute.Converse } qn
            ? qn
            : config?.Route is { Protocol: NativeInferenceRoute.Converse } cn
                ? cn
                : null;

        var expectedAccount = !string.IsNullOrWhiteSpace(overrideAccount)
            ? overrideAccount
            : config?.Tariff?.Account ?? qualifiedMeta?.Evidence.BedrockPricing?.Account ?? string.Empty;
        var expectedRegion = !string.IsNullOrWhiteSpace(overrideRegion) ? overrideRegion : native?.Region ?? string.Empty;
        var expectedModelId = !string.IsNullOrWhiteSpace(overrideModel) ? overrideModel : native?.Model ?? string.Empty;
        var expectedSenderRoleArn = !string.IsNullOrWhiteSpace(overrideSenderRoleArn)
            ? overrideSenderRoleArn
            : config?.Sender?.AssumedRoleArn ?? string.Empty;

        BedrockTariffInput? tariff = null;
        var srcTariff = config?.Tariff ?? qualifiedMeta?.Evidence.BedrockPricing;
        if (srcTariff is { } p)
        {
            tariff = new BedrockTariffInput(
                p.Account, p.Region, p.Model, p.Endpoint, p.PriceVersion,
                p.Contract, p.InputUsdPerMillion, p.OutputUsdPerMillion,
                p.OtherMaximumUsd, p.SourceSha256, p.ExpiresAt);
        }

        var model = new BedrockModelSelectionInput(
            ModelId: expectedModelId,
            ModelRevision: config?.ModelRevision ?? qualifiedMeta?.Evidence.ModelRevision,
            Region: expectedRegion,
            InputBytes: native?.InputBytes ?? 4096,
            InputTokens: config?.InputTokens ?? qualifiedMeta?.InputTokens ?? 4096,
            OutputTokens: native?.OutputTokens ?? 1024,
            PriceVersion: config?.PriceVersion ?? qualifiedMeta?.PriceVersion ?? string.Empty,
            MaximumUsd: qualifiedMeta?.MaximumUsd ?? 0m,
            LocalInputAccounting: native?.LocalInputAccounting,
            Tariff: tariff,
            RequireInputTokenCount: native?.RequireInputTokenCount ?? false,
            MaxCallDuration: native is not null ? TimeSpan.FromSeconds(native.TimeoutSeconds) : null);

        var custody = new BedrockCustodyInput(
            SenderCustodyDirectory: state.Directory,
            ExpectedSenderRoleArn: expectedSenderRoleArn,
            ExpectedReconcilerRoleArn: control.ExpectedReconcilerRoleArn,
            PermitAuthorityKeyPath: Path.Combine(state.Directory, "authorization.der"),
            ReconcilerPublicKeyPath: control.ReconcilerPublicKeyPath,
            LegacyCounterRoleArn: null,
            PermitLedgerDirectory: config?.PermitLedgerDirectory,
            StagingDirectory: control.StagingDirectory,
            ExpectedQualifiedConfigurationSha256: qualifiedMeta?.Evidence.DedicatedMetered?.ConfigurationSha256,
            ExpectedAuthorityKeySha256: qualifiedMeta?.Evidence.DedicatedMetered?.AuthorityKeySha256,
            ExpectedReconcilerKeySha256: control.ReconcilerPublicKeySha256 ??
                (qualifiedMeta?.Evidence.InstrumentPublicKey is { } ik
                    ? Convert.ToHexString(SHA256.HashData(ik))
                    : null),
            QualificationStatusExpiresAtUtc: qualifiedMeta?.StatusExpiresAt,
            RequireQualificationExpiry: state.Configuration.MeteredWorkspace is not null);

        var renewalWindow = control.ProactiveRenewalWindowSeconds is { } sec
            ? TimeSpan.FromSeconds(sec)
            : (TimeSpan?)null;

        var evalRequest = new BedrockReadinessRequest(
            expectedAccount, expectedRegion, model, custody, renewalWindow, BedrockEnabled: true);

        var evaluator = new BedrockSetupReadinessEvaluator(clock, awsTransportFactory ?? NativeInferenceRoute.Transport);
        var report = await evaluator.EvaluateAsync(evalRequest, ct).ConfigureAwait(false);
        var responseJson = BedrockReadinessEndpoint.SerializeSanitizedJson(
            new BedrockReadinessApiResponse(BedrockReadinessAccessStatus.Ok, state.Configuration.MeteredWorkspace!.Value, report));
        return Results.Text(responseJson, "application/json; charset=utf-8", Encoding.UTF8, StatusCodes.Status200OK);
    }

    private async Task<IResult> HandleStageAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle root,
        BedrockSenderControlSettings control,
        HttpRequest request,
        CancellationToken ct)
    {
        var body = await ReadJsonAsync<BedrockSenderControl.ControlStageRequest>(
            request.Body, BedrockSenderControl.MaxStageBodyBytes, ct);
        if (body is null)
            return Results.BadRequest();

        var config = TryReadConfiguration(root);
        var result = BedrockCredentialActivation.Stage(new BedrockCredentialStageRequest(
            StagingDirectory: control.StagingDirectory,
            AccessKeyId: body.AccessKeyId,
            SecretAccessKey: body.SecretAccessKey,
            SessionToken: body.SessionToken,
            ExpirationUtc: body.ExpirationUtc,
            SenderDirectory: state.Directory,
            PermitLedgerDirectory: config?.PermitLedgerDirectory), clock);

        var json = BedrockReadinessEndpoint.SerializeSanitizedStageJson(
            result, body.AccessKeyId, body.SecretAccessKey, body.SessionToken);
        var status = result.Staged
            ? StatusCodes.Status200OK
            : result.FailureCode == BedrockReadinessFailureCode.SenderRoleMissingOrDenied
                ? StatusCodes.Status400BadRequest
                : StatusCodes.Status409Conflict;
        return Results.Text(json, "application/json; charset=utf-8", Encoding.UTF8, status);
    }

    private async Task<IResult> HandleRenewAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle root,
        BedrockSenderControlSettings control,
        HttpRequest request,
        CancellationToken ct)
    {
        var body = await ReadJsonAsync<BedrockSenderControl.ControlRenewRequest>(
            request.Body, BedrockSenderControl.MaxRenewBodyBytes, ct);
        if (body is null ||
            string.IsNullOrWhiteSpace(body.ExpectedConfigurationSha256) ||
            body.ExpectedConfigurationSha256.Length != 64 ||
            !body.ExpectedConfigurationSha256.All(char.IsAsciiHexDigit))
            return Results.BadRequest();

        var config = TryReadConfiguration(root);
        if (config?.PermitLedgerDirectory is not { Length: > 0 } ledgerDir ||
            config.Tariff?.Account is not { Length: 12 } accountId ||
            config.Sender?.AssumedRoleArn is not { Length: > 0 } senderRoleArn)
            return Results.Text(
                BedrockReadinessEndpoint.SerializeSanitizedRenewalJson(
                    new(false, null, null, BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                        "Active sender configuration is missing or invalid.")),
                "application/json; charset=utf-8", Encoding.UTF8, StatusCodes.Status409Conflict);

        var result = BedrockCredentialActivation.Activate(new BedrockCredentialRenewalRequest(
            SenderDirectory: state.Directory,
            StagingDirectory: control.StagingDirectory,
            PermitLedgerDirectory: ledgerDir,
            ExpectedConfigurationSha256: body.ExpectedConfigurationSha256,
            ExpectedAccountId: accountId,
            ExpectedSenderRoleArn: senderRoleArn), clock);

        var json = BedrockReadinessEndpoint.SerializeSanitizedRenewalJson(result);
        var status = result.Activated ? StatusCodes.Status200OK : StatusCodes.Status409Conflict;
        return Results.Text(json, "application/json; charset=utf-8", Encoding.UTF8, status);
    }

    private static DedicatedProviderSender.Configuration? TryReadConfiguration(
        Microsoft.Win32.SafeHandles.SafeFileHandle root)
    {
        try
        {
            var bytes = DedicatedProviderSender.Read(root, "configuration.json", MaximumConfigBytes);
            return JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(bytes, QualifiedGateway.Json);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(Stream body, int maxBytes, CancellationToken ct) where T : class
    {
        var buffer = new byte[maxBytes + 1];
        var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (read == 0 || read > maxBytes)
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, read), BedrockSenderControl.WireJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Worker-side loopback TLS 1.3 client forwarding Bedrock setup requests to SenderUid without touching sender custody files.</summary>
public sealed class BedrockSenderControlClient
{
    private readonly Uri baseEndpoint;
    private readonly string certificateSha256;
    private readonly string rootCaPath;
    private readonly string tokenPath;
    private readonly string? defaultExpectedAccountId;
    private readonly string? defaultExpectedSenderRoleArn;
    private readonly Func<HttpMessageHandler>? transportFactoryOverride;

    public BedrockSenderControlClient(
        Uri endpoint,
        string certificateSha256,
        string rootCaPath,
        string tokenPath,
        Func<HttpMessageHandler>? transportFactoryOverride = null,
        string? expectedAccountId = null,
        string? expectedSenderRoleArn = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.IdnHost != "localhost" ||
            endpoint.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment) ||
            !string.IsNullOrEmpty(endpoint.UserInfo))
            throw new ArgumentException("Sender control endpoint must be https://localhost:<port>/ with no path or query.");

        if (certificateSha256 is not { Length: 64 } || !certificateSha256.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Sender control certificate pin must be a 64-character SHA-256 hex digest.");

        if (!IsNormalizedAbsolutePath(rootCaPath) || !IsNormalizedAbsolutePath(tokenPath))
            throw new ArgumentException("Sender control CA and token paths must be normalized absolute paths.");

        baseEndpoint = endpoint;
        this.certificateSha256 = certificateSha256;
        this.rootCaPath = rootCaPath;
        this.tokenPath = tokenPath;
        this.transportFactoryOverride = transportFactoryOverride;
        defaultExpectedAccountId = expectedAccountId;
        defaultExpectedSenderRoleArn = expectedSenderRoleArn;
    }

    public async Task<BedrockReadinessReport> EvaluateReadinessAsync(
        string? expectedAccountId = null,
        string? expectedRegion = null,
        string? expectedModelId = null,
        CancellationToken cancellationToken = default,
        string? expectedSenderRoleArn = null)
    {
        var payload = new BedrockSenderControl.ControlReadinessRequest(
            expectedAccountId ?? defaultExpectedAccountId,
            expectedRegion,
            expectedModelId,
            expectedSenderRoleArn ?? defaultExpectedSenderRoleArn);
        var (status, body) = await SendAsync(
            BedrockSenderControl.ReadinessPath, payload, BedrockSenderControl.MaxReadinessResponseBytes, cancellationToken)
            .ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
            throw new InvalidOperationException($"Sender control readiness request refused with HTTP {(int)status}.");
        var response = JsonSerializer.Deserialize<BedrockReadinessApiResponse>(body, BedrockSenderControl.WireJson);
        return response?.Report ?? throw new InvalidDataException("Sender control returned an empty readiness report.");
    }

    public async Task<BedrockReadinessReport> EvaluatePreflightAsync(
        string accountId, string region, string modelId, CancellationToken cancellationToken = default,
        string? expectedSenderRoleArn = null)
    {
        var payload = new BedrockSenderControl.ControlPreflightRequest(
            accountId, region, modelId, expectedSenderRoleArn ?? defaultExpectedSenderRoleArn);
        var (status, body) = await SendAsync(
            BedrockSenderControl.PreflightPath, payload, BedrockSenderControl.MaxReadinessResponseBytes, cancellationToken)
            .ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
            throw new InvalidOperationException($"Sender control preflight request refused with HTTP {(int)status}.");
        var response = JsonSerializer.Deserialize<BedrockReadinessApiResponse>(body, BedrockSenderControl.WireJson);
        return response?.Report ?? throw new InvalidDataException("Sender control returned an empty preflight report.");
    }

    public async Task<BedrockCredentialStageResult> StageAsync(
        BedrockCredentialStageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = new BedrockSenderControl.ControlStageRequest(
            request.AccessKeyId, request.SecretAccessKey, request.SessionToken, request.ExpirationUtc);
        var (status, body) = await SendAsync(
            BedrockSenderControl.StagePath, payload, BedrockSenderControl.MaxMutationResponseBytes, cancellationToken)
            .ConfigureAwait(false);
        if (status is not (HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.Conflict))
            throw new InvalidOperationException($"Sender control stage request refused with HTTP {(int)status}.");
        return JsonSerializer.Deserialize<BedrockCredentialStageResult>(body, BedrockSenderControl.WireJson)
            ?? throw new InvalidDataException("Sender control returned an empty stage result.");
    }

    public async Task<BedrockCredentialRenewalResult> RenewAsync(
        string expectedConfigurationSha256, CancellationToken cancellationToken = default)
    {
        var payload = new BedrockSenderControl.ControlRenewRequest(expectedConfigurationSha256);
        var (status, body) = await SendAsync(
            BedrockSenderControl.RenewPath, payload, BedrockSenderControl.MaxMutationResponseBytes, cancellationToken)
            .ConfigureAwait(false);
        if (status is not (HttpStatusCode.OK or HttpStatusCode.Conflict))
            throw new InvalidOperationException($"Sender control renewal request refused with HTTP {(int)status}.");
        return JsonSerializer.Deserialize<BedrockCredentialRenewalResult>(body, BedrockSenderControl.WireJson)
            ?? throw new InvalidDataException("Sender control returned an empty renewal result.");
    }

    private async Task<(HttpStatusCode Status, byte[] Body)> SendAsync<T>(
        string path, T payload, int maxResponseBytes, CancellationToken ct)
    {
        var token = ReadControlToken();
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(payload, BedrockSenderControl.WireJson);
        var target = new Uri(baseEndpoint, path);
        using var client = new HttpClient(CreateTransport()) { Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(HttpMethod.Post, target)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(bodyBytes)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[maxResponseBytes + 1];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct)
            .ConfigureAwait(false);
        if (read > maxResponseBytes)
            throw new InvalidDataException("Sender control response exceeded maximum size.");
        return (response.StatusCode, buffer[..read]);
    }

    private HttpMessageHandler CreateTransport()
    {
        if (transportFactoryOverride is not null)
            return transportFactoryOverride();

        var rootBytes = ReadPublicFile(rootCaPath, 16384);
        using var rootCert = X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(rootBytes));
        var chain = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.Offline,
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
        };
        chain.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(rootCert.RawData));
        int connections = 0;
        var pin = certificateSha256.ToUpperInvariant();
        return new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = 16,
            ActivityHeadersPropagator = null,
            MaxResponseDrainSize = 0,
            SslOptions = new()
            {
                EnabledSslProtocols = SslProtocols.Tls13,
                CertificateChainPolicy = chain,
                RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                    GatewayInferenceProvider.ValidPeer(cert, errors, pin)
            },
            ConnectCallback = async (context, ct) =>
            {
                if (Interlocked.Increment(ref connections) != 1 ||
                    context.DnsEndPoint.Host != baseEndpoint.IdnHost ||
                    context.DnsEndPoint.Port != baseEndpoint.Port)
                    throw new IOException("Sender control connection rejected.");
                return await PendingTlsRecordsStream.ConnectAsync(
                    new IPEndPoint(IPAddress.Loopback, baseEndpoint.Port), ct).ConfigureAwait(false);
            }
        };
    }

    private string ReadControlToken()
    {
        byte[] bytes;
        if (!OperatingSystem.IsWindows())
            bytes = ReadPosixPrivateFile(tokenPath, 256);
        else
            bytes = ReadPublicFile(tokenPath, 256);
        try
        {
            var token = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (!GatewayInferenceProvider.ValidToken(token))
                throw new InvalidDataException("Sender control bearer token is invalid.");
            return token;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static byte[] ReadPosixPrivateFile(string path, int maxBytes)
    {
        var parent = Path.GetDirectoryName(path) ?? throw new InvalidDataException("Invalid token path.");
        using var dir = PosixPrivateStorage.OpenDirectory(parent, requirePrivate: true);
        PosixPrivateStorage.RequireExclusiveAcl(dir);
        return DedicatedProviderSender.Read(dir, Path.GetFileName(path), maxBytes);
    }

    private static byte[] ReadPublicFile(string path, int maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || info.Length < 1 || info.Length > maxBytes)
            throw new InvalidDataException("Sender control CA or token file is missing, symlinked, or invalid size.");
        return File.ReadAllBytes(path);
    }

    private static bool IsNormalizedAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), path, StringComparison.Ordinal);
}
