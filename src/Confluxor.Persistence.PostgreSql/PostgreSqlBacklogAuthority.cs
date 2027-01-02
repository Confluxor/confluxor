using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBacklogAuthorityReader, IImportedIssueReader
{
    public Task<ImportedIssue?> ReadImportedIssueAsync(Guid workspace, Guid task, Guid requester,
        EngineeringRunIntent? intent, CancellationToken token) =>
        UseAsync<ImportedIssue?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, false, ct);
            return await ReadAuthoritySourceAsync(db, task, ct) is { } source ? new(source.Registration.Key, source.Checkpoint,
                await MayReadIssueAsync(db, source, workspace, task, requester, intent, ct) ? source.Tasks[0].Issue : null) : null;
        }, token);

    /// <summary>Allows the owner or delegate of an imported task, who is still a reader of its source.</summary>
    private static async Task<bool> MayReadIssueAsync(Session db, WorkSourceState source, Guid workspace, Guid task,
        Guid requester, EngineeringRunIntent? intent, CancellationToken ct)
    {
        if (intent is not null && (intent.Workspace != workspace || intent.Task != task || intent.Principal != requester)) return false;
        var members = await ReadSourceMembersAsync(db, workspace, source, requester, ct);
        var now = await DirectoryClockAsync(db, ct);
        // An admitted Build keeps its authority after the copy's freshness ends. Other runs need a fresh copy.
        return intent is not null && SchedulingTransaction.ResolveAdmittedBuildSourceAuthority(intent, source, members, now) is not null ||
            SchedulingTransaction.ResolveBacklogAuthority(workspace, task, requester, source, members, now, intent) is not null;
    }

    /// <summary>Reading a whole source needs an administrator. Reading one issue needs authority over its own task.</summary>
    private static async Task<WorkSourceCheckpoint?> ReadDecisionCheckpointAsync(Session db, WorkSourceDecision decision, CancellationToken ct)
    {
        if (decision.Issue is not { } read)
            return await ReadWorkSourceCheckpointAsync(db, decision.Key, decision.Actor, decision.Binding, ct);
        return await ReadAuthoritySourceAsync(db, read.Task, ct) is { } source &&
            source.Registration.Key == decision.Key && source.Registration.Binding == decision.Binding &&
            source.Tasks[0].Issue.Id == read.Id &&
            await MayReadIssueAsync(db, source, decision.Key.Workspace, read.Task, decision.Actor, read.Intent, ct)
                ? source.Checkpoint : null;
    }

    public Task<StepInputAuthority?> ReadBacklogAuthorityAsync(Guid workspace, Guid task, Guid requester, CancellationToken token) =>
        UseAsync<StepInputAuthority?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, false, ct);
            return await ReadBacklogAuthorityAsync(db, workspace, task, requester, ct);
        }, token);

    private static async Task<StepInputAuthority?> ReadBacklogAuthorityAsync(Session db, Guid workspace, Guid task,
        Guid requester, CancellationToken ct) =>
        (await ReadBacklogWindowAsync(db,workspace,task,requester,ct))?.Authority;

    private static async Task<(StepInputAuthority Authority,DateTimeOffset Until)?> ReadBacklogWindowAsync(Session db, Guid workspace, Guid task,
        Guid requester, CancellationToken ct, EngineeringRunIntent? intent = null)
    {
        var source = await ReadAuthoritySourceAsync(db, task, ct);
        if (source is null || source.Registration.Key.Workspace != workspace || source.Checkpoint.FreshUntil is not { } until) return null;
        var members = await ReadSourceMembersAsync(db, workspace, source, requester, ct);
        var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
            ?? throw new InvalidOperationException("The database clock is unavailable."));
        return SchedulingTransaction.ResolveBacklogAuthority(workspace, task, requester, source, members, new DateTimeOffset(now), intent) is { } authority ? (authority,until) : null;
    }

    private static async Task<bool> ReadAdmittedBuildSourceAuthorityAsync(Session db, EngineeringRunIntent intent, CancellationToken token)
        => await ReadAdmittedBuildBacklogAuthorityAsync(db, intent, token) is not null;

    private static async Task<StepInputAuthority?> ReadAdmittedBuildBacklogAuthorityAsync(Session db, EngineeringRunIntent intent,
        CancellationToken token)
    {
        if (await ReadAuthoritySourceAsync(db, intent.Task, token) is not { } source ||
            source.Registration.Key.Workspace != intent.Workspace) return null;
        var members = await ReadSourceMembersAsync(db, intent.Workspace, source, intent.Principal, token);
        return SchedulingTransaction.ResolveAdmittedBuildSourceAuthority(intent, source, members,
            await DirectoryClockAsync(db, token));
    }

    public Task<BuildReasonCode?> ReadImportedBuildSourceRefusalAsync(EngineeringRunIntent intent, CancellationToken token) =>
        ReadEngineeringAsync<BuildReasonCode?>(async (db, ct) =>
            intent is { Imported: true, Policy.BuildPolicy: not null } &&
            (await ReadCheckpointEventAsync(db, intent.Run, false, ct))?.Inputs.EngineeringIntent?.Intent == intent &&
            await ReadEngineeringProjectAsync(db, intent.Workspace, intent.Principal, intent.Project, ct) is not null
                ? await ReadImportedBuildSourceRefusalAsync(db, intent.Workspace, intent.Task, intent.Principal,
                    intent.Policy.WorkSource, intent.TaskRevision, intent.TaskContentRevision, await DirectoryClockAsync(db, ct), ct)
                : null, token);

    private static async Task<BuildReasonCode?> ReadImportedBuildSourceRefusalAsync(Session db, Guid workspace, Guid task,
        Guid requester, WorkSourceKey? expectedSource, string expectedRevision, string? pinnedContent,
        DateTimeOffset now, CancellationToken token)
    {
        if (expectedSource is null || await ReadAuthoritySourceAsync(db, task, token) is not { } source ||
            source.Registration.Key != expectedSource) return null;
        var members = await ReadSourceMembersAsync(db, workspace, source, requester, token);
        return SchedulingTransaction.DiagnoseImportedBuildSource(workspace, task, requester, source, members,
            now, expectedRevision, pinnedContent);
    }
}
