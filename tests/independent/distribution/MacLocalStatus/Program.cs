using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Confluxor.Host;

[assembly: SupportedOSPlatform("macos")]

// A second process holds a file the way the portal command or a Worker does.
if (args is ["--hold", var heldPath])
{
    using var held = new FileStream(heldPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    Console.WriteLine("held");
    Console.ReadLine();
    return 0;
}

if (args is not ([_] or [_, "--native-postgres"]) || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
    throw new ArgumentException("Supply an existing absolute scratch directory and optionally --native-postgres.");
if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
{
    Console.WriteLine("SKIP the local status fixture requires Apple Silicon macOS.");
    return 77;
}

var parent = args[0];
var passed = 0;
var failed = 0;

await Check("Status works while another local command holds the installation marker", async () =>
{
    using var profile = new Fixture(parent);
    using var portal = Holder.Start(Path.Combine(profile.Root, "installation"));
    var status = await profile.Run("status");
    Require(status.Error is null, status);
    Require(status.Output.Contains("prepared and stopped"), status);
});

await Check("Stop names the command that holds the profile instead of a generic failure", async () =>
{
    using var profile = new Fixture(parent);
    using var other = Holder.Start(Path.Combine(profile.Root, "installation"));
    var stop = await profile.Run("stop");
    Require(stop.Error is LocalSetupException && stop.Error.Message.Contains("Another local setup command"), stop);
});

await Check("An open portal window does not keep the profile locked", async () =>
{
    using var profile = new Fixture(parent);
    using var worker = profile.StartWorker();
    var opened = Path.Combine(profile.Base, "opened");
    var close = Path.Combine(profile.Base, "close");
    profile.Script(Path.Combine(profile.Release, "local-portal"), $"/usr/bin/touch '{opened}'\nwhile [ ! -e '{close}' ]; do /bin/sleep 0.05; done");
    Directory.CreateDirectory(Path.Combine(profile.Release, "console"));
    var portal = profile.Run("portal", capture: false);
    try
    {
        for (var wait = 0; wait < 200 && !File.Exists(opened) && !portal.IsCompleted; wait++) await Task.Delay(50);
        if (!File.Exists(opened)) throw new InvalidOperationException("The portal stand-in did not open: " + (await portal).Error?.Message);
        using var free = new FileStream(Path.Combine(profile.Root, "installation"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    finally { File.WriteAllText(close, ""); }
    Require((await portal).Error is null, await portal);
});

await Check("A stopped profile is reported stopped and named", async () =>
{
    using var profile = new Fixture(parent);
    var status = await profile.Run("status");
    Require(status.Error is null && status.Output.Contains(profile.Name) && status.Output.Contains("prepared and stopped"), status);
});

await Check("A missing profile says so and creates nothing", async () =>
{
    using var profile = new Fixture(parent);
    Directory.Delete(profile.Root, true);
    Problem(await profile.Run("status"), "PROFILE_NOT_FOUND");
    Require(!Directory.Exists(profile.Root), new("Status created the missing profile.", null));
});

await Check("A profile copied from another name is refused without reading further", async () =>
{
    using var profile = new Fixture(parent);
    var marker = Path.Combine(profile.Root, "installation");
    File.WriteAllText(marker, MacLocalInstallation.InstallationMarker(Guid.NewGuid(), "other-profile"));
    var status = await profile.Run("status");
    Problem(status, "PROFILE_MISMATCH");
    Require(!status.All.Contains("other-profile") && !status.Output.Contains("PostgreSQL"), status);
});

await Check("Unsafe profile directory permissions are named", async () =>
{
    using var profile = new Fixture(parent);
    File.SetUnixFileMode(profile.Root, Fixture.Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
    Problem(await profile.Run("status"), "PROFILE_PERMISSIONS");
});

await Check("Interrupted preparation points to prepare", async () =>
{
    using var profile = new Fixture(parent);
    Directory.Delete(profile.Profile, true);
    var status = await profile.Run("status");
    Problem(status, "CONFIGURATION_INCOMPLETE");
    Require(status.Output.Contains("prepare"), status);
});

await Check("Damaged settings do not hide the other components", async () =>
{
    using var profile = new Fixture(parent);
    File.WriteAllText(Path.Combine(profile.Profile, "local-settings"), "{broken");
    var status = await profile.Run("status");
    Problem(status, "CONFIGURATION_INVALID");
    Require(status.Output.Contains("PostgreSQL") && status.Output.Contains("Worker") && !status.Output.Contains("prepared and stopped"), status);
    Require(status.Output.Contains("Cause: Json") && !status.All.Contains("LineNumber"), status);
});

await Check("A credential file with shared permissions is named without its content", async () =>
{
    using var profile = new Fixture(parent);
    File.SetUnixFileMode(Path.Combine(profile.Profile, "management.frames"),
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
    var status = await profile.Run("status");
    Problem(status, "FILES_PERMISSIONS");
    Require(status.Output.Contains("management.frames") && !status.All.Contains("fixture-secret"), status);
});

await Check("A missing credential file is distinct from a permission problem", async () =>
{
    using var profile = new Fixture(parent);
    File.Delete(Path.Combine(profile.Profile, "runtime", "production-runtime"));
    Problem(await profile.Run("status"), "FILES_MISSING");
});

await Check("Missing, invalid and expired TLS material are distinct", async () =>
{
    using (var profile = new Fixture(parent))
    {
        File.Delete(Path.Combine(profile.Profile, "management-ca.pem"));
        Problem(await profile.Run("status"), "TLS_FILE_MISSING");
    }
    using (var profile = new Fixture(parent))
    {
        File.WriteAllText(Path.Combine(profile.Profile, "management.pem"), "not a certificate");
        var status = await profile.Run("status");
        Problem(status, "TLS_INVALID");
        Require(status.Output.Contains("Cause: "), status);
    }
    using (var profile = new Fixture(parent))
    {
        profile.ExpireCertificate();
        var status = await profile.Run("status");
        Problem(status, "TLS_EXPIRED");
        Require(status.All.Contains("The services are stopped."), status);
    }
});

await Check("Certificate dates do not follow the calendar of the Mac's region", async () =>
{
    var region = CultureInfo.CurrentCulture;
    try
    {
        // Saudi Arabia uses the Hijri calendar by default.
        CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
        using var profile = new Fixture(parent);
        var valid = await profile.Run("status");
        Require(valid.Error is null && valid.Output.Contains("is valid until " + profile.CertificateDates().To), valid);
        profile.ExpireCertificate();
        var expired = await profile.Run("status");
        Problem(expired, "TLS_EXPIRED");
        var (from, to) = profile.CertificateDates();
        Require(expired.Output.Contains($"is valid only from {from} to {to}."), expired);
    }
    finally { CultureInfo.CurrentCulture = region; }
});

await Check("A Worker left behind by launchd is not reported as stopped", async () =>
{
    using var profile = new Fixture(parent);
    using var worker = Holder.Start(Path.Combine(profile.Profile, "state", "management.lock"));
    var status = await profile.Run("status");
    Problem(status, "WORKER_LINGERING");
    Require(!status.Output.Contains("prepared and stopped") && status.All.Contains("backup"), status);
});

await Check("A loaded Worker job without a process is reported", async () =>
{
    using var profile = new Fixture(parent);
    profile.Job("management", null);
    Problem(await profile.Run("status"), "WORKER_NOT_RUNNING");
});

await Check("A job with this label from another location is left alone", async () =>
{
    using var profile = new Fixture(parent);
    File.WriteAllText(Path.Combine(profile.Jobs, profile.Label("management")), "path = /different.plist\npid = 987\n");
    Problem(await profile.Run("status"), "WORKER_FOREIGN");
});

await Check("A stale PostgreSQL PID file is not a running database", async () =>
{
    using var profile = new Fixture(parent);
    profile.PostmasterFile(FinishedProcess(), DateTimeOffset.UtcNow);
    Problem(await profile.Run("status"), "POSTGRESQL_STALE_PID");
});

await Check("A PID that now belongs to another process is stale evidence", async () =>
{
    using var profile = new Fixture(parent);
    using var unrelated = Process.Start("/bin/sleep", "60");
    try
    {
        profile.PostmasterFile(unrelated.Id, DateTimeOffset.UtcNow.AddDays(-2));
        Problem(await profile.Run("status"), "POSTGRESQL_STALE_PID");
        Require(!unrelated.HasExited, new("Status stopped an unrelated process.", null));
    }
    finally { unrelated.Kill(); }
});

await Check("A PID file for another cluster is refused", async () =>
{
    using var profile = new Fixture(parent);
    profile.PostmasterFile(987, DateTimeOffset.UtcNow, port: 40999);
    Problem(await profile.Run("status"), "POSTGRESQL_UNVERIFIED");
});

await Check("A running Worker without PostgreSQL keeps both results", async () =>
{
    using var profile = new Fixture(parent);
    using var worker = profile.StartWorker();
    var status = await profile.Run("status");
    Problem(status, "POSTGRESQL_NOT_RUNNING");
    Require(status.Output.Contains("[ok] Worker") && !status.Output.Contains("is ready at"), status);
});

await Check("Closed port, failed readiness and wrong certificate are distinct", async () =>
{
    using var profile = new Fixture(parent);
    using var worker = profile.StartWorker(listen: false, ready: false);
    var closed = await profile.Run("status");
    Problem(closed, "HTTPS_UNREACHABLE");
    Require(closed.Output.Contains("Cause: SocketException, ConnectionRefused"), closed);
    using (var listener = profile.Listen())
        Problem(await profile.Run("status"), "HTTPS_NOT_READY");
    using var other = new Fixture(parent);
    using var server = profile.ServeCertificateFrom(other);
    Problem(await profile.Run("status"), "HTTPS_UNTRUSTED");
});

await Check("Without a desktop session services are unknown, not stopped", async () =>
{
    using var profile = new Fixture(parent);
    File.WriteAllText(Path.Combine(profile.Jobs, "no-domain"), "");
    var status = await profile.Run("status");
    Problem(status, "SESSION_UNAVAILABLE");
    Require(!status.Output.Contains("prepared and stopped"), status);
});

if (args.Length == 2)
{
    await Check("A healthy profile is ready, and stopping PostgreSQL alone is reported", async () =>
    {
        var bin = await MacLocalPostgreSql.Find(null, CancellationToken.None);
        using var profile = new Fixture(parent, bin);
        await profile.PrepareDatabase();
        using var worker = profile.StartWorker();
        using var database = profile.StartDatabase();
        await MacLocalPostgreSql.WaitForPostmasterReady(profile.Database, profile.PostgresPort, CancellationToken.None);
        profile.Job("postgres", database.Id);
        var healthy = await profile.Run("status");
        Require(healthy.Error is null && healthy.Output.Contains($"is ready at https://127.0.0.1:{profile.WorkerPort}"), healthy);

        var password = Path.Combine(profile.Profile, "runtime", "production-runtime");
        var original = File.ReadAllText(password);
        File.WriteAllText(password, "wrong-fixture-password");
        var refused = await profile.Run("status");
        Problem(refused, "POSTGRESQL_CHECK_FAILED");
        Require(refused.Output.Contains("Cause: PostgresException, 28P01"), refused);
        Require(!refused.All.Contains("wrong-fixture-password") && refused.Output.Contains("[ok] Worker"), refused);
        File.WriteAllText(password, original);

        // Simulate a crash, then follow the documented recovery with the PostgreSQL tools.
        database.Kill();
        await database.WaitForExitAsync();
        File.Delete(Path.Combine(profile.Jobs, profile.Label("postgres")));
        worker.Dispose();
        File.Delete(Path.Combine(profile.Jobs, profile.Label("management")));
        Problem(await profile.Run("status"), "POSTGRESQL_STALE_PID");
        profile.PgCtl("-w", "-l", Path.Combine(profile.Base, "recovery.log"), "start");
        Problem(await profile.Run("status"), "POSTGRESQL_LINGERING");
        profile.PgCtl("-m", "smart", "-w", "stop");
        var stopped = await profile.Run("status");
        Require(stopped.Error is null && stopped.Output.Contains("prepared and stopped"), stopped);
    });
}

Console.WriteLine($"Local status: {passed} passed, {failed} failed, 0 skipped.");
return failed == 0 ? 0 : 1;

async Task Check(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception error) when (error is not OutOfMemoryException) { failed++; Console.WriteLine($"FAIL {name}\n     {error.GetType().Name}: {error.Message}"); }
}

static void Require(bool condition, Result result)
{
    if (!condition) throw new InvalidOperationException("Unexpected result:\n" + result.All);
}

// Every problem needs its code, a next step, exit 2 and no advice to rerun the same check.
static void Problem(Result result, string code)
{
    Require(result.Error is LocalSetupException && result.Output.Contains($"({code})") && result.Output.Contains("Next:"), result);
    Require(!result.All.Contains("Inspect local status", StringComparison.OrdinalIgnoreCase) &&
        !result.All.Contains("is ready at"), result);
    // A cause is a type and a code. A path, a message or file content does not fit this form.
    Require(result.Output.Split('\n').Where(line => line.Contains("Cause:")).All(line =>
        Regex.IsMatch(line, "^    Cause: [A-Za-z0-9]+, [A-Za-z0-9]+$")), result);
}

static int FinishedProcess()
{
    using var process = Process.Start("/usr/bin/true");
    process.WaitForExit();
    return process.Id;
}

internal sealed record Result(string Output, Exception? Error)
{
    internal string All => Output + "\n" + Error?.GetType().Name + ": " + Error?.Message;
}

internal sealed class Holder : IDisposable
{
    private readonly Process process;
    private bool disposed;
    private Holder(Process process) => this.process = process;
    internal int Id => process.Id;

    internal static Holder Start(string path)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("--hold");
        start.ArgumentList.Add(path);
        var process = Process.Start(start)!;
        if (process.StandardOutput.ReadLine() != "held") throw new InvalidOperationException("The holder did not start.");
        return new(process);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        process.StandardInput.WriteLine();
        process.WaitForExit();
        process.Dispose();
    }
}

internal sealed class Fixture : IDisposable
{
    internal const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    [DllImport("libc", EntryPoint = "geteuid")] private static extern uint EffectiveUser();
    private readonly List<IDisposable> owned = [];

    internal string Name { get; } = "t52-" + Guid.NewGuid().ToString("N")[..8];
    internal string Base { get; }
    internal string Root { get; }
    internal string Profile { get; }
    internal string Database { get; }
    internal string Release { get; }
    internal string Jobs { get; }
    internal string Bin { get; }
    internal int PostgresPort { get; } = FreePort();
    internal int WorkerPort { get; } = FreePort();

    internal Fixture(string parent, string bin = "/fixture/postgresql/bin")
    {
        Bin = bin;
        Base = Path.Combine(parent, "status-" + Guid.NewGuid().ToString("N")[..12]);
        Root = Path.Combine(Base, "profiles", Name);
        Profile = Path.Combine(Root, "profile");
        Database = Path.Combine(Profile, "postgres");
        Release = Path.Combine(Base, "release");
        Jobs = Path.Combine(Base, "jobs");
        foreach (var path in new[] { Base, Path.GetDirectoryName(Root)!, Root, Profile, Path.Combine(Profile, "state"), Release, Jobs })
            Directory.CreateDirectory(path, Private);
        MacLocalInstallation.WritePrivate(Path.Combine(Root, "installation"), MacLocalInstallation.InstallationMarker(Guid.NewGuid(), Name));
        MacLocalInstallation.WritePrivate(Path.Combine(Profile, "local-settings"),
            JsonSerializer.Serialize(new[] { bin, $"{PostgresPort}", $"{WorkerPort}" }));
        MacLocalInstallation.WritePrivate(Path.Combine(Profile, "management.frames"), "fixture-secret\nfixture-secret\n");
        MacLocalInstallation.WriteCertificate(Profile, "management");
        MacLocalInstallation.WriteCertificate(Profile, "postgres");
        if (bin.StartsWith("/fixture", StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Database, Private);
            Directory.CreateDirectory(Path.Combine(Profile, "runtime"), Private);
            MacLocalInstallation.WritePrivate(Path.Combine(Profile, "runtime", "production-runtime"), "fixture-secret");
        }
        Script(Path.Combine(Release, "Confluxor.Worker"), $"[ \"$1\" = ready ] && [ -e '{Base}/ready' ]");
        // Stands in for launchctl. Anything except a read is recorded and refused.
        Script(Path.Combine(Base, "launchctl"), $"""
            if [ "$1" != print ]; then echo "$@" >> '{Base}/writes'; exit 1; fi
            [ -e '{Jobs}/no-domain' ] && exit 125
            case "$2" in gui/*/*) name="$(/usr/bin/basename "$2")"; [ -e "{Jobs}/$name" ] || exit 113; /bin/cat "{Jobs}/$name";; esac
            exit 0
            """);
    }

    internal string Label(string service) => MacLocalInstallation.ServiceLabel(service, Name);

    internal void Script(string path, string body)
    {
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, Private);
    }

    internal void Job(string service, int? pid) => File.WriteAllText(Path.Combine(Jobs, Label(service)),
        $"\tpath = {Path.Combine(Profile, Label(service) + ".plist")}\n" + (pid is null ? "\tstate = not running\n" : $"\tpid = {pid}\n"));

    internal Holder StartWorker(bool listen = true, bool ready = true)
    {
        var worker = Holder.Start(Path.Combine(Profile, "state", "management.lock"));
        Job("management", worker.Id);
        MacLocalInstallation.WritePrivate(Path.Combine(Profile, Label("management") + ".plist"),
            MacLocalInstallation.BuildLaunchAgent(Root, Label("management"), ["/fixture", "manage"], new()
            {
                ["CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY"] = Profile,
                ["CONFLUXOR_MANAGEMENT_ADMISSION"] = "disabled", ["CONFLUXOR_MANAGEMENT_DISPATCH"] = "disabled",
            }).ToString());
        if (ready) File.WriteAllText(Path.Combine(Base, "ready"), "");
        if (listen) owned.Add(Listen());
        return worker;
    }

    // Accepts and closes connections, so a TLS handshake cannot complete.
    internal IDisposable Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, WorkerPort);
        listener.Start();
        _ = Task.Run(async () =>
        {
            try { while (true) (await listener.AcceptTcpClientAsync()).Dispose(); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or InvalidOperationException) { }
        });
        return listener;
    }

    internal IDisposable ServeCertificateFrom(Fixture other)
    {
        const string program = """
            import socket, ssl, sys
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            context.load_cert_chain(sys.argv[2], sys.argv[3])
            with socket.create_server(("127.0.0.1", int(sys.argv[1]))) as server:
                while True:
                    client, _ = server.accept()
                    try: context.wrap_socket(client, server_side=True).close()
                    except OSError: client.close()
            """;
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var argument in new[] { "-I", "-c", program, $"{WorkerPort}",
            Path.Combine(other.Profile, "management.pem"), Path.Combine(other.Profile, "management.key") })
            start.ArgumentList.Add(argument);
        var server = Process.Start(start)!;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            using var client = new TcpClient();
            try { client.Connect(IPAddress.Loopback, WorkerPort); break; }
            catch (SocketException) { Thread.Sleep(50); }
        }
        return new Stopper(server);
    }

    internal void PostmasterFile(int pid, DateTimeOffset started, int? port = null) =>
        MacLocalInstallation.WritePrivate(Path.Combine(Database, "postmaster.pid"),
            $"{pid}\n{Database}\n{started.ToUnixTimeSeconds()}\n{port ?? PostgresPort}\n\n127.0.0.1\n0 0\nready   \n");

    internal void ExpireCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=expired fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddDays(-9), DateTimeOffset.UtcNow.AddDays(-1), [1, 2, 3, 4]);
        foreach (var name in new[] { "management.pem", "management-ca.pem" })
            File.WriteAllText(Path.Combine(Profile, name), certificate.ExportCertificatePem());
        File.WriteAllText(Path.Combine(Profile, "management.key"), key.ExportPkcs8PrivateKeyPem());
    }

    internal (string From, string To) CertificateDates()
    {
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(Profile, "management.pem")));
        return (certificate.NotBefore.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            certificate.NotAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    internal async Task PrepareDatabase() => await MacLocalPostgreSql.Prepare(Profile, Bin, PostgresPort, CancellationToken.None);

    internal Process StartDatabase()
    {
        var start = new ProcessStartInfo(Path.Combine(Bin, "postgres")) { RedirectStandardError = true };
        start.Environment["LC_ALL"] = "C";
        start.ArgumentList.Add("-D");
        start.ArgumentList.Add(Database);
        var process = Process.Start(start)!;
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginErrorReadLine();
        owned.Add(new Stopper(process));
        return process;
    }

    internal void PgCtl(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Bin, "pg_ctl"));
        start.Environment["LC_ALL"] = "C";
        foreach (var argument in new[] { "-s", "-D", Database }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("pg_ctl failed.");
    }

    // Runs the real command. Reflection keeps this test runnable against the code before the fix.
    internal async Task<Result> Run(string command, bool capture = true)
    {
        var type = typeof(MacLocalInstallation);
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var installation = Activator.CreateInstance(type, all, null, [Root, Release, EffectiveUser(), Name], null)!;
        type.GetProperty("Launchctl", all)?.SetValue(installation, Path.Combine(Base, "launchctl"));
        var before = command == "status" ? Snapshot() : null;
        var console = Console.Out;
        using var output = new StringWriter();
        if (capture) Console.SetOut(output);
        Exception? failure = null;
        try { await (Task)type.GetMethod("Run", all)!.Invoke(installation, [new[] { command }, CancellationToken.None])!; }
        catch (Exception error) { failure = error is TargetInvocationException { InnerException: { } inner } ? inner : error; }
        finally { if (capture) Console.SetOut(console); }
        if (before is not null && (before != Snapshot() || File.Exists(Path.Combine(Base, "writes"))))
            throw new InvalidOperationException("Status changed the profile or asked launchd to change a job.");
        return new(output.ToString(), failure);
    }

    private string Snapshot() => !Directory.Exists(Root) ? "" : string.Join('\n',
        Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories)
            // A running PostgreSQL writes its own cluster files. Its directory is not evidence about status.
            .Where(path => Bin.StartsWith("/fixture", StringComparison.Ordinal) || !path.StartsWith(Database, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => $"{path} {File.GetUnixFileMode(path)} {File.GetLastWriteTimeUtc(path).Ticks} {(File.Exists(path) ? new FileInfo(path).Length : 0)}"));

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        foreach (var item in owned) item.Dispose();
        Directory.Delete(Base, true);
    }

    private sealed class Stopper(Process process) : IDisposable
    {
        public void Dispose()
        {
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(); } }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
    }
}
