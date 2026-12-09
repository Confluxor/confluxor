using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string TelemetryProfileRead = "installation.telemetry.profiles.read";
    internal const string TelemetryProfileManage = "installation.telemetry.profiles.manage";
    internal const string TelemetryProfileReadScope = "platform:telemetry:profiles:read";
    internal const string TelemetryProfileManageScope = "platform:telemetry:profiles:manage";
    private const string TelemetryProfilePath = "/api/v1/configuration/installation/telemetry/operations";

    internal sealed record Sampling(int SampleSeconds, int TraceSamplePercent, int RetentionDays, bool ExportConfigured);
    private sealed record ProfileChoice(Guid Generation, string Revision, Sampling Sampling);
    private sealed record ProfileRollback(long Version, Guid Generation);
    private sealed record TelemetryProfilePage(int SchemaVersion, string Owner, string? Inventory, long Version, long LoadedVersion,
        Sampling? Running, Guid? RunningGeneration, Guid? SelectedGeneration, GenerationEvent? Stage,
        ProfileChoice[] Profiles, ProfileRollback[] Rollbacks);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(TelemetryProfilePage))]
    private sealed partial class TelemetryProfileWire : JsonSerializerContext;

    private static Sampling ProjectSampling(RuntimeTelemetryConfiguration profile) =>
        new(profile.SampleSeconds, profile.TraceSamplePercent, profile.RetentionDays, profile.Export != null);

    private static async Task<GenerationReply> TelemetryProfileLifecycle(HttpContext context, string? effect,
        Guid deployment, Guid actor, string grant, RuntimeTelemetry? runtime, TelemetryProfiles? profiles,
        ITelemetryProfileStore? store, Func<bool> current, Func<IDisposable> holdGrant, Func<IDisposable>? holdEpoch)
    {
        if (context.Request.Query.Count != 0) return new(400);
        if (profiles != null && (store == null || !profiles.Current())) return new(409);
        var token = context.RequestAborted;
        if (effect == null)
        {
            if (profiles == null)
                return View(new(1, "deployment", null, 0, 0, runtime?.CurrentSampling(), null, null, null, [], []));
            var observed = await store!.ReadTelemetryProfilesAsync(deployment, token);
            var selected = observed.Selected?.Generation ?? profiles.Approved.Default;
            if (!profiles.Approved.CanFollow(observed.Latest?.Inventory) || !profiles.Approved.Approved(selected))
                return new(409);
            var choices = profiles.Variants.Select(profile => new ProfileChoice(profile.Key.Id, profile.Key.Revision,
                ProjectSampling(profile.Value))).ToArray();
            var stage = observed.Latest is { Action: InstallationControlAction.Stage } latest && latest.Inventory == profiles.Approved.Revision &&
                latest.Actor == actor && latest.Generation != selected ? GenerationResponse(latest) : null;
            var rollbacks = observed.PriorSelections.Where(row => profiles.Approved.Approved(row.Generation) && row.Generation != selected)
                .Select(row => new ProfileRollback(row.Version, row.Generation.Id)).ToList();
            if (selected != profiles.Approved.Default) rollbacks.Add(new(0, profiles.Approved.Default.Id));
            return View(new(1, "managed", profiles.Approved.Revision, observed.Version, profiles.LoadedVersion,
                ProjectSampling(profiles.Running), profiles.RunningProfile.Id, selected.Id, stage, choices, rollbacks.ToArray()));
        }
        if (profiles == null || store == null) return new(409);
        var input = await ReadProviderChange(context, GenerationWire.Default.GenerationRequest);
        if (input is not { Version: 1, ExpectedVersion: >= 0, SourceVersion: >= 0 } || input.Operation == Guid.Empty ||
            !EngineeringGenerationInventory.Digest(input.ExpectedInventory)) return new(400);
        var action = effect switch
        {
            "stage" => InstallationControlAction.Stage,
            "activate" => InstallationControlAction.Activate,
            "rollback" => InstallationControlAction.Rollback,
            _ => throw new InvalidOperationException("Unknown telemetry profile action.")
        };
        var command = new EngineeringGenerationCommand(input.Operation, input.ExpectedVersion, input.ExpectedInventory,
            action, input.SourceVersion, input.Generation);
        var approved = profiles.Approved.WithSelectionCheck(_ => profiles.Current())
            .WithTransitionCheck((state, source, target) =>
                target != (state.Selected?.Generation ?? profiles.Approved.Default) &&
                (action != InstallationControlAction.Activate || source?.Actor == actor && source == state.Latest));
        var requestDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"telemetry-profile/v1\n{input.Operation:D}\n{effect}\n{input.ExpectedVersion}\n{input.ExpectedInventory}\n{input.SourceVersion}\n{input.Generation:D}"))));
        GenerationReply Refusal(int status) => new(status, Operation: input.Operation) { RefusedCommandDigest = requestDigest };
        using var grantLease = holdGrant();
        IDisposable? epochLease;
        try { epochLease = holdEpoch?.Invoke(); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        { return Refusal(403); }
        using (epochLease)
        {
            if (!current()) return Refusal(403);
            var result = await store.ChangeTelemetryProfileAsync(deployment, actor, grant, approved, command,
                requestDigest, () => current() && profiles.Current(), token);
            if (result is { Status: 403 or 422, Event: null }) return Refusal(result.Status);
            return GenerationReply.Complete(result, input.Operation, saved =>
                JsonSerializer.SerializeToUtf8Bytes(GenerationResponse(saved)!, GenerationWire.Default.GenerationEvent));
        }

        static GenerationReply View(TelemetryProfilePage page) =>
            new(200, JsonSerializer.SerializeToUtf8Bytes(page, TelemetryProfileWire.Default.TelemetryProfilePage));
    }
}

internal sealed partial class RuntimeTelemetry
{
    internal InstallationManagementApi.Sampling CurrentSampling() =>
        new(config.SampleSeconds, config.TraceSamplePercent, config.RetentionDays, config.Export != null);
}
