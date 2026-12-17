#!/usr/bin/env dotnet
#:property PublishAot=false
#:property AssemblyName=Confluxor.Workflows.Tests
#:project ../../../src/Confluxor.Worker/Confluxor.Worker.csproj

using System.Collections.Immutable;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS()) return 77;
if (args is not [var docker, var socket, var config, var ownership, var engine, var volumeFree, var withVolume])
    throw new ArgumentException("Provide the approved Docker CLI, socket, fixture directories, engine and two cached image digests.");

var checks = ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("metadata", ["/bin/true"]);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
async Task<bool> Ready(string image) => await new DockerBuildBackend(docker, socket, config, image, checks,
    containmentApproved: true, ownershipDirectory: ownership, engineId: engine).ReadyForBuildAsync(timeout.Token);

Check(await Ready(volumeFree), "cached image with no volume declaration passes Build preflight");
Check(!await Ready(withVolume), "cached image declaring a volume is refused");
Check(!await Ready(volumeFree[..^64] + new string('0', 64)), "missing pinned image fails closed");
Console.WriteLine("Docker Build volume metadata: 3 passed, 0 failed, 0 skipped.");
return 0;

static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}
