using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Text.Json;
using System.Xml.Linq;
using System.Diagnostics;
using Confluxor.Host;
using Npgsql;

if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
{
    Console.WriteLine("SKIP Apple Silicon local setup fixtures require macOS with an ARM64 process.");
    return 77;
}

if (args is not ([_, "--offline"] or [_, "--native-postgres"]))
    throw new ArgumentException("Supply an absolute fixture parent directory and --offline or --native-postgres.");

var native = args[1] == "--native-postgres";
var parent = args[0];
if (!Path.IsPathFullyQualified(parent) || !Directory.Exists(parent))
    throw new ArgumentException("Supply an existing absolute fixture parent directory.");

var scratch = Path.Combine(parent, "confluxor-local-fixture-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var complete = false;
try
{
    foreach (var boundary in new[] { "management", "postgres" })
        MacLocalInstallation.WriteCertificate(scratch, boundary);
    VerifyTrust("management");
    VerifyTrust("postgres");
    using (var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(scratch, "management.pem"))))
    using (var unrelatedCa = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(scratch, "postgres-ca.pem"))))
        Require(!Trusted(certificate, unrelatedCa), "Management and PostgreSQL must have separate trust anchors.");
    Console.WriteLine("PASS generated loopback TLS certificates, matching private keys and independent CA trust");

    var template = Path.Combine(scratch, "registration.json");
    const string localTemplate = """
        {
          "origin": "https://127.0.0.1/",
          "issuer": "https://idp.example.invalid/",
          "discovery": "https://idp.example.invalid/.well-known/openid-configuration",
          "authorizationEndpoint": "https://idp.example.invalid/authorize",
          "tokenEndpoint": "https://idp.example.invalid/oauth/token",
          "clientId": "fixture-public-client",
          "redirectUri": "http://127.0.0.1:49876/cli-callback",
          "resourceParameter": "audience",
          "resource": "https://management.example.invalid/",
          "scope": "openid"
        }
        """;
    File.WriteAllText(template, localTemplate);
    using (var source = JsonDocument.Parse(localTemplate))
    using (var result = JsonDocument.Parse(MacLocalInstallation.ReadLocalRegistration(template, 41234)))
    {
        foreach (var field in source.RootElement.EnumerateObject())
        {
            var expected = field.Name == "origin" ? "https://127.0.0.1:41234/" : field.Value.GetString();
            Require(result.RootElement.GetProperty(field.Name).GetString() == expected, $"Registration changed {field.Name}.");
        }
    }
    File.WriteAllText(template, localTemplate.Replace("https://127.0.0.1/", "https://hosted.example.invalid/"));
    await Refused(() => Task.FromResult(MacLocalInstallation.ReadLocalRegistration(template, 41234)),
        "Hosted registration must be refused on the local path.");
    File.WriteAllText(template, localTemplate.Replace("\"scope\":", "\"origin\": \"https://127.0.0.1/\", \"scope\":"));
    await Refused(() => Task.FromResult(MacLocalInstallation.ReadLocalRegistration(template, 41234)),
        "Duplicate registration fields must be refused.");
    Console.WriteLine("PASS approved local registration preserves issuer and rejects hosted or ambiguous input");

    await Refused(() => MacLocalPostgreSql.Find(Path.Combine(scratch, "absent"), CancellationToken.None),
        "An unavailable PostgreSQL prerequisite must be refused.");
    Require(!Directory.Exists(Path.Combine(scratch, "postgres")), "A failed prerequisite must not create a cluster.");
    Console.WriteLine("PASS missing database tooling fails before cluster creation");

    var databaseAgent = MacLocalInstallation.BuildLaunchAgent(scratch, "org.confluxor.local.postgres",
        ["/opt/homebrew/opt/postgresql@17/bin/postgres", "-D", Path.Combine(scratch, "profile", "postgres")]);
    var environment = PlistValue(databaseAgent.Root!.Element("dict")!, "EnvironmentVariables");
    Require(environment is not null && PlistValue(environment, "LC_ALL")?.Value == "C",
        "The actual PostgreSQL GUI job must pin the preparation locale even when launchd inherits no locale.");
    var workerAgent = MacLocalInstallation.BuildLaunchAgent(scratch, "org.confluxor.local.management",
        ["/Applications/Confluxor/Confluxor.Worker", "manage"], new() { ["FIXTURE"] = "preserved" });
    var workerEnvironment = PlistValue(workerAgent.Root!.Element("dict")!, "EnvironmentVariables")!;
    Require(PlistValue(workerEnvironment, "FIXTURE")?.Value == "preserved" &&
        PlistValue(workerEnvironment, "LC_ALL") is null, "The locale fix must be scoped to PostgreSQL.");
    Console.WriteLine("PASS PostgreSQL launchd plist includes LC_ALL=C and leaves management configuration intact");

    var ownedPlist = Path.Combine(scratch, "owned.plist");
    var pgDirectory = Path.Combine(scratch, "postgres");
    Require(MacLocalInstallation.OwnedJobPid($"\tpath = {ownedPlist}\n\tpid = 987", ownedPlist) == 987,
        "The product failed to identify the registered process.");
    Require(MacLocalInstallation.OwnedJobPid($"\tpath = {ownedPlist}\n\tstate = not running", ownedPlist) is null,
        "The product treated an idle job as a running process.");
    await Refused(() => Task.FromResult(MacLocalInstallation.OwnedJobPid("path = /different.plist\npid = 987", ownedPlist)),
        "An unrelated launchd job must be refused before a process signal.");
    Require(MacLocalPostgreSql.ParsePostmasterPid($"987\n{pgDirectory}\n0\n41000\n", pgDirectory, 41000) == 987,
        "PostgreSQL ownership must match both the data directory and port.");
    await Refused(() => Task.FromResult(MacLocalPostgreSql.ParsePostmasterPid($"987\n{pgDirectory}\n0\n41000\n", pgDirectory, 41001)),
        "A PID file with a different port must not authorize stopping the server.");
    using (var child = Process.Start("/bin/sleep", "1") ?? throw new InvalidOperationException("Missing fixture process"))
    {
        var watched = MacLocalInstallation.ProcessIdentity.Observe(child.Id)
            ?? throw new InvalidOperationException("The fixture process exited prematurely.");
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ownedExit = MacLocalInstallation.WaitUntilStopped(watched.IsRunning, wait.Token);
        Require(!ownedExit.IsCompleted, "Stop reported success while the known process still ran.");
        await ownedExit;
        Require(!watched.IsRunning(), "Stop returned before the known process exited.");
    }
    using (var exiting = Process.Start("/bin/sleep", "30") ?? throw new InvalidOperationException("Missing fixture process"))
    {
        // The process exits after its lookup and before its start time is read.
        var reads = 0;
        var observed = MacLocalInstallation.ProcessIdentity.Observe(exiting.Id, _ =>
        {
            reads++;
            exiting.Kill();
            exiting.WaitForExit();
            throw new System.ComponentModel.Win32Exception(3);
        });
        Require(observed is null && reads == 1, "A process that exits while it is observed must be reported as stopped.");
    }
    using (var current = Process.GetCurrentProcess())
    {
        try
        {
            MacLocalInstallation.ProcessIdentity.Observe(current.Id, _ => throw new System.ComponentModel.Win32Exception(1));
            throw new InvalidOperationException("A live process that cannot be read was reported as stopped.");
        }
        catch (System.ComponentModel.Win32Exception) { }
    }
    using (var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250)))
    {
        try
        {
            await MacLocalInstallation.WaitUntilStopped(() => true, deadline.Token);
            throw new InvalidOperationException("A live process was reported stopped at the deadline.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
    }
    Console.WriteLine("PASS owned PID matching, delayed process exit and bounded stop refusal");

    Directory.CreateDirectory(pgDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var pidFile = Path.Combine(pgDirectory, "postmaster.pid");
    string PidRecord(string directory, string status) => $"987\n{directory}\n0\n41000\n\n127.0.0.1\n0 0\n{status}\n";
    MacLocalInstallation.WritePrivate(pidFile, PidRecord(pgDirectory, "starting"));
    using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
    {
        var ready = MacLocalPostgreSql.WaitForPostmasterReady(pgDirectory, 41000, deadline.Token);
        Require(!ready.IsCompleted, "A bound but starting PostgreSQL postmaster was reported usable.");
        File.WriteAllText(pidFile, PidRecord(pgDirectory, "ready   "));
        await ready;
    }
    await Refused(async () =>
    {
        await MacLocalPostgreSql.WaitForPostmasterReady(pgDirectory, 41001, CancellationToken.None);
        return true;
    }, "A ready PID file for a different port must be refused.");
    File.Delete(pidFile);
    Require(MacLocalPostgreSql.ListenerUnavailable(new PostgresException("fixture", "FATAL", "FATAL", "57P03")) &&
        MacLocalPostgreSql.ListenerUnavailable(new NpgsqlException("fixture", new EndOfStreamException())) &&
        !MacLocalPostgreSql.ListenerUnavailable(new NpgsqlException("fixture", new AuthenticationException("fixture", new EndOfStreamException()))) &&
        !MacLocalPostgreSql.ListenerUnavailable(new PostgresException("fixture", "FATAL", "FATAL", "28P01")),
        "Startup retries must preserve terminal credential and TLS failures.");
    Console.WriteLine("PASS bound-but-starting PostgreSQL waits for the exact ready cluster and retries only transient connection failures");

    var diagnosticCases = new (Exception Error, string Expected)[]
    {
        (new NpgsqlException("fixture-sensitive", new SocketException((int)SocketError.ConnectionRefused)), "loopback connection"),
        (new NpgsqlException("fixture-sensitive", new AuthenticationException("fixture-sensitive")), "TLS verification failed"),
        (new PostgresException("fixture-sensitive", "FATAL", "FATAL", "28P01"), "runtime authentication"),
        (new PostgresException("fixture-sensitive", "FATAL", "FATAL", "42501"), "access to the intended database"),
        (new PostgresException("fixture-sensitive", "FATAL", "FATAL", "57P03"), "not yet accepting"),
    };
    foreach (var (error, expected) in diagnosticCases)
    {
        var message = MacLocalPostgreSql.RuntimeFailure(error);
        Require(message.Contains(expected, StringComparison.Ordinal) &&
            !message.Contains("fixture-sensitive", StringComparison.Ordinal), "Database diagnostic misclassified a safe category or exposed raw details.");
    }
    Console.WriteLine("PASS refused listener, TLS, authentication, privilege and startup diagnostics are distinct and redacted");

    using var fixture = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var point = fixture.ExportParameters(includePrivateParameters: false).Q;
    var nativeLine = Convert.ToBase64String([4, .. point.X!, .. point.Y!]).TrimEnd('=')
        .Replace('+', '-').Replace('/', '_') + "\n";
    Require(MacLocalInstallation.TryReadNativePublicKey(nativeLine, out var ownerKey) && ownerKey == nativeLine[..^1],
        "The exact uncompressed P-256 native output must be accepted.");
    Require(!MacLocalInstallation.TryReadNativePublicKey(nativeLine.TrimEnd(), out _) &&
            !MacLocalInstallation.TryReadNativePublicKey(nativeLine + "\n", out _) &&
            !MacLocalInstallation.TryReadNativePublicKey(nativeLine.Replace("\n", "\r\n"), out _) &&
            !MacLocalInstallation.TryReadNativePublicKey("A" + nativeLine[1..], out _),
        "Incomplete, multiline, CRLF and invalid point representations must be refused.");
    Console.WriteLine("PASS native enrollment output admits only one canonical P-256 public key");

    if (native)
    {
        var bin = await MacLocalPostgreSql.Find(null, CancellationToken.None);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        int port;
        try
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally { listener.Stop(); }
        await MacLocalPostgreSql.Prepare(scratch, bin, port, CancellationToken.None);
        Require(!File.Exists(Path.Combine(scratch, "postgres", "postmaster.pid")), "The setup database must be stopped.");
        Require(!File.Exists(Path.Combine(scratch, "bootstrap-password")) &&
                !File.Exists(Path.Combine(scratch, "bootstrap-passfile")), "The one-time administrator files must be removed.");
        var hba = File.ReadAllText(Path.Combine(scratch, "postgres", "pg_hba.conf"));
        Require(hba.Contains("hostssl orchestrix orchestrix_migrator,orchestrix_app 127.0.0.1/32 scram-sha-256", StringComparison.Ordinal) &&
                !hba.Contains("confluxor_cluster_admin", StringComparison.Ordinal), "The final network rules must admit only the purpose-bound logins.");
        Console.WriteLine("PASS isolated native PostgreSQL setup, TLS validation, portable migrations and runtime privileges");
    }
    complete = true;
}
finally
{
    if (complete || !native)
        Directory.Delete(scratch, recursive: true);
    else
        Console.Error.WriteLine($"Failed native fixture retained at {scratch}.");
}

return 0;

static XElement? PlistValue(XElement dictionary, string name) =>
    dictionary.Elements("key").SingleOrDefault(key => key.Value == name)?.ElementsAfterSelf().FirstOrDefault();

void VerifyTrust(string name)
{
    using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(scratch, name + ".pem")));
    using var key = RSA.Create();
    key.ImportFromPem(File.ReadAllText(Path.Combine(scratch, name + ".key")));
    using var publicKey = certificate.GetRSAPublicKey();
    using var ca = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(scratch, name + "-ca.pem")));
    Require(publicKey is not null && key.ExportSubjectPublicKeyInfo().SequenceEqual(publicKey.ExportSubjectPublicKeyInfo()) &&
            certificate.MatchesHostname("127.0.0.1", allowWildcards: false, allowCommonName: false) &&
            !certificate.MatchesHostname("localhost", allowCommonName: false) &&
            Trusted(certificate, ca, name == "management" ? X509RevocationMode.Offline : X509RevocationMode.NoCheck),
        "The generated private key and loopback certificate must satisfy verified name and chain checks.");
}

static bool Trusted(X509Certificate2 certificate, X509Certificate2 ca, X509RevocationMode revocation = X509RevocationMode.NoCheck)
{
    using var chain = new X509Chain();
    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
    chain.ChainPolicy.RevocationMode = revocation;
    chain.ChainPolicy.DisableCertificateDownloads = true;
    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
    chain.ChainPolicy.CustomTrustStore.Add(ca);
    return chain.Build(certificate);
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static async Task Refused<T>(Func<Task<T>> action, string failure)
{
    try { await action(); }
    catch (LocalSetupException) { return; }
    throw new InvalidOperationException(failure);
}
