#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj

using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var store = new FixtureStore(now);
var scheduler = new DurableScheduling(store);
var workspace = Guid.NewGuid();
var otherWorkspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var engineer = Guid.NewGuid();
var alternateAdmin = Guid.NewGuid();
const WorkspaceRole adminRole = WorkspaceRole.Administrator;

Check(await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, admin)) == SchedulingStatus.Applied,
    "Operator bootstraps the first administrator.");
Check(await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, alternateAdmin)) == SchedulingStatus.Conflict,
    "A different operator bootstrap cannot replace an existing administrator.");
Check(await store.TransactAsync(tx => tx.BootstrapWorkspace(otherWorkspace, alternateAdmin)) == SchedulingStatus.Applied,
    "Separate workspace bootstrap.");
Check(await Change(engineer, admin, 1, MembershipChange.Disable) == SchedulingStatus.Denied,
    "An engineer cannot disable a member.");
Check(await Change(admin, engineer, 0, MembershipChange.Invite) == SchedulingStatus.Applied,
    "Admin creates a pending engineer invitation.");
Check(await Change(admin, engineer, 1, MembershipChange.Accept) == SchedulingStatus.Denied,
    "Only the invited principal can accept.");
Check(await Change(engineer, engineer, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
    "The verified invitee activates their membership.");
Check(await Change(engineer, admin, 1, MembershipChange.Disable) == SchedulingStatus.Denied,
    "An active engineer cannot disable a member.");
Check(await Change(alternateAdmin, engineer, 2, MembershipChange.ChangeRole, adminRole) == SchedulingStatus.Denied,
    "Admin role in a different workspace grants no access here.");
Check(await Change(admin, admin, 1, MembershipChange.Disable) == SchedulingStatus.Denied,
    "An administrator cannot remove the last active administrator.");
Check(await store.TransactAsync(tx => tx.ReadMembershipHistory(workspace, alternateAdmin)) is null,
    "Cross-workspace administrators cannot read audit history.");

var definition = new StepInputDefinition(1, "policy-v1", "export", WorkflowMode.Analyze,
    Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),
    [new("scope", "Include archived records?", TimeSpan.FromHours(1),
        [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes", "no"])]);
var scope = new StepInputScope(workspace.ToString("D"), "fixture", "v1");
var inputs = new ScheduledStepInputs(definition, new(scope, engineer, engineer, []), "checkpoint", []);
var capacity = new ResourceKey(ResourceKind.ConcurrentExecutions);
await scheduler.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, capacity, 2));
await scheduler.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", capacity, 2));
var work = Work();
var pending = await scheduler.EnqueueWorkspaceAsync(work, inputs);
Check(pending.Status == SchedulingStatus.Deferred && pending.Job is not null, "The CORE owner gate opens.");
var otherScope = scope with { Workspace = otherWorkspace.ToString("D") };
var replay = await scheduler.EnqueueWorkspaceAsync(work, inputs with
{
    Authority = new(otherScope, alternateAdmin, alternateAdmin, [])
});
Check(replay.Status == SchedulingStatus.Denied && replay.Job is null, "A job ID replay cannot disclose another workspace's job.");
var answer = new Dictionary<string, string> { ["scope"] = "no" };
Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, pending.Job!.Version, scope, admin, answer))).Status ==
    SchedulingStatus.Denied, "An active administrator still needs CORE owner or delegate authority.");
Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, pending.Job!.Version,
    scope with { Workspace = otherWorkspace.ToString("D") }, engineer, answer))).Status == SchedulingStatus.Denied,
    "A valid question ID cannot be used across workspaces.");
Check((await store.TransactAsync(tx => tx.AssignQuestion(work.Id, pending.Job!.Version,
    scope, engineer, engineer, [alternateAdmin]))).Status == SchedulingStatus.Denied,
    "An explicit delegate must also be active in the question workspace.");
Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, pending.Job!.Version, scope, engineer, answer))).Status ==
    SchedulingStatus.Applied, "The active owner can resume with a scoped answer.");
var lease = await scheduler.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
Check(lease.Status == SchedulingStatus.Applied, "Resumed work becomes eligible for acquisition.");
var waiting = Work();
var waitingQuestion = await scheduler.EnqueueWorkspaceAsync(waiting, inputs with
{
    Authority = new(scope, engineer, admin, [])
});
Check(waitingQuestion.Status == SchedulingStatus.Deferred, "A second task is waiting for an active owner.");
Check(await Change(admin, engineer, 1, MembershipChange.Disable) == SchedulingStatus.Conflict,
    "Stale revision cannot disable membership.");
