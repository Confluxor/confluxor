using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

public sealed record ReportingGrant(Guid Principal, bool Aggregate = false, ImmutableArray<Guid> Named = default,
    bool Confirm = false, bool Correct = false, bool Annotate = false, bool Export = false, bool Redact = false);
public sealed record ReportingHuman(Guid Principal, bool Human);
public sealed record ReportingMeteringIdentity(Guid Attempt, string Regime);
public sealed record ReportingWorkspace(Guid Workspace, string Notice, string Audience, int RetentionDays,
    OutcomePolicy Policy, ImmutableArray<ReportingHuman> Humans, ImmutableArray<ReportingGrant> Grants, bool ExportEnabled = false, ImmutableArray<ReportingMeteringIdentity> Metering = default, ImmutableArray<Guid> SyntheticRuns = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<Guid> DeliveryRecipients = default);
public sealed record ReportingConfiguration(int Version, ImmutableArray<ReportingWorkspace> Workspaces)
{
    internal Func<bool>? CurrentDeclaration { get; init; }

    public static ReportingConfiguration Load(string path)
    {
        if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 131072)
            throw new InvalidOperationException("Invalid reporting configuration path.");
        var bytes = Read();
        var config = JsonSerializer.Deserialize(bytes, ReportingJson.Default.ReportingConfiguration)
            ?? throw new InvalidOperationException("Invalid reporting configuration.");
        config.Validate();
        return config with { CurrentDeclaration = Current };

        bool Current()
        {
            try { return Read().AsSpan().SequenceEqual(bytes); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            { return false; }
        }

        byte[] Read()
        {
            using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) :
                PosixPrivateStorage.OpenDeploymentFile(path);
            if (input.Length is < 1 or > 131072) throw new InvalidDataException("Invalid reporting configuration length.");
            var content = new byte[(int)input.Length];
            input.ReadExactly(content);
            if (input.ReadByte() != -1) throw new InvalidDataException("Reporting configuration changed.");
            return content;
        }
    }
    public void Validate()
    {
        if (Version != 1 || Workspaces.IsDefaultOrEmpty || Workspaces.Length > 100 ||
            Workspaces.Select(w => w.Workspace).Distinct().Count() != Workspaces.Length)
            throw new InvalidOperationException("Invalid reporting configuration.");
        foreach (var w in Workspaces)
            if (w.Workspace == Guid.Empty || !Opaque(w.Notice) || !Opaque(w.Audience) || w.RetentionDays is < 28 or > 3650 ||
                w.Policy.Version != 1 || w.Policy.MinimumPeople < 5 || w.Policy.MinimumTasks < 10 ||
                w.Policy.MinimumAffectedTasks < 3 || w.Policy.EligibleHours is < 1 or > 168 || w.Policy.FollowUpDays is < 1 or > 365 ||
                w.Humans.IsDefault || w.Grants.IsDefault || w.Humans.Length > 10000 || w.Grants.Length > 10000 ||
                w.Humans.Any(h => h.Principal == Guid.Empty) || w.Grants.Any(g => g.Principal == Guid.Empty || !g.Named.IsDefault && (g.Named.Length > 10000 || g.Named.Any(n => n == Guid.Empty) || g.Named.Distinct().Count() != g.Named.Length)) ||
                !w.SyntheticRuns.IsDefault && (w.SyntheticRuns.Length > 10000 || w.SyntheticRuns.Any(r => r == Guid.Empty) || w.SyntheticRuns.Distinct().Count() != w.SyntheticRuns.Length) ||
                !w.DeliveryRecipients.IsDefault && (!w.ExportEnabled || w.DeliveryRecipients.Length > 32 ||
                    w.DeliveryRecipients.Any(id => id == Guid.Empty) || w.DeliveryRecipients.Distinct().Count() != w.DeliveryRecipients.Length) ||
                !w.Metering.IsDefault && (w.Metering.Length > 10000 || w.Metering.Any(m => m.Attempt == Guid.Empty || !Opaque(m.Regime)) || w.Metering.Select(m => m.Attempt).Distinct().Count() != w.Metering.Length) ||
                w.Humans.Select(h => h.Principal).Distinct().Count() != w.Humans.Length ||
                w.Grants.Select(g => g.Principal).Distinct().Count() != w.Grants.Length)
                throw new InvalidOperationException("Invalid reporting workspace policy.");
    }
    internal static bool Opaque(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonNode))]
[JsonSerializable(typeof(ReportingConfiguration))]
[JsonSerializable(typeof(ReportingWorkspace))]
[JsonSerializable(typeof(ReportingAccess))]
[JsonSerializable(typeof(OutcomePolicy))]
[JsonSerializable(typeof(ReportingOutcomeRequest))]
[JsonSerializable(typeof(ReportingSignalRequest))]
[JsonSerializable(typeof(ReportingEvidence))]
[JsonSerializable(typeof(ReportingRelease))]
[JsonSerializable(typeof(ReportingResponse))]
[JsonSerializable(typeof(ReportingTaskResponse))]
[JsonSerializable(typeof(ReportingWriteResponse))]
[JsonSerializable(typeof(ReportingRedaction))]
[JsonSerializable(typeof(OutcomeAggregateExport))]
internal partial class ReportingJson : JsonSerializerContext;
