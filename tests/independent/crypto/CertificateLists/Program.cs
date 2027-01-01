using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Confluxor.CertificateLists;
using Confluxor.Worker.Inference;
using static Confluxor.CertificateLists.ListOutcome;

if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var now = DateTimeOffset.UtcNow;
using var p = new Pki(now);
var address = new Uri(Pki.First);
var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri))) + ".crl";
var good = p.List();
var newer = p.List(start: -1);
var revoked = p.List(revoked: p.Leaf, start: -1);
var oversized = new byte[IssuerRevocationLists.MaximumBytes + 1];
var passed = 0;
var failed = 0;
var skipped = 0;
var folder = "";
string FileName() => Path.Combine(folder, name);
StoredCertificateLists Store() => new(folder);
ListOutcome Refresh(byte[] bytes) => CertificateListRefresh.Run([p.Leaf, p.Ca], Store(), (_, _) => bytes, now, default).Single().Outcome;
bool Kept(byte[] bytes) => File.ReadAllBytes(FileName()).SequenceEqual(bytes) && Store().Read(address, default).SequenceEqual(bytes);
void Seed() => Require(Refresh(good) == Saved && Kept(good));

Check("ECDSA round trip", Seed);
Check("RSA round trip", () =>
{
    using var rsa = new Pki(now, true);
    var bytes = rsa.List();
    Require(CertificateListRefresh.Run([rsa.Leaf, rsa.Ca], Store(), (_, _) => bytes, now, default).Single().Outcome == Saved && Kept(bytes));
});
Check("revocation replaces a good list and refuses the server", () =>
{
    Seed();
    Require(Refresh(revoked) == Saved && Kept(revoked));
    Require(!IssuerRevocationLists.Covers(Store().Read(address, default), address, p.Leaf, p.Ca, now));
});
var changed = newer.ToArray();
changed[^1] ^= 1;
foreach (var (label, bytes) in new (string, byte[])[]
{
    ("changed signature", changed), ("wrong issuer", p.List(p.Root)), ("same name, different key", p.List(p.Impostor)),
    ("expired", p.List(start: -4, end: -1)), ("future", p.List(start: 1)), ("unreadable", [1]), ("empty", []),
    ("oversized", oversized), ("wrong address", p.Scoped(Pki.Second, false)), ("authority only", p.Scoped(Pki.First, true))
})
    Check("reject " + label, () => { Seed(); Require(Refresh(bytes) == NotUsable && Kept(good)); });
Check("matching partition", () => Require(Refresh(p.Scoped(Pki.First, false)) == Saved));
Check("refuse rollback", () => Require(Refresh(revoked) == Saved && Refresh(good) == OlderRefused && Kept(revoked)));
Check("refuse rollback after clock setback", () =>
{
    Require(Refresh(revoked) == Saved);
    var older = p.List(start: -3);
    var result = CertificateListRefresh.Run([p.Leaf, p.Ca], Store(), (_, _) => older, now.AddHours(-2), default);
    Require(result.Single().Outcome == OlderRefused && Kept(revoked));
});
Check("refuse rollback after expiry", () =>
{
    var expired = p.List(revoked: p.Leaf, start: -3, end: -1);
    File.WriteAllBytes(FileName(), expired);
    Require(Refresh(p.List(start: -5)) == OlderRefused && Kept(expired));
});
Check("unchanged", () => { Seed(); Require(Refresh(good) == Unchanged && Kept(good)); });
Check("replace older", () => { Seed(); Require(Refresh(newer) == Saved && Kept(newer)); });
Check("replace expired", () => { File.WriteAllBytes(FileName(), p.List(start: -4, end: -1)); Seed(); });
Check("replace damaged", () => { File.WriteAllBytes(FileName(), [1]); Seed(); });
Check("save failure keeps stored list and continues", () =>
{
    Seed();
    var mode = File.GetUnixFileMode(folder);
    var results = CertificateListRefresh.Run([p.Server(Pki.First, Pki.Second), p.Ca], Store(), (uri, _) =>
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        File.SetUnixFileMode(folder, uri == address ? mode | UnixFileMode.GroupWrite : mode);
        return newer;
    }, now, default);
    Require(results.Count == 2 && results[0] == new ListResult(address, NotSaved));
    Require(results[1] == new ListResult(new(Pki.Second), Saved) && Kept(good));
    Require(Store().Read(new(Pki.Second), default).SequenceEqual(newer));
});
foreach (var error in new Exception[] { new HttpRequestException(), new IOException(), new TaskCanceledException(), new TimeoutException() })
    Check("continue after " + error.GetType().Name, () =>
    {
        Seed();
        var results = CertificateListRefresh.Run([p.Server(Pki.First, Pki.Second), p.Ca], Store(),
            (uri, _) => uri == address ? throw error : newer, now, default);
        Require(results.SequenceEqual([new ListResult(address, Unavailable), new ListResult(new(Pki.Second), Saved)]) && Kept(good));
    });
