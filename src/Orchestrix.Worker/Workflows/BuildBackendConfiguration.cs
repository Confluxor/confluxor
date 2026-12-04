using System.Collections.Immutable;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Server-only configuration. Check commands and containment approval come from the operator.</summary>
public sealed record BuildBackendConfiguration(string? Backend, string DockerExecutable, string DockerSocket,
    string DockerConfigDirectory, string Image, ImmutableDictionary<string, ImmutableArray<string>> Checks,
    bool ContainmentApproved)
{
    public IEngineeringBuildBackend? CreateBackend() => Backend switch
    {
        null or "docker" => new DockerBuildBackend(DockerExecutable, DockerSocket, DockerConfigDirectory,
            Image, Checks, ContainmentApproved),
        "disabled" => null,
        _ => throw new InvalidOperationException("Unsupported Build backend.")
    };
}
