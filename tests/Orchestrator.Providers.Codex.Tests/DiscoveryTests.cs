using System.Text.Json;
using Orchestrator.Core;
using Orchestrator.Providers.Codex;

internal static class DiscoveryTests
{
    internal static async Task PaginatesAndExcludesHiddenModels()
    {
        var fake = new FakeRpc(TestData.JsonFixture("models-first.json"), TestData.JsonFixture("models-second.json"));
        var models = await new CodexModels(fake).ListModelsAsync();
        Check.Sequence(new[] { "entry-visible", "entry-next" }, models.Select(model => model.Id));
        Check.Sequence(new[] { "model/list", "model/list" }, fake.Requests.Select(request => request.Method));
        Check.Equal(JsonValueKind.Null, fake.Requests[0].Parameters.GetProperty("cursor").ValueKind);
        Check.Equal("fixture-page-2", fake.Requests[1].Parameters.GetProperty("cursor").GetString());
        Check.Equal(100, fake.Requests[0].Parameters.GetProperty("limit").GetInt32());
        Check.Equal("openai", fake.Requests[0].Parameters.GetProperty("modelProvider").GetString());
        Check.Equal(false, fake.Requests[0].Parameters.GetProperty("includeHidden").GetBoolean());
        Check.Equal("fixture-visible", models[0].Model);
        Check.Equal("Visible Model", models[0].DisplayName);
        Check.Equal("Synthetic visible model", models[0].Description);
        Check.Equal("medium", models[0].DefaultReasoningEffort.Id);
        Check.Sequence(new[] { "medium", "high" }, models[0].SupportedReasoningEfforts.Select(option => option.Effort.Id));
        Check.Equal("priority", models[0].SupportedServiceTiers.Single().Id);
        Check.Sequence(new[] { "text", "image", "audio" }, models[0].InputModalities);
        Check.Equal("future-effort", models[1].DefaultReasoningEffort.Id);
        Check.Sequence(new[] { "text", "image" }, models[1].InputModalities);
        Check.Equal(0, models[1].SupportedServiceTiers.Count);
    }

