using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringPresentationReader
{
    public Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, CancellationToken token) =>
        ReadEngineeringAsync<EngineeringPresentationRows?>(async (db,ct) =>
        {
            var authority = await ReadBacklogAuthorityAsync(db,workspace,task,actor,ct);
            if (authority?.Requester!=actor) return null;
            var binding = await ReadPresentationBindingAsync(db,workspace,task,actor,run,kind,authority,ct);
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
            return new(binding,authority,snapshot);
        },token);

    private static async Task<EngineeringPresentationBinding?> ReadPresentationBindingAsync(Session db,Guid workspace,
        Guid task,Guid actor,Guid run,EngineeringPresentationKind kind,StepInputAuthority authority,CancellationToken ct)
    {
        var job=await ReadAuthorityJobAsync(db,run,ct);
        var checkpoint=await ReadCheckpointEventAsync(db,run,false,ct);
        new JobCheckpoint(job,checkpoint,null,[]).Validate();
        string? reference=null;
        if (kind!=EngineeringPresentationKind.Graph)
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
            authority,job,checkpoint,member,reference,await DirectoryClockAsync(db,ct));
    }

    private static async Task<SchedulingStatus> ValidateEngineeringPresentationAsync(Session db,Guid actor,
        EngineeringPresentationBinding expected,CancellationToken ct)
    {
        if (expected.Actor!=actor) return SchedulingStatus.Denied;
        var authority=await ReadBacklogAuthorityAsync(db,expected.Workspace,expected.TaskId,actor,ct);
        if (authority==null) return SchedulingStatus.Denied;
        var actual=await ReadPresentationBindingAsync(db,expected.Workspace,expected.TaskId,actor,expected.Run,expected.Kind,authority,ct);
        return actual==null ? SchedulingStatus.Denied : actual==expected ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }
}
