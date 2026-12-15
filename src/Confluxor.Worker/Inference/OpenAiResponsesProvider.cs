using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

/// <summary>Direct Responses protocol. Grant issuance and verified upstream funding are independent admission requirements.</summary>
internal sealed class OpenAiResponsesProvider : IProviderCapabilitySource, IExecutionProvider
{
    private sealed record Credential(string Provider, string Endpoint, string Model, string Authentication, string Token,
        DateTimeOffset ExpiresAt, string? IssuedClientId = null, string[]? GrantedScopes = null)
    {
        public override string ToString() => "Responses credential";
    }
    private readonly NativeInferenceRoute route;
    private readonly Func<Uri, HttpMessageHandler> transport;
    private readonly Func<string, string?> credentials;
    private readonly TimeProvider clock;
    private readonly QualifiedGateway? gateway;
    public ProviderCapabilities Capabilities => route.Descriptor;

    internal OpenAiResponsesProvider(NativeInferenceRoute route, Func<Uri, HttpMessageHandler>? transport = null,
        Func<string, string?>? credentials = null, TimeProvider? clock = null, QualifiedGateway? gateway = null)
    {
        route.Validate();
        if (route.Protocol is not (NativeInferenceRoute.Responses or NativeInferenceRoute.ChatGpt))
            throw new ArgumentException("A Responses protocol is required.");
        this.route = route;
        this.transport = transport ?? NativeInferenceRoute.Transport;
        this.credentials = credentials ?? (route.RegistrationDirectory is { } directory
            ? _ => new ChatGptCredentialStore(directory, route).Credential() : Environment.GetEnvironmentVariable);
        this.clock = clock ?? TimeProvider.System;
        this.gateway = gateway;
    }

