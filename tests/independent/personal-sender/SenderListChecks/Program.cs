using System.Diagnostics;
using System.Formats.Asn1;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using static Checks;
using static Confluxor.Worker.Inference.DedicatedProviderSender;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

if (OperatingSystem.IsWindows() || PosixPrivateStorage.User == 0) return 1;
var me = PosixPrivateStorage.User;
var endpoint = new Uri("https://api.openai.com/v1/responses");
if (args is ["native", var home, var pin, var socket])
{
    // Exercise the installed sender's startup check before the first refresh, using the
    // existing made-up installation and the current account in place of the installer.
    using var installed = new StartChecks.Installed(new Checks(home));
    var installedTransport = Path.Combine(installed.Folder, "transport");
    Directory.Move(Path.Combine(home, "transport"), installedTransport);
    var startup = await DedicatedSubscriptionNativeHost.RunGuardedAsync(installed.ServicePath, installed.RoutePath,
        installed.Pin, pin, checkOnly: true, me);
    if (startup != 0) return 1;
    var prepare = PersonalSubscriptionTransport.PrepareConnected(installed.Folder, pin, endpoint, 4096, 10, 4096, me);
    Console.WriteLine("ready");
    while (Console.ReadLine() == "send")
    {
        var transport = prepare();
        Console.WriteLine("prepared");
        if (Console.ReadLine() != "connect") return 1;
        using var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket));
        using var client = new HttpClient(transport(connection, endpoint));
        try
        {
            using var response = await client.PostAsync(endpoint, new StringContent("example"));
            Console.WriteLine((int)response.StatusCode);
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.SecureConnectionError)
        { Console.WriteLine("TLS refused"); }
    }
    return 0;
}

if (args is ["limited", var directory, var subject])
{
    try { return new PersonalRevocationLists(directory, Convert.FromHexString(subject), TimeProvider.System, me).Read().Length > 0 ? 0 : 1; }
    catch (PersonalGuardRefusal e) when (e.Reason == "lists-unreadable") { return 3; }
}

var temp = Directory.CreateDirectory(Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp",
    "sl-" + Guid.NewGuid().ToString("N")[..8]), (UnixFileMode)448).FullName;
