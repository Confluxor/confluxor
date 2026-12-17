using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var key = signer.ExportSubjectPublicKeyInfo();
var now = DateTimeOffset.UtcNow;
var hash = new string('A', 64);
var privateDocument = new QualifiedGateway.Document(5, "dedicated-subscription-v1",
    "fixture-chat", "fixture-small", "subscription", "https://localhost:41234/v1/dedicated-subscription",
    hash, "fixture-chat", "outside", QualifiedGateway.PersonalSubscriptionPolicy, true, true,
    hash, null, 1, "fixture-version", "USD", 0, null, 4096, 4096, 1024, 4096, now,
    now.AddSeconds(59), now.AddMinutes(2),
    [new("first", "v1", now, 1, 100, true), new("second", "v1", now, 1, 100, true)],
    ModelRevision: "fixture-revision", TransportPolicy: "tls13")
{
    DedicatedSubscription = new(hash, hash),
    SubscriptionInputLimits = new(2000, 16384)
};

var personal = Load(privateDocument, true);
Check(personal.UsesPersonalSubscription && personal.Quota is null,
    "signed personal receiver qualification carries no financial observation");
Reject(() => Load(privateDocument, false), "managed reader rejects the personal policy");
Reject(() => Load(privateDocument with { ModelRevision = null }, true), "model revision required");
Reject(() => Load(privateDocument with { StatusExpiresAt = now.AddSeconds(61) }, true), "fresh status required");
Reject(() => Load(privateDocument with { Endpoint = "https://example.invalid/v1/dedicated-subscription" }, true), "loopback required");
Reject(() => Load(privateDocument with { MaximumUsd = 1 }, true), "personal qualification cannot attach monetary funding");
var strict = privateDocument with
{
    Enforcement = "entitlement-only-v2",
    Entitlement = new("fixture-window", 1, 60, now.AddMinutes(1), true, false)
};
Check(Load(strict, false).Quota is not null, "strict receiver retains ordinary quota evidence");
Reject(() => Load(strict with { Entitlement = null }, true), "personal receiver cannot silently downgrade a strict qualification");
Reject(() => Load(privateDocument with { Entitlement = strict.Entitlement }, true), "mixed policy evidence refused");
Check(personal.ReviewedRuntimeVersion != Load(strict, false).ReviewedRuntimeVersion,
    "same-sender policy substitution changes the pinned runtime identity");
Reject(() => { personal.Register(new ProviderRegistry()); return personal; },
    "receiver qualification alone cannot enable Worker admission");
return 0;

QualifiedGateway Load(QualifiedGateway.Document document, bool receiver)
{
    var payload = JsonSerializer.SerializeToUtf8Bytes(document, QualifiedGateway.Json);
    var signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    var envelope = new QualifiedGateway.Envelope(1, "ES256", payload, signature);
    return QualifiedGateway.Load(JsonSerializer.SerializeToUtf8Bytes(envelope, QualifiedGateway.Json), key, null, null,
        personalReceiver: receiver);
}
static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}
static void Reject(Func<QualifiedGateway> load, string name)
{
    try { _ = load(); }
    catch (InvalidDataException) { Console.WriteLine($"PASS {name}"); return; }
    throw new InvalidOperationException(name);
}
