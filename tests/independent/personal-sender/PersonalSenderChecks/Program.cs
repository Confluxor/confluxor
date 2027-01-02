using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// Offline checks of the personal sender that runs under its own hidden account. They use made-up values, temporary
// folders and private sockets. No provider, credential, installation, hidden account or administrator right is used.
if (OperatingSystem.IsWindows() || PosixPrivateStorage.User == 0)
    throw new InvalidOperationException("Run as a non-root macOS or Linux user.");

if (RestartChecks.Inside(args) is { } inside) return inside;

// A short real path: macOS links /tmp, and a private socket's name may use at most 104 bytes.
var fixture = Directory.CreateDirectory(Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp",
    "ps-" + Guid.NewGuid().ToString("N")[..8]), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
try
{
    var checks = new Checks(fixture);
    if (args is [] or ["identity"]) await IdentityChecks.Run(checks);
    if (args is [] or ["guard"]) await GuardChecks.Run(checks);
    if (args is [] or ["send"]) { await SendingChecks.Handover(checks); await SendingChecks.Run(checks); }
    if (args is [] or ["worker"]) await WorkerChecks.Run(checks);
    if (args is [] or ["renewal"]) await RenewalChecks.Run(checks);
    if (args is [] or ["start"]) await StartChecks.Run(checks);
    if (args is [] or ["launch"]) await LaunchChecks.Run(checks);
    if (args is [] or ["restart"]) await RestartChecks.Run(checks);
    Console.WriteLine($"Personal sender: {checks.Passed} passed, {checks.Failed} failed, {checks.Skipped} skipped.");
    return checks.Failed == 0 && checks.Passed > 0 ? 0 : 1;
}
finally { Directory.Delete(fixture, recursive: true); }

internal sealed class Checks(string fixture)
{
    private int folders;
    internal int Passed { get; private set; }
    internal int Failed { get; private set; }
    internal int Skipped { get; private set; }

    internal async Task Check(string name, Func<Task> body, bool macOnly = false)
    {
        if (macOnly && !OperatingSystem.IsMacOS())
        {
            Skipped++;
            Console.WriteLine("SKIP " + name + " (macOS only)");
            return;
        }
        try
        {
            await body().WaitAsync(TimeSpan.FromSeconds(60));
            Passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception error)
        {
            Failed++;
            Console.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
        }
    }

    internal Task Check(string name, Action body, bool macOnly = false) =>
        Check(name, () => { body(); return Task.CompletedTask; }, macOnly);

    /// <summary>A new folder that others may read but not change, like one that an installer makes.</summary>
    internal string Folder(int mode = 0b111_101_101)
    {
        var path = Directory.CreateDirectory(Path.Combine(fixture, "f" + ++folders)).FullName;
        File.SetUnixFileMode(path, (UnixFileMode)mode); // Set afterwards, because a new folder does not get every bit.
        return path;
    }

    internal static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    internal static void Refused(Action action, string detail)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("accepted: " + detail);
    }
}
