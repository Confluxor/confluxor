using System.Diagnostics;

namespace Confluxor.Core.Observability;

/// <summary>Only engine-defined operations and opaque business identifiers enter the instrument.</summary>
public enum EngineOperation
{
    Admission, WorkerExecution, WorkerAcquisition, Routing, Stage, ProviderAcquisition,
    Inference, ContextAssembly, ContextRetrieval, ManagedTool, Verification, Candidate,
    IndependentReview, Settlement, Reconciliation, PublicationPreparation, Recovery
}

public static class EngineTrace
{
    public const string SourceName = "Confluxor.Engineering";
    // A deferred span can carry its original Stopwatch timestamp to in-process listeners.
    public const string MonotonicStartProperty = "confluxor.monotonic";
    private static readonly ActivitySource Source = new(SourceName, "1");

    public static void TransportFailed()
    {
        if (Activity.Current is { Source.Name: SourceName, OperationName: nameof(EngineOperation.Inference) } span)
            span.SetTag("confluxor.transport.failed", true);
    }

    public static Activity? Start(EngineOperation operation, Guid? job = null, Guid? workspace = null,
        Guid? task = null, Guid? dispatch = null, string? admissionTraceParent = null)
    {
        if (!Source.HasListeners()) return null;
        ActivityLink[]? links = admissionTraceParent is { Length: 55 } parent &&
            ActivityContext.TryParse(parent, null, out var context) ? [new(context)] : null;
        var parentSpan = Activity.Current;
        var span = links is null ? Source.StartActivity(operation.ToString(), ActivityKind.Internal) :
            Source.StartActivity(operation.ToString(), ActivityKind.Internal, parentSpan?.Context ?? default,
                tags: null, links: links);
        if (span is null) return null;
        SetIdentifiers(span, parentSpan, job, workspace, task, dispatch);
        return span;
    }

    internal static Activity? StartRecovery(long probeStarted)
    {
        var parent = Activity.Current;
        var span = Source.CreateActivity(nameof(EngineOperation.Recovery), ActivityKind.Internal);
        if (span is null) return null;
        span.SetStartTime(DateTime.UtcNow - Stopwatch.GetElapsedTime(probeStarted));
        span.SetCustomProperty(MonotonicStartProperty, probeStarted);
        span.Start();
        SetIdentifiers(span, parent, null, null, null, null);
        return span;
    }

    private static void SetIdentifiers(Activity span, Activity? parentSpan, Guid? job, Guid? workspace,
        Guid? task, Guid? dispatch)
    {
        if (parentSpan?.Source == Source)
        {
            job ??= parentSpan.GetTagItem("confluxor.job") as Guid?;
            workspace ??= parentSpan.GetTagItem("confluxor.workspace") as Guid?;
            task ??= parentSpan.GetTagItem("confluxor.task") as Guid?;
            dispatch ??= parentSpan.GetTagItem("confluxor.dispatch") as Guid?;
        }
        if (job.HasValue) span.SetTag("confluxor.job", job.Value);
        if (workspace.HasValue) span.SetTag("confluxor.workspace", workspace.Value);
        if (task.HasValue) span.SetTag("confluxor.task", task.Value);
        if (dispatch.HasValue) span.SetTag("confluxor.dispatch", dispatch.Value);
    }
}