    internal static async Task SupportsExplicitHiddenDiscoveryAndDetectsCursorLoops()
    {
        var page = TestData.JsonFixture("models-first.json");
        var fake = new FakeRpc(page, TestData.JsonFixture("models-second.json"));
        var models = await new CodexModels(fake).ListModelsAsync(includeHidden: true);
        Check.Equal(true, models.Single(model => model.Id == "entry-hidden").Hidden);
        Check.Equal(true, fake.Requests[0].Parameters.GetProperty("includeHidden").GetBoolean());

        var looping = new CodexModels(new FakeRpc(page, page));
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => looping.ListModelsAsync());
        Check.Equal(CodexProtocolError.InvalidPayload, error.Kind);
    }

    internal static async Task ParsesSparseQuotaRead()
    {
        var fake = new FakeRpc(
            TestData.Json("""{"rateLimits":{"primary":{"usedPercent":5}},"rateLimitResetCredits":{"availableCount":1}}"""),
            TestData.Json("""{"rateLimits":{},"rateLimitResetCredits":{"availableCount":0,"credits":[]}}"""));
        using var quota = new CodexQuota(fake);
        var snapshot = await quota.ReadQuotaAsync();
        Check.Equal("account/rateLimits/read", fake.Requests.Single().Method);
        Check.Equal(JsonValueKind.Null, fake.Requests.Single().Parameters.ValueKind);
        Check.Equal(null, snapshot.OrdinaryUsageAllowed);
        Check.Equal(null, snapshot.RateLimits.Secondary);
        Check.Equal(null, snapshot.RateLimits.Primary!.ResetsAt);
        Check.Equal(null, snapshot.RateLimits.Primary.WindowDurationMinutes);
        Check.Equal(null, snapshot.RateLimits.Credits);
        Check.Equal(null, snapshot.RateLimits.SpendControlReached);
        Check.Equal(0, snapshot.RateLimitsByLimitId.Count);
        Check.Equal(1L, snapshot.ResetCredits!.AvailableCount);
        Check.Equal(null, snapshot.ResetCredits.Credits);

        var second = await quota.ReadQuotaAsync();
        Check.Equal(null, second.RateLimits.Primary);
        Check.Equal(0, second.ResetCredits!.Credits!.Count);
    }

    internal static async Task ParsesCreditBalanceAndResetDetails()
    {
        var fake = new FakeRpc(TestData.JsonFixture("quota.json"),
            TestData.Json("""{"rateLimits":{"credits":{"balance":"0.12345678901234567890123456789","hasCredits":true,"unlimited":false}}}"""),
            TestData.Json("""{"rateLimits":{"credits":{"balance":"unavailable","hasCredits":true,"unlimited":false}}}"""));
        using var quota = new CodexQuota(fake);
        var snapshot = await quota.ReadQuotaAsync();
        Check.Equal(false, snapshot.OrdinaryUsageAllowed);
        Check.Equal(1234567890.123456789012345678m, snapshot.RateLimits.Credits!.Amount);
        Check.Equal("1234567890.123456789012345678", snapshot.RateLimits.Credits.ReportedAmount);
        Check.Equal(true, snapshot.RateLimits.Credits.HasCredits);
        Check.Equal(false, snapshot.RateLimits.Credits.Unlimited);
        Check.Equal(100, snapshot.RateLimits.Primary!.UsedPercent);
        Check.Equal(300L, snapshot.RateLimits.Primary.WindowDurationMinutes);
        Check.Equal(DateTimeOffset.FromUnixTimeSeconds(1796250000), snapshot.RateLimits.Primary.ResetsAt);
        Check.Equal(35, snapshot.RateLimits.Secondary!.UsedPercent);
        Check.Equal(true, snapshot.RateLimits.SpendControlReached);
        Check.Equal(20, snapshot.RateLimits.IndividualLimit!.RemainingPercent);
        Check.Equal("fixture-visible", snapshot.RateLimitsByLimitId["example-model"].NormalModelSlug);
        Check.Equal(2L, snapshot.ResetCredits!.AvailableCount);
        var resetCredit = snapshot.ResetCredits.Credits!.Single();
        Check.Equal(RateLimitResetType.CodexRateLimits, resetCredit.ResetType);
        Check.Equal(RateLimitResetCreditStatus.Available, resetCredit.Status);
        Check.Equal(DateTimeOffset.FromUnixTimeSeconds(1796350000), resetCredit.ExpiresAt);

        var precise = await quota.ReadQuotaAsync();
        Check.Equal(null, precise.RateLimits.Credits!.Amount);
        Check.Equal("0.12345678901234567890123456789", precise.RateLimits.Credits.ReportedAmount);
        fake.Notify("account/rateLimits/updated",
            """{"rateLimits":{"credits":{"hasCredits":true,"unlimited":false}}}""");
        Check.Equal(precise.RateLimits.Credits, quota.Latest!.RateLimits.Credits);

        var error = await Check.ThrowsAsync<CodexProtocolException>(() => quota.ReadQuotaAsync());
        Check.Equal(CodexProtocolError.InvalidPayload, error.Kind);
        Check.Equal(precise.RateLimits.Credits, quota.Latest!.RateLimits.Credits);
    }

    internal static async Task MergesSparseQuotaNotificationsInWireOrder()
    {
        var fake = new FakeRpc(TestData.JsonFixture("quota.json"), TestData.Json("""{"rateLimits":{}}"""));
        using var quota = new CodexQuota(fake);
        var snapshot = await quota.ReadQuotaAsync();
        fake.Notify("account/rateLimits/updated",
            """{"rateLimits":{"primary":{"usedPercent":15},"credits":null,"spendControlReached":null}}""");
        var merged = quota.Latest!;
        Check.Equal(15, merged.RateLimits.Primary!.UsedPercent);
        Check.Equal(snapshot.RateLimits.Primary!.ResetsAt, merged.RateLimits.Primary.ResetsAt);
        Check.Equal(snapshot.RateLimits.Secondary, merged.RateLimits.Secondary);
        Check.Equal(snapshot.RateLimits.Credits, merged.RateLimits.Credits);
        Check.Equal(snapshot.RateLimits.SpendControlReached, merged.RateLimits.SpendControlReached);
        Check.Equal(snapshot.ResetCredits, merged.ResetCredits);
        Check.Equal(false, merged.OrdinaryUsageAllowed);
        Check.Equal(15, merged.RateLimitsByLimitId["codex"].Primary!.UsedPercent);

        fake.Notify("account/rateLimits/updated",
            """{"rateLimits":{"limitId":"example-model","primary":{"usedPercent":72},"spendControlReached":false}}""");
        merged = quota.Latest!;
        Check.Equal(15, merged.RateLimits.Primary!.UsedPercent);
        Check.Equal("fixture-visible", merged.RateLimitsByLimitId["example-model"].NormalModelSlug);
        Check.Equal(72, merged.RateLimitsByLimitId["example-model"].Primary!.UsedPercent);
        Check.Equal(false, merged.RateLimitsByLimitId["example-model"].SpendControlReached);

        await quota.ReadQuotaAsync();
        Check.Equal(null, quota.Latest!.OrdinaryUsageAllowed);
        Check.Equal(null, quota.Latest.ResetCredits);
        Check.Equal(0, quota.Latest.RateLimitsByLimitId.Count);
        fake.Notify("account/updated", "{}");
        Check.Equal(null, quota.Latest);

        await using var provider = await CodexProvider.ConnectAsync(TestData.Options());
        var full = await provider.ReadQuotaAsync();
        Check.Equal(100, full.RateLimits.Primary!.UsedPercent);
        await provider.ListModelsAsync(); // The server writes its quota update before this response.
        Check.Equal(70, provider.LatestQuota!.RateLimits.Primary!.UsedPercent);
        Check.Equal(full.ResetCredits, provider.LatestQuota.ResetCredits);
    }

    internal static async Task ChecksProviderHealthThroughAppServer()
    {
        await using var provider = await CodexProvider.ConnectAsync(TestData.Options());
        Check.Equal(true, provider.Capabilities.SupportsAgentExecution);
        Check.Equal(ProviderHealthStatus.Healthy, (await provider.CheckHealthAsync()).Status);
        await provider.DisposeAsync();
        Check.Equal(ProviderHealthStatus.Unavailable, (await provider.CheckHealthAsync()).Status);
    }

    internal static async Task DisposedProviderCannotLaunchExecution()
    {
        using var directory = new TestDirectory();
        await using var provider = await CodexProvider.ConnectAsync(TestData.Options());
        await provider.DisposeAsync();

        var request = new ExecutionRequest("Fixture prompt", "fixture-success", new ReasoningEffort("high"), directory.Path);
        await Check.ThrowsAsync<ObjectDisposedException>(() => provider.ExecuteAsync(request));
        Check.Equal(false, File.Exists(Path.Combine(directory.Path, "exec-args.json")));
    }

    private sealed class FakeRpc(params JsonElement[] responses) : ICodexRpc
    {
        private readonly Queue<JsonElement> pending = new(responses);
        internal List<(string Method, JsonElement Parameters)> Requests { get; } = [];
        public event Action<string, JsonElement>? NotificationReceived;

        public Task<T> RequestAsync<T>(
            string method, object? parameters, Func<JsonElement, T> project, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((method, JsonSerializer.SerializeToElement(parameters)));
            return Task.FromResult(project(pending.Dequeue()));
        }

        internal void Notify(string method, string payload) =>
            NotificationReceived?.Invoke(method, TestData.Json(payload));
    }
}
