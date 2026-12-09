using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

internal static class PhysicalTlsCheck
{
    internal static async Task RunAsync(bool withdraw, CancellationToken token)
    {
        using var rsa = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=api.atlassian.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("api.atlassian.com");
        certificateRequest.CertificateExtensions.Add(san.Build());
        using var certificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endPoint = listener.LocalEndpoint;
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = (context, ct) => WorkSourceTransport.ConnectAsync(context,
                (socket, _, connect) => socket.ConnectAsync(endPoint, connect), ct),
            PlaintextStreamFilter = WorkSourceTransport.AuthorizePlaintextAsync,
            SslOptions = new()
            {
                AllowTlsResume = false,
                RemoteCertificateValidationCallback = (_, presented, _, _) =>
                    presented != null && presented.GetCertHashString(HashAlgorithmName.SHA256) == certificate.GetCertHashString(HashAlgorithmName.SHA256)
            }
        };
        using var http = new WorkSourceTransport.CompatibleClient(handler);
        var storage = new Boundary(null);
        var workspace = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var key = new WorkSourceKey(workspace, Guid.NewGuid(), "tls-fixture");
        var registration = new WorkSourceRegistration(key, "tls-binding", TimeSpan.FromMinutes(5), [admin]);
        await storage.TransactAsync(tx => { tx.BootstrapWorkspace(workspace, admin); return true; }, token);
        var source = new JiraIssueSource(http, new AuthenticationHeaderValue("Bearer", "synthetic-loopback-only"),
            TimeProvider.System, Guid.NewGuid(), "synthetic", "17");
        var backlog = new WorkSourceBacklog(storage, [new(registration, source)], TimeProvider.System) { RequireInvocationAuthority = true };
        await backlog.InitializeAsync(token);

        var sync = backlog.SyncAsync(key, admin, token);
        using var socket = await listener.AcceptTcpClientAsync(token);
        if (withdraw) await storage.TransactAsync(tx => { tx.ConfigureWorkSources([]); return true; }, token);
        using var tls = new SslStream(socket.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate, ApplicationProtocols = [SslApplicationProtocol.Http11], AllowTlsResume = false
        }, token);

        using var request = new MemoryStream();
        var buffer = new byte[4096];
        try
        {
            while (request.Length < buffer.Length)
            {
                var count = await tls.ReadAsync(buffer, token);
                if (count == 0) break;
                request.Write(buffer, 0, count);
                if (request.GetBuffer().AsSpan(0, (int)request.Length).EndsWith("\r\n\r\n"u8)) break;
            }
        }
        catch (IOException) when (withdraw) { }
        if (!withdraw)
        {
            var wire = Encoding.ASCII.GetString(request.ToArray());
            if (!wire.StartsWith("GET /ex/jira/", StringComparison.Ordinal) ||
                !wire.Contains("\r\nAuthorization: Bearer synthetic-loopback-only\r\n", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fixture did not receive the exact authorized stock request.");
            var body = """{"issues":[],"isLast":true}""";
            var response = FormattableString.Invariant($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
            await tls.WriteAsync(Encoding.ASCII.GetBytes(response), token);
        }
        else if (request.Length != 0) throw new InvalidOperationException("The peer received HTTP request bytes after source withdrawal.");
        var result = await sync;
        if (result.Status != (withdraw ? SchedulingStatus.Denied : SchedulingStatus.Applied))
            throw new InvalidOperationException("Unexpected socket fixture source status.");
    }
}