Check("caller cancellation", () =>
{
    Seed();
    using var stop = new CancellationTokenSource();
    var calls = 0;
    Throws<OperationCanceledException>(() => CertificateListRefresh.Run([p.Leaf, p.Ca, p.Root], Store(),
        (_, token) => { calls++; stop.Cancel(); token.ThrowIfCancellationRequested(); return newer; }, now, stop.Token));
    Require(calls == 1 && Kept(good));
});
Check("both levels", () => RefreshChain(null));
Check("no address", () => Require(CertificateListRefresh.Run([p.Server(), p.Ca], Store(),
    (_, _) => throw new Exception(), now, default).Count == 0));
Check("short chain", () => Throws<ArgumentException>(() => CertificateListRefresh.Run([p.Root], Store(), (_, _) => good, now, default)));
Check("missing file", RefuseRead);
Check("linked file", () =>
{
    File.WriteAllBytes(FileName() + ".target", good);
    File.CreateSymbolicLink(FileName(), FileName() + ".target");
    RefuseRead();
});
Check("empty file", () => { File.WriteAllBytes(FileName(), []); RefuseRead(); });
Check("oversized file", () => { File.WriteAllBytes(FileName(), oversized); RefuseRead(); });
Check("interrupted save", () => { File.WriteAllBytes(FileName() + ".new", newer); RefuseRead(); Seed(); });
Check("next save removes interrupted write", () =>
{
    Seed();
    File.WriteAllBytes(FileName() + ".new", [1]);
    Require(Refresh(newer) == Saved && Kept(newer));
    Require(!Directory.EnumerateFileSystemEntries(folder, "*.new").Any());
});
Check("0644", () => { Seed(); Require((int)File.GetUnixFileMode(FileName()) == 420); });
Check("missing folder", () => RefuseFolder(Path.Combine(folder, "missing")));
Check("relative folder", () => RefuseFolder("."));
Check("linked folder", () => RefuseFolder(Directory.CreateSymbolicLink(Path.Combine(folder, "link"), folder).FullName + "/"));
foreach (var mode in new[] { UnixFileMode.GroupWrite, UnixFileMode.OtherWrite })
    Check("folder " + mode, () => { File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | mode); RefuseFolder(folder); });

Platform("accepted after refresh", () => { RefreshChain(null); Require(Accepts(p.Leaf)); });
Platform("missing lists", () => Require(!Accepts(p.Leaf)));
Platform("revoked server", () => { RefreshChain(p.Leaf); Require(!Accepts(p.Leaf)); });
Platform("revoked intermediate", () => { RefreshChain(p.Ca); Require(!Accepts(p.Leaf)); });
Platform("unfetched address", () => { RefreshChain(null); Require(!Accepts(p.Server(Pki.Second))); });

Console.WriteLine($"Certificate lists: {passed} passed, {failed} failed, {skipped} skipped.");
return failed == 0 ? 0 : 1;

void RefreshChain(X509Certificate2? revoke)
{
    var results = CertificateListRefresh.Run([p.Leaf, p.Ca, p.Root], Store(),
        (uri, _) => uri == address ? (revoke == p.Leaf ? revoked : good) : p.List(p.Root, revoke == p.Ca ? p.Ca : null), now, default);
    Require(results.SequenceEqual([new ListResult(address, Saved), new ListResult(new(Pki.Parent), Saved)]));
}

bool Accepts(X509Certificate2 leaf)
{
    using var chain = new X509Chain();
    var policy = chain.ChainPolicy;
    policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
    policy.CustomTrustStore.Add(p.Root);
    policy.ExtraStore.Add(p.Ca);
    policy.RevocationMode = X509RevocationMode.Offline;
    policy.DisableCertificateDownloads = true;
    Require(!chain.Build(leaf) && chain.ChainElements.Count == 3 &&
        chain.ChainStatus.Any(s => s.Status.HasFlag(X509ChainStatusFlags.RevocationStatusUnknown)));
    var options = new SslClientAuthenticationOptions();
    IssuerRevocationLists.Apply(options, Store().Read);
    return options.RemoteCertificateValidationCallback!(options, leaf, chain, SslPolicyErrors.RemoteCertificateChainErrors);
}

void RefuseRead() => Throws<IOException>(() => Store().Read(address, default));
static void RefuseFolder(string path) => Throws<IOException>(() => new StoredCertificateLists(path));
static void Require(bool ok) { if (!ok) throw new Exception("Assertion failed"); }
static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

void Platform(string label, Action test)
{
    if (args.Contains("without-platform")) skipped++;
    else Check("platform " + label, test);
}

void Check(string label, Action test)
{
    folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    try { test(); passed++; Console.WriteLine("PASS " + label); }
    catch (Exception error) { failed++; Console.WriteLine($"FAIL {label}: {error.Message}"); }
    finally { Directory.Delete(folder, true); }
}
