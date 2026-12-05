using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Orchestrix.Core;

namespace Orchestrix.Providers.OpenAICompatible;

/// <summary>Tool-free chat against an operator-controlled, isolated and non-billable local runtime.</summary>
public sealed class LoopbackChatProvider : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck, IDisposable
{
    private readonly Uri chat;
    private readonly Uri models;
    private readonly HttpClient client;
    private readonly TimeSpan maximumDuration;

    public ProviderCapabilities Capabilities { get; }

    public static bool IsSupportedEndpoint(Uri? endpoint) =>
        endpoint is { IsAbsoluteUri: true, Scheme: "http", UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 }
        && IPAddress.TryParse(endpoint.IdnHost, out var address) && IPAddress.IsLoopback(address)
        && endpoint.Port > 0 && endpoint.AbsolutePath == "/v1/chat/completions";

    public static void Register(ProviderRegistry registry, string id, bool enabled, Uri endpoint,
        TimeSpan maximumDuration, bool isolatedLocalInferenceConfirmed) =>
        Register(registry, id, enabled, endpoint, maximumDuration, isolatedLocalInferenceConfirmed,
            () => CreateTransport(endpoint));

    internal static void Register(ProviderRegistry registry, string id, bool enabled, Uri endpoint,
        TimeSpan maximumDuration, bool isolatedLocalInferenceConfirmed, Func<HttpMessageHandler> transport)
    {
        if (!IsSupportedEndpoint(endpoint))
            throw new ArgumentException("Chat requires an explicit HTTP loopback endpoint.", nameof(endpoint));
        if (maximumDuration <= TimeSpan.Zero || maximumDuration > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(maximumDuration));
        if (enabled && !isolatedLocalInferenceConfirmed)
            throw new ArgumentException("Enabling chat requires confirmed isolated local inference.");

        var capabilities = new ProviderCapabilities(id,
            ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
                .Add(ExecutionMode.PureInference, CapabilitySupport.Supported)
                .Add(ExecutionMode.AgentExecution, CapabilitySupport.Unsupported),
            CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, CapabilitySupport.Supported,
            CapabilitySupport.Unsupported, CapabilitySupport.Unsupported,
            ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            isolatedLocalInferenceConfirmed
                ? ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
                    .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
                    .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
                    .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported)
                : ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty)
        {
            Funding = ExecutionFunding.Local,
            PreventsAdditionalUsageCredits = isolatedLocalInferenceConfirmed
                ? CapabilitySupport.Supported : CapabilitySupport.Unverified,
            PolicyBoundExecution = CapabilitySupport.Unsupported,
            StructuredOutput = CapabilitySupport.Unsupported
        };

