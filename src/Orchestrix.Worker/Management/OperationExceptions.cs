using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal enum ExceptionResourceKind { Task = 1, Run, Candidate, Connector }
internal sealed record ExceptionResource(ExceptionResourceKind Kind, Guid Id, string Revision);
internal enum ExceptionExposure { Internal = 1, ApprovedRecipient }
internal enum ExceptionRestoration { ExpiryOrOwnerWithdrawal = 1 }
internal enum ExceptionEffectObservation { Unconfirmed = 1, Applied, Absent }

internal sealed record EligibleOperation(string Rule, int RuleVersion, string Operation,
    ExceptionResourceKind Resource, ExceptionExposure Exposure, decimal MaximumUsd, int WarningVersion,
    string Warning, int LifetimeSeconds, ExceptionRestoration Restoration);

internal sealed record ExceptionEligibility(int Version, long Epoch, ImmutableArray<EligibleOperation> Operations);

internal sealed record ExceptionOperationRequest(string Action, Guid Workspace, Guid Request, Guid Grant,
    string Operation, ImmutableArray<ExceptionResource> Resources, ExceptionExposure Exposure,
    decimal MaximumUsd, string Reason, DateTimeOffset ExpiresAt, string? Acknowledgement);

/// <summary>Registered by trusted production composition. Ordinary authority remains mandatory.</summary>
internal interface IExceptionOperation
{
    string Rule { get; }
    string Operation { get; }
    string Scope { get; }
    Task<bool> HasOrdinaryAuthorityAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token);
    Task InvokeAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token);
    Task<bool> MayDiscloseAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token);
    Task<ExceptionEffectObservation> ObserveAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token);
}

internal sealed class OperationExceptionRegistry
{
    private readonly string file;
    private readonly byte[] digest;
    private readonly ExceptionEligibility policy;
    private readonly Dictionary<(string, string), IExceptionOperation> operations;

    internal OperationExceptionRegistry(string file, string independentlyApprovedDigest,
        IEnumerable<IExceptionOperation> implementations)
    {
        if (!Path.IsPathFullyQualified(file) || Path.GetFullPath(file) != file ||
            !Digest(independentlyApprovedDigest))
            throw new InvalidOperationException("An independently pinned exception registry is required.");
        this.file = file;
        digest = Convert.FromHexString(independentlyApprovedDigest);
        operations = implementations.ToDictionary(effect => (effect.Rule, effect.Operation));
        var bytes = ReadRegistry();
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), digest))
            throw new InvalidOperationException("The exception registry differs from its independent approval.");
        policy = JsonSerializer.Deserialize(bytes, OperationExceptionJson.Default.ExceptionEligibility)
            ?? throw new InvalidOperationException("Invalid exception registry.");
        if (policy.Version != 1 || policy.Epoch < 1 || policy.Operations.IsDefault || policy.Operations.Length > 128 ||
            policy.Operations.Any(entry => entry is null) ||
            policy.Operations.Select(entry => (entry.Rule, entry.Operation)).Distinct().Count() != policy.Operations.Length)
            throw new InvalidOperationException("Invalid exception registry version or inventory.");
        foreach (var entry in policy.Operations)
        {
            if (!Identifier(entry.Rule) || !Identifier(entry.Operation) || entry.RuleVersion < 1 ||
                GuardrailExceptionApi.Consequence(entry.Rule) is not null ||
                !operations.ContainsKey((entry.Rule, entry.Operation)) || !Enum.IsDefined(entry.Resource) ||
                !Enum.IsDefined(entry.Exposure) || entry.MaximumUsd is < 0 or > 1000000 ||
                decimal.Round(entry.MaximumUsd, 6) != entry.MaximumUsd ||
                entry.WarningVersion < 1 || entry.Warning is not { Length: > 0 and <= 1024 } || entry.Warning.Any(char.IsControl) ||
                entry.LifetimeSeconds is < 1 or > 300 || entry.Restoration != ExceptionRestoration.ExpiryOrOwnerWithdrawal)
                throw new InvalidOperationException("Unsupported exception eligibility entry.");
        }
    }

    private byte[] ReadRegistry()
    {
        if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("An exception registry regular file is required.");
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(file) : File.OpenRead(file);
        if (input.Length is < 1 or > 256 * 1024)
            throw new IOException("Invalid exception registry size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new IOException("The exception registry changed during the read.");
        return bytes;
    }

    internal bool Current()
    {
        try { return CryptographicOperations.FixedTimeEquals(SHA256.HashData(ReadRegistry()), digest); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    internal (EligibleOperation Policy, IExceptionOperation Effect)? Resolve(string rule, string operation)
    {
        if (!Current()) return null;
        var entry = policy.Operations.SingleOrDefault(entry => entry.Rule == rule && entry.Operation == operation);
        return entry is null ? null : (entry, operations[(rule, operation)]);
    }

    internal string Binding(EligibleOperation entry, Guid actor, ExceptionOperationRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new ExceptionBinding(1, policy.Epoch, Convert.ToHexStringLower(digest), entry, actor,
                request.Workspace, request.Resources, request.Exposure, request.MaximumUsd, request.Reason, request.ExpiresAt),
            OperationExceptionJson.Default.ExceptionBinding)));

    internal int EligibleCount => policy.Operations.Length;
    internal long Epoch => policy.Epoch;

    internal static bool Identifier(string? text) => text is { Length: > 0 and <= 80 } &&
        char.IsAsciiLetterLower(text[0]) && text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    private static bool Digest(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);
}

