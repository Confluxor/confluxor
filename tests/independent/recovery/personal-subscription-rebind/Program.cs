// Invoke the production DB transition only on an independently copied, stopped cluster.
using System.Reflection;
using System.Runtime.Loader;

if (!OperatingSystem.IsMacOS() || args is not
    [var host, var bin, var fixture, var backup, var deployment, var workspace,
     var provider, var previous, var next, var epoch, var expected])
    return 2;

var fixturePath = new DirectoryInfo(fixture);
var backupPath = new DirectoryInfo(backup);
if (fixturePath.Name != "rebind-fixture" || backupPath.Name != "rebind-copy" ||
    fixturePath.Parent?.FullName != backupPath.Parent?.FullName ||
    fixturePath.LinkTarget is not null || backupPath.LinkTarget is not null ||
    !Directory.Exists(fixturePath.FullName) || !Directory.Exists(backupPath.FullName) ||
    expected is not ("allow" or "deny"))
    return 2;

var assemblyPath = Path.GetFullPath(host);
var resolver = new AssemblyDependencyResolver(assemblyPath);
AssemblyLoadContext.Default.Resolving += (context, name) =>
    resolver.ResolveAssemblyToPath(name) is { } path ? context.LoadFromAssemblyPath(path) : null;
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
var method = assembly.GetType("Confluxor.Host.MacLocalPostgreSql", throwOnError: true)!
    .GetMethod("RebindDisabledSubscriptionSender", BindingFlags.Static | BindingFlags.NonPublic)!;

try
{
    await (Task)method.Invoke(null, [bin, fixturePath.FullName, backupPath.FullName,
        Guid.Parse(deployment), Guid.Parse(workspace), provider, previous, next, Guid.Parse(epoch),
        CancellationToken.None])!;
    if (expected != "allow")
        throw new InvalidOperationException("The clone accepted a transition that should have been refused.");
}
catch (Exception error) when (error.GetType().Name == "LocalSetupException" && expected == "deny")
{
    Console.WriteLine("Expected refusal.");
    return 0;
}

Console.WriteLine("Expected closed rebind.");
return 0;
