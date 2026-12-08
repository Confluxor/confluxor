using Microsoft.AspNetCore.Http;

namespace Orchestrix.Worker.Management;

public sealed class ManagementApi(QueueState queue, ManagementAccess access, bool admissionEnabled)
{
    public ManagementApi(QueueState queue, ManagementAccess access) : this(queue, access, true) { }
    internal Guid? Deployment { get; init; }
    internal string? PolicyDigest { get; init; }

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
