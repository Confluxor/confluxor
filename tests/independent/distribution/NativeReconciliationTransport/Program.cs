using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var directory = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetFullPath(Path.GetTempPath());
var root = Directory.CreateDirectory(Path.Combine(directory, "confluxor-reconciliation-egress-" + Guid.NewGuid().ToString("N")));
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(root.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var native = new NativeInferenceRoute("reconciliation-fence", NativeInferenceRoute.Responses, "fixture-model-v1",
        "api-key", 16_384, 4_096, 30);
    var fixture = QualifiedGatewayFixture.Write(root.FullName, now, provider: native.Id, model: native.Model,
        change: document =>
        {
            document["version"] = 4;
            document["contract"] = "bounded-native-inference-v1";
            document["native"] = JsonSerializer.SerializeToNode(native, QualifiedGateway.Json);
            document["instrumentPublicKey"] = Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo());
        });
    var clock = new FixtureClock(now);
    bool credentialCurrent = true;
    bool qualified = true;
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock, () => credentialCurrent);
    gateway.RequireModelQualification(() => qualified);
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities);
    var dispatch = Guid.NewGuid();
    var exact = NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, dispatch);
    Check(provider.PermitsIssuerInvocation(gateway.Endpoint) &&
          !provider.PermitsIssuerInvocation(exact) && provider.PermitsIssuerReconciliation(exact, dispatch),
        "Initial issuer operations are bound to distinct exact endpoints");
    Pass("Acquisition and exact dispatch lookup use separate endpoint predicates");

    qualified = false;
    Check(!provider.PermitsIssuerInvocation(gateway.Endpoint) &&
          provider.PermitsIssuerReconciliation(exact, dispatch),
        "Model withdrawal fences new acquisition while keeping the signed final-charge read");
    Pass("Withdrawn model authority permits only the already-issued dispatch lookup");

    Check(!provider.PermitsIssuerReconciliation(exact, Guid.NewGuid()) &&
          !provider.PermitsIssuerReconciliation(exact, Guid.Empty) &&
          !provider.PermitsIssuerReconciliation(gateway.Endpoint, dispatch) &&
          !provider.PermitsIssuerReconciliation(new Uri(exact.AbsoluteUri + "?anything=1"), dispatch) &&
          !provider.PermitsIssuerReconciliation(new Uri(exact.AbsoluteUri + "#elsewhere"), dispatch) &&
          !provider.PermitsIssuerReconciliation(new UriBuilder(exact) { Host = "outside.invalid" }.Uri, dispatch),
        "Neither the dispatch nor the pinned issuer path, authority or URI can widen");
    Pass("Mismatched dispatch and modified lookup destinations denied");

    credentialCurrent = false;
    Check(!provider.PermitsIssuerReconciliation(exact, dispatch), "Withdrawing issuer credentials closes reconciliation egress");
    credentialCurrent = true;
    clock.Now = gateway.ExpiresAt;
    Check(!provider.PermitsIssuerReconciliation(exact, dispatch), "Expired issuer evidence closes reconciliation egress");
    Pass("Withdrawn issuer credentials and expired evidence deny even the exact lookup");

    Console.WriteLine("Native reconciliation transport: 4 passed, 0 failed, 0 skipped.");
}
finally { root.Delete(recursive: true); }

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
}

static void Pass(string label) => Console.WriteLine($"PASS {label}");

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
