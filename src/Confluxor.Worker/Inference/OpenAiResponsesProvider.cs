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
    private readonly Guid? diagnosticDispatch;
    private readonly bool personalIdentityEncoding;
    private readonly bool allowUntypedEventStream;
    private readonly PersonalGuardToken? guardToken;
    public ProviderCapabilities Capabilities => route.Descriptor;

    internal OpenAiResponsesProvider(NativeInferenceRoute route, Func<Uri, HttpMessageHandler>? transport = null,
        Func<string, string?>? credentials = null, TimeProvider? clock = null, QualifiedGateway? gateway = null, Guid? diagnosticDispatch = null,
        bool personalIdentityEncoding = false, bool allowUntypedEventStream = false, PersonalGuardToken? guardToken = null)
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
        this.diagnosticDispatch = diagnosticDispatch;
        this.personalIdentityEncoding = personalIdentityEncoding;
        this.allowUntypedEventStream = allowUntypedEventStream;
        this.guardToken = guardToken;
    }

    // The checked, digested and transmitted bytes. Compact escaping keeps the nested stage
    // request literal instead of re-escaping every quote and HTML-sensitive character.
    internal static byte[] SubscriptionPayload(string model, string prompt) => CompactJson.SubscriptionRequest(model, prompt);

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token = default)
    {
        long start = Stopwatch.GetTimestamp();
        ExecutionResult Result(ExecutionStatus status, string? text = null, TokenUsage? usage = null) =>
            new(status, null, text, usage, Stopwatch.GetElapsedTime(start), null);
        if (request.Mode != ExecutionMode.PureInference) return Result(ExecutionStatus.UnsupportedExecutionMode);
        if (request.Model != route.Model || request.Sandbox != null || request.WorkingDirectory != null ||
            request.ReasoningEffort != null || string.IsNullOrWhiteSpace(request.Prompt) ||
            !route.UsesLocalSubscriptionLimits &&
                (request.Prompt.Length > route.InputBytes || Encoding.UTF8.GetByteCount(request.Prompt) > route.InputBytes - (route.OutputSchema?.BudgetBytes ?? 0)))
            return Result(ExecutionStatus.PolicyUnavailable);
        bool subscription = route.Protocol == NativeInferenceRoute.ChatGpt;
        var dispatch = diagnosticDispatch ?? request.ScheduledScope?.Dispatch;
        string phase = "credential";
        TokenUsage? observedUsage = null;
        ExecutionResult Invalid(string reason, TokenUsage? usage = null)
        {
            if (subscription && dispatch is { } identity)
                Console.Error.WriteLine($"Subscription response rejected: dispatch={identity} reason={reason}");
            return Result(ExecutionStatus.InvalidOutput, usage: usage);
        }
        byte[]? subscriptionPayload = null;
        if (subscription)
        {
            var limits = route.SubscriptionInputLimits ?? SubscriptionInputLimits.Default;
            if (request.WorkspaceSubscriptionInputLimits is { } workspace) limits = limits.Tighten(workspace);
            subscriptionPayload = ProviderPreventiveLimits.LocalSubscriptionPayload(route.Model, request.Prompt, limits, personalBuild: route.PersonalBuildBudget is not null);
            if (subscriptionPayload is null) return Result(ExecutionStatus.PolicyUnavailable);
        }
        var duration = TimeSpan.FromSeconds(route.TimeoutSeconds);
        if (request.Timeout is { } timeout && timeout < duration) duration = timeout;
        var now = clock.GetUtcNow();
        duration = request.LimitExecutionDuration(now, duration);
        if (duration <= TimeSpan.Zero) return Result(ExecutionStatus.PolicyUnavailable);
        using var authorizedDeadline = new CancellationTokenSource(duration, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, authorizedDeadline.Token);
        Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> start) => gateway is null ?
            request.StartProviderOperationAsync(start, deadline.Token) : gateway.StartQualifiedOperationAsync(request, start, deadline.Token);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var auth = await StartAsync(_ => Task.FromResult(ReadCredential(duration, now + duration)));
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
            if (subscription) message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
            using var client = new HttpClient(transport(route.Endpoint)) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = route.MaximumResponseStreamBytes };
            bool budgetedSubscription = subscription && route.PersonalBuildBudget is not null;
            phase = "transport";
            using var response = await StartAsync(ct => client.SendAsync(message,
                budgetedSubscription ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, ct));
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var status = NativeInferenceRoute.Map(response.StatusCode);
                string? providerCode = null;
                if (response is not LocalSendRefusal &&
                    response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    try
                    {
                        if (budgetedSubscription) await response.Content.LoadIntoBufferAsync(route.MaximumResponseStreamBytes, deadline.Token);
                        using var errorBody = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token),
                            new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false });
                        if (errorBody.RootElement.TryGetProperty("error", out var detail) && detail.ValueKind == JsonValueKind.Object &&
                            detail.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String)
                        {
                            providerCode = SanitizedProviderCode(code.GetString());
                            status = code.GetString() switch {
                                "context_length_exceeded" => ExecutionStatus.ContextOverflow,
                                "model_not_found" => ExecutionStatus.UnsupportedModel,
                                "insufficient_quota" or "organization_spend_limit_exceeded" or "project_spend_limit_exceeded"
                                    or "api_key_spend_limit_exceeded" => ExecutionStatus.FundingUnavailable,
                                _ => status };
                        }
                    }
                    catch (Exception parseFailure) when (parseFailure is JsonException or HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded })
                    { /* Keep the sanitized HTTP classification. */ }
                }
                if (subscription && dispatch is { } identity)
                    Console.Error.WriteLine(response is LocalSendRefusal local
                        ? FormattableString.Invariant($"Subscription send refused locally before transmission: dispatch={identity} reason={local.Reason}")
                        : FormattableString.Invariant(
                            $"Subscription response rejected: dispatch={identity} http={(int)response.StatusCode}{(providerCode is null ? "" : " code=" + providerCode)}"));
                return Result(status);
            }
            var untyped = false;
            if (subscription && personalIdentityEncoding)
            {
                var media = response.Content.Headers.ContentType?.MediaType;
                var raw = response.Content.Headers.NonValidated;
                var hasMediaHeader = raw.TryGetValues("Content-Type", out var mediaValues);
                if (hasMediaHeader && (mediaValues.Count != 1 || media is null)) return Invalid("media-malformed");
                if (!hasMediaHeader)
                {
                    if (!allowUntypedEventStream) return Invalid("media-missing");
                    untyped = true;
                }
                else if (!string.Equals(media, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                    return Invalid(string.Equals(media, "application/json", StringComparison.OrdinalIgnoreCase) ? "media-json" : "media-other");
                var encoding = response.Content.Headers.ContentEncoding;
                if (encoding.Count != 0 &&
                    !(encoding.Count == 1 && encoding.Single().Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    return Invalid("encoding-unsupported");
            }
            else if (!string.Equals(response.Content.Headers.ContentType?.MediaType, subscription ? "text/event-stream" : "application/json",
                    StringComparison.OrdinalIgnoreCase) || response.Content.Headers.ContentEncoding.Count != 0)
                return Invalid("media");
            phase = subscription ? "stream" : "json";
            if (budgetedSubscription) await response.Content.LoadIntoBufferAsync(route.MaximumResponseStreamBytes, deadline.Token);
            var body = await response.Content.ReadAsByteArrayAsync(deadline.Token);
            var options = new JsonDocumentOptions { MaxDepth = 20, AllowDuplicateProperties = false };
            if (untyped && (body.Length == 0 || body.Length > route.MaximumResponseStreamBytes))
                return Invalid("untyped-size") with { OutputLimitExceeded = body.Length > route.MaximumResponseStreamBytes };
            using var doc = subscription ? FinalEvent(body, options, untyped, acceptIncomplete: route.PersonalBuildBudget is not null)
                : JsonDocument.Parse(body, options);
            phase = "envelope";
            var root = subscription ? doc.RootElement.GetProperty("response") : doc.RootElement;
            if (root.GetProperty("object").GetString() != "response" || root.GetProperty("model").GetString() != route.Model)
                return Invalid("model-or-envelope");
            if (untyped && (!root.TryGetProperty("id", out var receipt) ||
                receipt.ValueKind != JsonValueKind.String ||
                receipt.GetString() is not { Length: > 0 and <= 256 } responseId ||
                !responseId.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
                return Invalid("untyped-receipt");
            var responseStatus = root.GetProperty("status").GetString();
            if (budgetedSubscription && responseStatus == "incomplete" && doc.RootElement.GetProperty("type").GetString() == "response.incomplete")
            {
                var reported = root.TryGetProperty("usage", out var usageObject) && usageObject.ValueKind == JsonValueKind.Object
                    ? Usage(usageObject) : null;
                return Result(ExecutionStatus.PartialOutput, usage: reported) with
                {
                    OutputLimitExceeded = root.TryGetProperty("incomplete_details", out var details) && details.ValueKind == JsonValueKind.Object &&
                        details.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
                        reason.GetString() == "max_output_tokens"
                };
            }
            phase = "usage";
            var usage = observedUsage = Usage(root.GetProperty("usage"));
            phase = "output";
            if (responseStatus == "incomplete") return Result(ExecutionStatus.PartialOutput, usage: usage);
            if (usage.OutputTokens > route.OutputTokens) return Invalid("output-tokens", usage) with { OutputLimitExceeded = true };
            if (responseStatus != "completed" || subscription && doc.RootElement.GetProperty("type").GetString() != "response.completed" ||
                root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null ||
                root.TryGetProperty("incomplete_details", out var partial) && partial.ValueKind != JsonValueKind.Null)
                return Invalid("output", usage);
            string? text = null;
            foreach (var item in root.GetProperty("output").EnumerateArray())
            {
                var type = item.GetProperty("type").GetString();
                if (type == "reasoning") continue;
                if (type != "message" || text != null || item.GetProperty("role").GetString() != "assistant" ||
                    item.GetProperty("status").GetString() != "completed") return Invalid("output", usage);
                var content = item.GetProperty("content");
                if (content.GetArrayLength() != 1 || content[0].GetProperty("type").GetString() != "output_text")
                    return Invalid("output", usage);
                text = content[0].GetProperty("text").GetString();
            }
            if (string.IsNullOrWhiteSpace(text) || route.OutputSchema?.Accepts(text) == false) return Invalid("output", usage);
            if (route.PersonalBuildBudget is { } build && Encoding.UTF8.GetByteCount(text) > build.FinalUtf8Bytes)
                return Invalid("output-bytes", usage) with { OutputLimitExceeded = true };
            return Result(ExecutionStatus.Succeeded, text, usage);
        }
        catch (OperationCanceledException ex)
        {
            var status = token.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut;
            ObserveInterruption(status, ex);
            return Result(status);
        }
        catch (HttpRequestException ex) when (subscription && route.PersonalBuildBudget is not null &&
            ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded && phase == "stream")
        {
            return Invalid("stream-bytes") with { OutputLimitExceeded = true };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            ObserveInterruption(ExecutionStatus.UnknownProviderOutcome, ex);
            Confluxor.Core.Observability.EngineTrace.TransportFailed();
            return Result(ExecutionStatus.UnknownProviderOutcome) with
                { UnavailableAdapter = Confluxor.Core.Observability.GovernanceAdapter.Network };
        }
        catch (RejectedStream ex) { return Invalid(ex.Reason); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or DecoderFallbackException)
        { return Invalid(phase, observedUsage); }

        // Diagnostics carry only a byte count from the native transport, never response content.
        void ObserveInterruption(ExecutionStatus status, Exception error)
        {
            if (subscription && dispatch is { } identity)
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"Subscription response interrupted: dispatch={identity} phase={phase} status={status} elapsedMs={(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds}") +
                    (Confluxor.Worker.Transport.IObservedTransfer.Find(error) is { } received
                        ? FormattableString.Invariant($" receivedBytes={received}") : ""));
        }
    }

    private Credential? ReadCredential(TimeSpan duration, DateTimeOffset ends)
    {
        // The guard keeps the sign-in and checked its client, account and scopes. It hands out only this token.
        if (guardToken is { } guarded)
            return route.Protocol == NativeInferenceRoute.ChatGpt && GatewayInferenceProvider.ValidToken(guarded.AccessToken) &&
                guarded.Expires >= ends
                ? new(route.Id, route.Endpoint.AbsoluteUri, route.Model, route.Authentication, guarded.AccessToken, guarded.Expires) : null;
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

    private sealed class RejectedStream(string reason) : Exception
    {
        internal string Reason => reason;
    }

    private static JsonDocument FinalEvent(byte[] body, JsonDocumentOptions options, bool requireFraming, bool acceptIncomplete)
    {
        // Read only dispatched SSE events. An unterminated final block cannot establish a received outcome.
        string wire = new UTF8Encoding(false, true).GetString(body).TrimStart('\uFEFF')
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string? final = null;
        var endMarker = false;
        for (var start = 0; start < wire.Length;)
        {
            var end = wire.IndexOf("\n\n", start, StringComparison.Ordinal);
            if (end < 0)
            {
                if ((final is not null || requireFraming) && wire[start..].Split('\n').Any(line => line.Length != 0 && !line.StartsWith(':')))
                    throw new RejectedStream("stream-after-completion");
                break;
            }
            var block = wire[start..end];
            start = end + 2;
            var data = new List<string>();
            string? eventType = null;
            foreach (var line in block.Split('\n'))
            {
                var colon = line.IndexOf(':');
                var field = colon < 0 ? line : line[..colon];
                var value = colon < 0 ? "" : line[(colon + 1)..];
                if (value.StartsWith(' ')) value = value[1..];
                if (field == "data") data.Add(value);
                if (field == "event")
                {
                    if (requireFraming && eventType is not null) throw new RejectedStream("stream-event-mismatch");
                    eventType = value;
                }
                if (requireFraming && field is not ("data" or "event" or "id" or "retry" or ""))
                    throw new RejectedStream("stream-framing");
            }
            if (data.Count == 0) continue;
            var payload = string.Join('\n', data);
            if (payload == "[DONE]" && final is not null && !endMarker && eventType is null or "" or "message")
            {
                endMarker = true;
                continue;
            }
            if (final is not null) throw new RejectedStream("stream-after-completion");
            using var item = JsonDocument.Parse(payload, options);
            var kind = item.RootElement.GetProperty("type").GetString();
            if (eventType is not (null or "" or "message") && eventType != kind)
                throw new RejectedStream("stream-event-mismatch");
            if (kind is "error" or "response.failed" || kind == "response.incomplete" && !acceptIncomplete)
                throw new RejectedStream("stream-unsuccessful");
            if (kind is "response.completed" or "response.incomplete") final = payload;
        }
        return JsonDocument.Parse(final ?? throw new RejectedStream("stream-missing-completion"), options);
    }

    // A provider error code is a short public identifier. Anything else is withheld from the log.
    private static string? SanitizedProviderCode(string? code) =>
        code is { Length: > 0 and <= 64 } && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '.' or '-')
            ? code : null;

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
