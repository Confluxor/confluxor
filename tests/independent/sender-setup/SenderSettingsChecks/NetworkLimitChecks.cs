using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

/// <summary>
/// The sender's own code must also work inside the network limit that the setup gives it. The limit closes macOS's directory
/// service, so a program there cannot ask which groups an account is in, and some file functions of .NET do ask that.
/// </summary>
internal static class NetworkLimitChecks
{
    private const string Read = "read-in-the-limit", Start = "start-in-the-limit", Connect = "connect-in-the-limit", Reach = "reach-in-the-limit";
    private const string TlsRule = "(allow network-outbound (remote udp \"localhost:42\"))", DatabaseUser = "made_up_sender";

    /// <summary>The part that runs inside the limit, as a second copy of this program.</summary>
    internal static async Task<int?> Inside(string[] args)
    {
        if (args is [Read, var file, var pin])
        {
            try { return ChatGptOAuthTransport.ReadPinned(file, pin, 4096).Length == 1 ? 0 : 1; }
            catch (Exception error) when (error is InvalidOperationException or IOException) { return 3; }
        }
        if (args is [Connect, var host, var port, var authority, var authorityPin]) return await AskDatabase(host, int.Parse(port), authority, authorityPin);
        if (args is [Reach]) return OnlyOneMore() ? 0 : 1;
        return args is [Start, var settings, var route, var settingsPin, var transportPin]
            ? await DedicatedSubscriptionNativeHost.RunGuardedAsync(settings, route, settingsPin, transportPin, checkOnly: true, PosixPrivateStorage.User) : null;
    }

