using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed record CreditMutationResult(SchedulingStatus Status, ClientCreditReceipt? Receipt = null, MemberCreditEvent? Entry = null);

internal static class WorkspaceFinancialDelivery
{
    internal static Task<IResult> BalanceAsync(HttpContext context, IAtomicSchedulingStorage storage, Guid workspace,
        Guid actor, Guid member, bool named, Func<bool> current) => DeliverAsync(context, storage, actor, current, async (source, token) =>
    {
        var selected = await ObserveAsync(storage, source, tx =>
            Allowed(tx, workspace, actor, named, member) && tx.FindMembership(workspace, member) is not null
                ? new WorkspaceResourceValue<ClientBalance>(new(CreditVersion(tx, workspace, member),
                    tx.ReadMemberCredit(workspace, actor, member)))
                : null, token);
        return selected.Value is { } value
            ? new Selection<ClientBalance>(new WorkspaceProjection.Finance.Balance(workspace, member, named, selected.SchedulerVersion), value.Data)
            : null;
    }, ClientApiJson.Default.ClientBalance);

    internal static Task<IResult> CreditReceiptAsync(HttpContext context, IAtomicSchedulingStorage storage, Guid workspace,
        Guid actor, Guid member, long previousVersion, CreditMutationResult result, Func<bool> current) =>
        DeliverAsync(context, storage, actor, current, async (source, token) =>
    {
        if (result.Receipt is not { } receipt || source is not null && result.Entry is null) return null;
        var selected = await ObserveAsync(storage, source, tx =>
        {
            if (!Allowed(tx, workspace, actor, true, member) || !tx.IsActiveMember(workspace, member))
                return null;
            var ledger = tx.Snapshot.MemberCreditEvents.Where(row => row.Workspace == workspace && row.Member == member).ToArray();
            if (ledger.LongLength != receipt.Version || tx.ReadMemberCredit(workspace, actor, member) != receipt.After)
                return null;
            if (result.Entry is { } entry && (previousVersion < 0 || previousVersion >= ledger.LongLength ||
                ledger[previousVersion] != entry))
                return null;
            return new WorkspaceResourceValue<ClientCreditReceipt>(receipt);
        }, token);
        return selected.Value is not { } value ? null : new Selection<ClientCreditReceipt>(
            result.Entry is not { } recorded ? null :
                new WorkspaceProjection.Finance.CreditReceipt(recorded, previousVersion, receipt.Version, receipt.Replayed,
                    selected.SchedulerVersion), value.Data);
    }, ClientApiJson.Default.ClientCreditReceipt);

    internal static Task<IResult> ActivityAsync(HttpContext context, IAtomicSchedulingStorage storage, MemberActivityReports reports,
        Guid workspace, Guid actor, Guid? member, bool namedOrAggregate, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        Func<bool> current) => DeliverAsync(context, storage, actor, current, async (source, token) =>
    {
        var snapshot = await ObserveAsync(storage, source, tx => Allowed(tx, workspace, actor, namedOrAggregate, member)
            ? new WorkspaceResourceValue<SchedulingSnapshot>(tx.Snapshot) : null, token);
        if (snapshot.Value is not { } value || !current()) return null;

        if (await reports.ProjectAsync(value.Data, workspace, actor, member, fromUtc, toUtc, token) is not { } observed)
            return null;
        if (source is null && !Allowed(SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), TimeProvider.System),
            workspace, actor, namedOrAggregate, member))
            return null;

        return new Selection<MemberActivityReport>(new WorkspaceProjection.Finance.Activity(workspace, member, namedOrAggregate,
            fromUtc, toUtc, snapshot.SchedulerVersion, observed.Executions), observed.Report);
    }, LegacyCreditJson.Default.MemberActivityReport);

    internal static long CreditVersion(SchedulingTransaction tx, Guid workspace, Guid member) =>
        tx.Snapshot.MemberCreditEvents.LongCount(entry => entry.Workspace == workspace && entry.Member == member);

    private static bool Allowed(SchedulingTransaction tx, Guid workspace, Guid actor, bool admin, Guid? member) =>
        tx.FindMembership(workspace, actor) is { Status: MembershipStatus.Active } membership &&
        (admin ? membership.Role == WorkspaceRole.Administrator : member == actor);

    private static async Task<WorkspaceResourceObservation<T>> ObserveAsync<T>(IAtomicSchedulingStorage storage,
        IWorkspaceResourceObservations? source, Func<SchedulingTransaction, WorkspaceResourceValue<T>?> select, CancellationToken token)
    {
        if (source is not null) return await source.ObserveWorkspaceResourceAsync(select, token);
        return new(0, select(SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), TimeProvider.System)));
    }

    private static async Task<IResult> DeliverAsync<T>(HttpContext context, IAtomicSchedulingStorage storage, Guid actor,
        Func<bool> current, Func<IWorkspaceResourceObservations?, CancellationToken, Task<Selection<T>?>> select, JsonTypeInfo<T> wire)
    {
        context.Response.Headers.CacheControl = "no-store";
        var source = storage as IWorkspaceResourceObservations;
        var durable = storage is IWorkspaceResponseDelivery;
        if (durable != (source is not null) || source is null && storage is IWorkspaceMembersPageReader)
            return Results.StatusCode(503);
        var token = context.RequestAborted;
        try
        {
            if (!current() || await select(source, token) is not { } selected || !current())
                return Results.NotFound();
            if (durable && selected.Projection is { } projection)
            {
                var result = await WorkspaceResponse.Write(context, storage, actor, projection, current, selected.Body, wire);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return result;
            }
            if (durable) return Results.NotFound();

            // Standalone fixtures retain their wire shape and still check request identity at the actual response boundary.
            await BoundedResponseHandoff.WriteAsync(context, JsonSerializer.SerializeToUtf8Bytes(selected.Body, wire), current);
            return Results.Empty;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or PostgreSqlPersistenceException)
        {
            if (!context.Response.HasStarted) return Results.StatusCode(503);
            context.Abort();
            return Results.Empty;
        }
    }

    private sealed record Selection<T>(WorkspaceProjection.Finance? Projection, T Body);
}
