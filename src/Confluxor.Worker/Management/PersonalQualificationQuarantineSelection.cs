using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Management;

internal static class PersonalQualificationQuarantineSelection
{
    internal static PersonalQualificationQuarantine Read(string path, string pin, Guid owner, bool additional = false, bool third = false, bool fourth = false, bool fifth = false)
    {
        if (Path.GetFileName(path) != (fifth ? "qualification-quarantine-090.json" : fourth ? "qualification-quarantine-088.json" : third ? "qualification-quarantine-086.json" : additional ? "qualification-quarantine-081.json" : "qualification-quarantine.json") ||
            !EngineeringGenerations.FileMatches(path, pin, 4096))
            throw new InvalidDataException("Qualification quarantine differs from its approved pin.");
        var bytes = Inference.ChatGptOAuthTransport.ReadPinned(path, pin, 4096);
        var plan = JsonSerializer.Deserialize<PersonalQualificationQuarantine>(bytes, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false
        });
        if (plan is not { Version: 1 } || owner == Guid.Empty || plan.Owner != owner ||
            plan.Workspace == Guid.Empty || plan.Operation == Guid.Empty || plan.Dispatch == Guid.Empty ||
            plan.Dispatch == plan.Operation || !WorkspaceProviderPolicy.ValidProvider(plan.Provider) ||
            !EngineeringGenerationInventory.Digest(plan.EvidenceSha256) ||
            plan.Qualification is not { Length: 64 } || !plan.Qualification.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid personal qualification quarantine.");
        return plan;
    }
}
