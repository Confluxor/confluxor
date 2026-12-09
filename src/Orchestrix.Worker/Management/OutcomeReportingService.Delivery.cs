using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

public sealed partial class OutcomeReportingService
{
    internal bool DeclarationCurrent() => configuration.CurrentDeclaration?.Invoke() != false;

    internal async Task<IResult> DeliverReportAsync(HttpContext context, Guid workspace, Guid actor, string scope,
        Guid? subject, DateOnly? week, bool requireDurable, Func<bool> currentIdentity, Func<Task<byte[]?>> select)
    {
        var policy = Policy(workspace);
        bool CurrentRecipient() => currentIdentity() && DeclarationCurrent();
        if (!CurrentRecipient()) return Results.Unauthorized();
        if (policy is null) return Results.NotFound();
        if (requireDurable && scope is ("aggregate" or "export") && store is not Orchestrix.Core.Observability.IReportingReleaseStorage)
            return Results.StatusCode(503);
        var token = context.RequestAborted;
        try
        {
            if (scheduling is IWorkspaceResourceObservations observations && ReferenceEquals(scheduling, store) &&
                store is IWorkspaceResponseDelivery delivery)
            {
                var observed = await observations.ObserveWorkspaceResourceAsync(Observe, token);
                if (!CurrentRecipient()) return Results.Unauthorized();
                if (observed.Value is not { } value) return Results.NotFound();
                var bytes = await select();
                if (!CurrentRecipient()) return Results.Unauthorized();
                if (bytes == null) return Results.NotFound();
                if (bytes.Length > 16 * 1024 * 1024) return Results.StatusCode(503);
                var binding = new WorkspaceProjection.OutcomeReport(workspace, scope, subject, week,
                    observed.SchedulerVersion, value.ExpiresAt);
                var status = await delivery.DeliverCheckedResponseAsync(actor, binding, bytes, CurrentRecipient,
                    (current, ct) => BoundedResponseHandoff.WriteAsync(context, bytes, current, ct), token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return status switch
                {
                    SchedulingStatus.Applied => Results.Empty,
                    SchedulingStatus.Conflict => Results.Conflict(),
                    SchedulingStatus.Deferred => Results.StatusCode(503),
                    _ => Results.NotFound()
                };
            }
            if (requireDurable || scheduling is IWorkspaceResourceObservations || store is IWorkspaceResponseDelivery)
                return Results.StatusCode(503);
            var payload = await select();
            if (!CurrentRecipient()) return Results.Unauthorized();
            if (payload == null) return Results.NotFound();
            await BoundedResponseHandoff.WriteAsync(context, payload, CurrentRecipient, token);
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
            var allowed = scope switch
            {
                "task" => subject is { } task && TaskReader(tx, policy, actor, task),
                "export" => policy.ExportEnabled && Grant(policy,actor)?.Export == true && Allowed(tx,policy,actor,"aggregate",null),
                "financial" or "self" => Allowed(tx,policy,actor,"self",actor),
                _ => Allowed(tx,policy,actor,scope,subject)
            };
            if (!allowed) return null;
            return new(true, ReportingSourceExpiry(tx, policy, week));
        }
    }

    private DateTimeOffset? ReportingSourceExpiry(SchedulingTransaction tx, ReportingWorkspace policy, DateOnly? week)
    {
        var applicationTime = clock.GetUtcNow();
        var earliestObservation = applicationTime < tx.TransactionTime ? applicationTime : tx.TransactionTime;
        // Capture the earliest time any currently eligible task, source, or report week could expire.
        // A scheduler revision change, including a signal, redaction or prune, invalidates this selection.
        var registrations = tx.Snapshot.Clarifications.Where(row => row.Kind == ClarificationEventKind.Registered &&
            row.Inputs.Authority.Scope.Workspace == policy.Workspace.ToString("D"));
        var deadlines = registrations.Select(row => (DateTimeOffset?)row.RecordedAt.AddDays(policy.RetentionDays))
            .Concat(tx.Snapshot.WorkSources.Where(source => source.Registration.Key.Workspace == policy.Workspace)
                .Select(source => source.Checkpoint.FreshUntil));
        if (week is { } from && from <= DateOnly.FromDateTime(applicationTime.UtcDateTime))
            deadlines = deadlines.Append(new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)).AddDays(policy.RetentionDays));
        return deadlines.Where(at => at >= earliestObservation).Min();
    }
}
