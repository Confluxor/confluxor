using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.CertificateLists;
using Microsoft.Win32.SafeHandles;
using Refresh = Confluxor.CertificateLists.Refresh.Program;

if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
const string auth = "auth.openai.com", api = "api.openai.com";
var now = DateTimeOffset.UtcNow;
using var pki = new Pki(now);
var good = pki.List();
var folder = "";
var passed = 0;
var failed = 0;
var skipped = 0;
List<string> hosts = [];
var times = 0;
var output = new StringWriter();
string Lock() => Path.Combine(folder, "refresh.lock");
byte[] Read(string uri) => new StoredCertificateLists(folder).Read(new(uri), default);
X509Certificate2[] Chain(string host) => [new(host == auth ? pki.Leaf : pki.Server(Pki.Second)), new(pki.Ca)];

int Run(string[]? arguments = null, Func<string, CancellationToken, X509Certificate2[]>? connect = null,
    Func<Uri, CancellationToken, byte[]>? download = null, int connectMs = 2000, int downloadMs = 2000, int runMs = 5000)
{
    hosts.Clear();
    output.GetStringBuilder().Clear();
    times = 0;
    return Refresh.Run(arguments ?? [folder], (host, token) =>
    {
        hosts.Add(host);
        return connect == null ? Chain(host) : connect(host, token);
    }, download ?? ((_, _) => good), () => { times++; return now; }, output, default, connectMs, downloadMs, runMs);
}

Check("both hosts, stored bytes and output", () =>
{
    Require(Run() == 0 && hosts.SequenceEqual([auth, api]) && times == 2);
    Require(Read(Pki.First).SequenceEqual(good) && Read(Pki.Second).SequenceEqual(good));
    Require(output.ToString() == $"{auth} Saved {Pki.First}\n{api} Saved {Pki.Second}\n");
});
Check("second run unchanged", () =>
{
    Require(Run() == 0 && Run() == 0);
    Require(output.ToString() == $"{auth} Unchanged {Pki.First}\n{api} Unchanged {Pki.Second}\n");
});
foreach (var bad in new[] { auth, api })
    Check("failed handshake " + bad, () =>
    {
        Require(Run(connect: (host, _) => host == bad ? throw new AuthenticationException("private detail") : Chain(host)) == 1);
        Require(hosts.SequenceEqual([auth, api]) && Read(bad == auth ? Pki.Second : Pki.First).SequenceEqual(good));
        Require(output.ToString() == (bad == auth ? $"{auth} Failed\n{api} Saved {Pki.Second}\n" :
            $"{auth} Saved {Pki.First}\n{api} Failed\n"));
    });

foreach (var outcome in new[] { "Unavailable", "NotUsable", "OlderRefused", "NotSaved" })
    Check(outcome, () =>
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var original = File.GetUnixFileMode(folder);
        var stored = pki.List(start: -1);
        if (outcome == "OlderRefused") new StoredCertificateLists(folder).Save(new(Pki.First), stored, default);
        Require(Run(download: (uri, _) =>
        {
            if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            if (outcome == "NotSaved")
                File.SetUnixFileMode(folder, uri.AbsoluteUri == Pki.First ? original | UnixFileMode.GroupWrite : original);
            if (uri.AbsoluteUri == Pki.First && outcome == "Unavailable") throw new IOException();
            return uri.AbsoluteUri == Pki.First && outcome == "NotUsable" ? [1] : good;
        }) == 1);
        Require(output.ToString() == $"{auth} {outcome} {Pki.First}\n{api} Saved {Pki.Second}\n");
        Require(Read(Pki.Second).SequenceEqual(good));
        if (outcome == "OlderRefused") Require(Read(Pki.First).SequenceEqual(stored));
    });