    internal static void Run(string fixture, SetupLayout at, SetupRequest request, string databaseHost, Action<string, bool> check)
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "limit")).FullName;
        string file = Path.Combine(folder, "file"), link = Path.Combine(folder, "link"), linked = Path.Combine(fixture, "linked"), pin = Convert.ToHexString(SHA256.HashData([1]));
        File.WriteAllBytes(file, [1]);
        File.CreateSymbolicLink(link, file);
        Directory.CreateSymbolicLink(linked, folder);
        check("a pinned file can be read inside the network limit", Limited(at, request, Read, file, pin) == 0);
        check("a link to it is still refused", Limited(at, request, Read, link, pin) == 3);
        check("a link in its path is still refused", Limited(at, request, Read, Path.Combine(linked, "file"), pin) == 3);
        check("a folder is still refused", Limited(at, request, Read, folder, pin) == 3);
        check("a missing file is still refused", Limited(at, request, Read, file + "x", pin) == 3);
        check("another file is still refused", Limited(at, request, Read, file, new string('A', 64)) == 3);

        check("the sender reaches the database over TLS inside the network limit", ReachesDatabase(folder, at, request, databaseHost, limit => limit));
        check("without the rule for UDP port 42 it does not", !ReachesDatabase(folder, at, request, databaseHost, limit => limit.Replace(TlsRule, "")));
        check("that rule opens UDP port 42 on this Mac and nothing beside it", Limited(at, request, Reach) == 0);
    }

    // The sender's own database code. The stand-in never answers after TLS, so only what arrives there counts.
    private static async Task<int> AskDatabase(string host, int port, string authority, string pin)
    {
        var binding = new ProviderDispatchBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "chatgpt-direct", "model-1",
            ExecutionFunding.Subscription, new('A', 64), null, "revision", new('A', 64));
        var request = new SubscriptionInputDispatchCheck(binding.Provider, SubscriptionInputLimits.Default, 1, 1, Guid.NewGuid()) { CommittedDispatch = binding, PromptSha256 = new('A', 64) };
        await using var database = new PostgreSqlSenderDispatchAuthority(new(host, port, "confluxor", DatabaseUser, authority, pin, Guid.NewGuid()), "made-up");
        try { await database.BeginAsync(binding, "task", request, DateTimeOffset.UtcNow.AddMinutes(1), _ => Task.FromResult(0), CancellationToken.None); }
        catch (Exception error) when (error is PostgreSqlPersistenceException or OperationCanceledException) { }
        return 0;
    }

    /// <summary>True when the sender's first message arrives at a stand-in for PostgreSQL. It comes after the whole TLS 1.3
    /// handshake, so the sender has then also accepted the certificate. .NET cannot serve TLS 1.3 on macOS, so openssl does.</summary>
    private static bool ReachesDatabase(string folder, SetupLayout at, SetupRequest request, string host, Func<string, string> change)
    {
        string authority = Path.Combine(folder, "database-ca.pem"), certificate = Path.Combine(folder, "database.pem");
        WriteCertificates(authority, certificate);
        using var database = new TcpListener(IPAddress.Loopback, 0);
        database.Start();
        int port = ((IPEndPoint)database.LocalEndpoint).Port, tlsPort = FreePort();
        using var tls = Process.Start(new ProcessStartInfo("/usr/bin/openssl", ["s_server", "-quiet", "-tls1_3", "-accept", $"{tlsPort}", "-cert", certificate, "-key", certificate])
            { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        try
        {
            var arrived = tls.StandardOutput.ReadToEndAsync();
            _ = tls.StandardError.ReadToEndAsync();
            using var inner = ConnectTo(tlsPort);
            var served = Serve(database, inner);
            if (Limited(change(Rules(at, request with { DatabasePort = port })), Connect, host, $"{port}", authority, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(authority)))) != 0 ||
                !served.Wait(TimeSpan.FromSeconds(10)) || !served.Result) throw new InvalidOperationException("The sender did not ask the database for TLS.");
            inner.Close();
            Thread.Sleep(200); // openssl writes what it has read.
            tls.Kill();
            return arrived.GetAwaiter().GetResult().Contains(DatabaseUser, StringComparison.Ordinal);
        }
        finally { if (!tls.HasExited) tls.Kill(); }
    }

    // PostgreSQL's own beginning: the client asks for TLS, the server says S, and then TLS begins. False when it asks for something else.
    private static async Task<bool> Serve(TcpListener database, TcpClient inner)
    {
        using var client = await database.AcceptTcpClientAsync();
        var asked = new byte[8];
        await client.GetStream().ReadExactlyAsync(asked);
        if (!asked.AsSpan().SequenceEqual(new byte[] { 0, 0, 0, 8, 4, 210, 22, 47 })) return false;
        await client.GetStream().WriteAsync("S"u8.ToArray());
        _ = Copy(inner.GetStream(), client.GetStream());
        await Copy(client.GetStream(), inner.GetStream());
        return true;
    }

    private static async Task Copy(NetworkStream from, NetworkStream to)
    {
        try { await from.CopyToAsync(to); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { } // The other side has ended.
    }

    // Tries the addresses beside the one that .NET's TLS needs. Only macOS's own refusal counts as closed.
    private static bool OnlyOneMore()
    {
        var wrong = 0;
        void Try(bool open, SocketType type, string address, int port)
        {
            var end = new IPEndPoint(IPAddress.Parse(address), port);
            using var socket = new Socket(end.AddressFamily, type, type == SocketType.Dgram ? ProtocolType.Udp : ProtocolType.Tcp);
            var refused = false;
            try { socket.ConnectAsync(end).Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException error) when (error.InnerException is SocketException problem) { refused = problem.SocketErrorCode == SocketError.AccessDenied; }
            if (refused != open) return;
            wrong++;
            Console.WriteLine($"{(open ? "closed" : "open")}: {type} {end}");
        }
        Try(true, SocketType.Dgram, "127.0.0.1", 42);
        // 192.0.2.1 and 2001:db8::1 are reserved for documentation, so nothing answers there even without a limit.
        foreach (var port in new[] { 41, 43, 53, 443, 5353 }) { Try(false, SocketType.Dgram, "127.0.0.1", port); Try(false, SocketType.Dgram, "::1", port); }
        foreach (var port in new[] { 42, 443 })
        {
            Try(false, SocketType.Stream, "127.0.0.1", port);
            Try(false, SocketType.Stream, "::1", port);
            foreach (var outside in new[] { "192.0.2.1", "2001:db8::1" }) { Try(false, SocketType.Dgram, outside, port); Try(false, SocketType.Stream, outside, port); }
        }
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { listener.Bind(new IPEndPoint(IPAddress.Loopback, 0)); wrong++; Console.WriteLine("open: receiving UDP"); }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AccessDenied) { }
        return wrong == 0;
    }

    private static void WriteCertificates(string authority, string database)
    {
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var root = new CertificateRequest("CN=made-up database authority", rootKey, HashAlgorithmName.SHA256);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var signer = root.CreateSelfSigned(now.AddDays(-1), now.AddDays(2));
        var own = new CertificateRequest("CN=made-up database", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback); // The only name in the certificate that the Mac Host makes.
        own.CertificateExtensions.Add(names.Build());
        own.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // TLS server
        using var certificate = own.Create(signer, now.AddDays(-1), now.AddDays(1), [1]);
        File.WriteAllText(authority, signer.ExportCertificatePem() + "\n");
        File.WriteAllText(database, certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem() + "\n");
    }

    private static int FreePort()
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        return ((IPEndPoint)free.LocalEndpoint).Port;
    }

    private static TcpClient ConnectTo(int port)
    {
        for (var tries = 0; ; tries++)
        {
            var client = new TcpClient();
            try { client.Connect(IPAddress.Loopback, port); return client; }
            catch (SocketException) when (tries < 50) { client.Dispose(); Thread.Sleep(100); }
        }
    }

    /// <summary>The sender's whole check command inside the limit.</summary>
    internal static bool Starts(SetupLayout at, SetupRequest request, SenderFiles files) =>
        Limited(at, request, Start, at.SenderSettings, at.Route, files.SettingsSha256, files.TransportSha256) == 0;

    // The limit that the setup writes. Only this program is added to the ones that may start.
    private static int Limited(SetupLayout at, SetupRequest request, params string[] arguments) => Limited(Rules(at, request), arguments);

    private static string Rules(SetupLayout at, SetupRequest request) => Encoding.UTF8.GetString(SetupFiles.NetworkLimit(at, request));

    private static int Limited(string rules, params string[] arguments)
    {
        var limit = rules + $"\n(allow process-exec (literal \"{Environment.ProcessPath}\"))";
        using var program = Process.Start(new ProcessStartInfo("/usr/bin/sandbox-exec", ["-p", limit, Environment.ProcessPath!, .. arguments])
            { Environment = { ["HOME"] = "/var/empty", ["DOTNET_EnableDiagnostics"] = "0" } })!;
        program.WaitForExit();
        return program.ExitCode;
    }
}
