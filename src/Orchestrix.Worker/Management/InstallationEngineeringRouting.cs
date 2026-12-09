using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string RoutingRead = "installation.routing.read";
    internal const string RoutingManage = "installation.routing.manage";
    internal const string RoutingReadScope = "platform:routing:read";
    internal const string RoutingManageScope = "platform:routing:manage";
    private const string RoutingPath = "/api/v1/configuration/installation/routing/engineering";

    internal sealed record RoutingBinding(string Role, string Provider, string? Model);
    internal sealed record RoutingModel(string Provider, string? Model);
    internal sealed record RoutingPreference(string Priority, string? PreferredProvider, bool SubscriptionFirst,
        int QualityWeight, int LatencyWeight, int TokenWeight, int MinimumReviewedFixtures);
    internal sealed record RoutingFallback(string Policy, bool PaidFallbackEnrolled);
    internal sealed record RoutingOption(Guid Generation, string Revision, RoutingBinding[] RoleBindings,
        RoutingModel[] EligibleModels, RoutingPreference? RouteOrder, string[] FundingRules,
        RoutingFallback Fallback, string RecipientPolicy, string ExecutionProfileRef);
    private sealed record RoutingPage(int Version, string Profile, long ExpectedVersion, string Inventory,
        Guid SelectedGeneration, Guid RunningGeneration, long LoadedVersion, string RunningRevision, RoutingBinding[] RoleBindings,
        RoutingModel[] EligibleModels, RoutingPreference? RouteOrder, string[] FundingRules, RoutingFallback Fallback,
        string RecipientPolicy, string ExecutionProfileRef, RoutingOption[] Choices);
    private sealed record RoutingRequest([property: JsonRequired] int Version, [property: JsonRequired] Guid Operation,
        [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string ExpectedInventory,
        [property: JsonRequired] Guid ExpectedBase, [property: JsonRequired] Guid Target,
        Guid? Declaration = null, long? SourceVersion = null);
    private sealed record RoutingReceipt(int Version, Guid Operation, Guid Actor, string Effect, long GenerationVersion,
        Guid Generation, string Revision, string Inventory, Guid ExpectedBase, Guid? Declaration, long? SourceVersion, bool RestartRequired);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(RoutingPage))]
    [JsonSerializable(typeof(RoutingRequest))]
    [JsonSerializable(typeof(RoutingReceipt))]
    private sealed partial class RoutingWire : JsonSerializerContext;

    private static Guid VariantOperation(string family, Guid operation)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"engineering-{family}/v1\n{operation:D}"));
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true);
    }

    private static string VariantSeal(string family, RoutingRequest request, bool declaring) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"engineering-{family}-consent/v1\n{declaring}\n{request.Operation:D}\n{request.ExpectedVersion}\n{request.ExpectedInventory}\n{request.ExpectedBase:D}\n{request.Target:D}\n{request.Declaration:D}\n{request.SourceVersion}"))));

    internal static bool IsRoutingVariant(EngineeringGenerations enrollment, EngineeringGeneration baseline, EngineeringGeneration target)
    {
        if (target == baseline || !enrollment.Approved.Approved(baseline) || !enrollment.Approved.Approved(target)) return false;
        var before = enrollment.Catalogs[baseline.Id];
        var after = enrollment.Catalogs[target.Id];
        return before.HasQualifiedRouting && after.HasQualifiedRouting && !before.SameRouting(after) &&
            before.RoutingScope() == after.RoutingScope() && CurrentProviderSelection(enrollment, target);
    }

    private static RoutingOption ProjectRouting(EngineeringGeneration generation, StockEngineeringCatalog catalog)
    {
        var grants = catalog.RoutingGrants;
        var aliases = grants.Where(grant => PublicProvider(grant.Provider) != null);
        var binding = aliases.Select(grant => new RoutingBinding(grant.Role ?? "Default", grant.Provider, PublicLabel(grant.Model)))
            .Distinct().OrderBy(item => item.Role, StringComparer.Ordinal).ThenBy(item => item.Provider, StringComparer.Ordinal);
        var eligible = aliases.Select(grant => new RoutingModel(grant.Provider, PublicLabel(grant.Model)))
            .Distinct().OrderBy(item => item.Provider, StringComparer.Ordinal);
        var rule = catalog.RoutingPreference;
        return new(generation.Id, generation.Revision, binding.ToArray(), eligible.ToArray(),
            rule == null ? null : new(rule.Priority.ToString(), PublicProvider(rule.PreferredProvider), rule.SubscriptionFirst,
                rule.QualityWeight, rule.LatencyWeight, rule.TokenWeight, rule.MinimumReviewedFixtures),
            grants.Select(grant => grant.Funding).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            new(grants.Any(grant => grant.FallbackFrom.HasValue) ? "enrolled-predecessor" : "none",
                grants.Any(grant => grant.AllowPaidFallback)), "enrolled-run-recipient",
            catalog.BuildMechanism + (catalog.ParallelAuthorEnabled ? "-parallel-author" : ""));
    }

    private static async Task<(int Status, byte[]? Payload)> EngineeringRoutingLifecycle(HttpContext context, string? effect,
        Guid deployment, Guid actor, string grant, EngineeringGenerations? enrolled, IEngineeringRoutingChangeStore? store,
        Func<bool> current, Func<IDisposable> hold, Func<IDisposable>? holdEpoch)
    {
        if (enrolled == null || store == null || !enrolled.CurrentFiles()) return (409, null);
        var ct = context.RequestAborted;
        if (effect == null)
        {
            var state = await store.ReadEngineeringGenerationsAsync(deployment, ct);
            var selected = state.Selected?.Generation ?? enrolled.Approved.Default;
            if (!enrolled.Approved.CanFollow(state.Latest?.Inventory) || !enrolled.Approved.Approved(selected)) return (409, null);
            var choices = enrolled.Views.Select(view => new EngineeringGeneration(view.Generation, view.Revision))
                .Where(target => IsRoutingVariant(enrolled, selected, target))
                .Select(target => ProjectRouting(target, enrolled.Catalogs[target.Id])).ToArray();
            var runningView = enrolled.Views.Single(view => view.Generation == enrolled.RunningGeneration);
            var running = ProjectRouting(new(runningView.Generation, runningView.Revision), enrolled.Running);
            var page = new RoutingPage(1, "engineering", state.Version, enrolled.Approved.Revision, selected.Id,
                enrolled.RunningGeneration, enrolled.LoadedVersion, running.Revision, running.RoleBindings, running.EligibleModels,
                running.RouteOrder, running.FundingRules, running.Fallback, running.RecipientPolicy, running.ExecutionProfileRef, choices);
            return (200, JsonSerializer.SerializeToUtf8Bytes(page, RoutingWire.Default.RoutingPage));
        }

        return await ApplyEngineeringVariant(context, effect, "routing", actor, enrolled, IsRoutingVariant, current, hold,
            holdEpoch, (inventory, command, consent, check, token) =>
                store.ChangeEngineeringRoutingAsync(deployment, actor, grant, inventory, command, consent, check, token));
    }

    private delegate Task<(int Status, EngineeringGenerationEvent? Event)> ApplyVariant(
        EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, EngineeringRoutingConsent consent,
        Func<bool> current, CancellationToken token);

    private static async Task<(int Status, byte[]? Payload)> ApplyEngineeringVariant(HttpContext context, string effect,
        string family, Guid actor, EngineeringGenerations enrolled,
        Func<EngineeringGenerations, EngineeringGeneration, EngineeringGeneration, bool> isVariant,
        Func<bool> current, Func<IDisposable> hold, Func<IDisposable>? holdEpoch, ApplyVariant apply)
    {
        var ct = context.RequestAborted;
        var request = await ReadProviderChange(context, RoutingWire.Default.RoutingRequest);
        var declaring = effect == "declare";
        if (request is not { Version: 1, ExpectedVersion: >= 0 } || request.Operation == Guid.Empty ||
            request.ExpectedBase == Guid.Empty || request.Target == Guid.Empty || request.Target == request.ExpectedBase ||
            !EngineeringGenerationInventory.Digest(request.ExpectedInventory) ||
            (declaring ? request.Declaration.HasValue || request.SourceVersion.HasValue :
                request.SourceVersion is not > 0 || request.Declaration == null || request.Declaration == Guid.Empty ||
                request.Declaration == request.Operation))
            return (400, null);
        var operation = VariantOperation(family, request.Operation);
        var command = new EngineeringGenerationCommand(operation, request.ExpectedVersion, request.ExpectedInventory,
            declaring ? InstallationControlAction.Stage : InstallationControlAction.Activate,
            request.SourceVersion ?? 0, declaring ? request.Target : null);
        var exactDeclaration = declaring ? Guid.Empty : VariantOperation(family, request.Declaration!.Value);
        var declarationSeal = declaring ? null : VariantSeal(family, request with
        {
            Operation = request.Declaration!.Value, ExpectedVersion = request.SourceVersion!.Value - 1,
            Declaration = null, SourceVersion = null
        }, declaring: true);
        var allowed = enrolled.Approved.WithSelectionCheck(target => CurrentProviderSelection(enrolled, target))
            .WithTransitionCheck((state, declaration, target) =>
            {
                var baseline = state.Selected?.Generation ?? enrolled.Approved.Default;
                return baseline.Id == request.ExpectedBase && target.Id == request.Target && isVariant(enrolled, baseline, target) &&
                    (declaring || declaration?.Operation == exactDeclaration && declaration.Actor == actor);
            });
        using var grantLease = hold();
        if (!current()) return (403, null);
        if (!enrolled.CurrentFiles()) return (409, null);
        IDisposable? epochLease;
        try { epochLease = holdEpoch?.Invoke(); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        { return (403, null); }
        using (epochLease)
        {
            var result = await apply(allowed, command,
                new(VariantSeal(family, request, declaring), declarationSeal), () => current() && enrolled.CurrentFiles(), ct);
            return result.Event is not { } saved ? (result.Status, null) :
                (result.Status, JsonSerializer.SerializeToUtf8Bytes(new RoutingReceipt(1, request.Operation, actor, effect,
                    saved.Version, saved.Generation.Id, saved.Generation.Revision, saved.Inventory, request.ExpectedBase,
                    request.Declaration, request.SourceVersion, !declaring), RoutingWire.Default.RoutingReceipt));
        }
    }
}
