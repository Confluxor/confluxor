using System.Net;
using System.Security.Cryptography.X509Certificates;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Transport;
using Orchestrix.Worker.Workflows;

if (args is ["--native-exception", var phase, var lineage, var port, var registry])
{
    await ExceptionLifecycleChecks.RunAsync(phase, lineage, port, registry);
    return;
}

if (args is [var endpoint, var certificate, var root, var outcome])
{
    using var leaf = X509Certificate2.CreateFromPem(File.ReadAllText(certificate));
    using var trust = X509Certificate2.CreateFromPem(File.ReadAllText(root));
    var target = new Uri(endpoint);
    var pin = outcome == "wrong-pin" ? new string('0', 64) : leaf.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
    using var client = new HttpClient(HybridCurlTransport.RequireConfigured().Handler(uri => uri == target, trust.RawData, pin))
    {
        Timeout = TimeSpan.FromSeconds(8)
    };
    byte[] body = "{\"fixture\":true}"u8.ToArray();
    using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new ByteArrayContent(body) };
    BedrockSignedTransport.Sign(request, body, "eu-west-2",
        new("SYNTHETICKEY", "synthetic-secret-key", "synthetic-session", null),
        new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero));
    request.Content.Headers.ContentType = new("application/json");
    try
    {
        using var response = await client.SendAsync(request);
        if (outcome != "success" || response.StatusCode != HttpStatusCode.OK ||
            await response.Content.ReadAsStringAsync() != "exact")
            throw new InvalidOperationException("Unexpected strict HTTPS result.");
    }
    catch (HttpRequestException) when (outcome != "success") { }
    Console.WriteLine("PASS strict HTTPS " + outcome);
    return;
}

var time = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
var seconds = time.ToUnixTimeSeconds().ToString();
var nonce = Guid.NewGuid();
bool Check(string? group, string? timestamp, string? target) =>
    HybridIngress.ValidEvidence("1", group, timestamp, nonce.ToString("D"), "POST", target,
        "POST", "/api?a=%2F", time, out var accepted, out var expiry) &&
    accepted == nonce && expiry == time.ToUnixTimeSeconds() + 20;
Assert(Check("X25519MLKEM768", seconds, "/api?a=%2F"), "ingress exact evidence");
Assert(!Check("X25519", seconds, "/api?a=%2F"), "ingress downgrade refusal");
Assert(!Check("X25519MLKEM768", (time.ToUnixTimeSeconds() - 21).ToString(), "/api?a=%2F"), "ingress stale refusal");
Assert(!Check("X25519MLKEM768", seconds, "/api?a=/"), "ingress request-target mismatch");

const string kex = "debug1: kex: algorithm: mlkem768x25519-sha256\n";
const string complete = "debug1: SSH2_MSG_NEWKEYS received\n";
const string authenticated = "Authenticated to fixture using \"publickey\".\n";
Assert(OpenSshHybridEvidence.Read(kex + complete + authenticated) == OpenSshHybridEvidence.Result.Verified, "SSH authenticated hybrid");
Assert(OpenSshHybridEvidence.Read(kex + complete + authenticated + kex + complete) == OpenSshHybridEvidence.Result.Verified, "SSH hybrid rekey");
Assert(OpenSshHybridEvidence.Read(kex + complete + authenticated + kex) == OpenSshHybridEvidence.Result.Pending, "SSH incomplete rekey");
Assert(OpenSshHybridEvidence.Read(kex + complete + authenticated + "debug1: kex: algorithm: curve25519-sha256\n")
    == OpenSshHybridEvidence.Result.Refused, "SSH rekey downgrade");
Assert(OpenSshHybridEvidence.Read(authenticated) == OpenSshHybridEvidence.Result.Refused, "SSH missing key exchange");
IngressAndEpochChecks.Run(Assert);
EligibilityChecks.Run(Assert);
Console.WriteLine("Strict transport, epoch and eligibility checks: 28 passed, 0 failed, 0 skipped.");

static void Assert(bool allowed, string label)
{
    if (!allowed) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}
