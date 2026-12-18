using Confluxor.Worker.Management;

var owner = Guid.NewGuid();
var workspace = Guid.NewGuid();
var now = DateTimeOffset.UtcNow;
var read = new InstallationManagementApi.Entry(owner, InstallationManagementApi.Providers);
var manage = new InstallationManagementApi.Entry(owner, WorkspaceProviderPolicyApi.Grant, workspace);

Check(read, true, true, "active personal read grant");
Check(read, false, false, "read grant cannot authorize management");
Check(read with { ExpiresAtUtc = now }, true, false, "expired personal grant");
Check(read with { Principal = Guid.NewGuid() }, true, false, "wrong personal principal");
Check(read with { Workspace = workspace }, true, false, "invalid installation-level grant shape");
Check(manage, false, true, "existing workspace management grant");
Check(manage with { Workspace = Guid.NewGuid() }, false, false, "wrong management workspace");
Console.WriteLine("7 personal workspace provider grant checks passed.");

void Check(InstallationManagementApi.Entry entry, bool personalRead, bool expected, string name)
{
    var active = new InstallationManagementApi.Current("fixture", new HashSet<InstallationManagementApi.Entry> { entry });
    if (WorkspaceProviderPolicyApi.HasReadOrManagementGrant(active, owner, workspace, personalRead, now) != expected)
        throw new InvalidOperationException(name);
}
