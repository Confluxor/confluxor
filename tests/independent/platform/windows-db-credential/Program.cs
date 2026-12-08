using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using Orchestrix.Worker.Management;

if (!OperatingSystem.IsWindows() || args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
{
    Console.Error.WriteLine("Run as the designated Windows verifier with its private disposable NTFS root.");
    return 2;
}

var storage = typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.WindowsManagementStorage", true)!;
var flags = BindingFlags.NonPublic | BindingFlags.Static;
var parent = new DirectoryInfo(args[0]);
storage.GetMethod("VerifyDirectory", flags)!.Invoke(null, [parent]);
var read = storage.GetMethod("LoadDatabasePassword", flags)!.CreateDelegate<Func<string, bool, string>>();
var directory = parent.CreateSubdirectory("v06-db-credential-" + Guid.NewGuid().ToString("N"));
var test = Path.Combine(directory.FullName, "test-runtime");
var production = Path.Combine(directory.FullName, "production-runtime");
try
{
    File.WriteAllText(test, "synthetic-test\r\n");
    if (read(directory.FullName, true) != "synthetic-test" || !Denied(rehearsal: false)) return 1;
    File.WriteAllText(production, "synthetic-production\n");
    if (read(directory.FullName, false) != "synthetic-production") return 1;
    // A later open must see the atomically replaced file.
    var replacement = Path.Combine(directory.FullName, "replacement");
    File.WriteAllText(replacement, "synthetic-rotated\n");
    File.Move(replacement, test, overwrite: true);
    if (read(directory.FullName, true) != "synthetic-rotated") return 1;

    File.WriteAllText(test, new string('x', 4097));
    if (!Denied(rehearsal: true)) return 1;
    File.WriteAllBytes(test, [0xff, 0xfe]);
    if (!Denied(rehearsal: true)) return 1;
    File.WriteAllText(test, "synthetic\nsecond-line");
    if (!Denied(rehearsal: true)) return 1;
    File.WriteAllText(test, "synthetic-private");

    var file = new FileInfo(test);
    var acl = file.GetAccessControl();
    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
        FileSystemRights.Read, AccessControlType.Allow));
    file.SetAccessControl(acl);
    if (!Denied(rehearsal: true)) return 1;
    Console.WriteLine("Windows database credential checks: 7 passed, 0 failed, 0 skipped.");
    return 0;
}
finally
{
    foreach (var path in new[] { test, production, Path.Combine(directory.FullName, "replacement") })
        File.Delete(path);
    directory.Delete();
}

bool Denied(bool rehearsal)
{
    try { read(directory.FullName, rehearsal); }
    catch (InvalidOperationException) { return true; }
    return false;
}
