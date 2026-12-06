using System.Diagnostics;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

/// <summary>Closed field projection over the exact before/after states protected by the scheduler lock.</summary>
internal static class SchedulingEventProjection
{
    internal static IEnumerable<OperationalEvent> Changes(SchedulingSnapshot before, SchedulingSnapshot after, DateTimeOffset now,
        Guid? verifiedParent = null)
    {
        var jobs = after.Jobs.ToDictionary(j => j.Work.Id);
        var inputs = after.Clarifications.ToLookup(c => c.JobId);
        var oldJobs = before.Jobs.ToDictionary(j => j.Work.Id);
        var activity = Activity.Current is { Source.Name: "Orchestrix.Engineering", IdFormat: ActivityIdFormat.W3C } active ? active : null;

        OperationalEvent Event(string kind, Guid? jobId = null, Guid? sourceId = null, long? version = null,
            int? state = null, int? reason = null, DateTimeOffset? observed = null, Guid? workspace = null,
            Guid? task = null, long? epoch = null, ResourceReservation? reservation = null)
        {
            var job = jobId.HasValue ? jobs.GetValueOrDefault(jobId.Value) : null;
            var scope = job is { Governed: true } ? inputs[job.Work.Id].FirstOrDefault(c =>
                c.Kind == ClarificationEventKind.Registered && c.Inputs.MembershipRevision.HasValue)?.Inputs.Authority.Scope : null;
            if (scope is not null && Guid.TryParse(scope.Workspace, out var owner) &&
                Guid.TryParse(scope.Task, out var workItem))
            {
                workspace = owner;
                task = workItem;
            }
            var run = jobId;
            if (job?.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) == true &&
                job.Work.WorkReference.Split(':') is [_, var parent, _, _, _] &&
                Guid.TryParseExact(parent, "N", out var parentId) && (jobs.ContainsKey(parentId) || verifiedParent == parentId))
                run = parentId;
            return new(0, 1, kind, workspace, task, run, jobId, epoch ?? job?.Lease?.Epoch, job?.DispatchId,
                sourceId, version, state, reason, observed ?? now, default,
                activity?.TraceId.ToHexString(), activity?.SpanId.ToHexString())
            { Reserved = reservation?.Reserved, Held = reservation?.Held, Actual = reservation?.Actual };
        }

        foreach (var job in after.Jobs)
            if (!oldJobs.TryGetValue(job.Work.Id, out var old) || old != job)
            {
                if (old is not null && job.State != old.State && job.State == ScheduledState.ReconciliationRequired)
                    yield return Event("security-decision", job.Work.Id, state: (int)SecurityDecision.ReconciliationRequired,
                        reason: (int)job.Reason);
                if (old?.State == ScheduledState.Leased && job.Reason is SchedulingReason.LeaseExpired or SchedulingReason.AttemptLimit)
                    yield return Event("security-decision", job.Work.Id, epoch: old.Lease?.Epoch, state: (int)SecurityDecision.RecoveredLease,
                        reason: (int)job.Reason);
                yield return Event("job", job.Work.Id, version: job.Version, state: (int)job.State, reason: (int)job.Reason,
                    epoch: job.Lease?.Epoch ?? old?.Lease?.Epoch);
            }

        var oldQuestions = before.Clarifications.Select(e => e.Id).ToHashSet();
        foreach (var item in after.Clarifications)
            if (!oldQuestions.Contains(item.Id))
                yield return Event(item.Kind == ClarificationEventKind.Dispatched ? "dispatch-input" : "clarification",
                    item.JobId, item.Id, item.Version, (int)item.Kind, observed: item.RecordedAt);

        var oldReservations = before.Reservations.ToDictionary(r => (r.JobId, r.Epoch, r.AccountId));
        foreach (var row in after.Reservations)
            if (!oldReservations.TryGetValue((row.JobId, row.Epoch, row.AccountId), out var previous) || previous != row)
                yield return Event("reservation", row.JobId, row.AccountId, epoch: row.Epoch, reservation: row);

        var settlements = before.Settlements.Select(e => e.Evidence.Id).ToHashSet();
        foreach (var row in after.Settlements)
            if (!settlements.Contains(row.Evidence.Id))
            {
                yield return Event("settlement", row.Evidence.JobId, row.Evidence.Id, state: row.Evidence.TerminalConfirmed ? 1 : 0,
                    observed: row.RecordedAt);
                if (inputs[row.Evidence.JobId].Any(c => c.Inputs.EngineeringPolicyDigest is not null &&
                    c.Inputs.Definition?.Mode == Orchestrix.Core.Workflows.WorkflowMode.Build) &&
                    row.Evidence.TerminalConfirmed && row.Evidence.EvidenceReference.Split(':') is [var prefix, var digest] &&
                    prefix is "t04-candidate" or "v02-verification-failed" && digest.Length == 64 && digest.All(char.IsAsciiHexDigit))
                    yield return Event("verification", row.Evidence.JobId, row.Evidence.Id,
                        state: prefix == "t04-candidate" ? 1 : 0, observed: row.RecordedAt);
            }

        foreach (var item in after.MembershipEvents.Skip(before.MembershipEvents.Length))
            yield return Event("membership", sourceId: item.Membership.Principal, version: item.Membership.Revision,
                state: (int)item.Membership.Status, reason: (int)item.Membership.Role, observed: item.RecordedAt,
                workspace: item.Membership.Workspace);

        foreach (var item in after.MemberCreditEvents.Skip(before.MemberCreditEvents.Length))
            yield return Event("member-credit", sourceId: item.Command.Operation, state: (int)item.Command.Change,
                observed: item.RecordedAt, workspace: item.Workspace);

        var oldAccounts = before.Accounts.Select(a => a.Definition.Id).ToHashSet();
        foreach (var account in after.Accounts)
            if (!oldAccounts.Contains(account.Definition.Id))
                yield return Event("capacity", sourceId: account.Definition.Id, state: (int)account.Definition.Resource.Kind,
                    workspace: account.Definition.WorkspaceFundingOwner);

        var sources = before.WorkSources.ToDictionary(s => s.Registration.Key);
        foreach (var source in after.WorkSources)
            if (!sources.TryGetValue(source.Registration.Key, out var prior) || prior.Enabled != source.Enabled ||
                prior.MappingVersion != source.MappingVersion || prior.Registration != source.Registration || prior.History.Length != source.History.Length)
                yield return Event("source-authority", sourceId: source.Registration.Key.Connection,
                    version: source.MappingVersion, state: source.Enabled ? 1 : 0, workspace: source.Registration.Key.Workspace);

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
