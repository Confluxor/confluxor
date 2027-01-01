using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

/// <summary>
/// The sender's own code must also work inside the network limit that the setup gives it. The limit closes macOS's directory
/// service, so a program there cannot ask which groups an account is in, and some file functions of .NET do ask that.
/// </summary>
internal static class NetworkLimitChecks
{
    private const string Read = "read-in-the-limit", Start = "start-in-the-limit";

    /// <summary>The part that runs inside the limit, as a second copy of this program.</summary>
    internal static async Task<int?> Inside(string[] args)
    {
        if (args is [Read, var file, var pin])
        {
            try { return ChatGptOAuthTransport.ReadPinned(file, pin, 4096).Length == 1 ? 0 : 1; }
            catch (Exception error) when (error is InvalidOperationException or IOException) { return 3; }
        }
        return args is [Start, var settings, var route, var settingsPin, var transportPin]
            ? await DedicatedSubscriptionNativeHost.RunGuardedAsync(settings, route, settingsPin, transportPin, checkOnly: true, PosixPrivateStorage.User) : null;
    }

    internal static void Run(string fixture, SetupLayout at, SetupRequest request, Action<string, bool> check)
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
    }

    /// <summary>The sender's whole check command inside the limit.</summary>
    internal static bool Starts(SetupLayout at, SetupRequest request, SenderFiles files) =>
        Limited(at, request, Start, at.SenderSettings, at.Route, files.SettingsSha256, files.TransportSha256) == 0;

    // The limit that the setup writes. Only this program is added to the ones that may start.
    private static int Limited(SetupLayout at, SetupRequest request, params string[] arguments)
    {
        var limit = Encoding.UTF8.GetString(SetupFiles.NetworkLimit(at, request)) + $"\n(allow process-exec (literal \"{Environment.ProcessPath}\"))";
        using var program = Process.Start(new ProcessStartInfo("/usr/bin/sandbox-exec", ["-p", limit, Environment.ProcessPath!, .. arguments])
            { Environment = { ["HOME"] = "/var/empty", ["DOTNET_EnableDiagnostics"] = "0" } })!;
        program.WaitForExit();
        return program.ExitCode;
    }
}
