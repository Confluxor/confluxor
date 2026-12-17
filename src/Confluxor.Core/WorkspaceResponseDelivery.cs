using System.Collections.Immutable;

namespace Confluxor.Core.Scheduling;

/// <summary>The private projection assembled for one authenticated recipient. The persistence
/// boundary compares it with current authority again when handing bytes to the HTTP server.</summary>
public abstract record WorkspaceProjection
{
    private WorkspaceProjection() { }
    public virtual DateTimeOffset? ExpiresAt => null;
    public bool WithinValidity(DateTimeOffset observed,TimeSpan elapsed) => elapsed>=TimeSpan.Zero &&
        (ExpiresAt is not { } cutoff || elapsed<cutoff-observed);
    public sealed record EngineeringRead(Confluxor.Core.Workflows.EngineeringPresentationBinding Binding) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => Binding.ExpiresAt;
        public Workflows.EngineeringCandidate? Candidate { get; init; }
    }
    public sealed record RegisteredRun(WorkspaceRunObservation View) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => View.Until;
    }
    public sealed record EngineeringOutput(Guid Workspace, Guid TaskId, Guid Run, Guid Dispatch,
        Confluxor.Core.Workflows.WorkflowMode Mode, bool Continuation) : WorkspaceProjection;
    public sealed record PublishedReceipt(Guid Workspace, Guid Task, Guid Reviewer, Guid Run, string Digest,
        Confluxor.Core.Workflows.PublishedDraft Receipt, DateTimeOffset SourceUntil) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => SourceUntil;
    }
    public sealed record Directory(Guid After, int MaximumRows, WorkspaceDirectoryDisclosure Page) : WorkspaceProjection;
    public sealed record Membership(WorkspaceMembership View) : WorkspaceProjection;
    public sealed record ReconciliationPage(Guid Workspace, Guid After, int Limit, ImmutableArray<ReconciliationCase> Rows,
        Guid Request) : WorkspaceProjection;
    public sealed record ReconciliationReceipt(Guid Workspace, Guid Job, Guid Dispatch, long Version, ScheduledState State,
        Guid Request) : WorkspaceProjection;
    public sealed record TerminalRecovery(RecoveryReceipt Receipt, Guid Deployment, string GrantActivation) : WorkspaceProjection;
    public sealed record FundingAllocation(Guid Deployment, Guid Pool, Guid[] Workspaces, long Version, Guid? Operation)
        : WorkspaceProjection;
    public sealed record OutcomeReport(Guid Workspace, string Scope, Guid? Subject, DateOnly? Week, long SchedulerVersion,
        DateTimeOffset? Until) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => Until;
    }
    public sealed record OutcomeMutationReceipt(Confluxor.Core.Observability.ReportingEntry Entry, Guid Task,
        Confluxor.Core.Observability.ReportingMutationKind Kind, string PolicyDigest, long SchedulerVersion,
        DateTimeOffset? Until) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => Until;
    }
    public sealed record History(Guid Workspace, int EventCount) : WorkspaceProjection;
    public sealed record Members(Guid Workspace, Guid After, int Limit, ImmutableArray<WorkspaceMembership> Rows) : WorkspaceProjection;
    public sealed record ProviderPolicy(Guid Workspace, long Revision, Guid? Operation) : WorkspaceProjection;
    public sealed record ProviderDelegationAdmin(Guid Workspace, Guid Principal, WorkspaceProviderDelegation? Grant, bool Receipt)
        : WorkspaceProjection;
    public sealed record DelegatedProviderRead(WorkspaceProviderDelegation Grant, long PolicyRevision) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => Grant.ExpiresAt;
    }
    public sealed record GovernanceDelegation(Guid Workspace, Guid Principal, WorkspaceGovernanceBinding Binding,
        WorkspaceGovernanceGrant? Grant, bool Receipt) : WorkspaceProjection;
    public sealed record DelegatedGovernanceRead(WorkspaceGovernanceEvidence Evidence) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => Evidence.Grant.Authority.ExpiresAt;
    }
    public sealed record TeamCreation(Guid Deployment, TeamWorkspaceReceipt Receipt) : WorkspaceProjection;
    public sealed record NameChange(WorkspaceNameReceipt Receipt, string Policy) : WorkspaceProjection;
    public sealed record Settings(WorkspaceSettingsView View) : WorkspaceProjection;
    public sealed record EngineeringProjectPage(Guid Workspace, Guid After, int Limit,
        ImmutableArray<Workflows.EngineeringProject> Projects) : WorkspaceProjection;
    public sealed record EngineeringProjectCreated(Workflows.EngineeringProject Project) : WorkspaceProjection;
    public sealed record EngineeringProjectMemberPage(Guid Workspace, Guid Project, Guid After, int Limit,
        ImmutableArray<Workflows.EngineeringProjectMember> Entries) : WorkspaceProjection;
    public sealed record EngineeringProjectMemberChanged(Guid Workspace, Guid Project, Guid Operation,
        Workflows.EngineeringProjectMember Member) : WorkspaceProjection;
    public sealed record EngineeringCodeProfilePage(Guid Workspace, Guid Project, Guid After, int Limit,
        ImmutableArray<Workflows.EngineeringCodeProfile> Profiles) : WorkspaceProjection;
    public sealed record EngineeringCodeProfileSaved(Guid Workspace, Guid Project,
        Workflows.EngineeringCodeProfile Profile) : WorkspaceProjection;
    public sealed record EngineeringIntentCreated(Workflows.EngineeringRunIntent Intent) : WorkspaceProjection;
    public sealed record EngineeringSourceSealed(Workflows.EngineeringRunIntent Intent,
        Workflows.EngineeringSourceBaseline Baseline) : WorkspaceProjection;
    public sealed record EngineeringLocalReview(Workflows.EngineeringRunIntent Intent,
        Workflows.EngineeringSourceBaseline Baseline, string CandidateDigest) : WorkspaceProjection
    {
        public ImportedBuildReview? ImportedReview { get; init; }
    }
    public sealed record ImportedBuildReview(string Reference, Workflows.EngineeringCandidate Candidate);
    public abstract record SchedulerResource(long SchedulerVersion, DateTimeOffset? SourceUntil) : WorkspaceProjection
    {
        public override DateTimeOffset? ExpiresAt => SourceUntil;
        public sealed record Clarification(Guid Job, Confluxor.Core.Workflows.StepInputScope Scope, bool RequireMembership,
            long Version, DateTimeOffset? Until) : SchedulerResource(Version, Until);
        public sealed record BacklogPage(Guid Workspace, Guid After, int Limit, long Version, DateTimeOffset? Until) :
            SchedulerResource(Version, Until);
        public sealed record BacklogTask(Guid Workspace, Guid Task, long Version, DateTimeOffset? Until) :
            SchedulerResource(Version, Until);
        public sealed record Runs(Guid Workspace, Guid? Task, Guid After, int Limit, long Version, DateTimeOffset? Until)
            : SchedulerResource(Version, Until);
        public sealed record Questions(Guid Workspace, Guid After, int Limit, long Version, DateTimeOffset? Until)
            : SchedulerResource(Version, Until);
        public sealed record Sources(Guid Workspace, Guid? AfterConnection, string? AfterContainer, int Limit, long Version)
            : SchedulerResource(Version, null);
        public sealed record Mappings(WorkSourceKey Key, string? AfterAccount, int Limit, long Version)
            : SchedulerResource(Version, null);
        public enum SourceKind { Checkpoint, History, SyncReceipt }
        public sealed record Source(WorkSourceKey Key, SourceKind Kind, long Version) : SchedulerResource(Version, null);
    }
    public abstract record Finance(Guid Workspace, Guid? Member, long SchedulerVersion) : WorkspaceProjection
    {
        public sealed record Balance(Guid Workspace, Guid Principal, bool Named, long Revision)
            : Finance(Workspace, Principal, Revision);
        public sealed record CreditReceipt(MemberCreditEvent Entry, long PreviousVersion, long Version, bool Replayed, long Revision)
            : Finance(Entry.Workspace, Entry.Member, Revision);
        public sealed record Activity(Guid Workspace, Guid? Principal, bool NamedOrAggregate, DateTimeOffset FromUtc,
            DateTimeOffset ToUtc, long Revision, ImmutableArray<Observability.MemberActivityExecutionVersion> Executions)
            : Finance(Workspace, Principal, Revision);
    }
    public sealed record BootstrapStatus(PersonalWorkspaceStatus Status, Guid AuthorityReceipt) : WorkspaceProjection;
    public sealed record BootstrapClaim(PersonalWorkspaceClaim Claim, Guid AuthorityReceipt) : WorkspaceProjection;
}

public interface IWorkspaceMembersPageReader
{
    Task<ImmutableArray<WorkspaceMembership>?> ReadMembersPageAsync(Guid workspace, Guid actor, Guid after, int limit, CancellationToken token);
}

public interface IWorkspaceResponseDelivery
{
    Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<Func<bool>,CancellationToken,Task> beginWrite, CancellationToken token) =>
        DeliverWorkspaceResponseAsync(actor,projection,payload,currentIdentity,
            ct=>beginWrite(()=>currentIdentity() && projection.WithinValidity(DateTimeOffset.UtcNow,TimeSpan.Zero),ct),token);

    Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> beginWrite, CancellationToken token);
}
