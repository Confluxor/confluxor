using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;
using static Confluxor.Worker.Management.ProviderReadinessApi;

/// <summary>Uses the installed registry, catalog and signed route types instead of prepared facts.</summary>
internal static class CompositionChecks
{
    internal const string Provider = "gateway-fixture", Endpoint = "https://127.0.0.1:28443/v1/dispatch", Recipient = "private-recipient";
    internal static readonly string Certificate = new('A', 64);
    private static readonly ReservationLimits Ready = new(ReservationLimitState.Current, ReservationLimitState.NotRequired);

    internal static async Task RunAsync(Action<bool, string> check, string root)
    {
        await Rehearsal(check, root);
        SignedRoute(check);
        Credentials(check);
        InvalidConfiguration(check);
    }

    private static ProviderView View(ProviderFacts facts, CredentialState credential = CredentialState.Missing, DateTimeOffset? at = null) =>
        Evaluate(facts, true, null, new(credential), Ready, 0, at ?? DateTimeOffset.UtcNow);
    private static Check Row(ProviderView view, string name) => view.Checks.Single(item => item.Name == name);

    private static async Task Rehearsal(Action<bool, string> check, string root)
    {
        await using var registry = new ProviderRegistry();
        InstallationFacts facts;
        if (OperatingSystem.IsWindows())
        {
            // The catalog accepts only owner-restricted files on Windows, so the same registration is composed directly.
            Console.WriteLine("NOTE rehearsal catalog: registration only; the catalog file is not loaded on Windows");
            OfflineEngineeringProvider.Register(registry);
            facts = FromInstallation(registry, true, _ => false, _ => OfflineEngineeringProvider.Model,
                provider => provider == StockEngineeringCatalog.RehearsalProvider, _ => null);
        }
        else
        {
            Console.WriteLine("NOTE rehearsal catalog: loaded from its file");
            var path = Path.Combine(root, "catalog.json");
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, profile = StockEngineeringCatalog.RehearsalProvider, workspace = Guid.NewGuid(), connection = Guid.NewGuid(),
                container = "fixture", repository = "repo", bareRepository = Directory.CreateDirectory(Path.Combine(root, "repo.git")).FullName,
                gitExecutable = Environment.ProcessPath, baseRevision = new string('a', 40), readPaths = new[] { "src/fixture.json" },
                writablePaths = Array.Empty<string>(), checks = Array.Empty<string>(), outputDirectory = Path.Combine(root, "results")
            }));
            var catalog = StockEngineeringCatalog.Load(path, new SubmissionChecks.MemoryScheduler(DateTimeOffset.UtcNow), TimeProvider.System);
            catalog.Register(registry);
            facts = FromInstallation(registry, true, _ => false, catalog.ConfiguredModel, catalog.RunsInProcess, catalog.CredentialRoute);
        }
        var item = facts.Providers.Single();
        var view = View(item);
        check(view.Status == Verified && new[] { "model-route", "model-qualification", "credential-custody", "transport", "live-provider-run" }
            .All(name => Row(view, name) is { Status: NotRequired, Reason: null, ExpiresAtUtc: null }),
            "the installed offline rehearsal needs no credential, endpoint or live run");
        check(View(item with { Available = false }) is { Status: Unavailable } disabled &&
            Row(disabled, "model-qualification").Reason == "qualification-missing", "a disabled in-process provider is still unavailable");
    }

    private static void SignedRoute(Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new Clock { Now = now };
        var qualified = true;
        var gateway = Route(now, clock);
        gateway.RequireModelQualification(() => qualified);
        var registry = new ProviderRegistry();
        gateway.Register(registry);
        ProviderFacts Facts() => FromInstallation(registry, true, _ => false, _ => gateway.Route.Model, _ => true, _ => gateway).Providers.Single();

        var view = View(Facts(), CredentialState.Verified, now);
        check(view.Status == LivePending && Row(view, "transport").Status == Verified && Row(view, "live-provider-run").Reason == "external-run-required",
            "an installed signed route is never treated as in-process and stays pending its live run");
        qualified = false;
        view = View(Facts(), CredentialState.Verified, now);
        check(view.Status == Unavailable && Row(view, "model-qualification").Reason == "qualification-missing" && Row(view, "transport").Status == Verified,
            "a withdrawn model qualification is not reported as a TLS fault");
        qualified = true;
        clock.Now = now.AddMinutes(4);
        view = View(Facts(), CredentialState.Verified, clock.Now);
        check(Row(view, "model-qualification") is { Status: Stale, Reason: "qualification-expired" } && Row(view, "transport").Status == Verified,
            "expired status evidence is not reported as a TLS fault");
        clock.Now = now.AddMinutes(6);
        check(Row(View(Facts(), CredentialState.Verified, clock.Now), "transport") is { Status: Stale, Reason: "route-expired" },
            "the installed TLS evidence expires with its route");
    }

    private static void Credentials(Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        var gateway = Route(now, new Clock { Now = now });
        check(ReadCredential(null, false, gateway, Provider, true).State == CredentialState.Missing, "an absent route binding reports no credential");
        Environment.SetEnvironmentVariable(gateway.CredentialVariable, "synthetic-secret");
        try
        {
            check(ReadCredential(null, false, gateway, Provider, true).State == CredentialState.Selected,
                "a present route binding is only selected, even for a custody reader");
            check(ReadCredential(null, true, gateway, Provider, true).State == CredentialState.Missing,
                "an environment binding never replaces configured custody");
        }
        finally { Environment.SetEnvironmentVariable(gateway.CredentialVariable, null); }
    }

    private static void InvalidConfiguration(Action<bool, string> check)
    {
        static bool Refused(Action load)
        {
            try { load(); return false; }
            catch (InvalidDataException) { return true; }
        }
        var now = DateTimeOffset.UtcNow;
        check(Refused(() => Route(now, new Clock { Now = now }, "http://127.0.0.1:28443/v1/dispatch")), "a route without TLS is refused at installation");
        NativeInferenceRoute Native(string region) => new("regional", NativeInferenceRoute.Converse, "fixture-model-v1", "scoped-aws", 1024, 128, 30)
            { Region = region };
        check(Refused(() => Native("cn-north-1").Validate()), "an unsupported region is refused at installation");
        var registry = new ProviderRegistry();
        var native = Native("us-east-1");
        native.Register(registry);
        var view = View(FromInstallation(registry, true, _ => false, _ => native.Model, _ => false, _ => null).Providers.Single());
        check(view.Status == Unavailable && Row(view, "model-route").Reason == "route-not-qualified" &&
            Row(view, "credential-custody").Reason == "credential-not-enrolled" && Row(view, "live-provider-run").Status == LivePending,
            "a configured regional model without qualified evidence is unavailable");
    }

    internal static QualifiedGateway Route(DateTimeOffset now, TimeProvider clock, string endpoint = Endpoint)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, contract = "orchestrix-inference-v1", provider = Provider, model = "model-v1", modelRevision = "reviewed-v1",
            funding = "local", endpoint, certificateSha256 = Certificate, recipient = Recipient, location = "inside",
            enforcement = "contained-offline-v1", healthy = true, modelReady = true, assessmentSha256 = new string('B', 64),
            localMemoryMiB = 256, maximumConcurrent = 1, priceVersion = "fixture-v1", currency = "USD", maximumUsd = 0,
            prepaidBalanceUsd = (decimal?)null, inputBytes = 4096, inputTokens = 4096, outputTokens = 128, outputBytes = 512,
            verifiedAt = now, statusExpiresAt = now.AddMinutes(3), expiresAt = now.AddMinutes(5),
            observations = new[] { "first", "second" }.Select(fixture => new { fixture, reviewVersion = "v1", reviewedAt = now,
                latencyMs = 1, totalTokens = 3, passed = true })
        });
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return QualifiedGateway.Load(JsonSerializer.SerializeToUtf8Bytes(new { version = 1, algorithm = "ES256", payload, signature }),
            key.ExportSubjectPublicKeyInfo(), clock, null);
    }

    internal sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