        registry.Register(capabilities, enabled, token =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IProviderCapabilitySource>(
                new LoopbackChatProvider(capabilities, endpoint, maximumDuration, transport()));
        });
    }

    private LoopbackChatProvider(ProviderCapabilities capabilities, Uri chat, TimeSpan maximumDuration,
        HttpMessageHandler transport)
    {
        Capabilities = capabilities;
        this.chat = chat;
        models = new Uri(chat, "/v1/models");
        this.maximumDuration = maximumDuration;
        client = new HttpClient(transport)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 1024 * 1024
        };
    }

    internal static SocketsHttpHandler CreateTransport(Uri endpoint)
    {
        if (!IsSupportedEndpoint(endpoint))
            throw new ArgumentException("Chat requires an explicit HTTP loopback endpoint.", nameof(endpoint));
        var destination = new IPEndPoint(IPAddress.Parse(endpoint.IdnHost), endpoint.Port);
        return new()
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null,
            MaxResponseHeadersLength = 32,
            MaxResponseDrainSize = 0,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(destination.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(destination, token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
    }

    public async Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(maximumDuration);
        try
        {
            using var response = await client.GetAsync(models, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return new(response.StatusCode == HttpStatusCode.OK ? ProviderHealthStatus.Healthy : ProviderHealthStatus.Unavailable);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            return new(ProviderHealthStatus.Unavailable);
        }
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        ExecutionResult Result(ExecutionStatus status, string? output = null, TokenUsage? usage = null) =>
            new(status, null, output, usage, Stopwatch.GetElapsedTime(started), null);

        if (request.Mode != ExecutionMode.PureInference)
            return Result(ExecutionStatus.UnsupportedExecutionMode);
        if (request is { WorkingDirectory: not null } or { Sandbox: not null } or { ReasoningEffort: not null } ||
            request.Timeout <= TimeSpan.Zero || string.IsNullOrWhiteSpace(request.Model) ||
            string.IsNullOrWhiteSpace(request.Prompt))
            return Result(ExecutionStatus.PolicyUnavailable);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(request.Timeout is { } requested && requested < maximumDuration ? requested : maximumDuration);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var message = new HttpRequestMessage(HttpMethod.Post, chat)
            {
                Content = JsonContent.Create(new
                {
                    model = request.Model,
                    messages = new[] { new { role = "user", content = request.Prompt } },
                    stream = false
                })
            };
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Result(ExecutionStatus.AuthenticationUnavailable);
            if (response.StatusCode != HttpStatusCode.OK)
                return Result(ExecutionStatus.ProcessFailed);

            await response.Content.LoadIntoBufferAsync(client.MaxResponseContentBufferSize, deadline.Token)
                .ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, new() { AllowDuplicateProperties = false },
                deadline.Token).ConfigureAwait(false);

            deadline.Token.ThrowIfCancellationRequested();
            var (text, usage) = ReadCompletion(document.RootElement);
            return Result(text is null ? ExecutionStatus.InvalidOutput : ExecutionStatus.Succeeded, text, usage);
        }
        catch (OperationCanceledException)
        {
            return Result(cancellationToken.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut);
        }
        catch (JsonException)
        {
            return Result(ExecutionStatus.InvalidOutput);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            return Result(ExecutionStatus.ProcessFailed);
        }
    }

    internal static (string? Text, TokenUsage? Usage) ReadCompletion(JsonElement root)
    {
        var usage = ReadUsage(root);
        var choices = Property(root, "choices");
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1) return (null, usage);
        var choice = choices[0];
        var reply = Property(choice, "message");
        var output = ReadString(reply, "content");
        if (ReadString(choice, "finish_reason") != "stop" || ReadString(reply, "role") != "assistant" ||
            HasValue(reply, "tool_calls") || HasValue(reply, "function_call") || HasValue(reply, "refusal") ||
            string.IsNullOrWhiteSpace(output)) return (null, usage);
        return (output, usage);
    }

    private static TokenUsage? ReadUsage(JsonElement root)
    {
        var usage = Property(root, "usage");
        var input = ReadCount(usage, "prompt_tokens");
        var output = ReadCount(usage, "completion_tokens");
        if (input is not { } inputCount || output is not { } outputCount || inputCount > long.MaxValue - outputCount ||
            (HasValue(usage, "total_tokens") && ReadCount(usage, "total_tokens") != inputCount + outputCount))
            return null;

        var promptDetails = Property(usage, "prompt_tokens_details");
        var completionDetails = Property(usage, "completion_tokens_details");
        var cached = ReadCount(promptDetails, "cached_tokens");
        var reasoning = ReadCount(completionDetails, "reasoning_tokens");
        if ((HasValue(promptDetails, "cached_tokens") && cached is null) || cached > inputCount ||
            (HasValue(completionDetails, "reasoning_tokens") && reasoning is null) || reasoning > outputCount)
            return null;

        return new(inputCount, cached ?? 0, null, outputCount, reasoning);
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static bool HasValue(JsonElement element, string name) =>
        Property(element, name).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    private static string? ReadString(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long? ReadCount(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value &&
        value.TryGetInt64(out var count) && count >= 0 ? count : null;

    public void Dispose() => client.Dispose();
}
