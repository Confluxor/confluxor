using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringPresentationReader, IDraftPublicationEvidenceReader
{
    public Task<string?> ReadPublicationEvidenceAsync(Guid workspace, Guid task, Guid actor, Guid run,
        string revision, string policy, CancellationToken token) =>
        UseAsync<string?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = AuthoritySession(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await ReadEngineeringPresentationWindowAsync(db, workspace, task, actor, run, ct) is not { } source) return null;
            var binding = await ReadPresentationBindingAsync(db, workspace, task, actor, run,
                EngineeringPresentationKind.PublicationManifest, source.Authority, source.Until, ct);
            return binding?.Revision == revision && binding.Policy == policy ? binding.CandidateReference : null;
        }, token);

    public Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, CancellationToken token) =>
        ReadEngineeringAsync<EngineeringPresentationRows?>(async (db,ct) =>
        {
            if (await ReadEngineeringPresentationWindowAsync(db,workspace,task,actor,run,ct, allowLocalBuild: kind == EngineeringPresentationKind.Graph) is not { } window || window.Authority.Requester!=actor) return null;
            var authority=window.Authority;
            var binding = await ReadPresentationBindingAsync(db,workspace,task,actor,run,kind,authority,window.Until,ct);
            if (binding == null) return null;
            var ids = new List<Guid> {run};
            if (kind == EngineeringPresentationKind.Graph)
            {
                // The closed graph permits at most one stage per role. Use the existing C-collated prefix index.
                var stages=EngineeringStageGraph.Roles(true).Length;
                using var command=db.Command("""
                    SELECT job_id FROM orchestration.scheduled_jobs WHERE work_reference >= $1 AND work_reference < $2
                    ORDER BY work_reference LIMIT $3
                    """,Text($"v02-stage:{run:N}:"),Text($"v02-stage:{run:N};"),Int(stages+1));
                await using var rows=await command.ExecuteReaderAsync(ct);
                while (await rows.ReadAsync(ct)) ids.Add(rows.GetGuid(0));
                if (ids.Count>stages+1) return null;
            }
            var snapshot=await LoadSchedulingAsync(db,ct,ids.ToArray(),presentation:kind);
            if (snapshot.Jobs.Length!=ids.Count || snapshot.Jobs.Any(j =>
                snapshot.Clarifications.LastOrDefault(c=>c.JobId==j.Work.Id)?.Inputs is not { } inputs ||
                inputs.Authority.Scope!=authority.Scope || inputs.Authority.Requester!=actor)) return null;
            return new(binding, authority, snapshot)
            {
                Lineage = kind == EngineeringPresentationKind.Graph ? await ReadRunLineageAsync(db, run, ct) : null
            };
        },token);

    private static async Task<(StepInputAuthority Authority, DateTimeOffset Until)?> ReadEngineeringPresentationWindowAsync(
        Session db, Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token, bool allowLocalBuild = false)
    {
        var checkpoint = await ReadCheckpointEventAsync(db, run, false, token);
        if (checkpoint?.Inputs.EngineeringIntent is not { } binding)
            return await ReadBacklogWindowAsync(db, workspace, task, actor, token);
        var intent = binding.Intent;
        var sourceKind = intent.Policy.SourceKind;
        if (intent.Mode != WorkflowMode.Build ||
            (sourceKind != "remote-git" && !(allowLocalBuild && sourceKind is ("local-directory" or "local-git"))) ||
            intent.Workspace != workspace || intent.Task != task || intent.Principal != actor || intent.Run != run) return null;
        if (allowLocalBuild && intent.Imported && await IsRunSupersededAsync(db, run, token))
        {
            // Check current project and task access before presenting the sealed historical revision.
            if (await ReadEngineeringProjectAsync(db, workspace, actor, intent.Project, token) is null ||
                (await ReadAuthoritySourceAsync(db, task, token))?.Registration.Key != intent.Policy.WorkSource ||
                await ReadBacklogWindowAsync(db, workspace, task, actor, token) is not { } current ||
                !current.Authority.MayAnswer(current.Authority.Scope, actor) || !MatchesSource(intent, binding.Source) ||
                await ReadEngineeringSourceBaselineAsync(db, workspace, run, token) != binding.Source) return null;
            return (checkpoint.Inputs.Authority, current.Until);
        }
        if (!await IntentBindingIsCurrentAsync(db, intent, binding.Source, token)) return null;
        return intent.Imported ? await ReadBacklogWindowAsync(db, workspace, task, actor, token, intent)
            : (intent.DirectAuthority(), DateTimeOffset.MaxValue);
    }

    private static async Task<EngineeringPresentationBinding?> ReadPresentationBindingAsync(Session db,Guid workspace,
        Guid task,Guid actor,Guid run,EngineeringPresentationKind kind,StepInputAuthority authority,DateTimeOffset until,CancellationToken ct)
    {
        var job=await ReadAuthorityJobAsync(db,run,ct);
        var checkpoint=await ReadCheckpointEventAsync(db,run,false,ct);
        new JobCheckpoint(job,checkpoint,null,[]).Validate();
        string? reference=null;
        if (kind != EngineeringPresentationKind.Graph && checkpoint?.Inputs.EngineeringIntent is not null)
        {
            if (kind == EngineeringPresentationKind.Candidate && checkpoint.Inputs.EngineeringIntent.Intent.Imported)
            {
                // Imported review metadata uses the accepted staged candidate. The other views
                // retain the existing remote draft evidence and publication eligibility checks.
                reference = (await ReadEngineeringRunAsync(db, run, ct)).AcceptedIntegratedCandidate;
            }
            else
            {
                if (await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", ct) is not true)
                    return null;
                reference = await ReadCurrentRemoteDraftEvidenceAsync(db, run, ct);
            }
        }
        else if (kind!=EngineeringPresentationKind.Graph)
        {
            using var accepted=db.Command("""
                SELECT evidence_reference FROM accounting.settlement_events WHERE job_id=$1 AND terminal_confirmed
                AND starts_with(evidence_reference,'t04-candidate:') LIMIT 2
                """,Uuid(run));
            await using var rows=await accepted.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) return null;
            reference=rows.GetString(0);
            if (await rows.ReadAsync(ct)) return null;
        }
        var member = kind==EngineeringPresentationKind.Graph ? null : await CurrentMembershipAsync(db,workspace,actor,ct);
        var observationVersion = kind==EngineeringPresentationKind.Graph ? await SchedulingRevisionAsync(db,ct) : 0;
        return EngineeringPresentationBinding.Authorize(workspace,task,actor,run,kind,observationVersion,
            authority,job,checkpoint,member,reference,await DirectoryClockAsync(db,ct),until);
    }

    private static async Task<SchedulingStatus> ValidateEngineeringPresentationAsync(Session db,Guid actor,
        WorkspaceProjection.EngineeringRead presentation,CancellationToken ct)
    {
        var expected = presentation.Binding;
        if (expected.Actor!=actor) return SchedulingStatus.Denied;
        if (await ReadEngineeringPresentationWindowAsync(db,expected.Workspace,expected.TaskId,actor,expected.Run,ct, allowLocalBuild: expected.Kind == EngineeringPresentationKind.Graph) is not { } window) return SchedulingStatus.Denied;
        var actual=await ReadPresentationBindingAsync(db,expected.Workspace,expected.TaskId,actor,expected.Run,expected.Kind,window.Authority,window.Until,ct);
        if (actual is null) return SchedulingStatus.Denied;
        if (actual != expected) return SchedulingStatus.Conflict;
        if (expected.Kind != EngineeringPresentationKind.Candidate) return SchedulingStatus.Applied;

        var accepted = await ReadEngineeringRunAsync(db, expected.Run, ct);
        if (accepted.Current?.Inputs.EngineeringIntent is not { Intent.Imported: true } binding)
            return SchedulingStatus.Applied;
        return presentation.Candidate is { } candidate && expected.CandidateReference is { } reference &&
            await HasAcceptedImportedReviewAsync(db, accepted, binding, reference, candidate, ct)
            ? SchedulingStatus.Applied : SchedulingStatus.Denied;
    }
}
