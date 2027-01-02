using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Confluxor.CertificateLists;
using Confluxor.CredentialGuard;

/// <summary>
/// Offline checks of the guard's connections with revocation lists from a folder. "OpenAI" is a TLS server on this computer
/// whose made-up issuers only publish lists, as the real ones do. How a list itself is judged is checked with the Worker.
/// </summary>
internal static class ListChecks
{
    private const string RootList = "http://lists.example.test/root.crl", CaList = "http://lists.example.test/ca.crl";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static async Task<int> Run(string folder)
    {
        SignInChecks.Fixture = Path.GetFullPath(folder);
        using var pki = new Pki();
        await using var openAi = new Server(pki);

        // Connections
        await SignInChecks.Check("without the setting the guard refuses the issuer and sends nothing", async () =>
            SignInChecks.Require(await Renew(pki, openAi, null) == (RenewalResult.NotSent, 0), "sent"));
        await SignInChecks.Check("with both lists in the folder a renewal goes through", async () =>
            SignInChecks.Require(await Renew(pki, openAi, new(Lists(pki))) == (RenewalResult.Renewed, 1), "refused"));
        await SignInChecks.Check("a list that arrives or changes later counts for the next connection", async () =>
        {
            var lists = SignInChecks.Folder();
            var stored = new StoredCertificateLists(lists);
            SignInChecks.Require(await Renew(pki, openAi, stored) == (RenewalResult.NotSent, 0), "sent without lists");
            Put(lists, RootList, pki.List(pki.Root));
            Put(lists, CaList, pki.List(pki.Ca));
            SignInChecks.Require(await Renew(pki, openAi, stored) == (RenewalResult.Renewed, 1), "new lists unused");
            Put(lists, CaList, pki.List(pki.Ca, revoked: pki.Leaf));
            SignInChecks.Require(await Renew(pki, openAi, stored) == (RenewalResult.NotSent, 0), "old list used");
        });
        foreach (var (reason, change) in new (string, Action<string>)[]
        {
            ("the server's certificate is revoked", lists => Put(lists, CaList, pki.List(pki.Ca, revoked: pki.Leaf))),
            ("the issuer's certificate is revoked", lists => Put(lists, RootList, pki.List(pki.Root, revoked: pki.Ca))),
            ("a list has ended", lists => Put(lists, CaList, pki.List(pki.Ca, days: -1))),
            ("a list is stored for another address", lists => Put(lists, CaList, pki.List(pki.Root))),
            ("a list is unreadable", lists => Put(lists, CaList, "not a list"u8.ToArray())),
            ("the issuer's list is missing", lists => File.Delete(At(lists, RootList))),
            ("the guard may not read a list", lists => File.SetUnixFileMode(At(lists, CaList), UnixFileMode.None)),
            ("others may now add lists", lists => File.SetUnixFileMode(lists, Private | UnixFileMode.UserExecute | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)),
            ("the folder is gone", lists => Directory.Delete(lists, true))
        })
            await SignInChecks.Check($"when {reason}, nothing is sent", async () =>
            {
                var lists = Lists(pki);
                var stored = new StoredCertificateLists(lists); // Once, before the change, as the program does.
                change(lists);
                SignInChecks.Require(await Renew(pki, openAi, stored) == (RenewalResult.NotSent, 0), "sent");
            });
        await SignInChecks.Check("lists do not replace the other certificate checks", async () =>
        {
            var stored = new StoredCertificateLists(Lists(pki));
            SignInChecks.Require(await Renew(pki, openAi, stored, trusted: false) == (RenewalResult.NotSent, 0), "unknown root");
            SignInChecks.Require(await Renew(pki, openAi, stored, new("https://other.openai.com/")) == (RenewalResult.NotSent, 0), "wrong name");
        });

        // Settings
        await SignInChecks.Check("the folder's setting needs a full path and a sign-in", () =>
        {
            var settings = Path.Combine(SignInChecks.Folder(), "settings.json");
            GuardConfiguration Load(JsonObject content)
            {
                File.WriteAllText(settings, content.ToJsonString());
                File.SetUnixFileMode(settings, Private);
                return GuardConfiguration.Load(settings);
            }
            JsonObject All(string? lists) => new()
            {
                ["version"] = 1, ["ownerUserId"] = 501, ["senderUserId"] = 498, ["guardUserId"] = 499, ["socketDirectory"] = "/run/guard",
                ["signInDirectory"] = "/a", ["ownerApprovalKey"] = "k", ["proofKeyDirectory"] = "/b",
                ["proof"] = new JsonObject { ["deployment"] = Guid.NewGuid(), ["provider"] = "p", ["model"] = "m", ["routeSha256"] = "r",
                    ["destination"] = "d", ["senderDirectory"] = "s", ["tlsHelperFile"] = "t", ["networkLimitFile"] = "n" },
                ["revocationListDirectory"] = lists
            };
            SignInChecks.Require(Load(All("/lists")).RevocationListDirectory == "/lists" && Load(All(null)).RevocationListDirectory is null, "read");
            foreach (var wrong in new[] { "", "lists", "./lists" }) SignInChecks.Throws<InvalidDataException>(() => Load(All(wrong)));
            var alone = All("/lists");
            foreach (var name in new[] { "signInDirectory", "ownerApprovalKey", "proofKeyDirectory", "proof" }) alone.Remove(name);
            SignInChecks.Throws<InvalidDataException>(() => Load(alone));
        });

        // The whole guard
        await ServiceChecks.Run(pki);

        var (passed, failed) = SignInChecks.Result;
        Console.WriteLine($"Credential guard revocation lists: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>One renewal with the guard's real connection rules. Only the address and the trusted root are changed.</summary>
    private static async Task<(RenewalResult, int Requests)> Renew(Pki pki, Server openAi, StoredCertificateLists? lists, Uri? address = null, bool trusted = true)
    {
        var before = openAi.Requests;
        SocketsHttpHandler Transport()
        {
            var handler = GuardRenewal.Transport(openAi.Connect, lists is null ? null : lists.Read);
            if (!trusted) return handler;
            handler.SslOptions.CertificateChainPolicy!.TrustMode = X509ChainTrustMode.CustomRootTrust;
            handler.SslOptions.CertificateChainPolicy.CustomTrustStore.Add(pki.Root);
            return handler;
        }
        if (address is null) return ((await GuardRenewal.SendAsync(SignInChecks.Session(), TimeProvider.System, Transport)).Result, openAi.Requests - before);
        using var client = new HttpClient(Transport());
        try { using var answer = await client.GetAsync(address); return (RenewalResult.Renewed, openAi.Requests - before); }
        catch (HttpRequestException) { return (RenewalResult.NotSent, openAi.Requests - before); }
    }

    internal static string Lists(Pki pki)
    {
        var lists = SignInChecks.Folder();
        Put(lists, RootList, pki.List(pki.Root));
        Put(lists, CaList, pki.List(pki.Ca));
        return lists;
    }

    private static string At(string lists, string address) =>
        Path.Combine(lists, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address))) + ".crl");

    private static void Put(string lists, string address, byte[] list) => new StoredCertificateLists(lists).Save(new(address), list, default);

    internal sealed class Server : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly SslStreamCertificateContext context;
        private readonly Task serving;
        private int requests, connections;
        internal int Requests => Volatile.Read(ref requests);
        internal int Connections => Volatile.Read(ref connections);
        internal ConcurrentQueue<string> Seen { get; } = []; // Each request's method, path and kind of grant.
        internal Func<string, string, string>? Route { get; init; }

        internal Server(Pki pki)
        {
            context = SslStreamCertificateContext.Create(pki.Leaf, [pki.Ca], offline: true);
            listener.Start();
            serving = Serve();
        }

        internal async ValueTask<Stream> Connect(SocketsHttpConnectionContext _, CancellationToken token)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(listener.LocalEndpoint, token);
            return new NetworkStream(socket, ownsSocket: true);
        }

        private async Task Serve()
        {
            while (true)
                try
                {
                    using var peer = await listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref connections);
                    await using var tls = new SslStream(peer.GetStream());
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context });
                    using var reader = new StreamReader(tls, Encoding.ASCII);
                    if (await reader.ReadLineAsync() is not { } first) continue; // The client refused the certificate.
                    Interlocked.Increment(ref requests);
                    var length = 0;
                    while (await reader.ReadLineAsync() is { Length: > 0 } line)
                        if (line.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line[16..]);
                    var body = new char[length];
                    if (length > 0) await reader.ReadBlockAsync(body);
                    var (asked, sent) = (first.Replace(" HTTP/1.1", ""), new string(body));
                    Seen.Enqueue(asked + (Regex.Match(sent, "^grant_type=([a-z_]+)") is { Success: true } grant ? " " + grant.Groups[1].Value : ""));
                    var text = Route?.Invoke(asked, sent) ?? JsonSerializer.Serialize(new { access_token = "access-1", refresh_token = "refresh-1", token_type = "Bearer", expires_in = 7200, scope = SignInChecks.Scope });
                    await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {text.Length}\r\nConnection: close\r\n\r\n{text}"));
                }
                catch (Exception error) when (error is IOException or AuthenticationException) { }
                catch (Exception error) when (error is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
        }

        public async ValueTask DisposeAsync()
        {
            listener.Stop();
            await serving;
        }
    }

    /// <summary>A made-up root, issuer and server certificate. They name lists and no other source.</summary>
    internal sealed class Pki : IDisposable
    {
        private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
        internal X509Certificate2 Root { get; }
        internal X509Certificate2 Ca { get; }
        internal X509Certificate2 Leaf { get; }

        internal Pki()
        {
            Root = Issue("Made-up root", null, null);
            Ca = Issue("Made-up issuer", Root, RootList);
            Leaf = Issue("Made-up server", Ca, CaList, "auth.openai.com", "api.openai.com");
        }

        private X509Certificate2 Issue(string subject, X509Certificate2? issuer, string? list, params string[] hosts)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=" + subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(hosts.Length == 0, false, 0, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(hosts.Length == 0 ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature, true));
            if (hosts.Length > 0)
            {
                var names = new SubjectAlternativeNameBuilder();
                foreach (var host in hosts) names.AddDnsName(host);
                request.CertificateExtensions.Add(names.Build());
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
            }
            if (list is not null) request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([list]));
            if (issuer is null) return request.CreateSelfSigned(now.AddDays(-10), now.AddDays(20));
            using var bare = request.Create(issuer, now.AddDays(-9), now.AddDays(10), RandomNumberGenerator.GetBytes(16));
            using var made = bare.CopyWithPrivateKey(key);
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null); // macOS needs it for a TLS server.
        }

        internal byte[] List(X509Certificate2 issuer, X509Certificate2? revoked = null, int days = 3)
        {
            var builder = new CertificateRevocationListBuilder();
            if (revoked is not null) builder.AddEntry(revoked, now.AddDays(-2));
            return builder.Build(issuer, 1, now.AddDays(days), HashAlgorithmName.SHA256, thisUpdate: now.AddDays(-3));
        }

        public void Dispose()
        {
            Root.Dispose();
            Ca.Dispose();
            Leaf.Dispose();
        }
    }
}