    internal static byte[] SubscriptionPayload(string model, string prompt) =>
        JsonSerializer.SerializeToUtf8Bytes(new { model, input = new[] { new { role = "user", content = prompt } },
            store = false, stream = true });

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token = default)
    {
        long start = Stopwatch.GetTimestamp();
        ExecutionResult Result(ExecutionStatus status, string? text = null, TokenUsage? usage = null) =>
            new(status, null, text, usage, Stopwatch.GetElapsedTime(start), null);
        if (request.Mode != ExecutionMode.PureInference) return Result(ExecutionStatus.UnsupportedExecutionMode);
        if (request.Model != route.Model || request.Sandbox != null || request.WorkingDirectory != null ||
            request.ReasoningEffort != null || string.IsNullOrWhiteSpace(request.Prompt) ||
            (route.Protocol != NativeInferenceRoute.ChatGpt || route.SubscriptionInputLimits is null) &&
                (request.Prompt.Length > route.InputBytes || Encoding.UTF8.GetByteCount(request.Prompt) > route.InputBytes - (route.OutputSchema?.BudgetBytes ?? 0)))
            return Result(ExecutionStatus.PolicyUnavailable);
        bool subscription = route.Protocol == NativeInferenceRoute.ChatGpt;
        byte[]? subscriptionPayload = null;
        if (subscription)
        {
            var limits = route.SubscriptionInputLimits ?? SubscriptionInputLimits.Default;
            if (request.WorkspaceSubscriptionInputLimits is { } workspace) limits = limits.Tighten(workspace);
            subscriptionPayload = ProviderPreventiveLimits.LocalSubscriptionPayload(route.Model, request.Prompt, limits);
            if (subscriptionPayload is null) return Result(ExecutionStatus.PolicyUnavailable);
        }
        var duration = TimeSpan.FromSeconds(route.TimeoutSeconds);
        if (request.Timeout is { } timeout && timeout < duration) duration = timeout;
        if (duration <= TimeSpan.Zero) return Result(ExecutionStatus.PolicyUnavailable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(duration);
        Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> start) => gateway is null ?
            request.StartProviderOperationAsync(start, deadline.Token) : gateway.StartQualifiedOperationAsync(request, start, deadline.Token);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var auth = await StartAsync(_ => Task.FromResult(ReadCredential(duration)));
            if (auth == null) return Result(ExecutionStatus.AuthenticationUnavailable);
            var input = new[] { new { role = "user", content = request.Prompt } };
            byte[] payload = subscriptionPayload ?? JsonSerializer.SerializeToUtf8Bytes(new { model = route.Model, input, store = false, stream = false,
                    max_output_tokens = route.OutputTokens, tool_choice = "none", truncation = "disabled" });
            if (route.OutputSchema is { } schema)
                payload = JsonSerializer.SerializeToUtf8Bytes(new { model = route.Model, input, store = false, stream = false,
                    max_output_tokens = route.OutputTokens, tool_choice = "none", truncation = "disabled",
                    text = new { format = new { type = "json_schema", name = schema.Name, strict = true, schema = schema.Schema } } });
            using var message = new HttpRequestMessage(HttpMethod.Post, route.Endpoint) { Content = new ByteArrayContent(payload) };
            message.Content.Headers.ContentType = new("application/json");
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
            using var client = new HttpClient(transport(route.Endpoint)) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 262144 };
            using var response = await StartAsync(ct => client.SendAsync(message, ct));
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var status = NativeInferenceRoute.Map(response.StatusCode);
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    try
                    {
                        using var errorBody = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token),
                            new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false });
                        if (errorBody.RootElement.TryGetProperty("error", out var detail) && detail.ValueKind == JsonValueKind.Object &&
                            detail.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String)
                            status = code.GetString() switch {
                                "context_length_exceeded" => ExecutionStatus.ContextOverflow,
                                "model_not_found" => ExecutionStatus.UnsupportedModel,
                                "insufficient_quota" or "organization_spend_limit_exceeded" or "project_spend_limit_exceeded"
                                    or "api_key_spend_limit_exceeded" => ExecutionStatus.FundingUnavailable,
                                _ => status };
                    }
                    catch (JsonException) { /* Keep the sanitized HTTP classification. */ }
                }
                return Result(status);
            }
            if (response.Content.Headers.ContentType?.MediaType != (subscription ? "text/event-stream" : "application/json") ||
                response.Content.Headers.ContentEncoding.Count != 0) return Result(ExecutionStatus.InvalidOutput);
            var body = await response.Content.ReadAsByteArrayAsync(deadline.Token);
            var options = new JsonDocumentOptions { MaxDepth = 20, AllowDuplicateProperties = false };
            using var doc = subscription ? FinalEvent(body, options) : JsonDocument.Parse(body, options);
            var root = subscription ? doc.RootElement.GetProperty("response") : doc.RootElement;
            if (root.GetProperty("object").GetString() != "response" || root.GetProperty("model").GetString() != route.Model)
                return Result(ExecutionStatus.InvalidOutput);
            var usage = Usage(root.GetProperty("usage"));
            if (root.GetProperty("status").GetString() == "incomplete") return Result(ExecutionStatus.PartialOutput, usage: usage);
            if (usage.OutputTokens > route.OutputTokens || root.GetProperty("status").GetString() != "completed" ||
                root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null ||
                root.TryGetProperty("incomplete_details", out var partial) && partial.ValueKind != JsonValueKind.Null)
                return Result(ExecutionStatus.InvalidOutput, usage: usage);
            string? text = null;
            foreach (var item in root.GetProperty("output").EnumerateArray())
            {
                var type = item.GetProperty("type").GetString();
                if (type == "reasoning") continue;
                if (type != "message" || text != null || item.GetProperty("role").GetString() != "assistant" ||
                    item.GetProperty("status").GetString() != "completed") return Result(ExecutionStatus.InvalidOutput, usage: usage);
                var content = item.GetProperty("content");
                if (content.GetArrayLength() != 1 || content[0].GetProperty("type").GetString() != "output_text")
                    return Result(ExecutionStatus.InvalidOutput, usage: usage);
                text = content[0].GetProperty("text").GetString();
            }
            return string.IsNullOrWhiteSpace(text) || route.OutputSchema?.Accepts(text) == false ? Result(ExecutionStatus.InvalidOutput, usage: usage) :
                Result(ExecutionStatus.Succeeded, text, usage);
        }
        catch (OperationCanceledException) { return Result(token.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { Confluxor.Core.Observability.EngineTrace.TransportFailed(); return Result(ExecutionStatus.UnknownProviderOutcome) with
                { UnavailableAdapter = Confluxor.Core.Observability.GovernanceAdapter.Network }; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or DecoderFallbackException)
        { return Result(ExecutionStatus.InvalidOutput); }
    }

    private Credential? ReadCredential(TimeSpan duration)
    {
        var raw = credentials(route.CredentialVariable);
        if (raw is not { Length: > 0 and <= 32768 }) return null;
        Credential? auth;
        try { auth = JsonSerializer.Deserialize<Credential>(raw, QualifiedGateway.Json); }
        catch (JsonException) { return null; }
        if (auth == null || auth.Provider != route.Id || auth.Authentication != route.Authentication ||
            auth.Endpoint != route.Endpoint.AbsoluteUri || auth.Model != route.Model || auth.ExpiresAt < clock.GetUtcNow() + duration ||
            auth.Token is not { Length: > 0 and <= 16384 } || !auth.Token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or '+' or '='))
            return null;
        if (route.Protocol == NativeInferenceRoute.ChatGpt)
            return auth.IssuedClientId is { Length: > 0 and <= 256 } && auth.IssuedClientId != "dynamic_agent_client" &&
                auth.GrantedScopes?.Contains("resource.invoke") == true &&
                auth.GrantedScopes.Contains("chatgpt.tokens.use.direct") ? auth : null;
        return auth.IssuedClientId == null && auth.GrantedScopes == null ? auth : null;
    }

    private static JsonDocument FinalEvent(byte[] body, JsonDocumentOptions options)
    {
        // The response byte limit applies to the complete SSE transcript. Only the final response can be accepted.
        string wire = new UTF8Encoding(false, true).GetString(body).Replace("\r\n", "\n", StringComparison.Ordinal);
        string? final = null;
        foreach (var block in wire.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var data = string.Join('\n', block.Split('\n').Where(s => s.StartsWith("data:", StringComparison.Ordinal)).Select(s => s[5..].TrimStart(' ')));
            if (data.Length == 0 || data == "[DONE]") continue;
            if (final != null) throw new JsonException();
            using var item = JsonDocument.Parse(data, options);
            string? kind = item.RootElement.GetProperty("type").GetString();
            if (kind is "error" or "response.failed" or "response.incomplete") throw new JsonException();
            if (kind == "response.completed") final = data;
        }
        return JsonDocument.Parse(final ?? throw new JsonException(), options);
    }

    private static TokenUsage Usage(JsonElement usage)
    {
        var input = usage.GetProperty("input_tokens").GetInt32();
        var output = usage.GetProperty("output_tokens").GetInt32();
        var details = usage.GetProperty("input_tokens_details");
        var cached = details.GetProperty("cached_tokens").GetInt32();
        int? write = details.TryGetProperty("cache_write_tokens", out var cacheWrite) ? cacheWrite.GetInt32() : null;
        int? reasoning = usage.TryGetProperty("output_tokens_details", out var breakdown) &&
            breakdown.ValueKind == JsonValueKind.Object && breakdown.TryGetProperty("reasoning_tokens", out var value) ? value.GetInt32() : null;
        if (input < 0 || output < 0 || cached < 0 || cached > input || write is < 0 || write > input || reasoning is < 0 ||
            reasoning > output || (long)input + output != usage.GetProperty("total_tokens").GetInt64()) throw new JsonException();
        return new(input, cached, write, output, reasoning);
    }
}
