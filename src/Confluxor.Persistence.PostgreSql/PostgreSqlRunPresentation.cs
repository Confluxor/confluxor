using System.Collections.Immutable;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Observability;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceRunHistoryPageReader
{
    public Task<WorkspaceRunPresentation?> ReadWorkspaceRunPresentationAsync(Guid workspace,Guid task,Guid actor,Guid run,bool history,
        CancellationToken token) => ReadWorkspaceRunProjectionAsync(workspace,task,actor,run,history,null,token);

    public Task<WorkspaceRunPresentation?> ReadWorkspaceRunPageAsync(Guid workspace,Guid task,Guid actor,Guid run,
        WorkspaceRunHistoryPage page,CancellationToken token) => page.Valid
        ? ReadWorkspaceRunProjectionAsync(workspace,task,actor,run,true,page,token)
        : throw new ArgumentOutOfRangeException(nameof(page));

    private Task<WorkspaceRunPresentation?> ReadWorkspaceRunProjectionAsync(Guid workspace,Guid task,Guid actor,Guid run,
        bool history,WorkspaceRunHistoryPage? page,CancellationToken token) => ReadEngineeringAsync<WorkspaceRunPresentation?>(async (db,ct)=>
    {
        var status=await ReadRunStatusAsync(db, workspace, task, actor, run, ct, includeImportedCandidate: !history);
        if (status==null) return null;
        var grant=WorkspaceRunObservation.Bind(workspace,task,actor,run,status,history ? await RunHistoryVersionAsync(db,run,ct) : null);
        if (grant==null || history && grant.HistoryVersion==null) return null;
        if (!history) return new(grant,status,[]);
        grant=grant with { Page=page };
        var limit=page?.Limit ?? WorkspaceRunHistoryPage.MaximumUnpagedRows;
        // Historical responses disclose only these six fields. The immutable job/version index orders the rows.
        using var command=db.Command("""
            SELECT event_id,job_version,event_kind,(payload->>'RecordedAt')::timestamptz,
                   (payload->>'Actor')::uuid,CASE WHEN octet_length(payload#>>'{Inputs,Authority,Scope,Revision}') <= $4
                        THEN payload#>>'{Inputs,Authority,Scope,Revision}' END,
                   octet_length(payload#>>'{Inputs,Authority,Scope,Revision}')
            FROM orchestration.clarification_events WHERE job_id=$1 AND job_version>$2 ORDER BY job_version LIMIT $3
            """,Uuid(run),Big(page?.AfterVersion ?? 0),Int(page==null ? limit+1 : limit),Int(WorkspaceRunHistoryPage.MaximumWireBytes/6));
        await using var rows=await command.ExecuteReaderAsync(ct);
        var events=ImmutableArray.CreateBuilder<WorkspaceRunHistoryEvent>();
        long wireBudget=2;
        while (await rows.ReadAsync(ct))
        {
            // Bound retained strings and escaped JSON before materializing the next version.
            if (rows.IsDBNull(5) || rows.IsDBNull(6) || events.Count>=limit ||
                (wireBudget+=256L+6L*rows.GetInt32(6))>WorkspaceRunHistoryPage.MaximumWireBytes)
                throw new OperationalQueryCapacityException();
            var kind=(ClarificationEventKind)rows.GetInt16(2);
            if (!Enum.IsDefined(kind)) throw new InvalidDataException("Unknown run history event.");
            events.Add(new(rows.GetGuid(0),rows.GetInt64(1),kind,rows.GetFieldValue<DateTimeOffset>(3),
                rows.IsDBNull(4) ? null : rows.GetGuid(4),rows.GetString(5)));
        }
        if (page==null && (events.Count==0 || events[^1].Version!=grant.HistoryVersion)) return null;
        return new(grant,status,events.ToImmutable());
    },token);

    private static async Task<long?> RunHistoryVersionAsync(Session db,Guid run,CancellationToken ct)
    {
        using var cmd=db.Command("SELECT job_version FROM orchestration.clarification_events WHERE job_id=$1 ORDER BY job_version DESC LIMIT 1",Uuid(run));
        return await cmd.ExecuteScalarAsync(ct) as long?;
    }

    private static async Task<SchedulingStatus> ValidateWorkspaceRunAsync(Session db,Guid actor,WorkspaceRunObservation expected,CancellationToken ct)
    {
        if (actor!=expected.Actor) return SchedulingStatus.Denied;
        var current=await ReadRunStatusAsync(db, expected.Workspace, expected.TaskId, actor, expected.Run, ct,
            includeImportedCandidate: expected.ImportedCandidateAuthorized);
        if (current==null) return SchedulingStatus.Denied;
        var head=expected.HistoryVersion.HasValue ? await RunHistoryVersionAsync(db,expected.Run,ct) : null;
        var actual=WorkspaceRunObservation.Bind(expected.Workspace,expected.TaskId,actor,expected.Run,current,head);
        return actual==null ? SchedulingStatus.Denied : actual with {Page=expected.Page}==expected ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }
}
