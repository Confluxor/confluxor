using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;

const string provider = "fixture";
const string model = "fixture-model";
if (args is ["qualify", var directory, var endpoint, var certificate, var root, var transport])
{
    if (new Uri(endpoint) is not { IsLoopback: true, Scheme: "https" })
        throw new ArgumentException("The independent provider fixture requires a loopback HTTPS peer.");
    var now = DateTimeOffset.UtcNow;
    using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllBytes(Path.Combine(directory, "qualification-key.der"), signing.ExportSubjectPublicKeyInfo());
    var evidence = new QualifiedGateway.Document(1, "orchestrix-inference-v1", provider, model, "local", endpoint,
        certificate, "fixture", "inside", "contained-offline-v1", true, true, new string('A', 64), 256, 1,
        "fixture-v1", "USD", 0, null, 4096, 4096, 128, 512, now, now.AddMinutes(5), now.AddMinutes(10),
        [new("first", "v1", now, 1, 5, true), new("second", "v1", now, 1, 5, true)],
        TlsRootDer: File.ReadAllBytes(root), TransportPolicy: transport);
    var payload = JsonSerializer.SerializeToUtf8Bytes(evidence, QualifiedGateway.Json);
    var signature = signing.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    File.WriteAllBytes(Path.Combine(directory, "qualification.json"),
        JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", payload, signature), QualifiedGateway.Json));
    return;
}
if (args is not ["run", var files, var marker, var approved, var manifest] || !Console.IsInputRedirected)
    throw new ArgumentException("An exact synthetic credential epoch and private command pipe are required.");
var epoch = new CredentialEpochFence(marker, approved);
var gateway = QualifiedGateway.Load(Path.Combine(files, "qualification.json"),
    Path.Combine(files, "qualification-key.der"), TimeProvider.System, epoch.Current);
if (!gateway.Endpoint.IsLoopback) throw new InvalidOperationException("Unexpected external endpoint.");
var credentials = new ProviderEpochCredentials(epoch, manifest, files);
credentials.RequireCoverage([gateway]);
await using var registry = new ProviderRegistry();
gateway.Register(registry, credentials);
var selected = registry.ListRegistered().Single().Capabilities;
var adapter = new GatewayInferenceProvider(gateway, selected) { EpochCredentials = credentials };
Console.WriteLine("ready");
while (await Console.In.ReadLineAsync() is { } command)
{
    if (command != "observe") throw new ArgumentException("Unknown fixture command.");
    var request = ExecutionRequest.ForPureInference("synthetic", model, TimeSpan.FromSeconds(6)) with
        { AuthorityExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1) };
    // Assign the synthetic scheduler scope in the same way as the existing provider-epoch fixture.
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request,
        new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision"));
    var result = await adapter.ExecuteAsync(request, new(ExecutionMode.PureInference), null);
    Console.WriteLine(result.Status);
}
