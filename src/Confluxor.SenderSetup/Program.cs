using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Confluxor.SenderSetup;

[assembly: UnsupportedOSPlatform("windows")]

if (!OperatingSystem.IsMacOS())
{
    Console.Error.WriteLine("This works only on macOS.");
    return 1;
}
// Closing the window or Ctrl-C must not leave the setup half done.
using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal => signal.Cancel = true);
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, signal => signal.Cancel = true);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => signal.Cancel = true);
var setup = new SenderSetup(new(), MacTools.Run);
try
{
    switch (args)
    {
        case ["install", ..]:
            var owner = uint.TryParse(Environment.GetEnvironmentVariable("SUDO_UID"), NumberStyles.None, CultureInfo.InvariantCulture, out var user) ? user : 0;
            setup.Install(SetupRequest.Parse(args.AsSpan(1), owner));
            Console.WriteLine("The guard is ready. The sender is not set up yet, so no ChatGPT call can start.");
            break;
        case ["uninstall"]: setup.Uninstall(); Console.WriteLine("The ChatGPT setup was removed."); break;
        case ["uninstall", "--session-stays-open"]: setup.Uninstall(leaveSession: true); Console.WriteLine("The ChatGPT setup was removed."); break;
        case ["status"]: foreach (var line in setup.Status()) Console.WriteLine(line); break;
        default:
            Console.Error.WriteLine($"Usage: {SetupRequest.Usage}\n       sudo sender-setup uninstall [--session-stays-open]\n       sender-setup status");
            return 2;
    }
    foreach (var note in setup.Notes) Console.WriteLine(note);
    return 0;
}
catch (Exception error) when (error is SetupException or IOException or UnauthorizedAccessException)
{
    foreach (var note in setup.Notes) Console.Error.WriteLine(note);
    Console.Error.WriteLine(error is SetupException ? error.Message : "A file or folder could not be used.");
    return 1;
}
