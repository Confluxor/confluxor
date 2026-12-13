using System.Diagnostics;
using Confluxor.Core.Observability;

using var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == EngineTrace.SourceName,
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
};
ActivitySource.AddActivityListener(listener);
var job = Guid.NewGuid();
var workspace = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var admission = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true);
var header = $"00-{admission.TraceId}-{admission.SpanId}-01";
using (var parent = Start(EngineOperation.WorkerExecution, workspace, job))
{
    using (var resumed = EngineTrace.Start(EngineOperation.Inference, dispatch: dispatch, admissionTraceParent: header)!)
    {
        var linked = resumed.Links.Single().Context;
        Require(resumed.ParentSpanId == parent.SpanId && resumed.TraceId == parent.TraceId &&
            linked.TraceId == admission.TraceId && linked.SpanId == admission.SpanId &&
            Equals(resumed.GetTagItem("confluxor.workspace"), workspace) &&
            Equals(resumed.GetTagItem("confluxor.job"), job) && Equals(resumed.GetTagItem("confluxor.dispatch"), dispatch),
            "Resumed inference must link the persisted admission and preserve its current native parent and scope.");
    }
    Console.WriteLine("PASS persisted admission link preserves the current scoped parent");
    using (var rejected = EngineTrace.Start(EngineOperation.Stage, admissionTraceParent: new string('q', 55))!)
        Require(!rejected.Links.Any() && rejected.ParentSpanId == parent.SpanId,
            "A malformed persisted trace header must not forge an admission link or detach from its parent.");
    Console.WriteLine("PASS malformed historical correlation does not introduce a fabricated link");
    using (var stage = Start(EngineOperation.Stage))
    {
        EngineTrace.TransportFailed();
        Require(stage.GetTagItem("confluxor.transport.failed") is null,
            "A non-inference stage must not acquire a provider transport failure.");
    }
    using (var inference = Start(EngineOperation.Inference))
    {
        EngineTrace.TransportFailed();
        Require(inference.GetTagItem("confluxor.transport.failed") is true &&
            parent.GetTagItem("confluxor.transport.failed") is null,
            "Transport failure belongs to the current exact inference span.");
    }
    Console.WriteLine("PASS provider transport failure is attributed only to exact inference span");
}
using (var ambient = new Activity("external").Start())
{
    ambient.SetTag("confluxor.workspace", workspace);
    ambient.SetTag("confluxor.job", job);
    ambient.SetTag("confluxor.dispatch", dispatch);
    EngineTrace.TransportFailed();
    using var independent = Start(EngineOperation.Inference);
    Require(independent.ParentSpanId == ambient.SpanId && independent.GetTagItem("confluxor.workspace") is null &&
        independent.GetTagItem("confluxor.job") is null && independent.GetTagItem("confluxor.dispatch") is null &&
        ambient.GetTagItem("confluxor.transport.failed") is null,
        "Foreign ambient context may correlate, but must be unable to supply product scope or provider failures.");
}
Console.WriteLine("PASS foreign ambient telemetry cannot supply workspace, job or dispatch authority");
Console.WriteLine("V04 trace correlation: 4 passed, 0 failed, 0 skipped.");

static Activity Start(EngineOperation operation, Guid? workspace = null, Guid? job = null) =>
    EngineTrace.Start(operation, job, workspace) ?? throw new InvalidOperationException("The required trace was not emitted.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
