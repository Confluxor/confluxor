using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

if (!OperatingSystem.IsWindows() || args is not [var parent] || !Path.IsPathFullyQualified(parent))
    return 2;
return await ExerciseWindowsAsync(parent);

[SupportedOSPlatform("windows")]
static async Task<int> ExerciseWindowsAsync(string parent)
{
    using var identity = WindowsIdentity.GetCurrent();
    if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) || identity.User is null)
        return 2;
    var root = new DirectoryInfo(Path.Combine(parent, "candidate-store-" + Guid.NewGuid().ToString("N")));
    var acl = new DirectorySecurity();
    acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    var allow = new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, AccessControlType.Allow);
    acl.AddAccessRule(allow);
    root.Create(acl);
    try
    {
        IEngineeringOutputStore store = new FileEngineeringCandidateStore(root.FullName);
        var dispatch = Guid.NewGuid();
        await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => store.StageAsync(dispatch, "synthetic-candidate-output", default)));
        Check(await store.ReadAsync(dispatch, default) == "synthetic-candidate-output", "immutable-roundtrip");

        var reference = Path.Combine(root.FullName, $"{dispatch:N}.response-ref");
        var alias = Path.Combine(root.FullName, "second-link");
        Check(CreateHardLink(alias, reference, IntPtr.Zero), "hard-link-fixture-created");
        Check(await store.ReadAsync(dispatch, default) is null, "hard-linked-reference-denied");
        File.Delete(alias);
        var response = root.GetFiles("*.response").Single();
        var world = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.ReadData, AccessControlType.Allow);
        var security = response.GetAccessControl();
        security.AddAccessRule(world);
        response.SetAccessControl(security);
        Check(await store.ReadAsync(dispatch, default) is null, "overbroad-leaf-denied");
        security.RemoveAccessRuleSpecific(world);
        response.SetAccessControl(security);
        Check(await store.ReadAsync(dispatch, default) == "synthetic-candidate-output", "private-leaf-recovered");
        Console.WriteLine("candidate-storage passed=5 failed=0 skipped=0");
        return 0;
    }
    finally
    {
        root.Delete(recursive: true);
    }
}

static void Check(bool condition, string invariant)
{
    if (!condition) throw new InvalidOperationException(invariant);
}

[DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
[return: MarshalAs(UnmanagedType.Bool)]
static extern bool CreateHardLink(string newName, string existingName, IntPtr security);
