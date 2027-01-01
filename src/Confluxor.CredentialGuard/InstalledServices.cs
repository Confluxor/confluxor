using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Confluxor.Worker.Management;

namespace Confluxor.CredentialGuard;

/// <summary>
/// The macOS system services of the personal ChatGPT sender, and macOS's service control. The installer compiles this
/// same file, so it depends only on PosixPrivateStorage, which the installer has too.
/// </summary>
internal static class InstalledServices
{
    internal const string Guard = "org.confluxor.credential-guard", Sender = "org.confluxor.personal-sender";
    /// <summary>Refreshes the certificate lists. It holds no sign-in and sends no call, so the emergency stop leaves it running.</summary>
    internal const string Lists = "org.confluxor.certificate-lists";
    /// <summary>
    /// Held by every command that starts or stops the services, from its start to its end. Its folder and the file belong to
    /// root and nobody else can open the file, so no other account can block a command. It is never deleted.
    /// </summary>
    internal const string LockPath = "/Library/Confluxor/chatgpt.lock";
    private const UnixFileMode OnlyRoot = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const int NoSuchService = 113; // What "launchctl print" answers for a service that is not loaded.

    /// <summary>The service's name for launchctl.</summary>
    internal static string Target(string service) => "system/" + service;

    /// <summary>The service's file. It must belong to root.</summary>
    internal static string PlistPath(string service) => $"/Library/LaunchDaemons/{service}.plist";

    /// <summary>True only when macOS says that the service is not loaded. Any other failure is no such answer.</summary>
    internal static bool IsGone(Func<string[], int> launchctl, string service) => launchctl(["print", Target(service)]) == NoSuchService;

    /// <summary>Whether macOS has loaded the service. It does not show that the program keeps running.</summary>
    internal static bool IsLoaded(Func<string[], int> launchctl, string service) => launchctl(["print", Target(service)]) == 0;

    /// <summary>
    /// Takes the lock until the result is disposed or the program ends, however it ends. Null when another command holds it.
    /// Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file cannot be used.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static FileStream? TryLock(string path = LockPath)
    {
        // Only this account, in production root, can change the folder, so nothing checked here can be exchanged afterwards.
        using (var folder = PosixPrivateStorage.OpenInstallerFolder(Path.GetDirectoryName(path)!, out var chain))
        {
            if (!PosixPrivateStorage.InstallerChain(chain, PosixPrivateStorage.User)) throw new IOException("Others can change the lock file's folder.");
            PosixPrivateStorage.OpenReceipt(folder, Path.GetFileName(path))?.Dispose(); // Refuses a link and a file that is not private, also by an access list.
        }
        try
        {
            // On macOS and Linux "no sharing" is an exclusive flock. Programs that this one starts do not inherit the file.
            var file = new FileStream(path, new FileStreamOptions
                { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = OnlyRoot });
            try { File.SetUnixFileMode(file.SafeFileHandle, OnlyRoot); } // The umask may have taken a right away.
            catch { file.Dispose(); throw; }
            return file;
        }
        catch (IOException error) when (error.HResult == (OperatingSystem.IsMacOS() ? 35 : 11)) { return null; } // EWOULDBLOCK
    }

    /// <summary>Runs launchctl and returns its exit code. Its output is dropped, and a missing answer is -1.</summary>
    internal static int Launchctl(string[] command)
    {
        try
        {
            using var program = Process.Start(new ProcessStartInfo("/bin/launchctl", command) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            program.OutputDataReceived += (_, _) => { };
            program.ErrorDataReceived += (_, _) => { };
            program.BeginOutputReadLine();
            program.BeginErrorReadLine();
            if (program.WaitForExit(TimeSpan.FromSeconds(60))) return program.ExitCode;
            program.Kill();
            program.WaitForExit(TimeSpan.FromSeconds(5));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        return -1;
    }
}
