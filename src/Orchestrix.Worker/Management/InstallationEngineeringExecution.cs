using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string ExecutionRead = "installation.execution.read";
    internal const string ExecutionManage = "installation.execution.manage";
    internal const string ExecutionReadScope = "platform:execution:read";
    internal const string ExecutionManageScope = "platform:execution:manage";
    private const string ExecutionPath = "/api/v1/configuration/installation/execution/engineering";

    internal sealed record ExecutionVariant(Guid Generation, string Revision, string Mechanism, int PartitionSize);
    private sealed record ExecutionPage(int Version, string Profile, long ExpectedVersion, string Inventory,
        Guid SelectedGeneration, Guid RunningGeneration, long LoadedVersion, ExecutionVariant Running,
        string HostLocation, string OperatingSystem, string Architecture, string Topology,
        bool ManagementReady, string ReadinessScope, ExecutionVariant[] Choices);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(ExecutionPage))]
    private sealed partial class ExecutionWire : JsonSerializerContext;

    internal static bool IsExecutionVariant(EngineeringGenerations enrollment, EngineeringGeneration baseline, EngineeringGeneration target) =>
        target != baseline && enrollment.Approved.Approved(baseline) && enrollment.Approved.Approved(target) &&
        enrollment.Catalogs[target.Id].IsExecutionVariantOf(enrollment.Catalogs[baseline.Id]) && CurrentProviderSelection(enrollment, target);

    private static ExecutionVariant ProjectExecution(EngineeringGeneration generation, StockEngineeringCatalog catalog) =>
        new(generation.Id, generation.Revision,
            catalog.BuildMechanism + (catalog.ParallelAuthorEnabled ? "-parallel-author" : ""), catalog.ExecutionPartitionSize);

    private static async Task<(int Status, byte[]? Payload)> EngineeringExecutionLifecycle(HttpContext context, string? effect,
        Guid deployment, Guid actor, string grant, EngineeringGenerations? enrolled, IEngineeringExecutionChangeStore? store,
        Func<bool> current, Func<IDisposable> hold, Func<IDisposable>? holdEpoch, Func<CancellationToken, Task<bool>> ready)
    {
        if (enrolled == null || store == null || !enrolled.CurrentFiles()) return (409, null);
        if (effect != null)
            return await ApplyEngineeringVariant(context, effect, "execution", actor, enrolled, IsExecutionVariant, current, hold,
                holdEpoch, (inventory, command, consent, check, token) =>
                    store.ChangeEngineeringExecutionAsync(deployment, actor, grant, inventory, command,
                        new(consent.RequestDigest, consent.DeclarationDigest), check, token));

        var ct = context.RequestAborted;
        var state = await store.ReadEngineeringGenerationsAsync(deployment, ct);
        var selected = state.Selected?.Generation ?? enrolled.Approved.Default;
        if (!enrolled.Approved.CanFollow(state.Latest?.Inventory) || !enrolled.Approved.Approved(selected)) return (409, null);
        var running = enrolled.Views.Single(view => view.Generation == enrolled.RunningGeneration);
        var choices = enrolled.Views.Select(view => new EngineeringGeneration(view.Generation, view.Revision))
            .Where(target => IsExecutionVariant(enrolled, selected, target))
            .Select(target => ProjectExecution(target, enrolled.Catalogs[target.Id])).ToArray();
        var page = new ExecutionPage(1, "engineering", state.Version, enrolled.Approved.Revision, selected.Id,
            enrolled.RunningGeneration, enrolled.LoadedVersion, ProjectExecution(new(running.Generation, running.Revision), enrolled.Running),
            "installed-worker", OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" :
                OperatingSystem.IsLinux() ? "linux" : "unknown", RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            enrolled.Running.BuildMechanism == "windows-isolated" ? "configured-isolated-guest" : "worker-managed",
            await ready(ct), "management-listener", choices);
        return (200, JsonSerializer.SerializeToUtf8Bytes(page, ExecutionWire.Default.ExecutionPage));
    }
}
