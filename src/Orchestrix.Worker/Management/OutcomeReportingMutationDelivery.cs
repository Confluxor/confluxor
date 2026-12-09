using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed record ReportingRedaction(Guid Actor);
internal sealed record ReportingMutationBinding(ReportingEntry Entry, Guid Task, ReportingMutationKind Kind, ReportingEvidence? Evidence = null);

internal sealed record ReportingMutationResult(ReportingWriteResponse Response, ReportingMutationBinding? Binding = null)
{
    internal ReportingMutationResult(string status, long revision) : this(new ReportingWriteResponse(status, revision)) { }

    internal static ReportingMutationResult From(ReportingWriteStatus result, long expected, ReportingMutationBinding mutation) =>
        result is ReportingWriteStatus.Applied or ReportingWriteStatus.AlreadyApplied
            ? new(new ReportingWriteResponse(result.ToString(), mutation.Entry.Revision), mutation)
            : new(result.ToString(), expected);
}

public sealed partial class OutcomeReportingService
{
    internal bool HasDurableMutationReceipts() =>
        ReferenceEquals(scheduling, store) && store is IWorkspaceResourceObservations and IWorkspaceResponseDelivery;

    private bool MutationAuthority(SchedulingTransaction tx, ReportingWorkspace policy, Guid actor, ReportingMutationBinding binding)
    {
        if (!DeclarationCurrent() || policy.Workspace != binding.Entry.Workspace || Grant(policy, actor) is not { } grant)
            return false;
        if (binding.Kind == ReportingMutationKind.Redaction)
            return grant.Redact && Resource(tx, policy.Workspace, actor, binding.Task);

        if (binding.Evidence is not { } evidence || evidence.Signal.Actor != actor ||
            binding.Kind == ReportingMutationKind.Confirmation && !grant.Confirm ||
            binding.Kind == ReportingMutationKind.Annotation && !grant.Annotate ||
            evidence.Signal.Supersedes.HasValue && !grant.Correct ||
            !Retained(tx, policy, binding.Task) ||
            !Resource(tx, policy.Workspace, actor, binding.Task, evidence.TaskRevision) ||
            Registered(tx, policy.Workspace, binding.Task, evidence.Run) is not { } row ||
            row.Inputs.Authority.Scope.Revision != evidence.TaskRevision)
            return false;

        return binding.Kind != ReportingMutationKind.Confirmation || row.Inputs.Authority.Requester == actor ||
            tx.ReadBacklogItem(policy.Workspace, actor, binding.Task)?.Owner == actor;
    }

    internal async Task<IResult> DeliverMutationReceiptAsync(HttpContext context, Guid actor, ReportingMutationResult result,
        bool requireDurable, Func<bool> currentIdentity)
    {
        bool CurrentRecipient() => currentIdentity() && DeclarationCurrent();
        if (!CurrentRecipient()) return Results.Unauthorized();
        if (result.Binding is not { } mutation)
            return result.Response.Status == "Conflict" ? Results.Conflict() : Results.NotFound();
        var entry = mutation.Entry;
        if (Policy(entry.Workspace) is not { } policy) return Results.NotFound();
        var token = context.RequestAborted;
        try
        {
            // The post-commit snapshot independently reapplies the mutation's resource and role.
            // The actual database handoff subsequently joins that snapshot version to the exact committed event.
            if (scheduling is IWorkspaceResourceObservations observations && ReferenceEquals(scheduling, store) &&
                store is IWorkspaceResponseDelivery)
            {
                var observation = await observations.ObserveWorkspaceResourceAsync(Observe, token);
                if (!CurrentRecipient()) return Results.Unauthorized();
                if (observation.Value is not { } selected) return Results.NotFound();
                return await WorkspaceResponse.Write(context, store, actor,
                    new WorkspaceProjection.OutcomeMutationReceipt(entry, mutation.Task, mutation.Kind,
                        Hash(JsonSerializer.Serialize(policy, ReportingJson.Default.ReportingWorkspace)),
                        observation.SchedulerVersion, selected.ExpiresAt),
                    CurrentRecipient, result.Response, ReportingJson.Default.ReportingWriteResponse);
            }

            if (requireDurable || scheduling is IWorkspaceResourceObservations || store is IWorkspaceResponseDelivery)
                return Results.StatusCode(503);
            // Lightweight injected profiles preserve their existing response contract without a synthetic durable receipt.
            var committed = await store.ReadReportingAsync(entry.Workspace, token);
            if (!CurrentRecipient()) return Results.Unauthorized();
            if (!committed.Contains(entry) ||
                entry.Kind == ReportingEntryKind.Signal && committed.Any(row => row.Kind == ReportingEntryKind.Redaction && row.LogicalId == mutation.Task) ||
                Observe(await Current(token)) is null)
                return Results.NotFound();

            await BoundedResponseHandoff.WriteAsync(context,
                JsonSerializer.SerializeToUtf8Bytes(result.Response, ReportingJson.Default.ReportingWriteResponse), CurrentRecipient);
            return Results.Empty;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or PostgreSqlPersistenceException)
        {
            if (!context.Response.HasStarted) return Results.StatusCode(503);
            context.Abort();
            return Results.Empty;
        }

        WorkspaceResourceValue<bool>? Observe(SchedulingTransaction tx)
        {
            if (!CurrentRecipient() || !MutationAuthority(tx, policy, actor, mutation) ||
                tx.ReadBacklogItem(entry.Workspace, actor, mutation.Task) is not { } task)
                return null;
            var expiry = tx.Snapshot.WorkSources.SingleOrDefault(source => source.Registration.Key == task.Source)?.Checkpoint.FreshUntil;
            if (mutation.Kind != ReportingMutationKind.Redaction)
            {
                var first = tx.Snapshot.Clarifications.Where(row => row.Kind == ClarificationEventKind.Registered &&
                    row.Inputs.Authority.Scope.Workspace == entry.Workspace.ToString("D") &&
                    row.Inputs.Authority.Scope.Task == mutation.Task.ToString("D")).Min(row => row.RecordedAt);
                var retained = first.AddDays(policy.RetentionDays);
                if (expiry is null || retained < expiry) expiry = retained;
            }
            return new(true, expiry);
        }
    }
}
