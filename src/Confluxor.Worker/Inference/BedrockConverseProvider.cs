using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

/// <summary>
/// Tool-free Converse wire adapter. The engine supplies the transport and owns signing and credentials.
/// The transport must enforce exact destination, TLS, cancellation and single-attempt dispatch.
/// </summary>
public sealed class BedrockConverseProvider : IProviderCapabilitySource, IExecutionProvider, IDisposable
{
    private readonly HttpClient client;
    private readonly Uri endpoint;
    private readonly string model;
    private readonly int outputTokens;
    private readonly int inputBytes;
    private readonly TimeSpan timeout;
    private readonly NativeOutputSchema? schema;

    public ProviderCapabilities Capabilities { get; }

    internal BedrockConverseProvider(NativeInferenceRoute route)
        : this(route.Region!, route.Model, route.InputBytes, route.OutputTokens, TimeSpan.FromSeconds(route.TimeoutSeconds),
            new BedrockSignedTransport(route, TimeProvider.System, Environment.GetEnvironmentVariable, NativeInferenceRoute.Transport), route.Id, route.OutputSchema)
    {
        route.Validate();
        Capabilities = route.Descriptor;
    }

    public BedrockConverseProvider(string region, string model, int inputBytes, int outputTokens,
        TimeSpan timeout, HttpMessageHandler transport, string providerId = "bedrock-converse", NativeOutputSchema? schema = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (region.Length is < 8 or > 20 || !char.IsAsciiDigit(region[^1]) ||
            !region.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ||
            model.Length is < 3 or > 128 || !char.IsAsciiLetterOrDigit(model[0]) ||
            !model.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':' or '_') ||
            inputBytes is < 1 or > 65536 || outputTokens is < 1 or > 8192 ||
            timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(5))
            throw new ArgumentException("Invalid Converse configuration.");

        Capabilities = new(providerId,
            ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
                .Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
            CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, CapabilitySupport.Supported,
            CapabilitySupport.Unknown, CapabilitySupport.Unsupported,
            ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
                .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported))
            {
                Funding = ExecutionFunding.MeteredMonetary,
                GeneratedOutputTokenLimit = CapabilitySupport.Supported,
                AcceptedOutputTokenLimit = CapabilitySupport.Supported
            };
        if (schema != null && (!schema.Valid() || schema.BudgetBytes >= inputBytes)) throw new ArgumentException("Invalid Converse schema.");
        this.schema = schema;
        this.model = model;
        this.inputBytes = inputBytes - (schema?.BudgetBytes ?? 0);
        this.outputTokens = outputTokens;
        this.timeout = timeout;
        endpoint = new Uri($"https://bedrock-runtime.{region}.amazonaws.com/model/{Uri.EscapeDataString(model)}/converse");
        client = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 256 * 1024 };
    }

    internal static byte[] SerializeTextRequest(string prompt, int outputTokens) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            messages = new[] { new { role = "user", content = new[] { new { text = prompt } } } },
            inferenceConfig = new { maxTokens = outputTokens }
        });

    internal static HttpContent CreateContent(string prompt, int outputTokens, NativeOutputSchema? schema = null)
    {
        if (schema is null)
        {
            var content = new ByteArrayContent(SerializeTextRequest(prompt, outputTokens));
            content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
            return content;
        }
        var messages = new[] { new { role = "user", content = new[] { new { text = prompt } } } };
        var inferenceConfig = new { maxTokens = outputTokens };
        var jsonSchema = new { name = schema.Name, schema = schema.Schema.GetRawText() };
        var textFormat = new { type = "json_schema", structure = new { jsonSchema } };
        return JsonContent.Create(new { messages, inferenceConfig, outputConfig = new { textFormat } });
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        ExecutionResult Result(ExecutionStatus status, string? output = null, TokenUsage? usage = null) =>
            new(status, null, output, usage, Stopwatch.GetElapsedTime(started), null);

        if (request.Mode != ExecutionMode.PureInference)
            return Result(ExecutionStatus.UnsupportedExecutionMode);
        if (request.Model != model || request.Sandbox is not null || request.WorkingDirectory is not null ||
            request.ReasoningEffort is not null || (request.Timeout is { } bound && bound <= TimeSpan.Zero) ||
            string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > inputBytes ||
            Encoding.UTF8.GetByteCount(request.Prompt) > inputBytes)
            return Result(ExecutionStatus.PolicyUnavailable);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(request.Timeout is { } requested && requested < timeout ? requested : timeout);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = CreateContent(request.Prompt, outputTokens, schema)
            };
            using var response = await client.SendAsync(message, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                return Result(response.Headers.TryGetValues("x-amzn-errortype", out var codes) ?
                    codes.FirstOrDefault()?.Split(':')[0] switch {
                        "ThrottlingException" => ExecutionStatus.RateLimited,
                        "ModelNotReadyException" or "ServiceUnavailableException" => ExecutionStatus.ProviderUnavailable,
                        "ModelTimeoutException" => ExecutionStatus.TimedOut,
                        "ResourceNotFoundException" => ExecutionStatus.UnsupportedModel,
                        _ => NativeInferenceRoute.Map(response.StatusCode) } : NativeInferenceRoute.Map(response.StatusCode));

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, new() { AllowDuplicateProperties = false, MaxDepth = 16 }, deadline.Token).ConfigureAwait(false);
            var root = document.RootElement;
            var usage = root.GetProperty("usage");
            var input = usage.GetProperty("inputTokens").GetInt32();
            var output = usage.GetProperty("outputTokens").GetInt32();
            var total = usage.GetProperty("totalTokens").GetInt32();
            var read = OptionalCounter(usage, "cacheReadInputTokens");
            var write = OptionalCounter(usage, "cacheWriteInputTokens");
            // The draft supports uncached single-turn text only. Do not invent inclusive totals
            // for cached responses with provider-specific accounting semantics.
            if (input < 0 || output < 0 || output > outputTokens || (long)input + output != total ||
                read is not (null or 0) || write is not (null or 0))
                return Result(ExecutionStatus.InvalidOutput);

            var observed = new TokenUsage(input, 0, write, output, null);
            var stopReason = root.GetProperty("stopReason").GetString();
            if (stopReason != "end_turn")
                return Result(stopReason == "max_tokens" ? ExecutionStatus.PartialOutput : ExecutionStatus.InvalidOutput, usage: observed);

            var reply = root.GetProperty("output").GetProperty("message");
            var content = reply.GetProperty("content");
            if (reply.GetProperty("role").GetString() != "assistant" || content.GetArrayLength() != 1)
                return Result(ExecutionStatus.InvalidOutput, usage: observed);
            var block = content[0];
            var text = block.GetProperty("text").GetString();
            deadline.Token.ThrowIfCancellationRequested();
            return block.EnumerateObject().Count() == 1 && !string.IsNullOrWhiteSpace(text) && schema?.Accepts(text) != false
                ? Result(ExecutionStatus.Succeeded, text, observed)
                : Result(ExecutionStatus.InvalidOutput, usage: observed);
        }
        catch (OperationCanceledException)
        {
            return Result(cancellationToken.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return Result(ExecutionStatus.InvalidOutput);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            Confluxor.Core.Observability.EngineTrace.TransportFailed();
            return Result(ExecutionStatus.UnknownProviderOutcome) with
                { UnavailableAdapter = Confluxor.Core.Observability.GovernanceAdapter.Network };
        }
    }

    private static int? OptionalCounter(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out var value) ? value.GetInt32() : null;

    public void Dispose() => client.Dispose();
}
