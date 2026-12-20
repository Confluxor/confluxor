using System.Data;
using System.Security.Cryptography;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceResponseDelivery
{
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> beginWrite, CancellationToken token) =>
        DeliverCheckedResponseAsync(actor,projection,payload,currentIdentity,(_,ct)=>beginWrite(ct),token);

    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<Func<bool>,CancellationToken,Task> beginWrite, CancellationToken token)
    {
        const int megabyte = 1024 * 1024;
        var maximumBytes = projection switch
        {
            WorkspaceProjection.History => int.MaxValue,
            WorkspaceProjection.OutcomeReport => 16 * megabyte,
            WorkspaceProjection.RegisteredRun {View.HistoryVersion:not null} => WorkspaceRunHistoryPage.MaximumWireBytes,
            // JSON escaping can expand one source byte to six bytes; include the bounded metadata and JSON framing.
            WorkspaceProjection.EngineeringLocalReview => 13 * megabyte,
            WorkspaceProjection.EngineeringRead {Binding.Kind: EngineeringPresentationKind.Review} => 6 * (ReviewedBuild.MaximumDiffBytes + 2 * megabyte),
            WorkspaceProjection.EngineeringRead {Binding.Kind: EngineeringPresentationKind.Candidate} => 7 * megabyte,
            _ => megabyte
        };
        if (actor == Guid.Empty || payload.IsEmpty || payload.Length > maximumBytes) throw new ArgumentException("Invalid workspace response.");
        var request = DisclosureRequest(projection);
        if (request == Guid.Empty) throw new ArgumentException("Invalid workspace response request.");
        var digest = Convert.ToHexStringLower(SHA256.HashData(payload.Span));
        var scope = projection switch
        {
            WorkspaceProjection.SchedulerResource.Clarification q => FormattableString.Invariant(
                $"question:read/{q.Job:N}/{q.RequireMembership}/{q.Scope.Workspace.Length}:{q.Scope.Workspace}/{q.Scope.Task.Length}:{q.Scope.Task}/{q.Scope.Revision.Length}:{q.Scope.Revision}"),
            WorkspaceProjection.SchedulerResource.BacklogPage p => FormattableString.Invariant($"workspace:read/backlog/{p.Workspace:N}/{p.After:N}/{p.Limit}"),
            WorkspaceProjection.SchedulerResource.BacklogTask b => $"workspace:read/backlog/{b.Workspace:N}/{b.Task:N}",
            WorkspaceProjection.SchedulerResource.Runs r => FormattableString.Invariant($"workflow:run/list/{r.Workspace:N}/{r.Task:N}/{r.After:N}/{r.Limit}/{r.Version}"),
            WorkspaceProjection.SchedulerResource.Questions q => FormattableString.Invariant($"question:read/list/{q.Workspace:N}/{q.After:N}/{q.Limit}/{q.Version}"),
            WorkspaceProjection.SchedulerResource.Sources s => FormattableString.Invariant(
                $"workspace:admin/work-sources/{s.Workspace:N}/{s.AfterConnection:N}/{s.AfterContainer?.Length}:{s.AfterContainer}/{s.Limit}/{s.Version}"),
            WorkspaceProjection.SchedulerResource.Mappings m => FormattableString.Invariant(
                $"workspace:admin/work-source-mappings/{m.Key.Workspace:N}/{m.Key.Connection:N}/{m.Key.Container.Length}:{m.Key.Container}/{m.AfterAccount?.Length}:{m.AfterAccount}/{m.Limit}/{m.Version}"),
            WorkspaceProjection.SchedulerResource.Source s => FormattableString.Invariant(
                $"workspace:admin/work-source/{s.Key.Workspace:N}/{s.Key.Connection:N}/{s.Key.Container.Length}:{s.Key.Container}/{s.Kind}"),
            WorkspaceProjection.RegisteredRun r => FormattableString.Invariant($"workflow:run/{r.View.Workspace:N}/{r.View.TaskId:N}/{r.View.Run:N}/{r.View.RegisteredRevision}/{r.View.Version}/{r.View.HistoryVersion}/{r.View.Page?.AfterVersion}/{r.View.Page?.Limit}"),
            WorkspaceProjection.EngineeringRead e => FormattableString.Invariant($"engineering/{e.Binding.Kind}/{e.Binding.Workspace:N}/{e.Binding.TaskId:N}/{e.Binding.Run:N}/{e.Binding.Revision}/{e.Binding.Policy}/{e.Binding.ObservationVersion}/{e.Binding.CandidateReference}") +
                (e.Binding.BuildVersion is { } buildVersion ? FormattableString.Invariant($"/build/{buildVersion}") : ""),
            WorkspaceProjection.EngineeringOutput e => FormattableString.Invariant($"workflow:run/output/{e.Workspace:N}/{e.TaskId:N}/{e.Run:N}/{e.Dispatch:N}/{e.Mode}/{e.Continuation}"),
            WorkspaceProjection.PublishedReceipt published => $"draft:disclose/{published.Workspace:N}/{published.Task:N}/{published.Run:N}/{published.Digest}",
            WorkspaceProjection.Directory d => FormattableString.Invariant($"workspace:read/directory/{d.After:N}/{d.MaximumRows}"),
            WorkspaceProjection.ReconciliationPage r => FormattableString.Invariant($"workspace:admin/reconciliation/{r.Workspace:N}/{r.After:N}/{r.Limit}"),
            WorkspaceProjection.ReconciliationReceipt r => FormattableString.Invariant($"workspace:admin/reconciliation/{r.Workspace:N}/{r.Job:N}/{r.Dispatch:N}/{r.Version}"),
            WorkspaceProjection.TerminalRecovery recovery => FormattableString.Invariant(
                $"installation:recovery/{recovery.Deployment:N}/{recovery.GrantActivation}/{recovery.Receipt.Key.Workspace:N}/{recovery.Receipt.Key.Job:N}/{recovery.Receipt.Key.Receipt:N}/{recovery.Receipt.Key.ExpectedVersion}"),
            WorkspaceProjection.OutcomeReport r => FormattableString.Invariant($"report:read/{r.Workspace:N}/{r.Scope}/{r.Subject:N}/{r.Week:yyyy-MM-dd}/{r.SchedulerVersion}"),
            WorkspaceProjection.OutcomeMutationReceipt r => FormattableString.Invariant(
                $"report:mutation-receipt/{r.Entry.Workspace:N}/{r.Task:N}/{r.Entry.EventId:N}/{r.Kind}/{r.Entry.LogicalId:N}/{r.Entry.Revision}/{r.SchedulerVersion}/{r.PolicyDigest}"),
            WorkspaceProjection.FundingAllocation a => FormattableString.Invariant(
                $"installation:funding-allocations/{a.Deployment:N}/{a.Pool:N}/{a.Version}/{a.Operation:N}/{string.Join(',', a.Workspaces.Order())}"),
            WorkspaceProjection.Finance finance => FinanceDisclosureScope(finance),
            WorkspaceProjection.History h => $"workspace:admin/membership-history/{h.Workspace:N}",
            WorkspaceProjection.Membership m => $"workspace:read/membership/{m.View.Workspace:N}",
            WorkspaceProjection.Members m => FormattableString.Invariant($"workspace:admin/members/{m.Workspace:N}/{m.After:N}/{m.Limit}"),
            WorkspaceProjection.ProviderPolicy p => FormattableString.Invariant($"workspace:admin/providers/{p.Workspace:N}/{p.Revision}/{p.Operation:N}"),
            WorkspaceProjection.ProviderDelegationAdmin d => FormattableString.Invariant($"workspace:admin/provider-delegation/{d.Workspace:N}/{d.Principal:N}/{d.Grant?.Revision}/{d.Grant?.Operation:N}/{d.Receipt}"),
            WorkspaceProjection.DelegatedProviderRead d => FormattableString.Invariant($"workspace:provider-read/{d.Grant.Workspace:N}/{d.Grant.Revision}/{d.PolicyRevision}"),
            WorkspaceProjection.GovernanceDelegation d => FormattableString.Invariant(
                $"workspace:governance-delegation/{d.Workspace:N}/{d.Principal:N}/{d.Binding.Rule:N}/{d.Binding.PolicyVersion}/{d.Binding.PolicyDigest}/{d.Grant?.Authority.Revision}"),
            WorkspaceProjection.DelegatedGovernanceRead d => FormattableString.Invariant(
                $"workspace:governance-read/{d.Evidence.Grant.Authority.Workspace:N}/{d.Evidence.Grant.Binding.Rule:N}/{d.Evidence.Grant.Binding.PolicyVersion}/{d.Evidence.Grant.Binding.PolicyDigest}/{d.Evidence.Grant.Authority.Revision}"),
            WorkspaceProjection.TeamCreation t => $"installation:workspaces/create/{t.Deployment:N}/{t.Receipt.Operation:N}/{t.Receipt.Workspace:N}",
            WorkspaceProjection.NameChange n => $"workspace:admin/name/{n.Receipt.Workspace:N}/{n.Receipt.Operation:N}",
            WorkspaceProjection.Settings s => $"workspace:read/settings/{s.View.Workspace:N}",
            WorkspaceProjection.EngineeringProjectPage page => FormattableString.Invariant(
                $"workspace:read/projects/{page.Workspace:N}/{page.After:N}/{page.Limit}"),
            WorkspaceProjection.EngineeringProjectCreated receipt => $"workspace:projects/create/{receipt.Project.Workspace:N}/{receipt.Project.Id:N}",
            WorkspaceProjection.EngineeringProjectMemberPage members => FormattableString.Invariant(
                $"workspace:admin/project-members/{members.Workspace:N}/{members.Project:N}/{members.After:N}/{members.Limit}"),
            WorkspaceProjection.EngineeringProjectMemberChanged change =>
                $"workspace:admin/project-member/{change.Workspace:N}/{change.Project:N}/{change.Operation:N}",
            WorkspaceProjection.EngineeringCodeProfilePage profiles => FormattableString.Invariant(
                $"workspace:read/code-profiles/{profiles.Workspace:N}/{profiles.Project:N}/{profiles.After:N}/{profiles.Limit}"),
            WorkspaceProjection.EngineeringCodeProfileSaved saved =>
                $"workspace:code-profile/{saved.Workspace:N}/{saved.Project:N}/{saved.Profile.Id:N}",
            WorkspaceProjection.EngineeringIntentCreated created =>
                $"workflow:run/intent/{created.Intent.Workspace:N}/{created.Intent.Run:N}",
            WorkspaceProjection.EngineeringSourceSealed source =>
                $"workflow:run/source/{source.Baseline.Workspace:N}/{source.Baseline.Run:N}",
            WorkspaceProjection.EngineeringLocalReview review =>
                $"workflow:run/local-review/{review.Baseline.Workspace:N}/{review.Baseline.Run:N}/{review.CandidateDigest}",
            WorkspaceProjection.BootstrapStatus => "installation:bootstrap/status",
            WorkspaceProjection.BootstrapClaim c => $"installation:bootstrap/claim/{c.Claim.Operation:N}",
            _ => throw new ArgumentException("Unknown workspace response.")
        };
        var workspace = projection switch
        {
            WorkspaceProjection.SchedulerResource.Clarification q when q.RequireMembership && Guid.TryParse(q.Scope.Workspace, out var id) => id,
            WorkspaceProjection.SchedulerResource.BacklogPage p => p.Workspace,
            WorkspaceProjection.SchedulerResource.BacklogTask b => b.Workspace,
            WorkspaceProjection.SchedulerResource.Runs r => r.Workspace,
            WorkspaceProjection.SchedulerResource.Questions q => q.Workspace,
            WorkspaceProjection.SchedulerResource.Sources s => s.Workspace,
            WorkspaceProjection.SchedulerResource.Mappings m => m.Key.Workspace,
            WorkspaceProjection.SchedulerResource.Source s => s.Key.Workspace,
            WorkspaceProjection.RegisteredRun r => r.View.Workspace,
            WorkspaceProjection.EngineeringRead e => e.Binding.Workspace,
            WorkspaceProjection.EngineeringOutput e => e.Workspace,
            WorkspaceProjection.PublishedReceipt r => r.Workspace,
            WorkspaceProjection.ReconciliationPage r => r.Workspace,
            WorkspaceProjection.Finance finance => finance.Workspace,
            WorkspaceProjection.ReconciliationReceipt r => r.Workspace,
            WorkspaceProjection.TerminalRecovery recovery => recovery.Receipt.Key.Workspace,
            WorkspaceProjection.History h => h.Workspace,
            WorkspaceProjection.Membership m => m.View.Workspace,
            WorkspaceProjection.Members m => m.Workspace,
            WorkspaceProjection.NameChange n => n.Receipt.Workspace,
            WorkspaceProjection.TeamCreation t => t.Receipt.Workspace,
            WorkspaceProjection.OutcomeReport r => r.Workspace,
            WorkspaceProjection.OutcomeMutationReceipt r => r.Entry.Workspace,
            WorkspaceProjection.ProviderPolicy p => p.Workspace,
            WorkspaceProjection.ProviderDelegationAdmin d => d.Workspace,
            WorkspaceProjection.DelegatedProviderRead d => d.Grant.Workspace,
            WorkspaceProjection.GovernanceDelegation d => d.Workspace,
            WorkspaceProjection.DelegatedGovernanceRead d => d.Evidence.Grant.Authority.Workspace,
            WorkspaceProjection.Settings s => s.View.Workspace,
            WorkspaceProjection.EngineeringProjectPage page => page.Workspace,
            WorkspaceProjection.EngineeringProjectCreated receipt => receipt.Project.Workspace,
            WorkspaceProjection.EngineeringProjectMemberPage members => members.Workspace,
            WorkspaceProjection.EngineeringProjectMemberChanged change => change.Workspace,
            WorkspaceProjection.EngineeringCodeProfilePage profiles => profiles.Workspace,
            WorkspaceProjection.EngineeringCodeProfileSaved saved => saved.Workspace,
            WorkspaceProjection.EngineeringIntentCreated created => created.Intent.Workspace,
            WorkspaceProjection.EngineeringSourceSealed source => source.Baseline.Workspace,
            WorkspaceProjection.EngineeringLocalReview review => review.Baseline.Workspace,
            WorkspaceProjection.BootstrapClaim c => c.Claim.Workspace,
            _ => (Guid?)null
        };
        var rule = projection switch
        {
            WorkspaceProjection.PublishedReceipt or WorkspaceProjection.EngineeringOutput or WorkspaceProjection.EngineeringRead or WorkspaceProjection.RegisteredRun => GovernanceRule.EngineeringDisclosure,
            WorkspaceProjection.EngineeringLocalReview => GovernanceRule.DraftReview,
            WorkspaceProjection.EngineeringIntentCreated => GovernanceRule.EngineeringAdmission,
            WorkspaceProjection.EngineeringSourceSealed => GovernanceRule.SourceAuthority,
            WorkspaceProjection.FundingAllocation => GovernanceRule.FundingAllocationAuthority,
            WorkspaceProjection.Finance or WorkspaceProjection.ReconciliationPage or WorkspaceProjection.ReconciliationReceipt or WorkspaceProjection.TerminalRecovery
                => GovernanceRule.FinancialAuthority,
            WorkspaceProjection.ProviderPolicy or WorkspaceProjection.ProviderDelegationAdmin or WorkspaceProjection.DelegatedProviderRead
                => GovernanceRule.RouteScope,
            WorkspaceProjection.SchedulerResource.Runs => GovernanceRule.EngineeringDisclosure,
            WorkspaceProjection.SchedulerResource.Questions or WorkspaceProjection.SchedulerResource.Clarification
                => GovernanceRule.ClarificationAuthority,
            WorkspaceProjection.SchedulerResource => GovernanceRule.SourceAuthority,
            WorkspaceProjection.TeamCreation or WorkspaceProjection.EngineeringProjectCreated or
                WorkspaceProjection.EngineeringProjectPage or WorkspaceProjection.EngineeringProjectMemberPage or
                WorkspaceProjection.EngineeringProjectMemberChanged or WorkspaceProjection.EngineeringCodeProfilePage or
                WorkspaceProjection.EngineeringCodeProfileSaved => GovernanceRule.WorkspaceAuthorization,
            WorkspaceProjection.OutcomeReport or WorkspaceProjection.OutcomeMutationReceipt => GovernanceRule.OutcomeReporting,
            WorkspaceProjection.GovernanceDelegation or WorkspaceProjection.DelegatedGovernanceRead => GovernanceRule.OperationalMonitoring,
            _ => GovernanceRule.MembershipAuthority
        };
        var attribution = new GovernanceAttribution(rule, GovernanceOutcome.Unconfirmed, request, actor, digest,
            HashPersonal(scope+"/v1")) { Recipient=actor };
        await RecordGovernanceDecisionAsync(attribution, SecurityDecision.AuthorityAllowed, token);
        try
        {
            var result = await UseAsync(async (connection, committing, ct) =>
            {
                var scopedNames = projection is WorkspaceProjection.Directory or WorkspaceProjection.Settings or WorkspaceProjection.NameChange
                    ? workspaceNames : null;
                using var naming = scopedNames?.Hold();
                if (scopedNames != null && naming == null) return SchedulingStatus.Deferred;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    ProjectionCheckpoint? checkpoint = projection switch
                    {
                        WorkspaceProjection.History h => await HistoryCheckpointAsync(new Session(connection,null), h.Workspace, ct),
                        WorkspaceProjection.ReconciliationPage r => await ReconciliationCheckpointAsync(connection,actor,r,currentIdentity,ct),
                        _ => null
                    };
                    var status = await AttemptAsync(checkpoint);
                    if (status != SchedulingStatus.Deferred) return status;
                }
                return SchedulingStatus.Deferred;

                async Task<SchedulingStatus> AttemptAsync(ProjectionCheckpoint? checkpoint)
                {
                    await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var db = AuthoritySession(connection, transaction);
                    await CheckSchedulingFormatAsync(db, true, ct);
                    var status = currentIdentity() ? await ValidateAsync(db, actor, projection, checkpoint, ct) : SchedulingStatus.Denied;
                    if (!currentIdentity()) status = SchedulingStatus.Denied;
                    if (status == SchedulingStatus.Deferred) return status;
                    var outcome = status switch { SchedulingStatus.Applied => GovernanceOutcome.Allowed,
                        SchedulingStatus.Conflict => GovernanceOutcome.Conflict, _ => GovernanceOutcome.Denied };
                    var classification = status == SchedulingStatus.Applied ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied;
                    var clockStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    var now = await DirectoryClockAsync(db, ct);
                    await AppendOperationalEventsAsync(db, [SecurityEvent(classification, null, null, null, null, null, now) with
                        { Governance = attribution with { Outcome = outcome, Workspace = status == SchedulingStatus.Applied ? workspace : null } }], ct);
                    if (status == SchedulingStatus.Applied)
                    {
                        // The database clock owns source and prerequisite expiry. Starting the monotonic
                        // timer before the query conservatively includes clock and journal latency.
                        bool Current() => currentIdentity() && projection.WithinValidity(now,System.Diagnostics.Stopwatch.GetElapsedTime(clockStart));
                        if (!Current()) throw new WorkspaceDeliveryWithdrawn();
                        ct.ThrowIfCancellationRequested();
                        await beginWrite(Current,ct);
                        // A client can close after receiving the complete body. Keep the allowed
                        // and completed handoff events atomic under a separate, bounded database budget.
                        using var completion = new CancellationTokenSource(source.OperationTimeout);
                        var completedAt = await DirectoryClockAsync(db, completion.Token);
                        await AppendOperationalEventsAsync(db,
                            [SecurityEvent(SecurityDecision.AuthorityAllowed, null, null, null, null, null, completedAt) with
                            { Governance = attribution with { Outcome = GovernanceOutcome.Resolved, Workspace = workspace } }],
                            completion.Token);
                        committing();
                        await transaction.CommitAsync(completion.Token);
                        return status;
                    }
                    committing();
                    await transaction.CommitAsync(ct);
                    return status;
                }
            }, token);
            if (result == SchedulingStatus.Deferred)
                await RecordGovernanceDecisionAsync(attribution with { Outcome = GovernanceOutcome.Unavailable },
                    SecurityDecision.AuthorizationDenied, token);
            return result;
        }
        catch (WorkspaceDeliveryWithdrawn)
        {
            await RecordGovernanceDecisionAsync(attribution with { Outcome = GovernanceOutcome.Denied },
                SecurityDecision.AuthorizationDenied, token);
            return SchedulingStatus.Denied;
        }
    }

    private static Guid DisclosureRequest(WorkspaceProjection projection) => projection switch
    {
        WorkspaceProjection.EngineeringIntentCreated created => created.Intent.Operation,
        WorkspaceProjection.EngineeringSourceSealed source => source.Intent.Operation,
        WorkspaceProjection.OutcomeMutationReceipt mutation => mutation.Entry.EventId,
        WorkspaceProjection.Finance.CreditReceipt credit => credit.Entry.Command.Operation,
        WorkspaceProjection.FundingAllocation a when a.Operation is { } operation => operation,
        WorkspaceProjection.ReconciliationPage page => page.Request,
        WorkspaceProjection.ReconciliationReceipt receipt => receipt.Request,
        WorkspaceProjection.GovernanceDelegation { Receipt: true, Grant: { } grant } => grant.Authority.Operation,
        _ => Guid.NewGuid()
    };

    private abstract record ProjectionCheckpoint(long SchedulerVersion);
    private sealed record HistoryCheckpoint(long SchedulerVersion, long EventCount) : ProjectionCheckpoint(SchedulerVersion);
    private sealed record CaseCheckpoint(long SchedulerVersion, bool MatchesPage) : ProjectionCheckpoint(SchedulerVersion);

    // The runtime can only append membership events. Check their cardinality and scheduler
    // revision in one MVCC snapshot outside the global write lock, regardless of history size.
    private static async Task<HistoryCheckpoint> HistoryCheckpointAsync(Session db, Guid workspace, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT version, (SELECT count(*) FROM orchestration.workspace_membership_events WHERE workspace_id=$1)
            FROM orchestration.scheduler_state WHERE singleton AND format_version=1
            """, Uuid(workspace));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Missing scheduling revision.");
        return new(reader.GetInt64(0), reader.GetInt64(1));
    }

    private async Task<SchedulingStatus> ValidateAsync(Session db, Guid actor, WorkspaceProjection scope,
        ProjectionCheckpoint? checkpoint, CancellationToken ct)
    {
        switch (scope)
        {
            case WorkspaceProjection.OutcomeMutationReceipt receipt:
                return await ValidateOutcomeMutationReceiptAsync(db, actor, receipt, ct);
            case WorkspaceProjection.OutcomeReport report:
                if (await CurrentMembershipAsync(db, report.Workspace, actor, ct) is not { Status: MembershipStatus.Active })
                    return SchedulingStatus.Denied;
                return await SchedulingRevisionAsync(db, ct) == report.SchedulerVersion ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.SchedulerResource resource:
                return await ValidateSchedulerResourceAsync(db, actor, resource, ct);
            case WorkspaceProjection.RegisteredRun registered:
                return await ValidateWorkspaceRunAsync(db,actor,registered.View,ct);
            case WorkspaceProjection.PublishedReceipt published:
                if (published.Reviewer != actor) return SchedulingStatus.Denied;
                var observed = await ReadPublishedReceiptAsync(db, published.Workspace, published.Task, actor,
                    published.Run, published.Digest, ct);
                return observed == null ? SchedulingStatus.Denied :
                    observed == published ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringRead presentation:
                return await ValidateEngineeringPresentationAsync(db,actor,presentation,ct);
            case WorkspaceProjection.EngineeringOutput e:
                var authority = await ReadBacklogAuthorityAsync(db,e.Workspace,e.TaskId,actor,ct);
                var grant = authority == null ? null : (await ReadEngineeringRunAsync(db,e.Run,ct)).AuthorizedOutput(authority);
                return grant is { } accepted && accepted.Dispatch==e.Dispatch && accepted.Mode==e.Mode
                    ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            case WorkspaceProjection.Directory d when d.MaximumRows is > 0 and <= 101:
                var rows = await ReadDirectoryPageAsync(db, actor, d.After, d.MaximumRows, ct);
                if (!rows.SequenceEqual(d.Page.Entries.Select(e => e.Membership))) return SchedulingStatus.Conflict;
                var label = await ReadVisiblePersonalAsync(db, actor, rows.Select(r => r.Workspace).ToArray(), ct);
                if (d.Page.PersonalDefault != (label?.Owner == actor ? label.Value.Workspace : (Guid?)null)) return SchedulingStatus.Conflict;
                return d.Page.Entries.SequenceEqual(await IncludeNamesAsync(db,rows,label,ct))
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.FundingAllocation allocation:
                if (allocation.Workspaces.Length is < 1 or > 64 ||
                    !(await FundingAdministratorsAsync(db, actor, allocation.Workspaces, ct)).SetEquals(allocation.Workspaces))
                    return SchedulingStatus.Denied;
                if (allocation.Operation is { } allocationOperation)
                {
                    var actual = await AllocationReceiptAsync(db, "operation_id=$1", allocationOperation, ct);
                    return actual is { } confirmed && confirmed.Pool == allocation.Pool && confirmed.Deployment == allocation.Deployment &&
                        confirmed.Actor == actor && confirmed.Version == allocation.Version &&
                        confirmed.Effects.Select(effect => effect.Workspace).ToHashSet().SetEquals(allocation.Workspaces)
                        ? SchedulingStatus.Applied : SchedulingStatus.Denied;
                }
                var latest = await LatestAllocationAsync(db, allocation.Pool, ct);
                return (latest?.Version ?? 0) == allocation.Version && (latest == null || latest.Deployment == allocation.Deployment)
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Finance finance:
                return await ValidateFinanceDisclosureAsync(db, actor, finance, ct);
            case WorkspaceProjection.ReconciliationPage r when checkpoint is CaseCheckpoint cases:
                if (!await IsReconciliationAdminAsync(db,r.Workspace,actor,ct)) return SchedulingStatus.Denied;
                if (await SchedulingRevisionAsync(db,ct) != checkpoint.SchedulerVersion) return SchedulingStatus.Deferred;
                return cases.MatchesPage ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.ReconciliationReceipt r:
                if (!await IsReconciliationAdminAsync(db,r.Workspace,actor,ct)) return SchedulingStatus.Denied;
                return await MatchesReconciliationReceiptAsync(db,r,ct) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.TerminalRecovery recovery:
                return await ReadRecoveryReceiptAsync(db, actor, recovery.Receipt.Key, ct) == recovery.Receipt
                    ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            case WorkspaceProjection.History h when checkpoint is HistoryCheckpoint history:
                if (await CurrentMembershipAsync(db, h.Workspace, actor, ct) is not
                    { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }) return SchedulingStatus.Denied;
                var version = (long)(await db.ScalarAsync("SELECT version FROM orchestration.scheduler_state WHERE singleton", ct)
                    ?? throw new InvalidOperationException("Missing scheduling revision."));
                if (version != checkpoint.SchedulerVersion) return SchedulingStatus.Deferred;
                return h.EventCount == history.EventCount ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Membership m:
                if (m.View.Principal != actor || await CurrentMembershipAsync(db, m.View.Workspace, actor, ct) is not
                    { Status: MembershipStatus.Active or MembershipStatus.Invited } membership) return SchedulingStatus.Denied;
                return membership == m.View ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Members m when m.Limit is > 0 and <= 100:
                var page = await CurrentMembersPageAsync(db, m.Workspace, actor, m.After, m.Limit, ct);
                if (page is null) return SchedulingStatus.Denied;
                return page.Value.SequenceEqual(m.Rows) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.ProviderPolicy p:
                if (!await IsProviderPolicyAdminAsync(db, p.Workspace, actor, ct)) return SchedulingStatus.Denied;
                if (p.Operation is { } operation)
                {
                    var receipt = await ReadProviderPolicyEventAsync(db, p.Workspace, operation, ct);
                    return receipt is { } found && found.Actor == actor && found.Policy.Revision == p.Revision
                        ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                }
                var policy = await ReadProviderPolicyAsync(db, p.Workspace, ct);
                return (policy?.Revision ?? 0) == p.Revision ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.ProviderDelegationAdmin delegation:
                if (!await IsDelegableWorkspaceAsync(db, delegation.Workspace, ct) || !await IsProviderPolicyAdminAsync(db, delegation.Workspace, actor, ct) ||
                    await CurrentMembershipAsync(db, delegation.Workspace, delegation.Principal, ct) is not { Status: MembershipStatus.Active })
                    return SchedulingStatus.Denied;
                var recorded = await LookupProviderDelegationAsync(db, delegation.Workspace, delegation.Principal,
                    delegation.Receipt ? delegation.Grant?.Operation : null, ct);
                return recorded?.Grant == delegation.Grant ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.DelegatedProviderRead delegated:
                var delegatedGrant = delegated.Grant;
                if (delegatedGrant.Principal != actor || !delegatedGrant.Active || !await IsDelegableWorkspaceAsync(db, delegatedGrant.Workspace, ct) ||
                    (await LookupProviderDelegationAsync(db, delegatedGrant.Workspace, actor, null, ct))?.Grant != delegatedGrant ||
                    !await MatchesDelegationMembersAsync(db, delegatedGrant, ct))
                    return SchedulingStatus.Denied;
                var delegatedPolicy = await ReadProviderPolicyAsync(db, delegatedGrant.Workspace, ct);
                return (delegatedPolicy?.Revision ?? 0) == delegated.PolicyRevision ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.GovernanceDelegation governance:
                return await ValidateGovernanceDelegationAsync(db, actor, governance, ct);
            case WorkspaceProjection.DelegatedGovernanceRead governance:
                return await ValidateDelegatedGovernanceReadAsync(db, actor, governance.Evidence, ct);
            case WorkspaceProjection.EngineeringProjectPage projectPage:
                var projects = await ReadEngineeringProjectPageAsync(db, projectPage.Workspace, actor, projectPage.After,
                    projectPage.Limit, ct);
                if (!projects.HasValue) return SchedulingStatus.Denied;
                return projects.Value.SequenceEqual(projectPage.Projects) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringProjectCreated project:
                if (project.Project.Owner != actor ||
                    (project.Project.Visibility == EngineeringProjectVisibility.Shared &&
                    await CurrentMembershipAsync(db, project.Project.Workspace, actor, ct) is not
                        { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }))
                    return SchedulingStatus.Denied;
                var createdProject = await ReadEngineeringProjectAsync(db, project.Project.Workspace, actor, project.Project.Id, ct);
                return createdProject == project.Project ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            case WorkspaceProjection.EngineeringProjectMemberPage memberPage:
                var members = await ReadEngineeringProjectMembersAsync(db, memberPage.Workspace, memberPage.Project, actor,
                    memberPage.After, memberPage.Limit, ct);
                if (!members.HasValue) return SchedulingStatus.Denied;
                return members.Value.SequenceEqual(memberPage.Entries) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringProjectMemberChanged memberChange:
                if (!await CanAdministerEngineeringProjectMembersAsync(db, memberChange.Workspace, memberChange.Project, actor, ct))
                    return SchedulingStatus.Denied;
                var memberOperation = await ReadProjectMemberOperationAsync(db, memberChange.Workspace, memberChange.Project,
                    actor, memberChange.Operation, ct);
                var member = await ReadCurrentEngineeringProjectMemberAsync(db, memberChange.Workspace, memberChange.Project,
                    memberChange.Member.Principal, ct);
                return member == memberChange.Member && memberOperation?.Member == memberChange.Member
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringCodeProfilePage profilePage:
                var profiles = await ReadEngineeringCodeProfilePageAsync(db, profilePage.Workspace, profilePage.Project,
                    actor, profilePage.After, profilePage.Limit, ct);
                if (!profiles.HasValue) return SchedulingStatus.Denied;
                return profiles.Value.SequenceEqual(profilePage.Profiles) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringCodeProfileSaved savedProfile:
                if (!await CanSaveEngineeringCodeProfileAsync(db, savedProfile.Workspace, savedProfile.Project, actor, ct))
                    return SchedulingStatus.Denied;
                var latestProfile = await ReadLatestCodeProfileAsync(db, savedProfile.Workspace, savedProfile.Project,
                    savedProfile.Profile.Id, ct);
                return latestProfile == savedProfile.Profile ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringIntentCreated createdIntent:
                return await ValidateEngineeringIntentProjectionAsync(db, actor, createdIntent.Intent, ct);
            case WorkspaceProjection.EngineeringSourceSealed sealedSource:
                var sourceDecision = await ValidateEngineeringIntentProjectionAsync(db, actor, sealedSource.Intent, ct);
                if (sourceDecision != SchedulingStatus.Applied) return sourceDecision;
                var sourceBaseline = await ReadEngineeringSourceBaselineAsync(db, sealedSource.Intent.Workspace, sealedSource.Intent.Run, ct);
                return sourceBaseline == sealedSource.Baseline ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.EngineeringLocalReview localReview:
                var reviewDecision = await ValidateEngineeringIntentProjectionAsync(db, actor, localReview.Intent, ct);
                var imported = localReview.ImportedReview;
                return reviewDecision == SchedulingStatus.Applied && localReview.CandidateDigest is { Length: 64 } localDigest &&
                    localDigest.All(char.IsAsciiHexDigitUpper) &&
                    (localReview.Intent.Imported ? imported?.Candidate.DiffDigest == localDigest : imported is null) &&
                    await HasCompletedLocalBuildAsync(db, localReview.Intent, localReview.Baseline, ct, importedReview: imported)
                        ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            case WorkspaceProjection.TeamCreation team:
                var teamMember = await CurrentMembershipAsync(db, team.Receipt.Workspace, actor, ct);
                if (teamMember is not { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator })
                    return SchedulingStatus.Denied;
                var created = await FindCreationAsync(db, team.Deployment, actor, team.Receipt.Operation, ct);
                return created?.Workspace == team.Receipt.Workspace && team.Receipt.Revision == 1
                    ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            case WorkspaceProjection.NameChange n:
                if (workspaceNames == null || !workspaceNames.Current() || workspaceNames.Digest != n.Policy ||
                    await CurrentMembershipAsync(db,n.Receipt.Workspace,actor,ct) is not {Role:WorkspaceRole.Administrator,Status:MembershipStatus.Active})
                    return SchedulingStatus.Denied;
                return await db.ScalarAsync("""
                    SELECT EXISTS(SELECT FROM orchestration.workspace_name_events
                        WHERE workspace_id=$1 AND operation_id=$2 AND actor_id=$3 AND revision=$4 AND deployment_id=$5 AND policy_digest=$6)
                    """,ct,Uuid(n.Receipt.Workspace),Uuid(n.Receipt.Operation),Uuid(actor),Big(n.Receipt.Revision),Uuid(workspaceNames.Deployment),Text(n.Policy)) is true
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.Settings s:
                if (await CurrentMembershipAsync(db, s.View.Workspace, actor, ct) is not { Status: MembershipStatus.Active })
                    return SchedulingStatus.Denied;
                var personal = await ReadVisiblePersonalAsync(db, actor, [s.View.Workspace], ct);
                var expected = (await ReadNameViewsAsync(db,[s.View.Workspace],personal,ct))[s.View.Workspace];
                return expected == s.View ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.BootstrapStatus s:
                if (!await OwnerFenceCurrentAsync(db,actor,s.AuthorityReceipt,ct)) return SchedulingStatus.Denied;
                var facts = await ReadPersonalFactsAsync(db, actor, ct);
                return PersonalWorkspaceAuthority.Describe(facts.Prior,facts.Existing,actor,facts.Member) == s.Status
                    ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
            case WorkspaceProjection.BootstrapClaim c:
                if (!await OwnerFenceCurrentAsync(db,actor,c.AuthorityReceipt,ct)) return SchedulingStatus.Denied;
                var current = await ReadPersonalFactsAsync(db, actor, ct);
                return c.Claim.Owner == actor && c.Claim == current.Prior &&
                    current.Member is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }
                    ? SchedulingStatus.Applied : SchedulingStatus.Denied;
            default: return SchedulingStatus.Denied;
        }
    }

    private sealed class WorkspaceDeliveryWithdrawn : Exception;
}
