using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

const string argumentProbe = "path with spaces\\and a quote\"\\";
if (!OperatingSystem.IsWindows()) return 2;
if (args is ["--hold", var locked])
{
    using var lease = new FileStream(locked, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    await Task.Delay(TimeSpan.FromSeconds(30));
    return 0;
}
if (args is ["--spawn", var leasePath, argumentProbe])
{
    var child = NativeHost(leasePath, "--hold");
    using var launched = Process.Start(child);
    Require(launched is not null, "descendant start");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    while (!File.Exists(leasePath)) await Task.Delay(25, deadline.Token);
    return 0;
}
if (args is not [var parent, var executable]) return 2;
return await RunAsync(parent, executable);

[SupportedOSPlatform("windows")]
static async Task<int> RunAsync(string parent, string executable)
{
    using var identity = WindowsIdentity.GetCurrent();
    if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
    var root = WindowsManagementStorage.EnsurePrivateChildDirectory(parent, "git-check-" + Guid.NewGuid().ToString("N"));
    try
    {
        var source = WindowsManagementStorage.EnsurePrivateChildDirectory(root, "source.git");
        var scratch = WindowsManagementStorage.EnsurePrivateChildDirectory(root, "private scratch");
        var candidate = WindowsManagementStorage.EnsurePrivateChildDirectory(root, "candidate");
        var objects = WindowsManagementStorage.EnsurePrivateChildDirectory(source, "objects");
        File.WriteAllText(Path.Combine(source, "config"), "[core]\n\tbare = true\n");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        var operation = new GitOperation(Guid.NewGuid(), Guid.NewGuid(), "inspect-review", new string('a', 64));
        using (var repository = await IsolatedGitRepository.OpenAsync(executable, source, 40, token, operation, scratch))
        {
            Require(await repository.SourceIsBareAsync(token), "bare source");
            var sourceEntries = Directory.GetFileSystemEntries(objects).Length;
            var bytes = Encoding.UTF8.GetBytes("synthetic candidate");
            var hash = (await repository.RunWithInputAsync(bytes, candidate, token, "hash-object", "-w", "--stdin"))?.Trim();
            Require(hash is { Length: 40 } &&
                await repository.RunWithInputAsync(default, candidate, token, "cat-file", "blob", hash) == "synthetic candidate",
                "candidate object is independently readable");
            Require(Directory.GetFileSystemEntries(objects).Length == sourceEntries, "source objects unchanged");
        }
        Require(!Directory.EnumerateFileSystemEntries(scratch).Any(), "attempt scratch cleaned");
        await RefuseAsync(() => IsolatedGitRepository.OpenAsync(executable, source, 40, token, operation), "missing scratch root");

        var exposed = new FileInfo(Path.Combine(objects, "exposed"));
        File.WriteAllText(exposed.FullName, "synthetic");
        var acl = exposed.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.ReadData, AccessControlType.Allow));
        exposed.SetAccessControl(acl);
        await RefuseAsync(() => IsolatedGitRepository.OpenAsync(executable, source, 40, token, operation, scratch),
            "exposed object leaf");
        Require(!Directory.EnumerateFileSystemEntries(scratch).Any(), "refusal leaves scratch empty");
        var leasePath = Path.Combine(root, "descendant lease");
        var launch = NativeHost(leasePath, "--spawn");
        launch.ArgumentList.Add(argumentProbe);
        using var helper = WindowsTrustedProcess.Start(launch);
        Require(await helper.Completion.WaitAsync(token) == 0 && File.Exists(leasePath) && !CanRead(leasePath),
            "quoted argument and live descendant after the root exits");
        helper.Stop();
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!CanRead(leasePath)) await Task.Delay(25, cleanup.Token);
        Console.WriteLine("Windows Git and trusted process boundary: 9 passed, 0 failed, 0 skipped.");
        return 0;
    }
    finally { Directory.Delete(root, recursive: true); }
}

static ProcessStartInfo NativeHost(string leasePath, string mode)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(leasePath)! };
    start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add(mode);
    start.ArgumentList.Add(leasePath);
    start.Environment.Clear();
    start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    return start;
}

static bool CanRead(string path)
{
    try { using var file = File.OpenRead(path); return true; }
    catch (IOException) { return false; }
}

static async Task RefuseAsync(Func<Task<IsolatedGitRepository>> open, string name)
{
    try { using var ignored = await open(); }
    catch (Exception error) when (error is IOException or InvalidOperationException) { return; }
    throw new InvalidOperationException(name);
}

static void Require(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
}