Check("no address", () =>
{
    Require(Run(connect: (host, _) => host == auth ? [new(pki.Server()), new(pki.Ca)] : Chain(host)) == 1);
    Require(output.ToString() == $"{auth} NoLists\n{api} Saved {Pki.Second}\n" && Read(Pki.Second).SequenceEqual(good));
});
Check("malformed distribution points", () =>
{
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest("CN=Malformed", key, HashAlgorithmName.SHA256);
    request.CertificateExtensions.Add(new X509Extension("2.5.29.31", new byte[] { 0x30, 1, 0 }, false));
    using var malformed = request.Create(pki.Ca.SubjectName, X509SignatureGenerator.CreateForECDsa(key),
        now.AddDays(-1), now.AddDays(1), [1]);
    Require(Run(connect: (host, _) => host == auth ? [new(malformed), new(pki.Ca)] : Chain(host)) == 1);
    Require(output.ToString() == $"{auth} Failed\n{api} Saved {Pki.Second}\n" && Read(Pki.Second).SequenceEqual(good));
});
Check("revocation stored", () =>
{
    var revoked = pki.List(revoked: pki.Leaf);
    Require(Run(download: (_, _) => revoked) == 0 && Read(Pki.First).SequenceEqual(revoked));
});
Check("download deadline and next address", () =>
{
    Require(Run(connect: (host, _) => host == auth ? [new(pki.Server(Pki.First, Pki.Second)), new(pki.Ca)] : Chain(host),
        download: (uri, token) => { if (uri.AbsoluteUri == Pki.First) Hang(token); return good; }, downloadMs: 50) == 1);
    Require(output.ToString() == $"{auth} Unavailable {Pki.First}\n{auth} Saved {Pki.Second}\n{api} Unchanged {Pki.Second}\n");
});
Check("connection deadline", () =>
{
    Require(Run(connect: (host, token) => { if (host == auth) Hang(token); return Chain(host); }, connectMs: 50) == 1);
    Require(Read(Pki.Second).SequenceEqual(good));
});
Check("whole run deadline", () =>
{
    Require(Run(download: (_, token) => { Hang(token); return good; }, runMs: 100) == 1);
    Require(hosts.SequenceEqual([auth]) && output.ToString() == $"{auth} Failed\n");
});
Check("no arguments", () => Refused([]));
Check("two arguments", () => Refused([folder, folder]));
Check("relative folder", () => Refused(["."]));
Check("missing folder", () => Refused([Path.Combine(folder, "missing")]));
Check("publicly writable folder", () =>
{
    File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | UnixFileMode.OtherWrite);
    Refused([folder]);
});
[DllImport("libc", EntryPoint = "flock", SetLastError = true)]
static extern int Flock(SafeFileHandle handle, int operation);

void WithLockedList(byte[] bytes, Action check)
{
    const int exclusive = 2; // LOCK_EX
    new StoredCertificateLists(folder).Save(new(Pki.First), bytes, default);
    using var reader = File.OpenRead(Directory.GetFiles(folder, "*.crl").Single());
    if (Flock(reader.SafeFileHandle, exclusive) != 0)
        throw new IOException($"flock failed with errno {Marshal.GetLastPInvokeError()}");
    check();
}

Check("read a locked list", () =>
    WithLockedList(good, () => Require(Read(Pki.First).SequenceEqual(good))));
Check("locked revocation prevents rollback", () =>
{
    var revoked = pki.List(revoked: pki.Leaf, start: -1);
    WithLockedList(revoked, () =>
    {
        Require(Run() == 1 && output.ToString() == $"{auth} OlderRefused {Pki.First}\n{api} Saved {Pki.Second}\n");
        Require(Read(Pki.First).SequenceEqual(revoked));
    });
});
Check("new refresh lock is owner only", () =>
{
    Require(Run() == 0);
    Require(File.GetUnixFileMode(Lock()) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
});
Check("held lock then released", () =>
{
    using (File.Open(Lock(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        Require(Run() == 3 && hosts.Count == 0 && Directory.GetFiles(folder).Length == 1);
    Require(Run() == 0 && File.Exists(Lock()));
});
Check("lock held throughout refresh", () =>
{
    Require(Run(download: (_, _) =>
    {
        try { using var other = File.Open(Lock(), FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) when (File.Exists(Lock())) { return good; }
        throw new Exception("lock missing");
    }) == 0);
});
Check("linked lock", () =>
{
    var target = Path.Combine(folder, "target");
    File.WriteAllText(target, "original");
    File.CreateSymbolicLink(Lock(), target);
    Refused([folder]);
    Require(File.ReadAllText(target) == "original" && new FileInfo(Lock()).LinkTarget == target);
});

foreach (var scenario in Loopback.Scenarios)
    if (args.Contains("without-platform")) skipped++;
    else Check(scenario, () => Loopback.Test(scenario, folder));

Console.WriteLine($"Certificate list refresh: {passed} passed, {failed} failed, {skipped} skipped.");
return failed == 0 ? 0 : 1;

void Refused(string[] arguments) => Require(Run(arguments) == 2 && hosts.Count == 0);
static void Hang(CancellationToken token)
{
    var watch = Stopwatch.StartNew();
    Require(token.WaitHandle.WaitOne(1500) && watch.ElapsedMilliseconds is >= 20 and < 1200);
    token.ThrowIfCancellationRequested();
}
static void Require(bool ok) { if (!ok) throw new Exception("Assertion failed"); }
void Check(string label, Action test)
{
    if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    try { test(); passed++; Console.WriteLine("PASS " + label); }
    catch (Exception error) { failed++; Console.WriteLine($"FAIL {label}: {error.GetType().Name} {error.Message}"); }
    finally { Directory.Delete(folder, true); }
}
