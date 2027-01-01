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
var layout = new SetupLayout();
var setup = new SenderSetup(layout, MacTools.Run, self: Environment.ProcessPath, patient: MacTools.Ask);
OwnerCommands Owner()
{
    var (owner, guard) = setup.Accounts();
    return new(layout, owner, new(layout.GuardSocket, guard), MacTools.Ask);
}
try
{
    switch (args)
    {
        case ["install", ..]:
            var owner = uint.TryParse(Environment.GetEnvironmentVariable("SUDO_UID"), NumberStyles.None, CultureInfo.InvariantCulture, out var caller) ? caller : 0;
            var request = SetupRequest.Parse(args.AsSpan(1), owner);
            SenderSetup.AgreeToDownloads(Console.In, Console.Out);
            setup.Install(request);
            Console.WriteLine("The guard is ready. The sender is not set up yet, so no ChatGPT call can start.");
            Console.WriteLine("Next, without sudo: sender-setup sign-in --key FILE, then sender-setup confirm --key FILE. After that: sudo sender-setup finish --database-ca FILE");
            break;
        case [OwnerCommands.SignIn, "--key", var key]:
            Console.WriteLine("Approve the sign-in with Touch ID, and then sign in to ChatGPT in the browser.");
            Owner().Approve(OwnerCommands.SignIn, key);
            Console.WriteLine("Signed in. Next: sender-setup confirm --key FILE");
            break;
        case [OwnerCommands.Confirm, "--key", var key]:
            Console.WriteLine("Look in ChatGPT's settings first: Confluxor needs a limit there, and extra credits must be off. Then confirm it with Touch ID.");
            Owner().Approve(OwnerCommands.Confirm, key);
            Console.WriteLine("Confirmed for 30 days.");
            break;
        case ["sign-out"]: Console.WriteLine(Owner().SignOut() ?? "Signed out of ChatGPT."); break;
        case ["finish", "--database-ca", var file]:
            setup.Finish(file);
            Console.WriteLine("The guard and the sender run. The Worker is not connected yet, so no ChatGPT call can start.");
            break;
        // The setup starts these two itself: as the owner, and as the sender inside its network limit.
        case ["proof"]: Console.WriteLine(Owner().Proof()); break;
        case ["try-limit", var socket, var sender, var database] when int.TryParse(sender, NumberStyles.None, CultureInfo.InvariantCulture, out var senderPort) &&
            int.TryParse(database, NumberStyles.None, CultureInfo.InvariantCulture, out var databasePort):
            var problems = NetworkTrial.Problems(socket, senderPort, databasePort, Path.GetTempPath());
            foreach (var problem in problems) Console.Error.WriteLine(problem);
            return problems.Length == 0 ? 0 : 1;
        case ["uninstall"]: setup.Uninstall(); Console.WriteLine("The ChatGPT setup was removed."); break;
        case ["uninstall", "--session-stays-open"]: setup.Uninstall(leaveSession: true); Console.WriteLine("The ChatGPT setup was removed."); break;
        case ["downloads", "off"]: Console.WriteLine(setup.Downloads(enabled: false)); break;
        case ["downloads", "on"]: Console.WriteLine(setup.Downloads(enabled: true)); break;
        case ["status"]: foreach (var line in setup.Status()) Console.WriteLine(line); break;
        default:
            Console.Error.WriteLine($"Usage: {SetupRequest.Usage}\n       sender-setup sign-in --key FILE\n       sender-setup confirm --key FILE\n" +
                "       sudo sender-setup finish --database-ca FILE\n       sudo sender-setup downloads off|on\n       sender-setup sign-out\n       sudo sender-setup uninstall [--session-stays-open]\n       sender-setup status");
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
