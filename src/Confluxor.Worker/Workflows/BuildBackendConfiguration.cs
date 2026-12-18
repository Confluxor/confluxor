using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>Server-only configuration. Check commands and containment approval come from the operator.</summary>
public sealed record BuildBackendConfiguration(string? Backend, string DockerExecutable, string DockerSocket,
    string DockerConfigDirectory, string Image, ImmutableDictionary<string, ImmutableArray<string>> Checks,
    bool ContainmentApproved)
{
    public string? OwnershipDirectory { get; init; }
    public string? EngineId { get; init; }

    public IEngineeringBuildBackend? CreateBackend() => CreateBackend(allowLocalImageId: false);

    internal IEngineeringBuildBackend? CreateBackend(bool allowLocalImageId) => Backend switch
    {
        null or "docker" when OwnershipDirectory is not null && EngineId is not null => new DockerBuildBackend(DockerExecutable, DockerSocket, DockerConfigDirectory,
            Image, Checks, ContainmentApproved, OwnershipDirectory, EngineId, allowLocalImageId),
        null or "docker" => throw new InvalidOperationException("Docker Build requires a durable private state directory and an approved engine identity."),
        "disabled" => null,
        _ => throw new InvalidOperationException("Unsupported Build backend.")
    };
}
