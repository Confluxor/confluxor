using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

internal static class PhysicalTlsCheck
{
    internal static async Task RunAsync(int port, string certificatePath, bool withdraw, CancellationToken token)
    {
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(certificatePath));
        var pin = certificate.GetCertHash(HashAlgorithmName.SHA256);
        var storage = new Boundary(null);
        var workspace = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var key = new WorkSourceKey(workspace, Guid.NewGuid(), "tls-fixture");
        var registration = new WorkSourceRegistration(key, "tls-binding", TimeSpan.FromMinutes(5), [admin]);
        await storage.TransactAsync(tx => { tx.BootstrapWorkspace(workspace, admin); return true; }, token);

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = (context, ct) => WorkSourceTransport.ConnectAsync(context, async (socket, _, connect) =>
            {
                await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), connect);
                if (withdraw) await storage.TransactAsync(tx => { tx.ConfigureWorkSources([]); return true; }, connect);
            }, ct),
            PlaintextStreamFilter = WorkSourceTransport.AuthorizePlaintextAsync,
            SslOptions = new()
            {
                AllowTlsResume = false,
                RemoteCertificateValidationCallback = (_, presented, _, errors) =>
                    presented != null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                    CryptographicOperations.FixedTimeEquals(presented.GetCertHash(HashAlgorithmName.SHA256), pin)
            }
        };
        using var http = new WorkSourceTransport.CompatibleClient(handler);
        var source = new JiraIssueSource(http, new AuthenticationHeaderValue("Bearer", "synthetic-loopback-only"),
            TimeProvider.System, Guid.NewGuid(), "synthetic", "17");
        var backlog = new WorkSourceBacklog(storage, [new(registration, source)], TimeProvider.System) { RequireInvocationAuthority = true };
        await backlog.InitializeAsync(token);
        var result = await backlog.SyncAsync(key, admin, token);
        if (result.Status != (withdraw ? SchedulingStatus.Denied : SchedulingStatus.Applied))
            throw new InvalidOperationException("Unexpected stock TLS fixture source status.");
    }
}
