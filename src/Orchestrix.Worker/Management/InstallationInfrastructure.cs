using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Worker.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string InfrastructureRead = "installation.infrastructure.read";
}

internal sealed class InstallationInfrastructure
{
    internal sealed record Execution(string State,string? Mechanism,bool ParallelAuthor,int WorkerSlots,string Source,
        string Topology,string? RequiredHostOs,string? GuestOs,string? Containment,string? HostLocation,long? MemoryLimitBytes);
    internal sealed record Observation(string OperatingSystem,string ProcessArchitecture,string OsArchitecture,
        int LogicalProcessors,bool Process64Bit,DateTimeOffset ObservedAtUtc);
    internal sealed record Readiness(string State,string? MaintenanceEvidence);
    internal sealed record Inventory(int Version,string Revision,string Owner,Execution Execution,Observation Observed,Readiness Readiness);

    private readonly StockEngineeringCatalog? running;
    private readonly string? file;
    private readonly EngineeringGenerations? generations;
    private readonly Execution execution;
    private readonly string revision;

    internal InstallationInfrastructure(StockEngineeringCatalog? running,string? file,EngineeringGenerations? generations,int workerSlots)
    {
        if ((file == null) != (running == null) || workerSlots is < 0 or > 32 ||
            (running == null) != (workerSlots == 0) || generations != null && !ReferenceEquals(running,generations.Running))
            throw new InvalidDataException("Invalid running infrastructure composition.");
        this.running=running;
        this.file=file;
        this.generations=generations;
        var isolated = running?.ExecutableCheck != null;
        execution = new(running == null ? "unconfigured" : "configured",running?.BuildMechanism,
            running?.ParallelAuthorEnabled ?? false,workerSlots,running == null ? "none" : generations == null ? "deployment" : "approved-generation",
            running == null ? "management-only" : isolated ? "worker-and-hyperv-guest" : "worker",
            isolated ? "windows" : null,isolated ? "linux" : null,
            running == null ? null : isolated ? "isolated-guest-check" : "declarative-checks",null,null);
        // This public revision covers only the disclosed configuration fields.
        revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(execution,InfrastructureWire.Default.Execution)));
    }

    internal bool Current()
    {
        try
        {
            return generations?.CurrentFiles() ?? (running == null || EngineeringGenerations.FileMatches(file!,running.RunningFileDigest,65536));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    internal Inventory Read() => new(1,revision,"deployment",execution,
        new(OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsWindows() ? "windows" : "other",
            RuntimeInformation.ProcessArchitecture.ToString(),RuntimeInformation.OSArchitecture.ToString(),Environment.ProcessorCount,
            Environment.Is64BitProcess,DateTimeOffset.UtcNow),new("unverified",null));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(InstallationInfrastructure.Execution))]
[JsonSerializable(typeof(InstallationInfrastructure.Inventory))]
internal sealed partial class InfrastructureWire : JsonSerializerContext;
