using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

/// <summary>Optional reporting boundary. No authority is inferred from an administrator role.</summary>
public sealed partial class OutcomeReportingService
{
    private readonly IAtomicSchedulingStorage scheduling;
    private readonly IReportingEvidenceStore store;
    private readonly IOrchestrationPersistence executions;
    private readonly ReportingConfiguration configuration;
    private readonly EngineeringWorkflowService? workflows;
    private readonly TimeProvider clock;
    public OutcomeReportingService(IAtomicSchedulingStorage scheduling, IReportingEvidenceStore store,
        IOrchestrationPersistence executions, ReportingConfiguration configuration,
        EngineeringWorkflowService? workflows = null, TimeProvider? clock = null)
    {
        configuration.Validate();
        this.scheduling = scheduling; this.store = store; this.executions = executions;
        this.configuration = configuration with { Workspaces=configuration.Workspaces.Select(w=>w with {
            Metering=w.Metering.IsDefault?[]:w.Metering, SyntheticRuns=w.SyntheticRuns.IsDefault?[]:w.SyntheticRuns,
            Grants=w.Grants.Select(g=>g with { Named=g.Named.IsDefault?[]:g.Named }).ToImmutableArray() }).ToImmutableArray() }; this.workflows = workflows; this.clock = clock ?? TimeProvider.System;
    }
    public ReportingWorkspace? Policy(Guid workspace) => configuration.Workspaces.FirstOrDefault(w => w.Workspace == workspace);
    private ReportingGrant? Grant(ReportingWorkspace p, Guid actor) => p.Grants.FirstOrDefault(g => g.Principal == actor);
    private async Task<SchedulingTransaction> Current(CancellationToken token) => new(await scheduling.ReadAsync(token), clock.GetUtcNow());
    private static bool Resource(SchedulingTransaction tx, Guid workspace, Guid actor, Guid task, string? revision = null) =>
        tx.IsActiveMember(workspace, actor) && tx.ReadBacklogItem(workspace, actor, task) is
            { Issue: not null, Ownership: TaskOwnerState.Verified or TaskOwnerState.Assigned } item &&
        (revision is null || item.Revision == revision);
    private bool Allowed(SchedulingTransaction tx, ReportingWorkspace p, Guid actor, string scope, Guid? subject) =>
        tx.IsActiveMember(p.Workspace, actor) && (scope == "self" && subject == actor ||
            scope == "aggregate" && Grant(p, actor)?.Aggregate == true ||
            scope == "member" && subject.HasValue && Grant(p, actor) is { Named.IsDefault: false } g && g.Named.Contains(subject.Value));
    private async Task<ImmutableArray<ReportingEntry>> Entries(ReportingWorkspace p, CancellationToken token)
    {
        await store.PruneReportingAsync(p.Workspace, clock.GetUtcNow().AddDays(-p.RetentionDays), token);
        var entries = await store.ReadReportingAsync(p.Workspace, token);
        if (entries.Length > 20000) throw new InvalidOperationException("Reporting evidence bound exceeded.");
        return entries;
    }
    private static ReportingEvidence Evidence(ReportingEntry e)
    {
        var evidence=JsonSerializer.Deserialize(e.PayloadJson,ReportingJson.Default.ReportingEvidence) ?? throw new InvalidOperationException("Invalid reporting evidence.");
        if(evidence.Signal.Run is {} run && run!=evidence.Run) throw new InvalidOperationException("Conflicting reporting run binding.");
        return evidence with { Signal=evidence.Signal with { Run=evidence.Run } };
    }
    private static ReportingRelease Release(ReportingEntry e) =>
        JsonSerializer.Deserialize(e.PayloadJson, ReportingJson.Default.ReportingRelease) ?? throw new InvalidOperationException("Invalid reporting release.");
    private static Guid Key(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0,16));
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static Guid Stream(Guid task, OutcomeSignalKind kind) => Key($"{task:D}:{kind}");

    public async Task<ReportingResponse?> ReadAsync(Guid workspace, Guid actor, string scope, Guid? subject,
        DateOnly week, CancellationToken token, Func<bool>? currentIdentity = null)
    {
        var result = currentIdentity?.Invoke() == false ? null :
            await ReadReportAsync(workspace, actor, scope, subject, week, token, currentIdentity);
        var policy = Policy(workspace);
        if (policy is null) return null;
        var tasks = result?.Report?.Tasks.Select(task => task.Task).ToArray() ?? [];
        if (!await RecordDisclosureAsync(policy, actor, scope, subject, week, null, result?.ReleaseId, result is not null,
            async () =>
            {
                var authority = await Current(token);
                return Allowed(authority, policy, actor, scope, scope == "self" ? actor : subject) &&
                    tasks.All(task => Resource(authority, workspace, actor, task)) && !await Redacted(workspace, tasks, token);
            }, currentIdentity, token)) return null;
        return result;
    }

    private async Task<ReportingResponse?> ReadReportAsync(Guid workspace, Guid actor, string scope, Guid? subject,
        DateOnly week, CancellationToken token, Func<bool>? currentIdentity)
    {
        var p = Policy(workspace);
        if (p is null || week.DayOfWeek != DayOfWeek.Monday) return null;
        WorkspaceProjection.OutcomeReport? releaseSelection = null;
        if (scope == "aggregate" && store is IReportingReleaseStorage)
        {
            if (scheduling is not IWorkspaceResourceObservations observations || !ReferenceEquals(scheduling, store)) return null;
            var selected = await observations.ObserveWorkspaceResourceAsync(tx => Allowed(tx, p, actor, scope, subject)
                ? new WorkspaceResourceValue<bool>(true, ReportingSourceExpiry(tx, p, week)) : null, token);
            if (selected.Value == null || currentIdentity?.Invoke() == false) return null;
            releaseSelection = new(workspace, scope, subject, week, selected.SchedulerVersion, selected.Value.ExpiresAt);
        }
        if (scope == "self") subject = actor;
        var tx = await Current(token);
        if (!Allowed(tx,p,actor,scope,subject)) return null;
        var now = clock.GetUtcNow();
        var from = new DateTimeOffset(week.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        ReportingResponse Suppressed() => new("suppressed",scope,subject,null,null,p.Notice,p.Audience,p.RetentionDays);
        if (from < now.AddDays(-p.RetentionDays) || from > now) return Suppressed();
        var entries = await Entries(p, token);
        var signals = await OutcomeReportingReceipts.ReadAsync(workspace, tx.Snapshot, executions, p, now, token);
        var redacted = entries.Where(e => e.Kind == ReportingEntryKind.Redaction).Select(e => e.LogicalId).ToHashSet();
        signals = signals.AddRange(entries.Where(e => e.Kind == ReportingEntryKind.Signal).Select(Evidence).Select(e => e.Signal))
            .Where(s => !redacted.Contains(s.Task) && Retained(tx,p,s.Task)).ToImmutableArray();
        tx = await Current(token);
        if (!Allowed(tx,p,actor,scope,subject)) return null;
        if (scope != "aggregate")
            signals = signals.Where(s => Resource(tx,workspace,actor,s.Task)).ToImmutableArray();
        var report = OutcomeProjection.Build(new(workspace,from,from.AddDays(7),now,subject,p.Policy),
            signals, OutcomeReportingReceipts.Memberships(tx.Snapshot,p));
        if (scope != "aggregate")
        {
            // Named access is separately authorized and auditable; task ACL remains mandatory.
            if (scope == "member")
            {
                var audit = new ReportingEntry(workspace,Guid.NewGuid(),ReportingEntryKind.AccessAudit,Guid.NewGuid(),1,now,
                    JsonSerializer.Serialize(new ReportingAccess(actor,subject!.Value,from), ReportingJson.Default.ReportingAccess));
                var status = await store.AppendReportingAsync(audit, 0,
                    t => currentIdentity?.Invoke() != false && Allowed(t, p, actor, scope, subject), token);
                if (status is not (ReportingWriteStatus.Applied or ReportingWriteStatus.AlreadyApplied)) return null;
            }
            if(await Redacted(workspace,report.Tasks.Select(t=>t.Task),token)) return Suppressed();
            var final = await Current(token);
            if (!Allowed(final,p,actor,scope,subject) || report.Tasks.Any(t => !Resource(final,workspace,actor,t.Task))) return null;
            return new("current",scope,subject,null,report,p.Notice,p.Audience,p.RetentionDays);
        }
        var id = Key($"week:{week:yyyy-MM-dd}");
        var prior = entries.Where(e => e.Kind == ReportingEntryKind.Release && e.LogicalId == id).MaxBy(e => e.Revision);
        // V1 releases never revise precise values. Any changed contribution suppresses repeat disclosure.
        var people = ImmutableDictionary<Guid,string>.Empty;
        var fingerprint = Hash(JsonSerializer.Serialize(report with { AsOfUtc=from, WatermarkUtc=null }, OutcomeJsonContext.Default.OutcomeReport) + JsonSerializer.Serialize(p,ReportingJson.Default.ReportingWorkspace));
        if (prior is not null)
        {
            var old = Release(prior);
            if (old.PolicyVersion != p.Policy.Version || old.Suppressed || redacted.Count != 0) return Suppressed();
            if (old.Fingerprint == fingerprint)
            {
                if(await Redacted(workspace,signals.Select(s=>s.Task),token)) return Suppressed();
                if (!Allowed(await Current(token),p,actor,scope,null)) return null;
                return new("frozen",scope,null,prior.EventId,old.Report,p.Notice,p.Audience,p.RetentionDays);
            }
            return Suppressed();
        }
        if (!SafeGroups(report,signals,p.Policy.MinimumPeople)) return Suppressed();
        // No raw identifiers, regimes, template labels or drill-down links in team releases.
        report = report with { Tasks = [], Templates = [], Metering = report.Metering with { Regimes = [] },
            Suggestions = report.Suggestions.Select(s => s with { Tasks = [], Evidence = [], Regime = null }).ToImmutableArray() };
        var released = new ReportingRelease(p.Policy.Version,fingerprint,people,report);
        var entry = new ReportingEntry(workspace,Guid.NewGuid(),ReportingEntryKind.Release,id,(prior?.Revision ?? 0)+1,now,
            JsonSerializer.Serialize(released,ReportingJson.Default.ReportingRelease));
        bool CanRelease(SchedulingTransaction t) => currentIdentity?.Invoke() != false && DeclarationCurrent() &&
            Allowed(t, p, actor, scope, null);
        var result = releaseSelection != null
            ? await ((IReportingReleaseStorage)store).AppendSelectedReleaseAsync(entry, entry.Revision - 1, releaseSelection, CanRelease, token)
            : await store.AppendReportingAsync(entry, entry.Revision - 1, CanRelease, token);
        if (result == ReportingWriteStatus.Denied) return null;
        if (result == ReportingWriteStatus.Conflict) return Suppressed(); // Concurrent release: do not emit an uncommitted snapshot.
        if(await Redacted(workspace,signals.Select(s=>s.Task),token)) return Suppressed();
        if (!Allowed(await Current(token),p,actor,scope,null)) return null;
        return new("frozen",scope,null,entry.EventId,report,p.Notice,p.Audience,p.RetentionDays);
    }

    private static bool SafeGroups(OutcomeReport report, ImmutableArray<OutcomeSignal> signals, int minimum)
    {
        bool Count(int value)=>value==0 || value>=minimum;
        bool Group(IEnumerable<OutcomeTask> rows)
        {
            var values=rows.ToArray();
            return values.Length==0 || values.All(t=>t.Requester.HasValue) && values.Select(t=>t.Requester).Distinct().Count()>=minimum;
        }
        if(report.Adoption.EligibleHumans<minimum || !Count(report.Adoption.ActiveHumans) ||
            !Count(report.Adoption.RepeatEligibleHumans) || !Count(report.Adoption.RepeatActiveHumans) ||
            !Count(report.Adoption.UnknownHumanClassification) || !Group(report.Tasks)) return false;
        foreach(var group in report.Tasks.GroupBy(t=>t.Disposition)) if(!Group(group)) return false;
        foreach(var group in report.Tasks.GroupBy(t=>t.Readiness)) if(!Group(group)) return false;
        foreach(var group in report.Tasks.GroupBy(t=>(t.KnownAttempts>0,t.ExpectedAttempts>t.KnownAttempts))) if(!Group(group)) return false;
        var superseded=signals.Where(s=>s.Supersedes.HasValue).Select(s=>s.Supersedes!.Value).ToHashSet();
        var live=signals.Where(s=>!superseded.Contains(s.EventId)).ToArray();
        foreach(var group in live.Where(s=>s.Review is not null).GroupBy(s=>(s.Review!.Disposition,s.Review.Submission==1,s.Review.MaterialRework,s.Review.ReviewedMode)))
            if(!Group(report.Tasks.Where(t=>group.Any(e=>e.Task==t.Task)))) return false;
        foreach(var group in live.Where(s=>s.Clarification is not null).GroupBy(s=>(s.Clarification!.Cause,s.Clarification.ResolvedAt.HasValue)))
            if(!Group(report.Tasks.Where(t=>group.Any(e=>e.Task==t.Task)))) return false;
        foreach(var group in live.Where(s=>s.FollowUp is not null).GroupBy(s=>(s.FollowUp!.ConfirmedLinkedRegression,s.FollowUp.CompleteThrough.HasValue,s.FollowUp.MissingReproducingTest)))
            if(!Group(report.Tasks.Where(t=>group.Any(e=>e.Task==t.Task)))) return false;
        foreach(var group in report.Tasks.Where(t=>t.Disposition==OutcomeDisposition.Accepted && t.ReviewedMode==WorkflowMode.Build)
            .GroupBy(t=>
            {
                var accepted=live.Where(s=>s.Task==t.Task && s.Review is not null).OrderBy(s=>s.Review!.Submission).ThenBy(s=>s.OccurredAt).ThenBy(s=>s.EventId).LastOrDefault();
                var follow=live.Where(s=>s.Task==t.Task && s.FollowUp is not null && s.Run.HasValue && s.Run==accepted?.Run).Select(s=>s.FollowUp!).ToArray();
                var immature=t.AcceptedAt!.Value.AddDays(report.Policy.FollowUpDays)>report.AsOfUtc;
                var covered=follow.Any(f=>f.ConfirmedLinkedRegression.HasValue && f.CompleteThrough>=t.AcceptedAt.Value.AddDays(report.Policy.FollowUpDays));
                return (immature,covered,regressed:follow.Any(f=>f.ConfirmedLinkedRegression==true));
            })) if(!Group(group)) return false;
        foreach(var suggestion in report.Suggestions)
            if(!Group(report.Tasks.Where(t=>suggestion.Tasks.Contains(t.Task)))) return false;
        return Count(report.Regressions.MatureAcceptedBuild) && Count(report.Regressions.ImmatureAcceptedBuild) &&
            Count(report.Regressions.ConfirmedLinkedRegressions) && Count(report.Regressions.UnknownFollowUp) &&
            Count(report.Outcomes.FirstReviews) && Count(report.Outcomes.UnknownFirstReview);
    }

    public async Task<ReportingTaskResponse?> TaskAsync(Guid workspace, Guid actor, Guid task, CancellationToken token,
        Func<bool>? currentIdentity = null)
    {
        var result = currentIdentity?.Invoke() == false ? null :
            await ReadTaskAsync(workspace, actor, task, token, currentIdentity);
        var policy = Policy(workspace);
        if (policy is null || !await RecordDisclosureAsync(policy, actor, "task", null, null, task, null, result is not null,
            async () => TaskReader(await Current(token), policy, actor, task) && !await Redacted(workspace, [task], token),
            currentIdentity, token)) return null;
        return result;
    }

    private async Task<ReportingTaskResponse?> ReadTaskAsync(Guid workspace, Guid actor, Guid task, CancellationToken token,
        Func<bool>? currentIdentity)
    {
        var p=Policy(workspace); if(p is null) return null;
        var tx=await Current(token); if(!TaskReader(tx,p,actor,task)) return null;
        var entries=await Entries(p,token);
        if(entries.Any(e=>e.Kind==ReportingEntryKind.Redaction && e.LogicalId==task)) return null;
        var rows=entries.Where(e=>e.Kind==ReportingEntryKind.Signal && e.LogicalId==Stream(task,OutcomeSignalKind.Review)).ToArray();
        var runs=ImmutableArray.CreateBuilder<ReportingRun>();
        foreach(var row in tx.Snapshot.Clarifications.Where(e=>e.Kind==ClarificationEventKind.Registered &&
            e.Inputs.Authority.Scope.Workspace==workspace.ToString("D") && e.Inputs.Authority.Scope.Task==task.ToString("D")))
        {
            if(row.Inputs.Definition is null || !Resource(tx,workspace,actor,task,row.Inputs.Authority.Scope.Revision)) continue;
            var review=row.Inputs.Definition.Mode==WorkflowMode.Build && workflows is not null
                ? await workflows.ReadReviewAsync(workspace,task,actor,row.JobId,token) : null;
            runs.Add(new(row.JobId,row.Inputs.Authority.Scope.Revision,row.Inputs.Definition.Mode.ToString(),review?.Candidate.DiffDigest,review?.ReportDigest));
        }
        var first=tx.Snapshot.Clarifications.Where(e=>e.Kind==ClarificationEventKind.Registered && e.Inputs.Authority.Scope.Workspace==workspace.ToString("D") &&
            e.Inputs.Authority.Scope.Task==task.ToString("D")).OrderBy(e=>e.RecordedAt).First();
        if(first.Inputs.Authority.Requester!=actor)
        {
            var audit=new ReportingEntry(workspace,Guid.NewGuid(),ReportingEntryKind.AccessAudit,Guid.NewGuid(),1,clock.GetUtcNow(),
                JsonSerializer.Serialize(new ReportingAccess(actor,first.Inputs.Authority.Requester,clock.GetUtcNow(),task),ReportingJson.Default.ReportingAccess));
            var status = await store.AppendReportingAsync(audit, 0,
                t => currentIdentity?.Invoke() != false && TaskReader(t, p, actor, task), token);
            if (status is not (ReportingWriteStatus.Applied or ReportingWriteStatus.AlreadyApplied)) return null;
        }
        if(await Redacted(workspace,[task],token) || !TaskReader(await Current(token),p,actor,task)) return null;
        return new(rows.Select(e=>e.Revision).DefaultIfEmpty().Max(),rows.Select(Evidence).Select(e=>new ReportingOutcome(e.Signal.EventId,e.Run,e.TaskRevision,
            e.CandidateDigest,e.ReportDigest,e.Signal.Review!.Disposition.ToString(),e.Signal.Supersedes,e.Signal.Review.Submission,e.Signal.Review.MaterialRework)).ToImmutableArray(),runs.ToImmutable());
    }

    public async Task<ReportingWriteResponse> ConfirmAsync(Guid workspace, Guid actor, Guid task,
        ReportingOutcomeRequest request, CancellationToken token, Func<bool>? hasCurrentIdentity = null) =>
        (await ConfirmMutationAsync(workspace, actor, task, request, token, hasCurrentIdentity)).Response;

    internal async Task<ReportingMutationResult> ConfirmMutationAsync(Guid workspace, Guid actor, Guid task,
        ReportingOutcomeRequest request, CancellationToken token, Func<bool>? hasCurrentIdentity)
    {
        var p=Policy(workspace);
        if(p is null || Grant(p,actor)?.Confirm != true || request.Operation==Guid.Empty || request.Run==Guid.Empty ||
            request.ExpectedRevision<0 || request.Disposition is not (OutcomeDisposition.Accepted or OutcomeDisposition.Rejected or OutcomeDisposition.Cancelled) ||
            request.Supersedes.HasValue && Grant(p,actor)?.Correct != true) return new("Denied",request.ExpectedRevision);
        var tx=await Current(token);
        var row=Registered(tx,workspace,task,request.Run);
        if(row?.Inputs.Definition is null || !Retained(tx,p,task) || !Resource(tx,workspace,actor,task,row.Inputs.Authority.Scope.Revision)) return new("Denied",request.ExpectedRevision);
        var item=tx.ReadBacklogItem(workspace,actor,task)!;
        if(actor!=item.Owner && actor!=row.Inputs.Authority.Requester) return new("Denied",request.ExpectedRevision);
        if(row.Inputs.Definition.Mode==WorkflowMode.Build)
        {
            var review=workflows is null ? null : await workflows.ReadReviewAsync(workspace,task,actor,request.Run,token);
            if(review is null)
            {
                if(request.Disposition==OutcomeDisposition.Accepted || request.CandidateDigest is not null || request.ReportDigest is not null ||
                    !tx.Snapshot.Jobs.Any(j=>j.Work.Id==request.Run && j.State is ScheduledState.Rejected or ScheduledState.Cancelled))
                    return new("Conflict",request.ExpectedRevision);
            }
            else if(review.Candidate.DiffDigest!=request.CandidateDigest || review.ReportDigest!=request.ReportDigest ||
                review.Candidate.TaskRevision!=row.Inputs.Authority.Scope.Revision || review.Candidate.Run!=request.Run ||
                request.Disposition==OutcomeDisposition.Accepted && (review.Candidate.Checks.IsDefaultOrEmpty || review.Candidate.Checks.Any(c=>c.Outcome!=EngineeringCheckOutcome.Passed)))
                return new("Conflict",request.ExpectedRevision);
        }
        else if(request.CandidateDigest is not null || request.ReportDigest is not null ||
            !tx.Snapshot.Jobs.Any(j=>j.Work.Id==request.Run && (request.Disposition==OutcomeDisposition.Accepted ?
                j.State==ScheduledState.Completed && j.TerminalConfirmed : j.State is ScheduledState.Completed or ScheduledState.Rejected or ScheduledState.Cancelled)))
            return new("Conflict",request.ExpectedRevision);
        var now=clock.GetUtcNow();
        var entries=await Entries(p,token);
        var prior=entries.FirstOrDefault(e=>e.EventId==request.Operation);
        if (prior is not null && (prior.Kind != ReportingEntryKind.Signal || prior.LogicalId != Stream(task, OutcomeSignalKind.Review)))
            return new("Conflict", request.ExpectedRevision);
        var priorSignal = prior is null ? null : Evidence(prior).Signal;
        if (priorSignal is not null && priorSignal.Actor != actor) return new("Denied", request.ExpectedRevision);
        var stamp = priorSignal?.ObservedAt ?? now;
        var reviews=entries.Where(e=>e.Kind==ReportingEntryKind.Signal && e.LogicalId==Stream(task,OutcomeSignalKind.Review)).Select(Evidence).ToArray();
        var corrected=request.Supersedes is {} sid ? reviews.FirstOrDefault(e=>e.Signal.EventId==sid) : null;
        if (request.Supersedes.HasValue && (corrected is null || corrected.Run!=request.Run || corrected.CandidateDigest!=request.CandidateDigest || corrected.ReportDigest!=request.ReportDigest))
            return new("Conflict",request.ExpectedRevision);
        if (prior is null && corrected is null && reviews.Any(e=>e.Run==request.Run)) return new("Conflict",request.ExpectedRevision);
        var submission=priorSignal is not null ? priorSignal.Review!.Submission : corrected?.Signal.Review?.Submission ??
            reviews.Select(e=>e.Signal.Review!.Submission).DefaultIfEmpty().Max()+1;
        var signal=new OutcomeSignal(workspace,"human-review",request.Operation,1,stamp,stamp,task,OutcomeSignalKind.Review,
            actor,request.Operation,request.Supersedes,Review:new(request.Disposition,true,submission,request.MaterialRework,ReviewedMode:row.Inputs.Definition.Mode),Run:request.Run);
        return await Append(p,actor,new(signal,request.Run,row.Inputs.Authority.Scope.Revision,request.CandidateDigest,request.ReportDigest),
            request.ExpectedRevision,entries,token,hasCurrentIdentity);
    }

    public async Task<ReportingWriteResponse> SignalAsync(Guid workspace, Guid actor, Guid task,
        ReportingSignalRequest request,CancellationToken token,Func<bool>? hasCurrentIdentity = null) =>
        (await SignalMutationAsync(workspace, actor, task, request, token, hasCurrentIdentity)).Response;

    internal async Task<ReportingMutationResult> SignalMutationAsync(Guid workspace, Guid actor, Guid task,
        ReportingSignalRequest request, CancellationToken token, Func<bool>? hasCurrentIdentity)
    {
        var p=Policy(workspace);
        if(p is null || Grant(p,actor)?.Annotate!=true || request.Kind is not (OutcomeSignalKind.Intake or OutcomeSignalKind.Clarification or OutcomeSignalKind.FollowUp) ||
            request.Operation==Guid.Empty || request.ExpectedRevision<0 || request.Supersedes.HasValue && Grant(p,actor)?.Correct!=true)
            return new("Denied",request.ExpectedRevision);
        var tx=await Current(token); var row=Registered(tx,workspace,task,request.Run);
        if(row is null || !Retained(tx,p,task) || !Resource(tx,workspace,actor,task,row.Inputs.Authority.Scope.Revision)) return new("Denied",request.ExpectedRevision);
        var entries=await Entries(p,token); var prior=entries.FirstOrDefault(e=>e.EventId==request.Operation);
        if (prior is not null && (prior.Kind != ReportingEntryKind.Signal || prior.LogicalId != Stream(task, request.Kind)))
            return new("Conflict", request.ExpectedRevision);
        var priorSignal = prior is null ? null : Evidence(prior).Signal;
        if (priorSignal is not null && priorSignal.Actor != actor) return new("Denied", request.ExpectedRevision);
        var now = priorSignal?.ObservedAt ?? clock.GetUtcNow();
        var signal=new OutcomeSignal(workspace,"human-metadata",request.Operation,1,now,now,task,request.Kind,
            actor,request.Operation,request.Supersedes,Intake:request.Intake,Clarification:request.Clarification,FollowUp:request.FollowUp,Run:request.Run);
        if(!OutcomeProjection.Validate(signal)) return new("Conflict",request.ExpectedRevision);
        ReportingEvidence? accepted=null;
        if(request.Kind==OutcomeSignalKind.FollowUp)
        {
            var reviews=entries.Where(e=>e.Kind==ReportingEntryKind.Signal && e.LogicalId==Stream(task,OutcomeSignalKind.Review)).Select(Evidence).ToArray();
            var replaced=reviews.Where(e=>e.Signal.Supersedes.HasValue).Select(e=>e.Signal.Supersedes!.Value).ToHashSet();
            accepted=reviews.Where(e=>!replaced.Contains(e.Signal.EventId)).OrderBy(e=>e.Signal.Review!.Submission).ThenBy(e=>e.Signal.OccurredAt).ThenBy(e=>e.Signal.EventId).LastOrDefault();
            if(accepted?.Signal.Review is not { Disposition:OutcomeDisposition.Accepted,ReviewedMode:WorkflowMode.Build } ||
                accepted.Run!=request.Run || accepted.TaskRevision!=row.Inputs.Authority.Scope.Revision) return new("Conflict",request.ExpectedRevision);
        }
        return await Append(p,actor,new(signal,request.Run,row.Inputs.Authority.Scope.Revision,accepted?.CandidateDigest,accepted?.ReportDigest),request.ExpectedRevision,entries,token,hasCurrentIdentity);
    }
    private async Task<ReportingMutationResult> Append(ReportingWorkspace p,Guid actor,ReportingEvidence evidence,long expected,
        ImmutableArray<ReportingEntry> entries,CancellationToken token,Func<bool>? hasCurrentIdentity)
    {
        var signal=evidence.Signal; var logical=Stream(signal.Task,signal.Kind);
        if(entries.Any(e=>e.Kind==ReportingEntryKind.Redaction && e.LogicalId==signal.Task)) return new("Denied",expected);
        var history=entries.Where(e=>e.Kind==ReportingEntryKind.Signal && e.LogicalId==logical).OrderBy(e=>e.Revision).ToArray();
        var replay=history.FirstOrDefault(e=>e.EventId==signal.EventId);
        if (replay is null)
        {
            if (signal.Supersedes is { } superseded)
            {
                var old=history.FirstOrDefault(e=>e.EventId==superseded);
                if (old is null || history.Length==0 || history[^1].Revision!=expected ||
                    history.Any(e=>Evidence(e).Signal.Supersedes==superseded)) return new("Conflict",expected);
                var previous=Evidence(old).Signal;
                if(previous.Kind!=signal.Kind || previous.Source!=signal.Source ||
                    signal.Review is {} review && previous.Review?.Submission!=review.Submission ||
                    signal.Intake is {} intake && previous.Intake?.Revision!=intake.Revision) return new("Conflict",expected);
            }
            else if (signal.Review is {} review)
            {
                var latest=history.Select(e=>Evidence(e).Signal.Review?.Submission??0).DefaultIfEmpty().Max();
                if(review.Submission!=latest+1) return new("Conflict",expected);
            }
            else if(expected!=0) return new("Conflict",expected);
        }
        var entry=new ReportingEntry(p.Workspace,signal.EventId,ReportingEntryKind.Signal,logical,expected+1,signal.ObservedAt,
            JsonSerializer.Serialize(evidence,ReportingJson.Default.ReportingEvidence));
        var mutation = new ReportingMutationBinding(entry, signal.Task,
            signal.Kind == OutcomeSignalKind.Review ? ReportingMutationKind.Confirmation : ReportingMutationKind.Annotation, evidence);
        var result = await store.AppendReportingAsync(entry, expected,
            tx => hasCurrentIdentity?.Invoke() != false && MutationAuthority(tx, p, actor, mutation), token);
        return ReportingMutationResult.From(result, expected, mutation);
    }
    private bool Retained(SchedulingTransaction tx, ReportingWorkspace p, Guid task) =>
        tx.Snapshot.Clarifications.Where(e=>e.Kind==ClarificationEventKind.Registered && e.Inputs.Authority.Scope.Workspace==p.Workspace.ToString("D") &&
            e.Inputs.Authority.Scope.Task==task.ToString("D")).OrderBy(e=>e.RecordedAt).FirstOrDefault() is {} first &&
        first.RecordedAt.AddDays(p.RetentionDays) > tx.TransactionTime;
    private async Task<bool> Redacted(Guid workspace, IEnumerable<Guid> tasks, CancellationToken token)
    {
        var ids=tasks.ToHashSet();
        return (await store.ReadReportingAsync(workspace,token)).Any(e=>e.Kind==ReportingEntryKind.Redaction && ids.Contains(e.LogicalId));
    }
    private bool TaskReader(SchedulingTransaction tx, ReportingWorkspace p, Guid actor, Guid task)
    {
        var first=tx.Snapshot.Clarifications.Where(e=>e.Kind==ClarificationEventKind.Registered &&
            e.Inputs.Authority.Scope.Workspace==p.Workspace.ToString("D") && e.Inputs.Authority.Scope.Task==task.ToString("D"))
            .OrderBy(e=>e.RecordedAt).FirstOrDefault();
        if(first is null || !Retained(tx,p,task) || !Resource(tx,p.Workspace,actor,task)) return false;
        return first.Inputs.Authority.Requester==actor || Grant(p,actor) is { Named.IsDefault:false } g && g.Named.Contains(first.Inputs.Authority.Requester);
    }
    private static ClarificationEvent? Registered(SchedulingTransaction tx,Guid workspace,Guid task,Guid run) =>
        tx.Snapshot.Clarifications.FirstOrDefault(e=>e.JobId==run && e.Kind==ClarificationEventKind.Registered &&
            e.Inputs.Authority.Scope.Workspace==workspace.ToString("D") && e.Inputs.Authority.Scope.Task==task.ToString("D"));

    public async Task<ReportingWriteResponse> RedactAsync(Guid workspace, Guid actor, Guid task, Guid operation,
        CancellationToken token, Func<bool>? hasCurrentIdentity = null) =>
        (await RedactMutationAsync(workspace, actor, task, operation, token, hasCurrentIdentity)).Response;

    internal async Task<ReportingMutationResult> RedactMutationAsync(Guid workspace, Guid actor, Guid task, Guid operation,
        CancellationToken token, Func<bool>? hasCurrentIdentity)
    {
        var policy = Policy(workspace);
        if (policy is null || operation == Guid.Empty || Grant(policy, actor)?.Redact != true)
            return new("Denied", 0);
        var snapshot = await Current(token);
        if (!Resource(snapshot, workspace, actor, task)) return new("Denied", 0);
        var entries = await Entries(policy, token);
        var previous = entries.FirstOrDefault(entry => entry.Kind == ReportingEntryKind.Redaction && entry.LogicalId == task);
        if (previous is not null && previous.EventId != operation) return new("Conflict", 1);
        // Historical markers still suppress disclosure. An empty marker cannot attest who asked for it.
        if (previous is not null && !OwnsRedaction(previous, actor))
            return new("Denied", 0);
        var entry = new ReportingEntry(workspace, operation, ReportingEntryKind.Redaction, task, 1,
            previous?.RecordedAt ?? clock.GetUtcNow(), JsonSerializer.Serialize(new ReportingRedaction(actor), ReportingJson.Default.ReportingRedaction));
        var mutation = new ReportingMutationBinding(entry, task, ReportingMutationKind.Redaction);
        var result = await store.AppendReportingAsync(entry, 0,
            tx => hasCurrentIdentity?.Invoke() != false && MutationAuthority(tx, policy, actor, mutation), token);
        return ReportingMutationResult.From(result, 0, mutation);
    }

    private static bool OwnsRedaction(ReportingEntry entry, Guid actor)
    {
        try { return JsonSerializer.Deserialize(entry.PayloadJson, ReportingJson.Default.ReportingRedaction)?.Actor == actor; }
        catch (JsonException) { return false; }
    }

    /// <summary>Explicit trusted adapter invocation only. No background or default outbound delivery.
    /// Receivers must deduplicate the stable released DeliveryId; uncertain acknowledgements do not mint a new id.</summary>
    public async Task<bool> DeliverAsync(Guid workspace,Guid actor,DateOnly week,IOutcomeAggregateSink sink,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var p=Policy(workspace);
        if(sink.Version!=1 || p is null || !p.ExportEnabled || Grant(p,actor)?.Export!=true) return false;
        var journal = store as IGovernanceDecisionJournal;
        Guid? recipient = (sink as IRegisteredOutcomeAggregateSink)?.Recipient;
        if (recipient.HasValue && journal is null) return false;
        if (journal is not null && (recipient is null || p.DeliveryRecipients.IsDefaultOrEmpty ||
            !p.DeliveryRecipients.Contains(recipient.Value))) return false;
        var aggregate=await ExportAsync(workspace,actor,week,token);
        if(aggregate is null || (await store.ReadReportingAsync(workspace,token)).Any(e=>e.Kind==ReportingEntryKind.Redaction) ||
            !Allowed(await Current(token),p,actor,"aggregate",null)) return false;
        var request = Guid.NewGuid();
        var binding = Hash(JsonSerializer.Serialize(aggregate, ReportingJson.Default.OutcomeAggregateExport));
        var policy = Hash(JsonSerializer.Serialize(p, ReportingJson.Default.ReportingWorkspace));
        await Record(GovernanceOutcome.Allowed, token);
        if (!Allowed(await Current(token),p,actor,"aggregate",null) ||
            (await store.ReadReportingAsync(workspace,token)).Any(e=>e.Kind==ReportingEntryKind.Redaction) ||
            recipient != (sink as IRegisteredOutcomeAggregateSink)?.Recipient)
        {
            await Record(GovernanceOutcome.Denied, token);
            return false;
        }
        token.ThrowIfCancellationRequested();
        try { await sink.DeliverAsync(aggregate,token); }
        catch (Exception)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Record(GovernanceOutcome.Unconfirmed, deadline.Token);
            throw;
        }
        using var outcomeBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Record(GovernanceOutcome.Resolved, outcomeBudget.Token);
        return true;

        Task Record(GovernanceOutcome outcome, CancellationToken ct) => journal?.RecordGovernanceDecisionAsync(
            new(GovernanceRule.DeliveryAuthority, outcome, request, actor, binding, policy)
            { Workspace = workspace, Recipient = recipient },
            outcome == GovernanceOutcome.Denied ? SecurityDecision.AuthorityDenied : SecurityDecision.AuthorityAllowed, ct)
            ?? Task.CompletedTask;
    }

    public async Task<OutcomeAggregateExport?> ExportAsync(Guid workspace,Guid actor,DateOnly week,CancellationToken token,
        Func<bool>? currentIdentity = null)
    {
        var p=Policy(workspace); if(p is null || !p.ExportEnabled || Grant(p,actor)?.Export!=true) return null;
        var response=await ReadAsync(workspace,actor,"aggregate",null,week,token,currentIdentity);
        if(response?.Report is not { } r || response.ReleaseId is not { } id ||
            !await RecordDisclosureAsync(p, actor, "export", null, week, null, id, true,
                async () => Allowed(await Current(token),p,actor,"aggregate",null), currentIdentity, token)) return null;
        return new(1,id,workspace,r.FromUtc,r.ToUtc,r.AsOfUtc,"outcome-v1",r.Adoption.EligibleHumans,r.Adoption.ActiveHumans,
            r.Outcomes.Admitted,r.Outcomes.Accepted,r.Metering.KnownAttempts,r.Metering.ExpectedAttempts,r.Metering.KnownTokens,r.Metering.TokensPerAcceptedTask);
    }

    private async Task<bool> RecordDisclosureAsync(ReportingWorkspace policy, Guid actor, string scope, Guid? subject,
        DateOnly? week, Guid? task, Guid? release, bool allowed, Func<Task<bool>> authorize,
        Func<bool>? currentIdentity, CancellationToken token)
    {
        var current = allowed && currentIdentity?.Invoke() != false && await authorize();
        if (store is not IGovernanceDecisionJournal journal) return current;
        var policyDigest = Hash(JsonSerializer.Serialize(policy, ReportingJson.Default.ReportingWorkspace));
        var resourceDigest = Hash(FormattableString.Invariant($"report-disclosure-v1\n{scope}\n{subject:D}\n{week:yyyy-MM-dd}\n{task:D}\n{release:D}"));
        var request = Guid.NewGuid();
        await Record(current ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied);
        if (!current) return false;
        if (currentIdentity?.Invoke() != false && await authorize()) return true;
        await Record(GovernanceOutcome.Denied);
        return false;

        Task Record(GovernanceOutcome outcome) => journal.RecordGovernanceDecisionAsync(
            new(GovernanceRule.OutcomeReporting, outcome, request, actor, resourceDigest, policyDigest)
            { Workspace = policy.Workspace, Recipient = actor },
            outcome == GovernanceOutcome.Allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorityDenied, token);
    }
}
public sealed record ReportingAccess(Guid Actor,Guid Subject,DateTimeOffset Week,Guid? Task=null);
