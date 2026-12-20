using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBacklogAuthorityReader
{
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
}
