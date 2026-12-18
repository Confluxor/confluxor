using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

if (OperatingSystem.IsWindows() || args is not [var directory]) return 2;
var path = Path.Combine(directory, "profiles.json");
var owner = Guid.NewGuid();
var project = Guid.NewGuid();
var workspace = Guid.NewGuid();
var profileId = Guid.NewGuid();
var task = new EngineeringImportedTaskPin(Guid.NewGuid(), "revision-A");
var policy = new EngineeringProfilePolicies.Policy(Guid.NewGuid(), workspace, project, Guid.NewGuid(), "remote-git",
    new('a', 64), new string('b', 64), [owner], Guid.NewGuid(), "fixture", ImportedTask: task);

var pin = Write(policy);
Refuse(pin, personal: false);
var inventory = EngineeringProfilePolicies.Load(path, pin, allowPersonalTaskPin: true);
var execution = inventory.ResolvePolicy(workspace, project, owner, policy.Id)
    ?? throw new InvalidOperationException("The pinned personal policy did not resolve.");
var intent = new EngineeringRunIntent(workspace, owner, Guid.NewGuid(), project, profileId, 1, task.Task, task.Revision,
    true, Guid.NewGuid(), WorkflowMode.Build, execution, new('c', 64));
if (execution.ImportedTask != task || !intent.MatchesProfileTask() ||
    (intent with { Task = Guid.NewGuid() }).MatchesProfileTask() ||
    (intent with { TaskRevision = "revision-a" }).MatchesProfileTask() ||
    (intent with { Imported = false }).MatchesProfileTask() ||
    (intent with { Mode = WorkflowMode.Analyze }).MatchesProfileTask() ||
    inventory.ResolvePolicy(workspace, project, Guid.NewGuid(), policy.Id) is not null)
    throw new InvalidOperationException("Imported Build scope accepted a different task, revision, mode or principal.");

var replacementPin = Write(policy with { ImportedTask = task with { Revision = "revision-B" } });
var replacement = EngineeringProfilePolicies.Load(path, replacementPin, allowPersonalTaskPin: true)
    .ResolvePolicy(workspace, project, owner, policy.Id);
if (replacement is null || replacement.Binding == execution.Binding ||
    inventory.ResolvePolicy(workspace, project, owner, policy.Id) is not null ||
    (intent with { Policy = replacement }).MatchesProfileTask())
    throw new InvalidOperationException("A replacement task revision retained the previous execution binding.");

Refuse(Write(policy with { SourceKind = "local-git" }), personal: true);
Refuse(Write(policy with { ImportedTask = task with { Revision = "invalid\nrevision" } }), personal: true);
Refuse(Write(policy with { PreSubmit = true, ExecutionPolicy = null }), personal: true);

var oldPin = Write(policy with { ImportedTask = null });
var existing = EngineeringProfilePolicies.Load(path, oldPin).ResolvePolicy(workspace, project, owner, policy.Id);
if (existing is null || !existing.AllowsIntent(WorkflowMode.Build, null, null))
    throw new InvalidOperationException("The pre-existing managed profile lost its underlying intent semantics.");
Console.WriteLine("4 groups passed: exact task and role, revision replacement, invalid pin refusal, managed compatibility.");
return 0;

string Write(EngineeringProfilePolicies.Policy row)
{
    if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, policies = new[] { row } },
        new JsonSerializerOptions(JsonSerializerDefaults.Web));
    File.WriteAllBytes(path, bytes);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}

void Refuse(string digest, bool personal)
{
    try { EngineeringProfilePolicies.Load(path, digest, allowPreSubmit: true, allowPersonalTaskPin: personal); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("An invalid deployment or task pin was accepted.");
}