Check(await Change(admin, engineer, 2, MembershipChange.Disable) == SchedulingStatus.Applied,
    "The administrator disables the requesting member.");
store = new FixtureStore(now, await scheduler.ReadAsync());
scheduler = new DurableScheduling(store);
var dispatch = await scheduler.DispatchGovernedAsync(lease.Job!, Guid.NewGuid(), inputs);
Check(dispatch.Status == SchedulingStatus.Denied && dispatch.Job is null &&
    (await scheduler.ReadAsync()).Jobs.Single(job => job.Work.Id == work.Id).DispatchId is null,
    "A pre-revocation lease cannot authorize a dispatch after reload.");
Check((await store.TransactAsync(tx => tx.AnswerQuestion(waiting.Id, waitingQuestion.Job!.Version,
    scope, admin, answer))).Status == SchedulingStatus.Denied,
    "Even the active task owner cannot resume work for a disabled requester.");
Check((await scheduler.EnqueueWorkspaceAsync(Work(), inputs)).Status == SchedulingStatus.Denied,
    "New work cannot be admitted for a disabled member.");
Check(await Change(admin, engineer, 3, MembershipChange.Invite) == SchedulingStatus.Applied &&
    await Change(engineer, engineer, 4, MembershipChange.Accept) == SchedulingStatus.Applied,
    "An explicitly re-invited engineer receives a fresh membership revision.");
Check((await scheduler.DispatchGovernedAsync(lease.Job!, Guid.NewGuid(), inputs)).Status == SchedulingStatus.Denied,
    "Reinstatement never restores the old work's authority.");
Check(await Change(admin, engineer, 5, MembershipChange.ChangeRole, adminRole) == SchedulingStatus.Applied,
    "A workspace admin can explicitly grant a new role to an active member.");
var history = await store.TransactAsync(tx => tx.ReadMembershipHistory(workspace, admin));
Check(history is { } events && events.Where(e => e.Membership.Principal == engineer)
    .Select(e => e.Membership.Revision).SequenceEqual([1L, 2L, 3L, 4L, 5L, 6L]) &&
    events.Any(e => e.Membership is { Revision: 6, Role: adminRole } && e.Actor == admin) &&
    events.Single(e => e.Actor is null).Membership.Principal == admin,
    "The audit records membership revisions, role grant and original operator bootstrap.");
Check((await scheduler.EnqueueWorkspaceAsync(Work(), inputs with
{
    Authority = new(new(Guid.NewGuid().ToString("D"), scope.Task, scope.Revision), engineer, engineer, [])
})).Status == SchedulingStatus.Denied, "Team admission requires a provisioned workspace.");

var legacyMigrations = MigrationCatalog.LoadEmbedded().Migrations;
var portableMigrations = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1).Migrations;
Check(legacyMigrations[4] is { Id: 5, Name: "workspace_membership" } &&
    portableMigrations[4] is { Id: 1005, Name: "workspace_membership" },
    "Both lineages preserve the membership migration in its original position.");
Check(legacyMigrations[5] is { Id: 6, Name: "work_sources" } &&
    portableMigrations[5] is { Id: 1006, Name: "work_sources" },
    "Both lineages preserve the work-source migration in its original position.");
Check(legacyMigrations[6] is { Id: 7, Name: "member_credits" } &&
    portableMigrations[6] is { Id: 1007, Name: "member_credits" },
    "Both lineages preserve the member-credit migration in its original position.");
