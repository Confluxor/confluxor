using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Inference;

/// <summary>Direct wire protocols whose native APIs lack a verified per-invocation monetary limit.</summary>
public sealed record NativeInferenceRoute(string Id, string Protocol, string Model, string Authentication,
    int InputBytes, int OutputTokens, int TimeoutSeconds, string? Region = null, string? InstanceRole = null,
    string? Funding = null, NativeOutputSchema? OutputSchema = null, string? RegistrationDirectory = null)
{
    internal const string Converse = "bedrock-converse-2023-09-30";
    internal const string Responses = "openai-responses-v1";
    internal const string ChatGpt = "chatgpt-responses-preview";
    internal ExecutionFunding FundingBasis => (Protocol, Funding) switch
    {
        (ChatGpt, null or "subscription") => ExecutionFunding.Subscription,
        (Responses or Converse, null or "metered") => ExecutionFunding.MeteredMonetary,
        (Responses or Converse, "prepaid") => ExecutionFunding.PrepaidMonetaryCredit,
        _ => ExecutionFunding.Unknown
    };

    internal Uri Endpoint => Protocol == Converse
        ? new($"https://bedrock-runtime.{Region}.amazonaws.com/model/{Uri.EscapeDataString(Model)}/converse")
        : new("https://api.openai.com/v1/responses");

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireInputTokenCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SubscriptionInputLimits? SubscriptionInputLimits { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PersonalBuildTransportBudget? PersonalBuildBudget { get; init; }

    internal int MaximumResponseStreamBytes => PersonalBuildBudget?.RawStreamBytes ?? PersonalBuildLimits.Compatibility.RawStreamBytes;
    internal int CatalogueValiditySeconds => PersonalBuildBudget?.CatalogueValiditySeconds ?? PersonalBuildLimits.Compatibility.CatalogueValiditySeconds;
    internal int MaximumDedicatedOutputTokens => PersonalBuildBudget?.AuthorizedCeilings.OutputTokens ?? MaximumMeteredOutputTokens;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalTokenQualification? LocalInputAccounting { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PrivateSettlementPolicy { get; init; }

    internal bool HasMeteredInputAccounting => RequireInputTokenCount || LocalInputAccounting is not null;

    internal bool UsesPrivateQwenEnvelope => LocalInputAccounting?.Mechanism == LocalTokenAccounting.PrivateQwenWireBound;
    internal int MaximumMeteredInputTokens => UsesPrivateQwenEnvelope ? LocalTokenAccounting.PrivateMaximumInputTokens : 4096;
    internal int MaximumMeteredOutputTokens => UsesPrivateQwenEnvelope ? LocalTokenAccounting.PrivateMaximumOutputTokens : 1024;
    internal decimal MaximumMeteredUsd => UsesPrivateQwenEnvelope ? LocalTokenAccounting.PrivateMaximumUsd : 0.025m;

    internal int? LocalInputBound(string? revision, string prompt, int limit, DateTimeOffset deadline) =>
        LocalInputAccounting is { } evidence
            ? UsesPrivateQwenEnvelope
                ? LocalTokenAccounting.BoundConverseWire(evidence, Model, revision, Endpoint, prompt, InputBytes, limit, OutputTokens, deadline)
                : LocalTokenAccounting.Bound(evidence, Model, revision, Endpoint, prompt, InputBytes, limit, deadline)
            : null;

    internal const string DefaultLocalSubscriptionModel = "gpt-6.2-sol";
    internal bool UsesLocalSubscriptionLimits => Protocol == ChatGpt &&
        (SubscriptionInputLimits is not null || Model == DefaultLocalSubscriptionModel);

    internal Uri CountTokensEndpoint => new(Endpoint.AbsoluteUri[..^"converse".Length] + "count-tokens");

    internal string CredentialVariable => "CONFLUXOR_INFERENCE_" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join('\n', Id, Protocol, Model, Authentication, FundingBasis.ToString(), Endpoint.AbsoluteUri))));

    internal void Validate()
    {
        if (!Identifier(Id) || !Identifier(Model) || InputBytes is < 1 or > 65536 ||
            OutputTokens < 1 || (PersonalBuildBudget is null && OutputTokens > 8192) ||
            TimeoutSeconds is < 1 or > PersonalBuildTechnicalBounds.TransportSeconds || FundingBasis == ExecutionFunding.Unknown)
            throw new InvalidDataException("Invalid native inference limits or identity.");
        if (SubscriptionInputLimits is { } subscriptionLimits && (Protocol != ChatGpt || !(PersonalBuildBudget is null ? subscriptionLimits.Valid : subscriptionLimits.ValidPersonalWire)))
            throw new InvalidDataException("Invalid local subscription input limits.");
        if (PersonalBuildBudget is { } budget &&
            (Protocol != ChatGpt || !budget.ValidFor(this)))
            throw new InvalidDataException("Invalid personal Build budget.");
        if (RegistrationDirectory != null && (Protocol != ChatGpt || !Path.IsPathFullyQualified(RegistrationDirectory) ||
            Path.GetFullPath(RegistrationDirectory) != RegistrationDirectory))
            throw new InvalidDataException("Invalid OAuth registration directory.");
        if (OutputSchema is { } schema && (Protocol == ChatGpt || !schema.Valid() || schema.BudgetBytes >= InputBytes))
            throw new InvalidDataException("Invalid native structured output contract.");
        if (RequireInputTokenCount && LocalInputAccounting is not null)
            throw new InvalidDataException("Metered input accounting must select exactly one mechanism.");
        if (PrivateSettlementPolicy is not null &&
            (PrivateSettlementPolicy != PendingMeteredComputation.Policy || !UsesPrivateQwenEnvelope))
            throw new InvalidDataException("Pending billing requires the private qualified Qwen route.");
        if (HasMeteredInputAccounting && (Protocol != Converse || Authentication != "scoped-aws" ||
            OutputSchema != null || OutputTokens > MaximumMeteredOutputTokens || TimeoutSeconds != 30 ||
            FundingBasis != ExecutionFunding.MeteredMonetary ||
            UsesPrivateQwenEnvelope && (Model != LocalTokenAccounting.QwenModel || Region != "us-east-1")))
            throw new InvalidDataException("Counted Bedrock routes require tool-free text and scoped metered credentials.");
        if (Protocol == Converse)
        {
            if (Model.Length < 3 || Region is not { Length: >= 8 and <= 20 } || !char.IsAsciiDigit(Region[^1]) ||
                !Region.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ||
                Region.StartsWith("cn-", StringComparison.Ordinal) ||
                Authentication is not ("scoped-aws" or "ec2-imdsv2") ||
                (Authentication == "ec2-imdsv2" ? !Identifier(InstanceRole) : InstanceRole != null))
                throw new InvalidDataException("Invalid Bedrock region or authentication.");
        }
        else if (Region != null || InstanceRole != null || (Protocol, Authentication) is not
            ((Responses, "api-key") or (ChatGpt, "registered-oauth")))
            throw new InvalidDataException("Invalid Responses protocol or authentication.");
    }

    private static bool Identifier(string? value) => value is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' or '_');

    internal ProviderCapabilities Descriptor => new(Id, ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
        .Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, CapabilitySupport.Supported,
        CapabilitySupport.Unknown, CapabilitySupport.Unsupported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty.Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported))
        {
            Funding = FundingBasis,
            InferenceLocation = InferenceLocation.OutsideDeployment,
            GeneratedOutputTokenLimit = Protocol == ChatGpt ? CapabilitySupport.Unsupported : CapabilitySupport.Supported,
            AcceptedOutputTokenLimit = CapabilitySupport.Supported
        };

    internal void Register(ProviderRegistry registry)
    {
        Validate();
        if (PersonalBuildBudget is not null)
            throw new InvalidDataException("Personal Build requires the qualified dedicated sender.");
        registry.Register(Descriptor, enabled: false, token =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IProviderCapabilitySource>(Protocol == Converse
                ? new BedrockConverseProvider(this) : new OpenAiResponsesProvider(this));
        });
    }

    // One connection per invocation. A failed connect or disconnect cannot start a second transmission.
    internal static SocketsHttpHandler Transport(Uri endpoint) =>
        Transport(endpoint, SslProtocols.Tls12 | SslProtocols.Tls13);

    internal static SocketsHttpHandler Transport(Uri endpoint, SslProtocols protocols)
    {
        int connections = 0;
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, Credentials = null,
            AutomaticDecompression = DecompressionMethods.None, MaxResponseHeadersLength = 16,
            ActivityHeadersPropagator = null, MaxResponseDrainSize = 0,
            SslOptions = new()
            {
                EnabledSslProtocols = protocols,
                CertificateChainPolicy = new() { DisableCertificateDownloads = true,
                    RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.Offline,
                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") } }
            },
            ConnectCallback = async (context, ct) =>
            {
                if (context.DnsEndPoint.Host != endpoint.IdnHost || context.DnsEndPoint.Port != endpoint.Port ||
                    Interlocked.Increment(ref connections) != 1) throw new IOException("Unexpected native transport destination or retry.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(context.DnsEndPoint, ct); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            }
        };
    }

    internal static ExecutionStatus Map(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ExecutionStatus.AuthenticationUnavailable,
        HttpStatusCode.TooManyRequests => ExecutionStatus.RateLimited,
        HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.RequestEntityTooLarge =>
            ExecutionStatus.InvalidProviderRequest,
        HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout =>
            ExecutionStatus.ProviderUnavailable,
        _ => ExecutionStatus.AgentFailed
    };
}