internal sealed record ExceptionBinding(int Version, long Epoch, string RegistryDigest, EligibleOperation Policy,
    Guid Actor, Guid Workspace, ImmutableArray<ExceptionResource> Resources, ExceptionExposure Exposure,
    decimal MaximumUsd, string Reason, DateTimeOffset ExpiresAt);

internal sealed record ExceptionOperationDecision(bool Allowed, Guid Grant, DateTimeOffset ExpiresAt, string? Warning,
    int WarningVersion, string? Acknowledgement, ExceptionEffectObservation? Observation = null);

internal sealed class OperationExceptions(OperationExceptionRegistry registry, PostgreSqlOrchestrationPersistence store, TimeProvider clock)
{
    internal async Task<ExceptionOperationDecision?> DecideAsync(string rule, ApiActor actor,
        Func<bool> currentOwnerAndActor, ExceptionOperationRequest request, CancellationToken token)
    {
        var observing = request.Action == "observe";
        if (actor.Kind != ApiIdentityKind.User || actor.PrincipalId == Guid.Empty ||
            registry.Resolve(rule, request.Operation) is not { } registration ||
            request.Workspace == Guid.Empty || request.Request == Guid.Empty ||
            request.Resources.IsDefaultOrEmpty || request.Resources.Length > 16 ||
            request.Resources.Any(resource => resource is null) ||
            request.Resources.Select(resource => resource.Id).Distinct().Count() != request.Resources.Length ||
            request.Resources.Any(resource => resource.Id == Guid.Empty || resource.Kind != registration.Policy.Resource ||
                resource.Revision is not { Length: > 0 and <= 128 } ||
                !resource.Revision.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':')) ||
            request.Exposure != registration.Policy.Exposure || request.MaximumUsd < 0 ||
            request.MaximumUsd > registration.Policy.MaximumUsd || decimal.Round(request.MaximumUsd, 6) != request.MaximumUsd ||
            request.Reason is not { Length: > 0 and <= 512 } || request.Reason.Any(char.IsControl) ||
            request.ExpiresAt.Offset != TimeSpan.Zero || !observing && (request.ExpiresAt <= clock.GetUtcNow() ||
            request.ExpiresAt > clock.GetUtcNow().AddSeconds(registration.Policy.LifetimeSeconds)))
            return null;

        var policy = registration.Policy;
        var binding = registry.Binding(policy, actor.PrincipalId, request);
        var warning = FormattableString.Invariant(
            $"{policy.Warning} Exposure: {request.Exposure}. Maximum USD: {request.MaximumUsd}. Restoration: {policy.Restoration}. Ends by {request.ExpiresAt:O}.");
        var acknowledgement = FormattableString.Invariant($"acknowledge-v{policy.WarningVersion}:{binding}");
        GuardrailRequestKind? action = request.Action switch
        {
            "preview" when request.Grant == Guid.Empty && request.Acknowledgement is null => GuardrailRequestKind.Preview,
            "activate" when request.Request == request.Grant && request.Grant != Guid.Empty &&
                request.Acknowledgement == acknowledgement => GuardrailRequestKind.Activate,
            "restore" when request.Request == request.Grant && request.Grant != Guid.Empty &&
                request.Acknowledgement == acknowledgement => GuardrailRequestKind.Revoke,
            "use" or "observe" when request.Request != request.Grant && request.Grant != Guid.Empty &&
                request.Acknowledgement == acknowledgement => GuardrailRequestKind.Use,
            _ => null
        };
        if (action is null) return null;