Check(legacyMigrations.Skip(7).Select(m => (m.Id, m.Name)).SequenceEqual([
        (8, "draft_publication"), (9, "draft_publication_events"), (10, "reporting_events"),
        (11, "operational_events"), (12, "operational_incidents"), (13, "security_decisions"), (14, "stage_reference_index"), (15, "security_decision_retention"), (16, "guardrail_exception_events"),
        (17, "governance_archive"), (18, "governance_attribution"), (19, "draft_publication_continuations"), (20, "personal_workspace"), (21, "membership_directory_index"), (22, "installation_stop_policy"), (23, "bootstrap_owner_fence"), (24, "engineering_generation"), (25, "global_funding_ceilings"), (26, "funding_wake_progress"), (27, "workspace_name_events"), (28, "personal_governance_seek"), (29, "workspace_provider_policy"), (30, "team_workspace_creation"), (31, "workspace_provider_read_delegations"), (32, "telemetry_profiles"), (33, "workspace_delegated_policies"), (34, "funding_allocations"), (35, "authority_allowed_evidence"), (36, "project_execution"), (37, "project_profiles"), (38, "engineering_run_intents"), (39, "engineering_source_baselines"), (40, "remote_build_verification"), (41, "subscription_input_limits"), (42, "subscription_sender_authority"), (43, "subscription_sender_engineering_scope"), (44, "subscription_sender_checkpoint_scalars"), (45, "metered_sender_authority"), (46, "subscription_sender_author_recovery"), (47, "subscription_sender_recovery_continuity"), (48, "subscription_sender_execution_budget"), (49, "stored_subscription_input_limits"), (50, "subscription_sender_checkpoint_flag"), (51, "engineering_task_execution"), (52, "build_execution_lifecycle"), (53, "typed_subscription_sender_authority"), (54, "legacy_build_author_adoption"), (55, "admitted_review_renewal"), (56, "sender_authority_refusal_reasons"), (57, "sender_execution_window_bound"), (58, "build_input_limit_reason"), (59, "build_revision_rounds"), (60, "build_verification_failures"), (61, "build_candidate_checks")]) &&
    portableMigrations.Skip(7).Select(m => (m.Id, m.Name)).SequenceEqual([
        (1008, "draft_publication"), (1009, "draft_publication_events"), (1010, "reporting_events"),
        (1011, "operational_events"), (1012, "operational_incidents"), (1013, "security_decisions"), (1014, "stage_reference_index"), (1015, "security_decision_retention"), (1016, "guardrail_exception_events"),
        (1017, "governance_archive"), (1018, "governance_attribution"), (1019, "draft_publication_continuations"), (1020, "personal_workspace"), (1021, "membership_directory_index"), (1022, "installation_stop_policy"), (1023, "bootstrap_owner_fence"), (1024, "engineering_generation"), (1025, "global_funding_ceilings"), (1026, "funding_wake_progress"), (1027, "workspace_name_events"), (1028, "personal_governance_seek"), (1029, "workspace_provider_policy"), (1030, "team_workspace_creation"), (1031, "workspace_provider_read_delegations"), (1032, "telemetry_profiles"), (1033, "workspace_delegated_policies"), (1034, "funding_allocations"), (1035, "authority_allowed_evidence"), (1036, "project_execution"), (1037, "project_profiles"), (1038, "engineering_run_intents"), (1039, "engineering_source_baselines"), (1040, "remote_build_verification"), (1041, "subscription_input_limits"), (1042, "subscription_sender_authority"), (1043, "subscription_sender_engineering_scope"), (1044, "subscription_sender_checkpoint_scalars"), (1045, "metered_sender_authority"), (1046, "subscription_sender_author_recovery"), (1047, "subscription_sender_recovery_continuity"), (1048, "subscription_sender_execution_budget"), (1049, "stored_subscription_input_limits"), (1050, "subscription_sender_checkpoint_flag"), (1051, "engineering_task_execution"), (1052, "build_execution_lifecycle"), (1053, "typed_subscription_sender_authority"), (1054, "legacy_build_author_adoption"), (1055, "admitted_review_renewal"), (1056, "sender_authority_refusal_reasons"), (1057, "sender_execution_window_bound"), (1058, "build_input_limit_reason"), (1059, "build_revision_rounds"), (1060, "build_verification_failures"), (1061, "build_candidate_checks")]),
    "Only the exact approved draft, claim, reporting and operational migrations follow member credits.");
Check(legacyMigrations.Single(migration => migration.Id == 45).Checksum == "09b275535734dcf7e2af5ee14e7174a91b8123b295466148c73a054bcffa1221" &&
    legacyMigrations.Single(migration => migration.Id == 45).Checksum == portableMigrations.Single(migration => migration.Id == 1045).Checksum,
    "Both metered sender migrations preserve the exact authority boundary bytes.");
Console.WriteLine("PASS T01MembershipChecks scenario");
return 0;

ScheduledWork Work() => new(Guid.NewGuid(), "fixture", scope.Task, null, "synthetic", scope.Revision,
    ExecutionFunding.Subscription, [], now);

Task<SchedulingStatus> Change(Guid actor, Guid principal, long revision, MembershipChange change, WorkspaceRole? role = null) =>
    store.TransactAsync(tx => tx.ChangeMembership(workspace, actor, principal, revision, change, role));

static void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
}

sealed class FixtureStore(DateTimeOffset now, SchedulingSnapshot? initial = null) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = initial ?? SchedulingSnapshot.Empty;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transaction = new SchedulingTransaction(snapshot, now);
        var result = transition(transaction);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(snapshot);
}
