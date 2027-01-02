using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;
using static Checks;
using Host = Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost;

/// <summary>macOS starts the installed sender again by itself, and always inside a network limit. The sender must start after
/// its own crash, and its own code must work inside that limit.</summary>
internal static class RestartChecks
{
    private const string Read = "read-in-the-limit", Load = "load-in-the-limit";

    internal static async Task Run(Checks checks)
    {
        // ---- the socket that a killed sender leaves behind

        await checks.Check("a start without an old socket works", () =>
        {
            using var f = new StartChecks.Installed(checks);
            using var state = f.Open();
            Require(Starts(state), "refused");
        }, macOnly: true);
        await checks.Check("the socket of a sender that was killed is removed", () =>
        {
            using var f = new StartChecks.Installed(checks);
            using var state = f.Open();
            Leave(state.MacSocket!);
            Require(Starts(state) && !File.Exists(state.MacSocket), "still there");
        }, macOnly: true);
        await checks.Check("a socket where a program still answers is never removed", () =>
        {
            using var f = new StartChecks.Installed(checks);
            using var state = f.Open();
            using var other = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            other.Bind(new UnixDomainSocketEndPoint(state.MacSocket!));
            other.Listen();
            Require(!Starts(state) && File.Exists(state.MacSocket), "removed");
        }, macOnly: true);
        await checks.Check("a file with the socket's name that is no socket is not removed", () =>
        {
            using var f = new StartChecks.Installed(checks);
            using var state = f.Open();
            File.WriteAllText(state.MacSocket!, "something else");
            Require(!Starts(state) && File.Exists(state.MacSocket), "removed");
        }, macOnly: true);
        await checks.Check("a second sender is refused until the first one has ended", () =>
        {
            using var f = new StartChecks.Installed(checks);
            using var second = f.Open();
            using (var first = f.Open()) Require(Starts(first) && !Starts(second), "two senders");
            Require(Starts(second), "the first one has ended");
        }, macOnly: true);

        // ---- the network limit

        await checks.Check("a pinned file can be read inside the network limit", () =>
        {
            var (file, pin) = Pinned(checks);
            Require(Limited(Read, file, pin) == 0, "not read");
        }, macOnly: true);
        await checks.Check("the HTTPS library is found and checked inside the network limit", () =>
        {
            var (file, pin) = Pinned(checks);
            Require(Limited(Load, file, pin) == 0, "not found");
        }, macOnly: true);
        await checks.Check("links, folders, missing files and other files are still refused inside the network limit", () =>
        {
            var (file, pin) = Pinned(checks);
            string folder = Path.GetDirectoryName(file)!, link = Path.Combine(folder, "link"), linked = Path.Combine(checks.Folder(), "linked");
            File.CreateSymbolicLink(link, file);
            Directory.CreateSymbolicLink(linked, folder);
            foreach (var what in new[] { Read, Load })
            {
                foreach (var path in new[] { link, Path.Combine(linked, "file"), folder, file + "x" })
                    Require(Limited(what, path, pin) == 3, what + " " + Path.GetFileName(path));
                Require(Limited(what, file, new string('0', 64)) == 3, what + " another file");
            }
        }, macOnly: true);
    }

    /// <summary>The part that runs inside the limit, as a second copy of this program. 0 means that the file passed every check.</summary>
    internal static int? Inside(string[] args)
    {
        if (args is not [Read or Load, var file, var pin]) return null;
        try
        {
            if (args[0] == Read) return ChatGptOAuthTransport.ReadPinned(file, pin, 4096).Length == 1 ? 0 : 1;
            HybridCurlTransport.Load(file, pin);
            return 1;
        }
        catch (DllNotFoundException) { return 0; } // The path and the pin were accepted. The made-up file is no library.
        catch (Exception error) when (error is InvalidOperationException or IOException) { return 3; }
    }

    private static (string File, string Pin) Pinned(Checks checks)
    {
        var file = Path.Combine(checks.Folder(), "file");
        File.WriteAllBytes(file, [1]);
        return (file, Convert.ToHexString(SHA256.HashData([1])));
    }

    // The rules that matter here, from the limit that the installer will write: no network, and of macOS's services only the
    // ones for certificates and keys. So a program cannot ask the directory service which groups an account is in.
    private static int Limited(params string[] arguments)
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
        var program = Environment.ProcessPath!;
        string[] itself = Path.GetFileNameWithoutExtension(program) == "dotnet" ? [program, typeof(RestartChecks).Assembly.Location] : [program];
        using var process = Process.Start(new ProcessStartInfo("/usr/bin/sandbox-exec", ["-p", limit, .. itself, .. arguments])
            { Environment = { ["HOME"] = "/var/empty", ["DOTNET_EnableDiagnostics"] = "0" }, RedirectStandardError = true })!;
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static bool Starts(Host.Selection state)
    {
        try { state.RequireUnusedSocket(); return true; }
        catch (Exception error) when (error is IOException or InvalidDataException) { return false; }
    }

    // Closing a socket in .NET deletes its file, but a killed program leaves it. A second name for the file does the same.
    private static void Leave(string socket)
    {
        using (var old = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            old.Bind(new UnixDomainSocketEndPoint(socket));
            old.Listen();
            using var link = Process.Start("/bin/ln", [socket, socket + ".old"]);
            link.WaitForExit();
        }
        File.Move(socket + ".old", socket);
    }
}
