using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Orchestrix.Worker.Management;

var state = Directory.CreateTempSubdirectory("ingress-epoch-");
var marker = Path.Combine(state.FullName,"epoch.json");
using var old = new Pair("old");
using var next = new Pair("new");
var count = 0;
try
{
    var oldEpoch = Set(1, old);
    using (var ingress = Open(old, old, oldEpoch))
    {
        Check(Admits(ingress, old.Leaf));
        Check(!Admits(ingress, next.Leaf));
        File.WriteAllText(marker,"{\"version\":1,\"generation\":2,\"phase\":\"fenced\"}");
        Check(!Admits(ingress, old.Leaf));
        var active = Set(2, next);
        Check(!Admits(ingress, old.Leaf));
        Check(Refuses(() => Open(old, next, active)));
        Check(Refuses(() => Open(next, old, active)));
    }
    using (var replacement = Open(next, next, Existing()))
    {
        Check(!Admits(replacement, old.Leaf));
        Check(Admits(replacement, next.Leaf));
        Set(3, old);
        Check(!Admits(replacement, next.Leaf));
    }
    using (var rollback = Open(old, old, Existing()))
    {
        Check(Admits(rollback, old.Leaf));
        Check(!Admits(rollback, next.Leaf));
    }
    if (args is ["--versions"])
    {
        const string rootOption = "ORCHESTRIX_MANAGEMENT_INGRESS_VERSIONS";
        const string peerOption = "ORCHESTRIX_MANAGEMENT_INGRESS_CLIENT_SHA256";
        Environment.SetEnvironmentVariable(rootOption,state.FullName);
        try
        {
            void Stage(Pair pair,CredentialEpochFence epoch)
            {
                var directory=Directory.CreateDirectory(Path.Combine(state.FullName,epoch.ArtifactPin("ingress-trust")));
                File.WriteAllText(Path.Combine(directory.FullName,"root.pem"),pair.Root.ExportCertificatePem());
                File.WriteAllText(Path.Combine(directory.FullName,"trust.txt"),Descriptor(pair));
            }
            var first=Set(4,old);
            Stage(old,first);
            using(var running=EpochArtifactMount.OpenIngress(8444,state.FullName,first))
            {
                Check(Admits(running,old.Leaf) && !Admits(running,next.Leaf));
                Set(5,next);
                Check(!Admits(running,old.Leaf));
            }
            var second=Existing();
            Stage(next,second);
            using(var mounted=EpochArtifactMount.OpenIngress(8444,state.FullName,second))
                Check(Admits(mounted,next.Leaf) && !Admits(mounted,old.Leaf));
            var directory=Path.Combine(state.FullName,second.ArtifactPin("ingress-trust"));
            File.WriteAllText(Path.Combine(directory,"root.pem"),old.Root.ExportCertificatePem());
            Check(Refuses(()=>EpochArtifactMount.OpenIngress(8444,state.FullName,second)));
            Stage(next,second);
            File.WriteAllText(Path.Combine(directory,"trust.txt"),Descriptor(old));
            Check(Refuses(()=>EpochArtifactMount.OpenIngress(8444,state.FullName,second)));
            var restored=Set(6,old);
            Environment.SetEnvironmentVariable(peerOption,new string('a',64));
            Check(Refuses(()=>EpochArtifactMount.OpenIngress(8444,state.FullName,restored)));
            Environment.SetEnvironmentVariable(peerOption,null);
            using var rollback=EpochArtifactMount.OpenIngress(8444,state.FullName,restored);
            Check(Admits(rollback,old.Leaf) && !Admits(rollback,next.Leaf));
        }
        finally
        {
            Environment.SetEnvironmentVariable(rootOption,null);
            Environment.SetEnvironmentVariable(peerOption,null);
        }
    }
    Console.WriteLine($"Ingress epoch checks: {count} passed, 0 failed, 0 skipped.");
}
finally { state.Delete(true); }

void Check(bool value)
{
    if (!value) throw new InvalidDataException($"Ingress epoch assertion {count+1}.");
    count++;
}
static bool Refuses(Func<HybridIngress> open)
{
    try { using var unused = open(); return false; }
    catch (InvalidOperationException) { return true; }
}
HybridIngress Open(Pair root, Pair peer, CredentialEpochFence fence)
{
    var pem = Path.Combine(state.FullName,"root.pem");
    File.WriteAllText(pem,root.Root.ExportCertificatePem());
    return new(8444,state.FullName,pem,peer.Leaf.GetCertHashString(HashAlgorithmName.SHA256),fence);
}
static bool Admits(HybridIngress ingress, X509Certificate2 client)
{
    var listener = new HttpsConnectionAdapterOptions();
    ingress.Configure(listener, client, null);
    return listener.ClientCertificateValidation!(client,null,System.Net.Security.SslPolicyErrors.None);
}
CredentialEpochFence Existing() => new(marker,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(marker))));
CredentialEpochFence Set(int generation, Pair pair)
{
    var lines = Descriptor(pair);
    File.WriteAllBytes(marker,JsonSerializer.SerializeToUtf8Bytes(new { version=1,generation,phase="active",artifacts=
        new Dictionary<string,string> { ["ingress-trust"]=Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(lines))) } }));
    return Existing();
}

static string Descriptor(Pair pair) => $"orchestrix-ingress-trust-v1\n{pair.Root.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()}\n" +
        pair.Leaf.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()+"\n";

sealed class Pair : IDisposable
{
    public X509Certificate2 Root { get; }
    public X509Certificate2 Leaf { get; }
    public Pair(string name)
    {
        var now = DateTimeOffset.UtcNow;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ca = new CertificateRequest("CN="+name+"-ca",key,HashAlgorithmName.SHA256);
        ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        ca.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        var signer = X509SignatureGenerator.CreateForECDsa(key);
        Root = ca.Create(ca.SubjectName,signer,now.AddHours(-1),now.AddHours(2),[1]);
        using var clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN="+name+"-hop",clientKey,HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.2") },true));
        Leaf = req.Create(ca.SubjectName,signer,now.AddMinutes(-30),now.AddHours(1),[2]);
    }
    public void Dispose() { Leaf.Dispose(); Root.Dispose(); }
}
