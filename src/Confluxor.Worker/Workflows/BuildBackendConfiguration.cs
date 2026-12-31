using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>Server-only configuration. Check commands and containment approval come from the operator.</summary>
public sealed record BuildBackendConfiguration(string? Backend, string DockerExecutable, string DockerSocket,
    string DockerConfigDirectory, string Image, ImmutableDictionary<string, ImmutableArray<string>> Checks,
    bool ContainmentApproved)
{
    public string? OwnershipDirectory { get; init; }
    public string? EngineId { get; init; }

    /// <summary>Written by the built-in practice setup. It approves nothing by itself: the containment exception
    /// exists only when the Worker finds an isolated offline practice. Omitted when unset, so other digests are unchanged.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OfflinePracticeOnly { get; init; }

    public IEngineeringBuildBackend? CreateBackend() => CreateBackend(allowLocalImageId: false);

    internal IEngineeringBuildBackend? CreateBackend(bool allowLocalImageId) =>
        CreateBackend(allowLocalImageId, isolatedPractice: false);

    internal IEngineeringBuildBackend? CreateBackend(bool allowLocalImageId, bool isolatedPractice) => Backend switch
    {
        _ when OfflinePracticeOnly && ContainmentApproved =>
            throw new InvalidOperationException("A practice Build cannot also carry a general containment approval."),
        null or "docker" when OwnershipDirectory is not null && EngineId is not null => new DockerBuildBackend(DockerExecutable, DockerSocket, DockerConfigDirectory,
            Image, Checks, OfflinePracticeOnly ? isolatedPractice : ContainmentApproved, OwnershipDirectory, EngineId,
            allowLocalImageId),
        null or "docker" => throw new InvalidOperationException("Docker Build requires a durable private state directory and an approved engine identity."),
        "disabled" => null,
        _ => throw new InvalidOperationException("Unsupported Build backend.")
    };
}
