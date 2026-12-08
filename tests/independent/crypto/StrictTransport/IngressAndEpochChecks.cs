using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Worker.Management;

internal static class IngressAndEpochChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("ox-ingress-check-");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var ca = new CertificateRequest("CN=synthetic-authority", signingKey, HashAlgorithmName.SHA256);
            ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            ca.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            var now = DateTimeOffset.UtcNow;
            var signer = X509SignatureGenerator.CreateForECDsa(signingKey);
            using var root = ca.Create(ca.SubjectName, signer, now.AddHours(-1), now.AddHours(1), [2]);
            using var ingressKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=synthetic-ingress", ingressKey, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.2") }, true));
            using var client = request.Create(ca.SubjectName, signer, now.AddMinutes(-30), now.AddMinutes(30), [1]);
            var rootPath = Path.Combine(directory.FullName, "root.pem");
            File.WriteAllText(rootPath, root.ExportCertificatePem());
            var pin = client.GetCertHashString(HashAlgorithmName.SHA256);
            var accepted = Request(Guid.NewGuid(), client);
            using (var ingress = new HybridIngress(8444, directory.FullName, rootPath, pin))
            {
                check(!ingress.Admit(Request(Guid.NewGuid(), root)), "ingress forged client certificate");
                check(!ingress.Admit(Request(Guid.NewGuid(), client, 8443)), "ingress evidence on direct listener");
                check(ingress.Admit(accepted), "ingress pinned client and durable intent");
                check(!ingress.Admit(accepted), "ingress duplicate request");
            }
            using (var restarted = new HybridIngress(8444, directory.FullName, rootPath, pin))
            {
                check(!restarted.Admit(accepted), "ingress replay after restart");
                check(restarted.Admit(Request(Guid.NewGuid(), client)), "ingress fresh request after restart");
            }

            var artifact = Path.Combine(directory.FullName, "epoch.json");
            byte[] active = Encoding.ASCII.GetBytes("{\"version\":1,\"generation\":1,\"phase\":\"active\"}");
            File.WriteAllBytes(artifact, active);
            var fence = new CredentialEpochFence(artifact, Convert.ToHexString(SHA256.HashData(active)));
            check(fence.Current(), "credential epoch current");
            File.WriteAllText(artifact, "{\"version\":1,\"generation\":2,\"phase\":\"fenced\"}");
            check(!fence.Current(), "credential withdrawal fences the old process");
            File.WriteAllBytes(artifact, active);
            check(!fence.Current(), "credential replay cannot reopen a fenced process");

            using var queue = new QueueState(directory.FullName, 2);
            queue.Start();
            var operation = Guid.NewGuid();
            var policy = new string('a', 64);
            check(queue.Submit(operation, QueueActor.ManagementSubmitter, Guid.NewGuid(), policy) == 202, "queue durable admission");
            check(queue.Submit(operation, QueueActor.ManagementSubmitter, Guid.NewGuid(), policy) == 200, "queue idempotent submission");
            queue.ProcessOne(default);
            check(queue.Find(operation)?.State == "completed", "queue outcome remains bound to the admitted task");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static DefaultHttpContext Request(Guid nonce, X509Certificate2 client, int port = 8444)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Method = "POST";
        context.Connection.LocalPort = port;
        context.Connection.ClientCertificate = client;
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = "/api?x=%2F";
        context.Request.Headers["X-Orchestrix-Ingress-Version"] = "1";
        context.Request.Headers["X-Orchestrix-Ingress-Group"] = "X25519MLKEM768";
        context.Request.Headers["X-Orchestrix-Ingress-Method"] = "POST";
        context.Request.Headers["X-Orchestrix-Ingress-Target"] = "/api?x=%2F";
        context.Request.Headers["X-Orchestrix-Ingress-Nonce"] = nonce.ToString("D");
        context.Request.Headers["X-Orchestrix-Ingress-Time"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        return context;
    }
}
