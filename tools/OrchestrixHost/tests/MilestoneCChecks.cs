#:property PublishAot=false
#:include ../DeploymentConfiguration.cs
#:include ../HostComposition.cs
#:include ../DatabaseCredentials.cs
#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../../src/Orchestrix.Providers.Codex/Orchestrix.Providers.Codex.csproj
#:project ../../../src/Orchestrix.Providers.OpenAICompatible/Orchestrix.Providers.OpenAICompatible.csproj
#:project ../../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj

using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Host;
using Orchestrix.Providers.OpenAICompatible;

var checks = new (string Name, Func<Task> Run)[]
{
    ("TransportAndCompositionAreExplicit", TransportAndComposition),
    ("RegistryIsLazyAndCapabilitiesMatch", Registration),
    ("KnownUsageReachesCoordinator", () => Accounting(Synthetic.Known, new(3, 1, null, 4, 2))),
    ("ExplicitZeroIsKnown", () => Accounting(Synthetic.Zero, new(0, 0, null, 0, null))),
    ("MissingUsageRemainsUnknown", () => Accounting(Synthetic.Missing, null)),
    ("InconsistentUsageRemainsUnknown", () => Accounting(Synthetic.Inconsistent, null)),
    ("RequiredUnknownUsageFailsAcceptance", RequiredUsage),
    ("ErrorsExposeOnlyTypedStatusAndNeverFallBack", SafeErrors),
    ("HealthRedirectDoesNotDispatch", HealthRedirect),
    ("CallerCancellationReachesTransport", Cancel),
    ("RequestDeadlineReachesTransport", Deadline)
};

var failed = 0;
foreach (var (name, run) in checks)
{
    try { await run(); Console.WriteLine($"C PASS {name}"); }
    catch (Exception error) { failed++; Console.WriteLine($"C FAIL {name}: {error.GetType().Name} {error.Message}"); }
}
Console.WriteLine($"Milestone C checks: {checks.Length - failed} passed, {failed} failed, 0 skipped.");
return failed == 0 ? 0 : 1;

static void Check(bool condition, string reason)
{
    if (!condition)
        throw new InvalidOperationException(reason);
}

static async Task TransportAndComposition()
{
    using var transport = LoopbackChatProvider.CreateTransport(Synthetic.Endpoint);
    Check(!transport.AllowAutoRedirect && !transport.UseProxy && !transport.UseCookies &&
        transport.ConnectCallback is not null && transport.ActivityHeadersPropagator is null, "Transport policy");
    foreach (var address in new[]
    {
        "http://localhost:9000/v1/chat/completions", "http://192.0.2.1:9000/v1/chat/completions",
        "https://127.0.0.1:9000/v1/chat/completions", "http://user@127.0.0.1:9000/v1/chat/completions",
        "http://127.0.0.1:9000/v1/chat/completions?key=fixture", "http://127.0.0.1:9000/v1/models"
    })
        Check(!LoopbackChatProvider.IsSupportedEndpoint(new Uri(address)), "Ineligible endpoint");
    Check(LoopbackChatProvider.IsSupportedEndpoint(new Uri("http://[::1]:9000/v1/chat/completions")), "IPv6 loopback");

    var config = Synthetic.Config();
    var provider = new ProviderConfiguration("fixture", HostComposition.LoopbackChatAdapter, false,
        new(EndpointKind.LocalHttp, Synthetic.Endpoint.AbsoluteUri));
    await using var disabled = HostComposition.Create(config with { Providers = [provider] });
    Check(disabled.RegisteredCount == 1 && disabled.EnabledCount == 0, "Disabled configuration");
    try
    {
        await using var unconfirmed = HostComposition.Create(config with { Providers = [provider with { Enabled = true }] });
        throw new InvalidOperationException("Unconfirmed configuration enabled.");
    }
    catch (ConfigurationException) { }
    await using var confirmed = HostComposition.Create(config with
    {
        Providers = [provider with { Enabled = true, IsolatedLocalInferenceConfirmed = true }]
    });
    Check(confirmed.EnabledCount == 1, "Confirmed configuration");
}

