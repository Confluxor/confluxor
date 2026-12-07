using System.Collections.Immutable;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

if (args is not [var docker, var socket, var config, var image]) return 2;
var checks = ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("interrupt", ["/bin/sleep", "45"]);
var backend = new DockerBuildBackend(docker, socket, config, image, checks, containmentApproved: true);
var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("fixture.txt", [1]);
var job = new EngineeringBuildJob(Guid.NewGuid(), "synthetic",
    ImmutableDictionary<string, string>.Empty.Add("fixture", new string('a', 40)),
    files, files, ["interrupt"], TimeSpan.FromSeconds(60));
await backend.ExecuteAsync(job, _ => Task.FromResult(true), default);
return 1; // The verifier must interrupt this process while the exact container exists.
