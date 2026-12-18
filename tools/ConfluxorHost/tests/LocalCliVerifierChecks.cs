#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Worker/Confluxor.Worker.csproj

using System.Collections.Immutable;
using System.Text;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (args is not [var docker, var socket, var config, var ownership, var engine, var image]) return 2;
var checks = ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("compile",
    ["/bin/sh", "-eu", "-c", "python3 -I -B -c 'assert 2 + 2 == 4'; exec /opt/verify-cli"]);

DockerBuildBackend Backend(string selected, bool allowLocal) =>
    new(docker, socket, config, selected, checks, containmentApproved: true, ownership, engine, allowLocal);

void Refuse(string selected, bool allowLocal)
{
    try { _ = Backend(selected, allowLocal); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException("An ineligible verifier image was accepted.");
}

Refuse(image, false);
Refuse("sha256:1234", true);
Refuse("dotnet:latest", true);
var backend = Backend(image, true);
foreach (var (source, success) in new[]
{
    ("internal sealed class VerifierFixture { }", true),
    ("internal sealed class VerifierFixture { missing-type member; }", false),
})
{
    var candidate = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add(
        "tools/ConfluxorCli/VerifierFixture.cs", [.. Encoding.UTF8.GetBytes(source)]);
    var job = new EngineeringBuildJob(Guid.NewGuid(), "fixture",
        ImmutableDictionary<string, string>.Empty.Add("fixture", new string('a', 40)),
        candidate, candidate, ["compile"], TimeSpan.FromSeconds(90));
    var results = await backend.ExecuteAsync(job, _ => Task.FromResult(true), default);
    if (results is not [{ ExitCode: { } exit }] || (exit == 0) != success)
        throw new InvalidOperationException($"Expected compile success={success}, received {string.Join(", ", results)}.");
}
Console.WriteLine("Local CLI verifier: five checks passed.");
return 0;