static async Task Registration()
{
    await using var registry = new ProviderRegistry();
    var factories = 0;
    LoopbackChatProvider.Register(registry, "fixture", true, Synthetic.Endpoint, TimeSpan.FromSeconds(5), true, () =>
    {
        factories++;
        return new SyntheticHandler((_, _) => throw new InvalidOperationException("Unexpected request."));
    });
    var capabilities = registry.GetCapabilities("fixture");
    Check(factories == 0 && capabilities.SupportsExecutionMode(ExecutionMode.PureInference) &&
        !capabilities.SupportsAgentExecution && !capabilities.SupportsModelCatalogue &&
        !capabilities.SupportsSubscriptionQuota && capabilities.Funding == ExecutionFunding.Local &&
        capabilities.TokenUsageReporting == CapabilitySupport.Supported, "Registered capability contract");
    var adapter = await registry.AcquireAsync("fixture");
    Check(adapter is IExecutionProvider and IProviderHealthCheck && adapter is not IAgentExecution &&
        adapter.Capabilities == capabilities && factories == 1, "Acquired capability contract");
    var executor = (IExecutionProvider)adapter;
    var unsupported = await executor.ExecuteAsync(Synthetic.Request().Execution with { Mode = ExecutionMode.AgentExecution });
    Check(unsupported.Status == ExecutionStatus.UnsupportedExecutionMode, "Agent execution denied");
}

static async Task Accounting(string json, TokenUsage? expected)
{
    var posts = 0;
    await using var host = Synthetic.Host(async (request, token) =>
    {
        if (request.Method == HttpMethod.Get)
        {
            Check(request.RequestUri?.AbsolutePath == "/v1/models" && posts == 0, "Health precedes dispatch");
            return new(HttpStatusCode.OK);
        }
        Check(++posts == 1 && request.Method == HttpMethod.Post && request.RequestUri == Synthetic.Endpoint &&
            request.Headers.Authorization is null, "Single eligible chat request");
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var root = payload.RootElement;
        Check(root.EnumerateObject().Count() == 3 &&
            root.GetProperty("model").GetString() == "fixture-model" &&
            !root.GetProperty("stream").GetBoolean() &&
            root.GetProperty("messages")[0].GetProperty("content").GetString() == "fixture-input", "Tool-free wire request");
        return Synthetic.Response(json);
    });
    var result = await host.ExecuteAsync(Synthetic.Request(), default);
    Check(result.Outcome == CoordinatedExecutionOutcome.Succeeded && result.FinalResponse == "fixture response" &&
        result.Consumption.Attempts == 1 && result.Consumption.Tokens == expected &&
        result.Consumption.MeteredSpend is null && result.Consumption.AdditionalUsageCredits is null &&
        result.Consumption.LocalComputeSlots is null && posts == 1, "Coordinator accounting");
}

static async Task RequiredUsage()
{
    await using var host = Synthetic.Host((request, _) => Task.FromResult(request.Method == HttpMethod.Get
        ? new HttpResponseMessage(HttpStatusCode.OK) : Synthetic.Response(Synthetic.Missing)));
    var request = Synthetic.Request() with { Acceptance = new() { RequireTokenUsage = true } };
    var result = await host.ExecuteAsync(request, default);
    Check(result.Reason == CoordinationReason.RequiredTokenUsageUnavailable &&
        result.Consumption.Tokens is null && result.FinalResponse is null, "Unknown required usage must fail");
}

static async Task SafeErrors()
{
    foreach (var (code, status) in new[]
    {
        (HttpStatusCode.Redirect, ExecutionStatus.ProcessFailed),
        (HttpStatusCode.Unauthorized, ExecutionStatus.AuthenticationUnavailable),
        (HttpStatusCode.OK, ExecutionStatus.InvalidOutput)
    })
    {
        var posts = 0;
        await using var host = Synthetic.Host((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            posts++;
            var response = Synthetic.Response("private-fixture-payload", code);
            response.Headers.Location = new Uri("http://192.0.2.1/fixture");
            return Task.FromResult(response);
        });
        var result = await host.ExecuteAsync(Synthetic.Request(), default);
        Check(result.ProviderStatus == status && result.FinalResponse is null &&
            result.Consumption.Tokens is null && posts == 1, "Safe provider failure");
    }
}

