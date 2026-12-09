using System.Diagnostics;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

/// <summary>Closed field projection over the exact before/after states protected by the scheduler lock.</summary>
internal static class SchedulingEventProjection
{
    internal static ClarificationEvent? TeamRegistration(IEnumerable<ClarificationEvent> events, Guid? job) =>
        events.FirstOrDefault(c => c.JobId == job && c.Kind == ClarificationEventKind.Registered &&
            c.Inputs.MembershipRevision.HasValue);

    // Use immutable registrations to resolve the run even after a parent completes or authority is revoked.
    // A stage reference alone cannot associate a child with another workspace's run.
    internal static Guid? RunFor(Guid? id, ScheduledJob? job, ClarificationEvent? registration,
        Func<Guid, ClarificationEvent?> findParent)
    {
        if (job is not { Governed: true } || registration is null ||
            !job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) ||
            DispatchAuthorityEvidence.ReferencedParent(job.Work) is not { } parent) return id;
        var bound = findParent(parent);
        return bound?.JobId == parent && bound.Kind == ClarificationEventKind.Registered &&
            bound.Inputs.MembershipRevision.HasValue && bound.Inputs.Authority.Scope == registration.Inputs.Authority.Scope &&
            bound.Inputs.Authority.Requester == registration.Inputs.Authority.Requester ? parent : id;
    }

    internal static IEnumerable<OperationalEvent> Changes(SchedulingSnapshot before, SchedulingSnapshot after, DateTimeOffset now,
        ClarificationEvent? parentRegistration = null)
    {
        var jobs = after.Jobs.ToDictionary(j => j.Work.Id);
        var inputs = after.Clarifications.ToLookup(c => c.JobId);
        Func<Guid, ClarificationEvent?> lookupParent = id => parentRegistration?.JobId == id
            ? parentRegistration : TeamRegistration(inputs[id], id);
        var oldJobs = before.Jobs.ToDictionary(j => j.Work.Id);
        var activity = Activity.Current is { Source.Name: "Orchestrix.Engineering", IdFormat: ActivityIdFormat.W3C } active ? active : null;

        OperationalEvent Event(string kind, Guid? jobId = null, Guid? sourceId = null, long? version = null,
            int? state = null, int? reason = null, DateTimeOffset? observed = null, Guid? workspace = null,
            Guid? task = null, long? epoch = null, ResourceReservation? reservation = null)
        {
            var job = jobId.HasValue ? jobs.GetValueOrDefault(jobId.Value) : null;
            var registration = job is { Governed: true } ? TeamRegistration(inputs[job.Work.Id], job.Work.Id) : null;
            var scope = registration?.Inputs.Authority.Scope;
            if (scope is not null && Guid.TryParse(scope.Workspace, out var owner) &&
                Guid.TryParse(scope.Task, out var workItem))
            {
                workspace = owner;
                task = workItem;
            }
            var run = RunFor(jobId, job, registration, lookupParent);
            return new(0, 1, kind, workspace, task, run, jobId, epoch ?? job?.Lease?.Epoch, job?.DispatchId,
                sourceId, version, state, reason, observed ?? now, default,
                activity?.TraceId.ToHexString(), activity?.SpanId.ToHexString())
            { Reserved = reservation?.Reserved, Held = reservation?.Held, Actual = reservation?.Actual };
        }

        foreach (var job in after.Jobs)
            if (!oldJobs.TryGetValue(job.Work.Id, out var old) || old != job)
            {
                if (old is not null && job.State != old.State && job.State == ScheduledState.ReconciliationRequired)
                {
                    var unresolved = Event("security-decision", job.Work.Id, state: (int)SecurityDecision.ReconciliationRequired,
                        reason: (int)job.Reason);
                    if (job.DispatchId is { } dispatch && TeamRegistration(inputs[job.Work.Id], job.Work.Id) is { } registered)
                        unresolved = unresolved with
                        {
                            Governance = new(GovernanceRule.DispatchAuthority, GovernanceOutcome.Unconfirmed, dispatch,
                                registered.Inputs.Authority.Requester, PolicyDigest: registered.Inputs.EngineeringPolicyDigest,
                                Before: (int)old.State, After: (int)job.State)
                        };
                    yield return unresolved;
                }
                if (old?.State == ScheduledState.Leased && job.Reason is SchedulingReason.LeaseExpired or SchedulingReason.AttemptLimit)
                    yield return Event("security-decision", job.Work.Id, epoch: old.Lease?.Epoch, state: (int)SecurityDecision.RecoveredLease,
                        reason: (int)job.Reason);
                yield return Event("job", job.Work.Id, version: job.Version, state: (int)job.State, reason: (int)job.Reason,
                    epoch: job.Lease?.Epoch ?? old?.Lease?.Epoch);
            }

        var oldQuestions = before.Clarifications.Select(e => e.Id).ToHashSet();
        foreach (var item in after.Clarifications)
            if (!oldQuestions.Contains(item.Id))
            {
                var rule = item.Kind switch
                {
                    ClarificationEventKind.Registered => GovernanceRule.EngineeringAdmission,
                    ClarificationEventKind.Dispatched => GovernanceRule.DispatchAuthority,
                    _ => GovernanceRule.ClarificationAuthority
                };
                yield return Event(item.Kind == ClarificationEventKind.Dispatched ? "dispatch-input" : "clarification",
                    item.JobId, item.Id, item.Version, (int)item.Kind, observed: item.RecordedAt) with
                {
                    Governance = new(rule, GovernanceOutcome.Allowed, item.Id,
                        item.Actor ?? (item.Kind == ClarificationEventKind.Dispatched ? item.Inputs.Authority.Requester : null),
                        PolicyDigest: item.Inputs.EngineeringPolicyDigest, After: (int)item.Kind)
                };
            }

        var oldReservations = before.Reservations.ToDictionary(r => (r.JobId, r.Epoch, r.AccountId));
        foreach (var row in after.Reservations)
            if (!oldReservations.TryGetValue((row.JobId, row.Epoch, row.AccountId), out var previous) || previous != row)
                yield return Event("reservation", row.JobId, row.AccountId, epoch: row.Epoch, reservation: row);

        var settlements = before.Settlements.Select(e => e.Evidence.Id).ToHashSet();
        foreach (var row in after.Settlements)
            if (!settlements.Contains(row.Evidence.Id))
            {
                var settlement = Event("settlement", row.Evidence.JobId, row.Evidence.Id, state: row.Evidence.TerminalConfirmed ? 1 : 0,
                    observed: row.RecordedAt);
                if (row.Evidence.Governance is { } resolution)
                    settlement = settlement with
                    {
                        Governance = resolution is { Rule: GovernanceRule.FinancialAuthority, Outcome: GovernanceOutcome.Resolved }
                            ? resolution with
                            {
                                Before = (int?)oldJobs.GetValueOrDefault(row.Evidence.JobId)?.State,
                                After = (int?)jobs.GetValueOrDefault(row.Evidence.JobId)?.State
                            } : resolution
                    };
                yield return settlement;
                if (inputs[row.Evidence.JobId].Any(c => c.Inputs.EngineeringPolicyDigest is not null &&
                    c.Inputs.Definition?.Mode == Orchestrix.Core.Workflows.WorkflowMode.Build) &&
                    row.Evidence.TerminalConfirmed && row.Evidence.EvidenceReference.Split(':') is [var prefix, var digest] &&
                    prefix is "t04-candidate" or "v02-verification-failed" && digest.Length == 64 && digest.All(char.IsAsciiHexDigit))
                {
                    var succeeded = prefix == "t04-candidate";
                    var verification = Event("verification", row.Evidence.JobId, row.Evidence.Id,
                        state: succeeded ? 1 : 0, observed: row.RecordedAt);
                    var registered = TeamRegistration(inputs[row.Evidence.JobId], row.Evidence.JobId);
                    if (!succeeded && verification.Workspace is { } incidentWorkspace && verification.TaskId is not null &&
                        verification.Run is not null && registered?.Inputs is
                            { Definition.Mode: Orchestrix.Core.Workflows.WorkflowMode.Build, EngineeringPolicyDigest: { } policy })
                    {
                        verification = verification with
                        {
                            Governance = new(GovernanceRule.OperationalMonitoring, GovernanceOutcome.Changed, row.Evidence.Id,
                                ArtifactDigest: digest, PolicyDigest: policy)
                            { Workspace = incidentWorkspace, Recipient = registered.Inputs.Authority.Requester }
                        };
                    }
                    yield return verification;
                }
            }

        if (after.MembershipEvents.Length > before.MembershipEvents.Length)
        {
            var membershipByRevision = after.MembershipEvents
                .ToDictionary(e => (e.Membership.Workspace, e.Membership.Principal, e.Membership.Revision));
            foreach (var item in after.MembershipEvents.Skip(before.MembershipEvents.Length))
            {
                var prior = membershipByRevision.GetValueOrDefault(
                    (item.Membership.Workspace, item.Membership.Principal, item.Membership.Revision - 1))?.Membership;
                yield return Event("membership", sourceId: item.Membership.Principal, version: item.Membership.Revision,
                    state: (int)item.Membership.Status, reason: (int)item.Membership.Role, observed: item.RecordedAt,
                    workspace: item.Membership.Workspace) with
                {
                    Governance = new(GovernanceRule.MembershipAuthority, GovernanceOutcome.Changed, Guid.NewGuid(), item.Actor,
                        Before: (int?)prior?.Status, After: (int)item.Membership.Status,
                        BeforeRole: (int?)prior?.Role, AfterRole: (int)item.Membership.Role)
                };
            }
        }

        foreach (var item in after.MemberCreditEvents.Skip(before.MemberCreditEvents.Length))
            yield return Event("member-credit", sourceId: item.Command.Operation, state: (int)item.Command.Change,
                observed: item.RecordedAt, workspace: item.Workspace) with
            {
                Governance = new(GovernanceRule.FinancialAuthority, GovernanceOutcome.Changed, item.Command.Operation,
                    item.Actor, After: (int)item.Command.Change)
            };

        var oldAccounts = before.Accounts.Select(a => a.Definition.Id).ToHashSet();
        foreach (var account in after.Accounts)
            if (!oldAccounts.Contains(account.Definition.Id))
                yield return Event("capacity", sourceId: account.Definition.Id, state: (int)account.Definition.Resource.Kind,
                    workspace: account.Definition.WorkspaceFundingOwner);

        var sources = before.WorkSources.ToDictionary(s => s.Registration.Key);
        foreach (var source in after.WorkSources)
            if (!sources.TryGetValue(source.Registration.Key, out var prior) || prior.Enabled != source.Enabled ||
                prior.MappingVersion != source.MappingVersion || prior.Registration != source.Registration || prior.History.Length != source.History.Length)
            {
                var changes = source.History.Skip(prior?.History.Length ?? 0).ToArray();
                var previous = prior is null ? (int?)null : prior.Enabled ? 1 : 0;
                var current = source.Enabled ? 1 : 0;
                if (changes.Length == 0)
                    yield return SourceDecision(null, null);
                foreach (var change in changes)
                    yield return SourceDecision(change.Actor == Guid.Empty ? null : change.Actor, change.Task);

                OperationalEvent SourceDecision(Guid? actor, Guid? task) =>
                    Event("source-authority", sourceId: source.Registration.Key.Connection, version: source.MappingVersion,
                        state: current, workspace: source.Registration.Key.Workspace, task: task) with
                    {
                        Governance = new(GovernanceRule.SourceAuthority, GovernanceOutcome.Changed, Guid.NewGuid(),
                            actor, Before: previous, After: current)
                    };
            }

        var intents = before.DraftIntents.Select(i => i.Digest).ToHashSet(StringComparer.Ordinal);
        foreach (var intent in after.DraftIntents)
            if (!intents.Contains(intent.Digest))
                yield return Event("draft-approval", intent.Manifest.Run, observed: intent.ApprovedAt,
                    workspace: intent.Manifest.Workspace, task: intent.Manifest.Task);

        foreach (var publication in after.DraftEvents.Skip(before.DraftEvents.Length))
        {
            var manifest = after.DraftIntents.First(i => i.Digest == publication.Digest).Manifest;
            yield return Event("draft-publication", manifest.Run, state: publication.Receipt is null ? 0 : 1,
                workspace: manifest.Workspace, task: manifest.Task);
        }
    }
}
