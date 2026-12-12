using System.Runtime.InteropServices;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Confluxor.Host;

if (args is not ([_] or [_, "--rehearsal-postgres"]) ||
    !Path.IsPathFullyQualified(args[0]) || Directory.Exists(args[0]))
    throw new ArgumentException("Supply a fresh absolute scratch directory.");
if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
{
    Console.WriteLine("SKIP the named-profile fixture requires Apple Silicon macOS.");
    return 77;
}

var fixture = args[0];
const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
Directory.CreateDirectory(fixture, privateDirectory);
var passed = 0;

Require(new[] { "a", "v09", "owner-2" }.All(MacLocalInstallation.ValidProfileName),
    "Valid profile selectors are accepted");
Require(new[] { "", "..", "/tmp", "n/a", "a\\b", "A", "á", "default", "-a", "a-", "a--b", new string('a', 33) }
    .All(name => !MacLocalInstallation.ValidProfileName(name)), "Ambiguous names and traversal are refused");

var defaultRoot = MacLocalInstallation.InstallationRoot(fixture, null);
var firstRoot = MacLocalInstallation.InstallationRoot(fixture, "v09");
var secondRoot = MacLocalInstallation.InstallationRoot(fixture, "other");
Require(defaultRoot == Path.Combine(fixture, ".confluxor-local") &&
    firstRoot == Path.Combine(fixture, ".confluxor-local-profiles", "v09") && secondRoot != firstRoot &&
    !firstRoot.StartsWith(defaultRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal),
    "Named paths leave the existing default namespace intact");

var deployment = Guid.NewGuid();
var defaultMarker = MacLocalInstallation.InstallationMarker(deployment, null);
var namedMarker = MacLocalInstallation.InstallationMarker(deployment, "v09");
Require(defaultMarker == deployment.ToString("D") &&
    MacLocalInstallation.ReadInstallationMarker(defaultMarker, null) == deployment &&
    MacLocalInstallation.ReadInstallationMarker(namedMarker, "v09") == deployment,
    "Installation markers bind the deployment and preserve the legacy encoding");
Require(MacLocalInstallation.ReadInstallationMarker(defaultMarker, "v09") is null &&
    MacLocalInstallation.ReadInstallationMarker(namedMarker, null) is null &&
    MacLocalInstallation.ReadInstallationMarker(namedMarker, "other") is null,
    "Copied markers do not cross profile namespaces");

var defaultWorker = MacLocalInstallation.ServiceLabel("management", null);
var worker = MacLocalInstallation.ServiceLabel("management", "v09");
var database = MacLocalInstallation.ServiceLabel("postgres", "v09");
Require(defaultWorker == "org.confluxor.local.management" &&
    worker == "org.confluxor.local.named.v09.management" &&
    worker != MacLocalInstallation.ServiceLabel("management", "other") && worker != database,
    "Each named service has its own label and legacy labels stay stable");
var firstProfile = Path.Combine(firstRoot, "profile");
var secondProfile = Path.Combine(secondRoot, "profile");
var plist = MacLocalInstallation.BuildLaunchAgent(firstRoot, database,
    ["/fixture/postgres", "-D", Path.Combine(firstProfile, "postgres")]);
var agent = plist.Root!.Element("dict")!;
Require(Value(agent, "WorkingDirectory")?.Value == firstRoot &&
    Value(agent, "StandardErrorPath")?.Value == Path.Combine(firstProfile, database + ".log") &&
    Value(Value(agent, "EnvironmentVariables")!, "LC_ALL")?.Value == "C",
    "Named PostgreSQL services bind the active directory, their own logs and the preparation locale");

var rejected = false;
try
{
    MacLocalInstallation.OwnedJobPid("path = " + Path.Combine(secondProfile, worker + ".plist") + "\npid = 987",
        Path.Combine(firstProfile, worker + ".plist"));
}
catch (LocalSetupException) { rejected = true; }
Require(rejected, "A service reported at another profile path is refused");

Directory.CreateDirectory(firstProfile, privateDirectory);
Directory.CreateDirectory(secondProfile, privateDirectory);
foreach (var profile in new[] { firstProfile, secondProfile })
    MacLocalInstallation.WriteCertificate(profile, "management");
using var first = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(firstProfile, "management-ca.pem")));
using var second = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(secondProfile, "management-ca.pem")));
using var trust = new X509Chain();
trust.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
trust.ChainPolicy.CustomTrustStore.Add(first);
trust.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
trust.ChainPolicy.DisableCertificateDownloads = true;
Require(trust.Build(first), "The selected named profile's management TLS anchor is trusted");
Require(!trust.Build(second), "The same TLS selection refuses another named profile's certificate");

if (args.Length == 2)
{
    var bin = await MacLocalPostgreSql.Find(null, CancellationToken.None);
    MacLocalInstallation.WriteCertificate(firstProfile, "postgres");
    using var reservation = new TcpListener(IPAddress.Loopback, 0);
    reservation.Start();
    var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
    reservation.Stop();
    await MacLocalPostgreSql.Prepare(firstProfile, bin, port, CancellationToken.None, rehearsal: true);
    var hba = File.ReadAllText(Path.Combine(firstProfile, "postgres", "pg_hba.conf"));
    Require(hba.Contains("hostssl orchestrix_test orchestrix_test_migrator,orchestrix_test 127.0.0.1/32 scram-sha-256") &&
        !hba.Contains("confluxor_cluster_admin") && !hba.Contains("hostssl orchestrix orchestrix_migrator"),
        "The real rehearsal cluster migrates and verifies through TLS using the test database roles only");
    Require(File.Exists(Path.Combine(firstProfile, "runtime", "test-runtime")) &&
        !File.Exists(Path.Combine(firstProfile, "runtime", "production-runtime")) &&
        !File.Exists(Path.Combine(firstProfile, "postgres", "postmaster.pid")),
        "Rehearsal uses separate credential mounts and leaves the test database stopped");
}

Console.WriteLine($"Named local installation profiles: {passed} passed, 0 failed, 0 skipped.");
return 0;

void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    passed++;
    Console.WriteLine("PASS " + message);
}

static XElement? Value(XElement dictionary, string key) =>
    dictionary.Elements("key").SingleOrDefault(item => item.Value == key)?.ElementsAfterSelf().FirstOrDefault();
