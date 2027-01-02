using System.Runtime.Versioning;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

[assembly: UnsupportedOSPlatform("windows")]

// Usage: FIXTURE [HTTPS-LIBRARY]. The sender's own code must accept the settings file that the setup writes, and only from the administrator.
if (await NetworkLimitChecks.Inside(args) is { } inside) return inside;
var layout = new SetupLayout("/Library");
var request = new SetupRequest(501, Guid.NewGuid(), "chatgpt", "chatgpt-direct", "model-1", "", 5001, 5002);
var file = Path.Combine(args[0], "service.json");
File.WriteAllBytes(file, SetupFiles.SenderSettings(layout, request, 499, 498));
File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

int passed = 0, failed = 0;
PersonalSenderService? settings = null;
try { settings = PersonalSenderService.Load(file, PosixPrivateStorage.User); }
catch (InvalidDataException) { }
Check("the sender accepts the settings", settings is { Version: 1, Profile: "chatgpt", OwnerUserId: 501, SenderUserId: 499, GuardUserId: 498 } &&
    settings.Deployment == request.Deployment);
Check("the sender finds its folder and the guard's socket", settings?.SenderDirectory == layout.SenderHome && settings.GuardSocket == layout.GuardSocket);
// The sender refuses to start when its ledger is in its own folder.
Check("the ledger is outside the sender's folder", !PosixPrivateStorage.DirectoryTreesOverlap(layout.SenderHome, layout.SenderLedger));
var refused = false;
try { PersonalSenderService.Load(file, PosixPrivateStorage.User + 1); }
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { refused = true; }
Check("the sender refuses settings from anyone else", refused);
var route = new RouteChecks(args[0], Check);
route.Run();
if (OperatingSystem.IsMacOS()) NetworkLimitChecks.Run(args[0], layout, request, route.DatabaseHost(), Check);
if (args.Length > 1) await route.RunCommand(args[1]);
Console.WriteLine($"Sender settings: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Check(string name, bool ok)
{
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
}
