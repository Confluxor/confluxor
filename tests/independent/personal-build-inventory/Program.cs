using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Management;

if (args.Length != 1)
    throw new ArgumentException("Supply a private fixture directory.");
var path = Path.GetFullPath(Path.Combine(args[0], "profile-inventory.json"));
var workspace = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var owner = Guid.NewGuid();
var connection = Guid.NewGuid();
var task = Guid.NewGuid();
var preSubmit = Guid.NewGuid();
var build = Guid.NewGuid();
var digest = new string('a', 64);

object Policy(Guid id, bool readOnly, string? execution, object? importedTask) => new
{
    id, workspace, project, repository, sourceKind = "remote-git", sourcePolicy = digest,
    executionPolicy = execution, principals = new[] { owner }, workSourceConnection = connection,
    workSourceContainer = "1481393647", preSubmit = readOnly, importedTask
};

string WriteInventory(params object[] policies)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, policies });
    using var file = File.Create(path);
    file.Write(bytes);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}

void Require(bool predicate, string message)
{
    if (!predicate) throw new InvalidOperationException(message);
}

void Denied(string pin, bool personal, bool closed)
{
    try
    {
        EngineeringProfilePolicies.LoadForInstallation(path, pin, personalPreSubmit: closed, managedPersonal: personal);
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new InvalidOperationException("Invalid inventory was accepted.");
}

var readOnly = Policy(preSubmit, true, null, null);
var taskBuild = Policy(build, false, digest, new { task, revision = "7:0" });
var pin = WriteInventory(readOnly);
var closedPolicies = EngineeringProfilePolicies.LoadForInstallation(path, pin, personalPreSubmit: true, managedPersonal: true);
Require(closedPolicies.Resolve(workspace, project, owner, preSubmit) is not null, "Expected closed profile visibility.");
Require(closedPolicies.ResolvePolicy(workspace, project, owner, preSubmit) is null, "Closed profile acquired execution.");
Denied(pin, personal: false, closed: false);

pin = WriteInventory(readOnly, taskBuild);
var switched = EngineeringProfilePolicies.LoadForInstallation(path, pin, personalPreSubmit: false, managedPersonal: true);
Require(switched.Resolve(workspace, project, owner, preSubmit) is not null, "Transition lost the read-only profile.");
Require(switched.ResolvePolicy(workspace, project, owner, preSubmit) is null, "Read-only profile acquired execution.");
Require(switched.ResolvePolicy(workspace, project, Guid.NewGuid(), build) is null, "Wrong actor acquired execution.");
var chosen = switched.ResolvePolicy(workspace, project, owner, build);
Require(chosen?.ImportedTask is { Revision: "7:0" } imported && imported.Task == task, "Task pin changed during transition.");
Denied(pin, personal: false, closed: false);
Denied(WriteInventory(Policy(preSubmit, true, digest, null)), personal: true, closed: false);
Denied(WriteInventory(Policy(preSubmit, true, null, new { task, revision = "7:0" })), personal: true, closed: false);
Require(switched.ResolvePolicy(workspace, project, owner, build) is null, "Changed inventory retained execution.");
Console.WriteLine("PASS: closed profile remains read-only alongside exact task Build. Managed, wrong actor, invalid scope and changed pin are refused.");