        bool Current() => currentOwnerAndActor() && registry.Current() && (observing || clock.GetUtcNow() < request.ExpiresAt);
        async Task<bool> Authorized(CancellationToken ct) => Current() &&
            await registration.Effect.HasOrdinaryAuthorityAsync(actor, request, ct) && Current();

        if (!await Authorized(token))
        {
            await Record(GovernanceOutcome.Denied, token);
            return null;
        }
        var bound = new GuardrailRequest(action.Value, request.Workspace, actor.PrincipalId, rule, request.Operation,
            policy.RuleVersion, request.Request, request.Grant, binding, policy.LifetimeSeconds)
        {
            AbsoluteExpiry = request.ExpiresAt,
            ApprovalEvidence = request.Resources.Select(resource => Attribution(GovernanceOutcome.Allowed) with
            {
                ArtifactDigest = Digest(resource.Revision),
                PrivilegedEffect = new(1, registry.Epoch, policy.RuleVersion, rule, request.Operation,
                    (int)request.Exposure, request.MaximumUsd, request.ExpiresAt, (int)policy.Restoration,
                    Digest(request.Reason), resource.Id, (int)resource.Kind)
            }).ToArray()
        };
        if (observing)
        {
            using var observationBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
            observationBudget.CancelAfter(TimeSpan.FromSeconds(10));
            var observed = await store.ObserveGuardrailEffectAsync(bound, Authorized, Observe,
                value => Attribution(value == (int)ExceptionEffectObservation.Unconfirmed
                    ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Resolved) with { After = value },
                observationBudget.Token);
            if (!observed.HasValue || !await Authorized(token) ||
                !await registration.Effect.MayDiscloseAsync(actor, request, token) || !Current()) return null;
            return new(true, request.Grant, request.ExpiresAt, null, policy.WarningVersion, null,
                (ExceptionEffectObservation)observed.Value);
        }
        var decision = await store.RecordGuardrailRequestAsync(bound, Current, token);
        if (!decision.Allowed)
            return new(false, Guid.Empty, decision.ExpiresAt, null, policy.WarningVersion, null);

        if (action == GuardrailRequestKind.Use)
        {
            // The committed use row is single-use evidence. A missing outcome after admission is uncertain.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            var remaining = request.ExpiresAt - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return null;
            deadline.CancelAfter(remaining < TimeSpan.FromSeconds(10) ? remaining : TimeSpan.FromSeconds(10));
            bool executed;
            try
            {
                executed = await store.InvokeGuardrailEffectAsync(bound, Authorized, Current,
                    ct => registration.Effect.InvokeAsync(actor, request, ct), deadline.Token);
            }
            catch (Exception)
            {
                using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await Record(GovernanceOutcome.Unconfirmed, recording.Token);
                throw;
            }
            using var outcomeBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Record(executed ? GovernanceOutcome.Resolved : GovernanceOutcome.Denied, outcomeBudget.Token);
            if (!executed || !await Authorized(token) ||
                !await registration.Effect.MayDiscloseAsync(actor, request, token) || !Current()) return null;
        }

        if (!await Authorized(token)) return null;
        return new(true, decision.Grant, decision.ExpiresAt < request.ExpiresAt ? decision.ExpiresAt : request.ExpiresAt,
            action == GuardrailRequestKind.Preview ? warning : null, policy.WarningVersion,
            action == GuardrailRequestKind.Preview ? acknowledgement : null);

        Task Record(GovernanceOutcome outcome, CancellationToken ct) => store.RecordGovernanceDecisionAsync(
                Attribution(outcome),
                outcome == GovernanceOutcome.Denied ? SecurityDecision.AuthorityDenied : SecurityDecision.AuthorityAllowed, ct);

        GovernanceAttribution Attribution(GovernanceOutcome outcome) =>
            new(GovernanceRule.GuardrailEligibility, outcome, request.Request, actor.PrincipalId,
                PolicyDigest: binding, Before: (int)action.Value, WarningVersion: policy.WarningVersion,
                Acknowledged: request.Acknowledgement is not null)
            { Workspace = request.Workspace, Recipient = actor.PrincipalId };

        static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        async Task<int> Observe(CancellationToken ct)
        {
            var result = await registration.Effect.ObserveAsync(actor, request, ct);
            return (int)(Enum.IsDefined(result) ? result : ExceptionEffectObservation.Unconfirmed);
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(ExceptionEligibility))]
[JsonSerializable(typeof(ExceptionBinding))]
[JsonSerializable(typeof(ExceptionOperationRequest))]
[JsonSerializable(typeof(ExceptionOperationDecision))]
internal partial class OperationExceptionJson : JsonSerializerContext;