static async Task HealthRedirect()
{
    var calls = 0;
    await using var host = Synthetic.Host((request, _) =>
    {
        Check(++calls == 1 && request.Method == HttpMethod.Get, "Health must not redirect or dispatch.");
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri("http://192.0.2.1/fixture");
        return Task.FromResult(response);
    });
    var result = await host.ExecuteAsync(Synthetic.Request(), default);
    Check(result.Outcome == CoordinatedExecutionOutcome.ProviderUnavailable && result.Consumption.Attempts == 0 &&
        calls == 1, "Readiness failure before inference");
}

static async Task Cancel()
{
    using var stop = new CancellationTokenSource();
    await using var registry = new ProviderRegistry();
    LoopbackChatProvider.Register(registry, "fixture", true, Synthetic.Endpoint, TimeSpan.FromSeconds(5), true,
        () => new SyntheticHandler((_, token) =>
        {
            stop.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Transport did not receive caller cancellation.");
        }));
    var adapter = (IExecutionProvider)await registry.AcquireAsync("fixture");
    var result = await adapter.ExecuteAsync(Synthetic.Request().Execution, stop.Token);
    Check(result.Status == ExecutionStatus.Cancelled, "Caller cancellation status");
}

static async Task Deadline()
{
    var observed = false;
    await using var registry = new ProviderRegistry();
    LoopbackChatProvider.Register(registry, "fixture", true, Synthetic.Endpoint, TimeSpan.FromSeconds(5), true,
        () => new SyntheticHandler(async (_, token) =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token);
                throw new InvalidOperationException("Transport did not receive the deadline.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                observed = true;
                throw;
            }
        }));
    var adapter = (IExecutionProvider)await registry.AcquireAsync("fixture");
    var result = await adapter.ExecuteAsync(Synthetic.Request().Execution with { Timeout = TimeSpan.FromSeconds(1) });
    Check(result.Status == ExecutionStatus.TimedOut && observed, "Request timeout reaches handler");
}

sealed class SyntheticHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token) =>
        send(message, token);
}

static class Synthetic
{
    internal static readonly Uri Endpoint = new("http://127.0.0.1:9000/v1/chat/completions");
    private const string Choices = """
        {"choices":[{"message":{"role":"assistant","content":"fixture response"},"finish_reason":"stop"}]
        """;
    internal const string Known = Choices + """
        ,"usage":{"prompt_tokens":3,"completion_tokens":4,"total_tokens":7,"prompt_tokens_details":{"cached_tokens":1},"completion_tokens_details":{"reasoning_tokens":2}}}
        """;
    internal const string Zero = Choices + ""","usage":{"prompt_tokens":0,"completion_tokens":0,"total_tokens":0}}""";
    internal const string Missing = Choices + "}";
    internal const string Inconsistent = Choices + ""","usage":{"prompt_tokens":3,"completion_tokens":4,"total_tokens":1}}""";

    internal static DeploymentConfiguration Config()
    {
        var config = DeploymentConfiguration.Load(null, _ => null);
        return config with { Resources = config.Resources with { AllowLocal = true } };
    }

    internal static HostComposition Host(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        var registry = new ProviderRegistry();
        LoopbackChatProvider.Register(registry, "fixture", true, Endpoint, TimeSpan.FromSeconds(5), true,
            () => new SyntheticHandler(handler));
        registry.Register(registry.GetCapabilities("fixture") with { ProviderId = "alternative" }, true,
            _ => throw new InvalidOperationException("Fallback acquired an alternative."));
        return new(registry, Config(), TimeProvider.System);
    }

    internal static CoordinatedExecutionRequest Request() => new("fixture", "fixture-task",
        ExecutionRequest.ForPureInference("fixture-input", "fixture-model"), ExecutionPolicyProfiles.PureInference(),
        new() { AllowedModes = [ExecutionMode.PureInference], HumanApprovalGranted = true },
        new(), new(), new() { Duration = TimeSpan.FromSeconds(1), LocalComputeSlots = 1 }, TimeSpan.FromSeconds(5))
    {
        LocalComputeSlotsAvailable = 1
    };

    internal static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}
