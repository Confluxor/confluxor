using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string ProviderRegistrationRead = "installation.providers.registration.read";
    internal const string ProviderRegistrationManage = "installation.providers.registration.manage";
    private const string ProviderRegistrationPath = "/api/v1/platform/provider-registrations";

    internal sealed record RegistrationChoice(string Provider, string Action, Guid Generation, string? Model, string Revision);
    private sealed record RegistrationPage(int Version, long ExpectedVersion, string Inventory, Guid SelectedGeneration,
        Guid RunningGeneration, long LoadedVersion, RegistrationChoice[] Choices);
    private sealed record RegistrationRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string ExpectedInventory,
        [property: JsonRequired] Guid ExpectedBase, [property: JsonRequired] string Provider,
        [property: JsonRequired] string Action, [property: JsonRequired] Guid Target,
        Guid? Declaration = null, long? SourceVersion = null);
    private sealed record RegistrationReceipt(int Version, Guid Operation, Guid Actor, string Provider, string Action, string Effect,
        long GenerationVersion, Guid Generation, string Revision, string Inventory, Guid ExpectedBase,
        Guid? Declaration, long? SourceVersion, bool RestartRequired);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(RegistrationPage))]
    [JsonSerializable(typeof(RegistrationRequest))]
    [JsonSerializable(typeof(RegistrationReceipt))]
    private sealed partial class RegistrationWire : JsonSerializerContext;

    private const string RegisterProvider = "register";
    private const string DisableProvider = "disable";
    private const string ReenableProvider = "re-enable";

    private static Guid RegistrationOperation(Guid operation)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"provider-registration/v1\n{operation:D}"));
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true);
    }

    private static string RegistrationSeal(RegistrationRequest request, bool declaring) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"provider-registration-consent/v1\n{declaring}\n{request.Operation:D}\n{request.ExpectedVersion}\n{request.ExpectedInventory}\n{request.ExpectedBase:D}\n{request.Provider}\n{request.Action}\n{request.Target:D}\n{request.Declaration:D}\n{request.SourceVersion}"))));

    internal static RegistrationChoice? ProviderTransition(EngineeringGenerations enrollment, EngineeringGenerationState state,
        EngineeringGeneration target, string provider)
    {
        var baseline = state.Selected?.Generation ?? enrollment.Approved.Default;
        if (target == baseline || !enrollment.Approved.Approved(baseline) || !enrollment.Approved.Approved(target) ||
            PublicProvider(provider) != provider) return null;
        var before = enrollment.Views.Single(view => view.Generation == baseline.Id);
        var after = enrollment.Views.Single(view => view.Generation == target.Id);
        bool Enabled(EngineeringGenerations.View view) => view.Providers.Any(entry => entry.Id == provider && entry.Enabled);
        if (Enabled(before) == Enabled(after) ||
            !before.Providers.Where(entry => entry.Id != provider).SequenceEqual(after.Providers.Where(entry => entry.Id != provider)) ||
            enrollment.Catalogs[baseline.Id].RegistrationScope(provider) != enrollment.Catalogs[target.Id].RegistrationScope(provider))
            return null;
        if (!CurrentProviderSelection(enrollment, target)) return null;
        if (!Enabled(after))
            return new(provider, DisableProvider, target.Id, PublicLabel(before.Providers.Single(entry => entry.Id == provider).Model), target.Revision);
        var targetRoute = enrollment.Catalogs[target.Id].CredentialRoute(provider);
        if (targetRoute == null) return null;
        var readyHistory = state.PriorSelections.Select(entry => entry.Generation)
            .Prepend(enrollment.Approved.Default).Where(enrollment.Approved.Approved);
        var known = readyHistory.Any(previous =>
            enrollment.Catalogs[previous.Id].CredentialRoute(provider)?.EvidenceDigest == targetRoute.EvidenceDigest);
        return new(provider, known ? ReenableProvider : RegisterProvider, target.Id,
            PublicLabel(after.Providers.Single(entry => entry.Id == provider).Model), target.Revision);
    }

    private static async Task<(int Status, byte[]? Payload)> ProviderRegistrationLifecycle(HttpContext context,
        string? effect, Guid deployment, Guid actor, string grant, EngineeringGenerations? enrolled,
        IProviderRegistrationChangeStore? store, Func<bool> current, Func<IDisposable> hold, Func<IDisposable>? holdEpoch)
    {
        if (enrolled == null || store == null || !enrolled.CurrentFiles()) return (409, null);
        var ct = context.RequestAborted;
        if (effect == null)
        {
            var state = await store.ReadEngineeringGenerationsAsync(deployment, ct);
            var selected = state.Selected?.Generation ?? enrolled.Approved.Default;
            if (!enrolled.Approved.CanFollow(state.Latest?.Inventory) || !enrolled.Approved.Approved(selected)) return (409, null);
            var active = enrolled.Views.Single(view => view.Generation == selected.Id);
            var offers = new List<RegistrationChoice>();
            foreach (var target in enrolled.Views.Where(view => view.Generation != selected.Id))
            {
                var currentIds = active.Providers.Where(entry => entry.Enabled).Select(entry => entry.Id);
                var targetIds = target.Providers.Where(entry => entry.Enabled).Select(entry => entry.Id);
                var differences = currentIds.Except(targetIds, StringComparer.Ordinal)
                    .Concat(targetIds.Except(currentIds, StringComparer.Ordinal)).Take(2).ToArray();
                if (differences is [var provider] &&
                    ProviderTransition(enrolled, state, new(target.Generation, target.Revision), provider) is { } choice)
                    offers.Add(choice);
            }
            var page = new RegistrationPage(1, state.Version, enrolled.Approved.Revision, selected.Id,
                enrolled.RunningGeneration, enrolled.LoadedVersion, offers.ToArray());
            return (200, JsonSerializer.SerializeToUtf8Bytes(page, RegistrationWire.Default.RegistrationPage));
        }

        var request = await ReadProviderChange(context, RegistrationWire.Default.RegistrationRequest);
        var declaring = effect == "declare";
        if (request is not { Version: 1, ExpectedVersion: >= 0 } || request.Operation == Guid.Empty ||
            request.ExpectedBase == Guid.Empty || request.Target == Guid.Empty || request.Target == request.ExpectedBase ||
            PublicProvider(request.Provider) != request.Provider || request.Provider == null ||
            !EngineeringGenerationInventory.Digest(request.ExpectedInventory) ||
            request.Action is not (RegisterProvider or DisableProvider or ReenableProvider) ||
            (declaring ? request.SourceVersion != null || request.Declaration != null :
                request.SourceVersion is not > 0 || request.Declaration == null || request.Declaration == Guid.Empty ||
                request.Declaration == request.Operation))
            return (400, null);
        var op = RegistrationOperation(request.Operation);
        var command = new EngineeringGenerationCommand(op, request.ExpectedVersion, request.ExpectedInventory,
            declaring ? InstallationControlAction.Stage : InstallationControlAction.Activate,
            request.SourceVersion ?? 0, declaring ? request.Target : null);
        var expectedDeclaration = request.Declaration is { } declared
            ? RegistrationOperation(declared) : Guid.Empty;
        var declarationDigest = declaring ? null : RegistrationSeal(request with
        {
            Operation = request.Declaration!.Value, ExpectedVersion = request.SourceVersion!.Value - 1,
            Declaration = null, SourceVersion = null
        }, declaring: true);
        var approved = enrolled.Approved.WithSelectionCheck(value => CurrentProviderSelection(enrolled, value))
            .WithTransitionCheck((state, declaration, generation) =>
                (state.Selected?.Generation ?? enrolled.Approved.Default).Id == request.ExpectedBase &&
                generation.Id == request.Target && ProviderTransition(enrolled, state, generation, request.Provider)?.Action == request.Action &&
                (declaring || declaration?.Operation == expectedDeclaration && declaration.Actor == actor));
        using var authority = hold();
        if (!current()) return (403, null);
        if (!enrolled.CurrentFiles()) return (409, null);
        IDisposable? lease;
        try { lease = holdEpoch?.Invoke(); }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or UnauthorizedAccessException)
        { return (403, null); }
        using (lease)
        {
            var result = await store.ChangeProviderRegistrationAsync(deployment, actor, grant, approved, command,
                new(RegistrationSeal(request, declaring), declarationDigest), () => enrolled.CurrentFiles() && current(), ct);
            return result.Event is not { } saved ? (result.Status, null) :
                (result.Status, JsonSerializer.SerializeToUtf8Bytes(new RegistrationReceipt(1, request.Operation, actor, request.Provider,
                    request.Action, effect, saved.Version, saved.Generation.Id, saved.Generation.Revision, saved.Inventory,
                    request.ExpectedBase, request.Declaration, request.SourceVersion, !declaring),
                    RegistrationWire.Default.RegistrationReceipt));
        }
    }
}
