using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Confluxor.Core.Scheduling;

// The caller supplies two independent private clones of a stopped PostgreSQL fixture.
// The fixture already has a disabled sender and two deliberately unresolved qualifications.
if (!OperatingSystem.IsMacOS() || args is not
    [var host, var bin, var database, var backup, var first, var second, var epoch, var replacement, var scenario])
    return 2;

var fixture = new DirectoryInfo(database);
var copy = new DirectoryInfo(backup);
if (fixture.Name != "rebind-fixture" || copy.Name != "rebind-copy" ||
    fixture.Parent?.FullName != copy.Parent?.FullName ||
    fixture.LinkTarget is not null || copy.LinkTarget is not null || !fixture.Exists || !copy.Exists ||
    scenario is not ("valid" or "wrong-dispatch" or "duplicate"))
    return 2;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
var plans = new[] { Read(first), Read(second) };
var original = plans[0];
if (scenario == "wrong-dispatch") plans[1] = plans[1] with { Dispatch = Guid.NewGuid() };
if (scenario == "duplicate") plans[1] = plans[0];

var assemblyPath = Path.GetFullPath(host);
var resolver = new AssemblyDependencyResolver(assemblyPath);
AssemblyLoadContext.Default.Resolving += (context, name) =>
    resolver.ResolveAssemblyToPath(name) is { } path ? context.LoadFromAssemblyPath(path) : null;
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
var method = assembly.GetType("Confluxor.Host.MacLocalPostgreSql", throwOnError: true)!
    .GetMethod("RebindQuarantinedSubscriptionSender", BindingFlags.Static | BindingFlags.NonPublic)!;
try
{
    await (Task)method.Invoke(null, [bin, database, backup, original.Owner, original.Workspace, original.Provider,
        original.Qualification, replacement, Guid.Parse(epoch), plans, CancellationToken.None])!;
    if (scenario != "valid") throw new InvalidOperationException("Quarantined rebind accepted an unauthorized plan.");
}
catch (Exception error) when ((error is TargetInvocationException ? error.InnerException : error)?.GetType().Name ==
    "LocalSetupException" && scenario != "valid")
{
    Console.WriteLine("PASS refused " + scenario);
    return 0;
}
Console.WriteLine("PASS rebound the disabled sender with both exact quarantines");
return 0;

PersonalQualificationQuarantine Read(string path) =>
    JsonSerializer.Deserialize<PersonalQualificationQuarantine>(File.ReadAllBytes(path), options)
    ?? throw new InvalidDataException("Invalid quarantine fixture.");
