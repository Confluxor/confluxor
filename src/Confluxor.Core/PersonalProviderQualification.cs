using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Context;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed record PersonalQualificationQuarantine(int Version, Guid Owner, Guid Workspace, string Provider,
    Guid Operation, Guid Dispatch, string Qualification, string EvidenceSha256);

/// <summary>The fixed, source-free work admitted for one personal subscription qualification.</summary>
public sealed record PersonalProviderQualification(Guid Operation, Guid Workspace, Guid Owner,
    RouteIdentity Route, string Qualification, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, int OutputTokens)
{
    public const string WorkReference = "personal-provider-qualification:v1";
    public static int MaximumLegacyOutputTokens => PersonalBuildLimits.Compatibility.OutputTokens;
    public static int MaximumAcceptedOutputTokens => PersonalBuildTechnicalBounds.OutputTokens;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseInstalledBuildBudget { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool OutputBudgetValid => OutputTokens > 0 &&
        OutputTokens <= (UseInstalledBuildBudget ? MaximumAcceptedOutputTokens : MaximumLegacyOutputTokens);
    public const string Prompt = "Reply with the single word READY.";
    private const string Prerequisite = "personal-provider-qualification";

    internal bool Current(DateTimeOffset now) =>
        Operation != Guid.Empty && Workspace != Guid.Empty && Owner != Guid.Empty &&
        Route is not null && WorkspaceProviderPolicy.ValidProvider(Route.ProviderId) && Route.Model is { Length: > 0 and <= 256 } &&
        !Route.Model.Any(char.IsControl) && Route.ReasoningEffort is null &&
        Qualification is { Length: 64 } && Qualification.All(char.IsAsciiHexDigit) && OutputBudgetValid &&
        IssuedAt <= now && now < ExpiresAt && ExpiresAt - IssuedAt <= TimeSpan.FromMinutes(5);

    internal (ScheduledWork Work, ScheduledStepInputs Inputs) Registration()
    {
        var budgetBinding = UseInstalledBuildBudget ? "\ninstalled-build-budget-v1" : "";
        var revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{WorkReference}\n{Workspace:D}\n{Owner:D}\n{Operation:D}\n{Route.ProviderId}\n{Route.Model}\n{Qualification}\n{IssuedAt.UtcTicks}\n{ExpiresAt.UtcTicks}\n{OutputTokens}{budgetBinding}"))));
        var scope = new StepInputScope(Workspace.ToString("D"), Operation.ToString("D"), revision);
        var origin = new StepInputSource(ContextOrigin.External, WorkReference);
        var definition = new StepInputDefinition(1, revision, WorkReference, WorkflowMode.Analyze,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
            [new(Prerequisite, "Which installed personal provider qualification applies?", ExpiresAt - IssuedAt, [origin], [Qualification])]);
        var evidence = new StepInputEvidence(scope, Prerequisite, Qualification,
            new(origin.Origin, origin.SourceId, IssuedAt, revision));
        var work = new ScheduledWork(Operation, Route.ProviderId, scope.Task, null, WorkReference,
            revision, ExecutionFunding.Subscription, [new(new(ResourceKind.OutputTokens), OutputTokens)], IssuedAt, MaximumClaims: 1);
        return (work, new(definition, new(scope, Owner, Owner, []), revision, [evidence])
        {
            EngineeringPolicyDigest = revision,
            UsageQuote = new("personal-provider-qualification-v1", IssuedAt, ExpiresAt, 0, true)
        });
    }

    internal bool Matches(ScheduledWork booked, ScheduledStepInputs? registered)
    {
        var (work, inputs) = Registration();
        return booked.Id == work.Id && booked.WorkReference == work.WorkReference && booked.WorkVersion == work.WorkVersion &&
            booked.Funding == work.Funding && booked.ProviderId == work.ProviderId && booked.TaskId == work.TaskId &&
            booked.ProjectId is null && booked.MaximumClaims == 1 && booked.Resources.SequenceEqual(work.Resources) &&
            registered is { EngineeringIntent: null, MembershipRevision: not null } &&
            registered.Authority.Scope == inputs.Authority.Scope && registered.Authority.Requester == Owner &&
            registered.Authority.Owner == Owner && registered.Authority.Delegates.IsEmpty &&
            registered.EngineeringPolicyDigest == inputs.EngineeringPolicyDigest && registered.UsageQuote == inputs.UsageQuote;
    }
}

public sealed partial class DurableScheduling
{
    public async Task<JobCheckpoint?> ReadPersonalQualificationAsync(PersonalProviderQualification qualification,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(qualification);
        var state = await ReadCheckpointAsync(qualification.Operation, 0, token).ConfigureAwait(false);
        return state.Job is { } job && qualification.Matches(job.Work, state.Registration?.Inputs) ? state : null;
    }

    public Task<SchedulingResult> EnqueuePersonalQualificationAsync(PersonalProviderQualification qualification,
        Func<bool> hasCurrentAuthority, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(qualification);
        ArgumentNullException.ThrowIfNull(hasCurrentAuthority);
        // Validate the shape before building the storage dependency projection.
        if (!qualification.Current(qualification.IssuedAt))
            return Task.FromResult(new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.InvalidInput));
        var (work, inputs) = qualification.Registration();
        return ApplyAsync(new SchedulingMutation.RegisterPersonalQualification(qualification, work, inputs, hasCurrentAuthority), token);
    }

    public Task<SchedulingResult> AcquirePersonalQualificationAsync(PersonalProviderQualification qualification, string worker,
        Guid leaseToken, TimeSpan leaseDuration, Func<bool> hasCurrentAuthority, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(qualification);
        ArgumentNullException.ThrowIfNull(hasCurrentAuthority);
        return ApplyAsync(new SchedulingMutation.Acquire(qualification.Operation, worker, leaseToken, leaseDuration)
            { Qualification = qualification, HasCurrentQualificationAuthority = hasCurrentAuthority }, token);
    }
}
