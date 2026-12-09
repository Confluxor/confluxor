using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace Orchestrix.Worker.Management;

public sealed class ManagementApi(QueueState queue, ManagementAccess access, bool admissionEnabled)
{
    public ManagementApi(QueueState queue, ManagementAccess access) : this(queue, access, true) { }
    internal Guid? Deployment { get; init; }
    internal string? PolicyDigest { get; init; }

    internal CredentialEpochFence? Epoch { get; init; }

    // Submit permission includes status read. Reauthorize this separate disclosure at
    // the server handoff even if an earlier admission or telemetry observation succeeded.
    internal async Task<IResult> Deliver(HttpContext context, IResult result, Action? observed = null)
    {
        if (result is not IValueHttpResult { Value: { } payload }) return result;
        var wire = DiagnosticReceiptJson.Default.GetTypeInfo(payload.GetType());
        if (wire is null) return Results.StatusCode(503);
        return await DeliverBytes(context, () => JsonSerializer.SerializeToUtf8Bytes(payload, wire),
            (result as IStatusCodeHttpResult)?.StatusCode ?? 200, observed: observed);
    }

    internal int ReaderStatus(HttpContext context) => access.Authorize(context.Request.Headers.Authorization, submit: false);

    internal async Task<IResult> DeliverBytes(HttpContext context, Func<byte[]> serialize, int status = 200,
        string contentType = "application/json; charset=utf-8", Func<bool>? sourceCurrent = null, Action? observed = null)
    {
        bool Recipient() => Epoch?.Current() != false && ReaderStatus(context) == 200 && sourceCurrent?.Invoke() != false;
        try
        {
            using var lease = Epoch?.HoldDiagnosticOperation();
            if (!Recipient()) return Results.StatusCode(503);
            var bytes = serialize();
            context.Response.StatusCode = status;
            await BoundedResponseHandoff.WriteAsync(context, bytes, Recipient, contentType: contentType);
            observed?.Invoke();
            return Results.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            if (!context.Response.HasStarted) return Results.StatusCode(503);
            context.Abort();
            return Results.Empty;
        }
    }

    public IResult Health() => Results.StatusCode(queue.Ready ? 200 : 503);

    public IResult Status(string? authorization, Guid id)
    {
        var code = access.Authorize(authorization, submit: false);
        if (code != 200) return Results.StatusCode(code);
        return queue.Find(id) is { } found ? Results.Json(found) : Results.NotFound();
    }

    public IResult Submit(string? authorization, Guid id, long? contentLength, bool hasTransferEncoding)
    {
        var code = access.Authorize(authorization, submit: true);
        if (code != 200) return Results.StatusCode(code);
        if (!admissionEnabled) return Results.StatusCode(503);
        if (contentLength > 0 || hasTransferEncoding) return Results.BadRequest();
        try
        {
            code = queue.Submit(id, QueueActor.ManagementSubmitter, Deployment, PolicyDigest);
        }
        catch (IOException)
        {
            return Results.StatusCode(503);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(503);
        }

        return code is 200 or 202
            ? Results.Json(queue.Find(id), statusCode: code)
            : Results.StatusCode(code);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TaskReceipt))]
[JsonSerializable(typeof(DiagnosticTaskTelemetry))]
[JsonSerializable(typeof(DiagnosticOperations))]
internal partial class DiagnosticReceiptJson : JsonSerializerContext;
