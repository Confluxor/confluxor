using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

var catalog = new StockEngineeringSettings(2, StockEngineeringCatalog.QualifiedProfile,
    Guid.NewGuid(), Guid.NewGuid(), "fixture", "fixture", "/fixture/mirror", "/usr/bin/git", new('a', 40),
    ["README.md"], [], [], "/fixture/output",
    Gateways: new([], []) { DirectIntents = true, PersonalCatalogueEpoch = new('A', 64) });
if (!StockEngineeringCatalog.ValidPersonalPreSubmitPaths(catalog) ||
    StockEngineeringCatalog.ValidPersonalPreSubmitPaths(catalog with { WritablePaths = ["README.md"] }) ||
    StockEngineeringCatalog.ValidPersonalPreSubmitPaths(catalog with { Checks = ["fixture"] }) ||
    StockEngineeringCatalog.ValidPersonalPreSubmitPaths(catalog with { ReadPaths = ["../README.md"] }))
    throw new InvalidOperationException("Personal pre-submit catalogue path boundary failed.");

if (args is not [var directory]) return 2;
var path = Path.Combine(directory, "profiles.json");
var id = Guid.NewGuid();
var workspace = Guid.NewGuid();
var project = Guid.NewGuid();
var owner = Guid.NewGuid();
var policy = new EngineeringProfilePolicies.Policy(id, workspace, project, Guid.NewGuid(), "remote-git",
    new('a', 64), null, [owner], Guid.NewGuid(), "fixture", PreSubmit: true);
string Write(EngineeringProfilePolicies.Policy row)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, policies = new[] { row } },
        new JsonSerializerOptions(JsonSerializerDefaults.Web));
    File.WriteAllBytes(path, bytes);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}

void Refuse(string pin, bool allow)
{
    try { EngineeringProfilePolicies.Load(path, pin, allow); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("An inappropriate execution or deployment policy was accepted.");
}

var pin = Write(policy);
Refuse(pin, false);
var profile = EngineeringProfilePolicies.Load(path, pin, allowPreSubmit: true);
var binding = profile.Resolve(workspace, project, owner, id)
    ?? throw new InvalidOperationException("Read-only profile enrollment was refused.");
if (!profile.IsRemoteSource(workspace, project, owner, binding) ||
    profile.ResolvePolicy(workspace, project, owner, id) is not null ||
    profile.Resolve(workspace, project, Guid.NewGuid(), id) is not null)
    throw new InvalidOperationException("Read-only profile exposed execution or bypassed membership.");
Refuse(Write(policy with { ExecutionPolicy = new('c', 64) }), true);
Refuse(Write(policy with { SourceKind = "local-git" }), true);
var normal = EngineeringProfilePolicies.Load(path, Write(policy with { PreSubmit = false, ExecutionPolicy = new('c', 64) }));
if (normal.ResolvePolicy(workspace, project, owner, id)?.ExecutionPolicy != new string('c', 64))
    throw new InvalidOperationException("The normal profile lost its exact execution pin.");
Console.WriteLine("Personal pre-submit read paths, remote binding, managed refusal and execution separation passed.");
return 0;