var checks = new Checks(temp);
try
{
    using var make = Process.Start("python3", ["-I", "-B", Path.Combine(AppContext.BaseDirectory, "certificates.py"), temp])!;
    await make.WaitForExitAsync();
    Require(make.ExitCode == 0, "fixture generation");
    byte[] Der(string name) => File.ReadAllBytes(Path.Combine(temp, name + ".der"));
    using var root = X509CertificateLoader.LoadCertificate(Der("root"));
    var issuer = root.SubjectName.RawData;
    var clock = new SendingChecks.MovableClock { Now = DateTimeOffset.UtcNow };
    PersonalRevocationLists Reader(string folder) => new(folder, issuer, clock, me);
    void WriteList(string file, string name)
    {
        File.WriteAllBytes(file, Der(name));
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }
    string Put(string folder, string name, int index = 0)
    {
        var file = Path.Combine(folder, $"{index:x64}.crl");
        WriteList(file, name);
        return file;
    }
    void Exactly(byte[] pem, params string[] names)
    {
        var text = Encoding.ASCII.GetString(pem).AsSpan().Trim();
        var expected = names.ToList();
        while (!text.IsEmpty)
        {
            var fields = PemEncoding.Find(text);
            Require(fields.Location.Start.Value == 0 && text[fields.Label].SequenceEqual("X509 CRL"), "unexpected PEM");
            var bytes = Convert.FromBase64String(text[fields.Base64Data].ToString());
            var index = expected.FindIndex(name => Der(name).SequenceEqual(bytes));
            Require(index >= 0, "unexpected DER in bundle");
            expected.RemoveAt(index);
            text = text[fields.Location.End..].Trim();
        }
        Require(expected.Count == 0, "missing list");
    }
    Task Case(string name, Action<string> action, bool mac = false) => checks.Check(name, () => action(checks.Folder()), mac);
    await Case("DER survives PEM, unrelated names are ignored", d =>
    {
        Put(d, "base"); Put(d, "good", 1);
        foreach (var name in new[] { "refresh.lock", new string('a', 64) + ".crl.new", new string('B', 64) + ".crl",
            new string('g', 64) + ".crl", new string('f', 63) + ".crl", "short.crl" })
            File.WriteAllText(Path.Combine(d, name), "ignored");
        Exactly(Reader(d).Read(), "base", "good");
    });
    await Case("missing folder", d => Refuses(Reader(d + "/absent")));
    await Case("empty folder", d => Refuses(Reader(d), "lists-not-current"));
    await Case("only another issuer", d => { Put(d, "good"); Refuses(Reader(d), "lists-not-current"); });
    await Case("wrong owner", d => { Put(d, "base"); Refuses(new(d, issuer, clock, me + 1)); });
    await Case("unsafe folder", d => { Put(d, "base"); File.SetUnixFileMode(d, (UnixFileMode)511); Refuses(Reader(d)); });
    foreach (var (name, damage) in new (string, Action<string>)[]
    {
        ("empty file", p => File.WriteAllBytes(p, [])),
        ("oversized file", p => File.WriteAllBytes(p, new byte[8 * 1024 * 1024 + 1])),
        ("not a list", p => File.WriteAllBytes(p, Der("root"))),
        ("trailing data", p => File.AppendAllText(p, "x")),
        ("missing nextUpdate", p => File.WriteAllBytes(p, WithoutNext(Der("good")))),
        ("directory", p => { File.Delete(p); Directory.CreateDirectory(p); }),
        ("writable by others", p => File.SetUnixFileMode(p, (UnixFileMode)438)),
        ("symbolic link", p => { File.Delete(p); File.CreateSymbolicLink(p, Path.Combine(temp, "good.der")); })
    })
        await Case(name + " beside a good list", d => { Put(d, "base"); damage(Put(d, "good", 1)); Refuses(Reader(d)); });

    foreach (var name in new[] { "expired", "future" })
        await Case("omit " + name, d => { Put(d, "base"); Put(d, name, 1); Exactly(Reader(d).Read(), "base"); });
    var (start, end) = Dates(Der("base"));
    foreach (var now in new[] { start.AddTicks(-1), start, end.AddTicks(-1), end })
        await Case("validity at " + now.ToString("O"), d =>
        {
            Put(d, "base");
            var reader = new PersonalRevocationLists(d, issuer, new SendingChecks.MovableClock { Now = now }, me);
            if (now < start || now >= end) Refuses(reader, "lists-not-current");
            else Exactly(reader.Read(), "base");
        });
    foreach (var count in new[] { 64, 65 })
        await Case(count + " current lists", d =>
        {
            for (int i = 0; i < count; i++) Put(d, "base", i);
            Put(d, "expired", count);
            if (count == 64) Exactly(Reader(d).Read(), Enumerable.Repeat("base", count).ToArray());
            else Refuses(Reader(d), "lists-too-large");
        });
    await Case("PEM exceeds 8 MiB", d =>
    {
        for (int i = 0; i < 64; i++) Put(d, "large", i);
        Refuses(Reader(d), "lists-too-large");
    });
    await Case("replacement on same reader", d =>
    {
        var file = Put(d, "base");
        var reader = Reader(d);
        Exactly(reader.Read(), "base");
        WriteList(file + ".new", "replacement");
        File.Move(file + ".new", file, true);
        Exactly(reader.Read(), "replacement");
    });

    var parent = checks.Folder();
    var transportDir = Directory.CreateDirectory(Path.Combine(parent, "transport")).FullName;
    File.WriteAllBytes(Path.Combine(transportDir, "root.der"), Der("root"));
    File.WriteAllBytes(Path.Combine(transportDir, "bridge.dylib"), [1]);
    string Selection(int version, object extra)
    {
        var fields = new Dictionary<string, object> { ["version"] = version, ["librarySha256"] = Digest([1]), ["rootSha256"] = Digest(Der("root")) };
        foreach (var property in extra.GetType().GetProperties()) fields.Add(property.Name, property.GetValue(extra)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(fields);
        File.WriteAllBytes(Path.Combine(transportDir, "selection.json"), bytes);
        return Digest(bytes);
    }
    var path = checks.Folder();
    await checks.Check("connected v2 reaches library loading with empty folder and no fixed PEM", () =>
    {
        try { PersonalSubscriptionTransport.LoadConnected(parent, Selection(2, new { revocationLists = path }), endpoint, 4096, 10, 4096); }
        catch (DllNotFoundException) { return; }
        throw new Exception("loaded fake library");
    });
    await checks.Check("ordinary Load refuses v2", () =>
        Reject(() => PersonalSubscriptionTransport.Load(parent, Selection(2, new { revocationLists = path }), endpoint, 4096, 10, 4096)));
    foreach (var (name, version, extra) in new (string, int, object)[]
    {
        ("mixed v1", 1, new { revocationLists = path, revocationsSha256 = Digest([1]) }),
        ("mixed v2", 2, new { revocationLists = path, revocationsSha256 = Digest([1]) }),
        ("null foreign field", 2, new { revocationLists = path, revocationsSha256 = (string?)null }),
        ("relative", 2, new { revocationLists = "lists" }),
        ("parent", 2, new { revocationLists = path + "/../lists" }),
        ("double separator", 2, new { revocationLists = path + "//lists" }),
        ("version 3", 3, new { revocationLists = path })
    })
        await checks.Check("reject " + name, () => Reject(() =>
            PersonalSubscriptionTransport.LoadConnected(parent, Selection(version, extra), endpoint, 4096, 10, 4096)));

    await checks.Check("refuse before token, record not sent, repair for new work", async () =>
    {
        var d = checks.Folder();
        var file = Put(d, "base");
        File.WriteAllBytes(file, []);
        await WholeCall(checks, Reader(d), () => Put(d, "base"));
    }, macOnly: true);
    foreach (var link in new[] { false, true })
        await Case("network limit " + (link ? "refuses link" : "reads list"), d =>
        {
            var file = Put(d, "base");
            if (link) { File.Delete(file); File.CreateSymbolicLink(file, Path.Combine(temp, "base.der")); }
            Require(Limited(d, issuer) == (link ? 3 : 0), "unexpected child result");
        }, true);
}
catch (Exception e) { checks.Fail("setup", e); }
finally { Directory.Delete(temp, recursive: true); }
return checks.Result();

static void Reject(Action action)
{
    try { action(); }
    catch (Exception e) when (e is JsonException or InvalidDataException) { return; }
    throw new Exception("accepted invalid selection");
}

static void Refuses(PersonalRevocationLists lists, string reason = "lists-unreadable")
{
    try { lists.Read(); }
    catch (PersonalGuardRefusal e) when (e.Reason == reason) { return; }
    throw new Exception("expected " + reason);
}

static (DateTimeOffset, DateTimeOffset) Dates(byte[] der)
{
    var tbs = new AsnReader(der, AsnEncodingRules.DER).ReadSequence().ReadSequence();
    for (int i = 0; i < 3; i++) tbs.ReadEncodedValue();
    return (tbs.ReadUtcTime(), tbs.ReadUtcTime());
}

static byte[] WithoutNext(byte[] der)
{
    var outer = new AsnReader(der, AsnEncodingRules.DER).ReadSequence();
    var tbs = outer.ReadSequence();
    var writer = new AsnWriter(AsnEncodingRules.DER);
    using (writer.PushSequence())
    {
        using (writer.PushSequence())
        {
            for (int i = 0; i < 4; i++) writer.WriteEncodedValue(tbs.ReadEncodedValue().Span);
            tbs.ReadUtcTime();
            while (tbs.HasData) writer.WriteEncodedValue(tbs.ReadEncodedValue().Span);
        }
        while (outer.HasData) writer.WriteEncodedValue(outer.ReadEncodedValue().Span);
    }
    return writer.Encode();
}

// The registered suite keeps its sender fixture private. Reuse its real permit, scheduler,
// guard socket and provider without changing that suite or its count.
static async Task WholeCall(Checks checks, PersonalRevocationLists lists, Action repair)
{
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var type = typeof(SendingChecks).GetNestedType("Fixture", BindingFlags.NonPublic)!;
    await using var fixture = (IAsyncDisposable)Activator.CreateInstance(type, flags, null, [checks, null], null)!;
    T Get<T>(string name) => (T)type.GetProperty(name, flags)!.GetValue(fixture)!;
    var service = (PersonalSenderService)type.GetField("service", flags)!.GetValue(fixture)!;
    var provider = type.GetMethod("Transport", flags)!.CreateDelegate<Func<Socket, Uri, HttpMessageHandler>>(fixture);
    var binding = Get<SenderProof.Binding>("Binding");
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var publicKey = signer.ExportSubjectPublicKeyInfo();
    var route = new PersonalGuardedRoute(service, binding, new(new(publicKey, Digest(publicKey), binding),
        Get<SendingChecks.MovableClock>("Clock")), new PersonalGuardClient(service.GuardSocket, PosixPrivateStorage.User),
        () => { lists.Read(); return provider; });
    type.GetField("route", flags)!.SetValue(fixture, route);
    Task<DedicatedSubscriptionHandoff.Receipt?> Receive(long sequence)
    {
        var proof = (SenderProof.Payload)type.GetMethod("Proof", flags)!.Invoke(fixture, null)!;
        // Only the proof is given. Every other parameter keeps its default, also one that the fixture gets later.
        var receive = type.GetMethod("Receive", flags)!;
        return (Task<DedicatedSubscriptionHandoff.Receipt?>)receive.Invoke(fixture,
            [SenderProof.Sign(proof with { Sequence = sequence }, signer), .. receive.GetParameters().Skip(1).Select(parameter => parameter.DefaultValue)])!;
    }
    var error = Console.Error;
    var log = new StringWriter();
    Console.SetError(log);
    try { Require(await Receive(1) is { NotSent: true }, "missing not-sent receipt"); }
    finally { Console.SetError(error); }
    Require(log.ToString().Contains("stage=guard reason=lists-unreadable\n", StringComparison.Ordinal) &&
        Directory.Exists(Get<string>("Claim")) && Get<IReadOnlyList<string>>("Steps").Count == 0 && Get<int>("Sent") == 0,
        "wrong reason, missing record or reached guard");
    repair();
    type.GetMethod("NewDispatch", flags)!.Invoke(fixture, [true]);
    Require(await Receive(2) is { Status: ExecutionStatus.Succeeded } && Get<int>("Sent") == 1, "new work failed");
}

static int Limited(string directory, byte[] issuer)
{
    const string limit = """
        (version 1)
        (allow default)
        (deny network*)
        (deny job-creation)
        (deny mach-lookup)
        (deny appleevent-send)
        (allow mach-lookup (global-name "com.apple.trustd") (global-name "com.apple.trustd.agent") (global-name "com.apple.SecurityServer"))
        """;
    using var child = Process.Start(new ProcessStartInfo("/usr/bin/sandbox-exec",
        ["-p", limit, Environment.ProcessPath!, "limited", directory, Convert.ToHexString(issuer)])
        { Environment = { ["HOME"] = "/var/empty", ["DOTNET_EnableDiagnostics"] = "0" } })!;
    child.WaitForExit();
    return child.ExitCode;
}

internal sealed class Checks(string temp)
{
    private int passed, failed, skipped;
    internal string Folder(int mode = 493)
    {
        var path = Directory.CreateDirectory(Path.Combine(temp, Guid.NewGuid().ToString("N")[..8])).FullName;
        File.SetUnixFileMode(path, (UnixFileMode)mode);
        return path;
    }
    internal static void Refused(Action action, string detail)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("accepted " + detail);
    }
    internal static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    internal Task Check(string name, Action body, bool macOnly = false) =>
        Check(name, () => { body(); return Task.CompletedTask; }, macOnly);
    internal async Task Check(string name, Func<Task> body, bool macOnly = false)
    {
        if (macOnly && !OperatingSystem.IsMacOS()) { skipped++; Console.WriteLine("SKIP " + name); return; }
        try { await body().WaitAsync(TimeSpan.FromSeconds(60)); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception e) { Fail(name, e); }
    }
    internal void Fail(string name, Exception e)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {e.GetType().Name} {e.Message}");
    }
    internal int Result()
    {
        Console.WriteLine($"Sender lists: {passed} passed, {failed} failed, {skipped} skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}
