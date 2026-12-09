using Microsoft.AspNetCore.Http;

namespace Orchestrix.Worker.Management;

/// <summary>Begin and finish a bounded local HTTP handoff while the caller holds resource
/// authority. A stalled client is disconnected before the caller releases its grant.</summary>
internal static class BoundedResponseHandoff
{
    internal sealed class AuthorityWithdrawnBeforeStart() : IOException("Response authority was withdrawn before start.");

    internal static async Task WriteAsync(HttpContext context, ReadOnlyMemory<byte> bytes, Func<bool> currentIdentity,
        CancellationToken authority = default, TimeSpan? maximumDuration = null,
        string contentType = "application/json; charset=utf-8", bool reportPreStartDenial = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, authority);
        deadline.CancelAfter(maximumDuration ?? TimeSpan.FromMilliseconds(750));
        var token = deadline.Token;
        // A caller may journal a known refusal while the response is still untouched.
        if (reportPreStartDenial && !currentIdentity()) throw new AuthorityWithdrawnBeforeStart();
        try
        {
            if (!reportPreStartDenial) RequireIdentity();
            context.Response.ContentType = contentType;
            context.Response.ContentLength = bytes.Length;
            // Kestrel exposes its own response pipe after StartAsync. No custom awaitable
            // write can defer the actual copy beyond the authority check.
            await context.Response.StartAsync(token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var writer = context.Response.BodyWriter;
            while (!bytes.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(bytes.Length, 64 * 1024);
                bytes[..count].CopyTo(writer.GetMemory(count));
                RequireIdentity();
                writer.Advance(count);
                var flush = await writer.FlushAsync(token).AsTask().WaitAsync(token);
                if (flush.IsCanceled || flush.IsCompleted) throw new IOException("Response handoff is uncertain.");
                bytes = bytes[count..];
            }
        }
        catch
        {
            context.Abort();
            throw;
        }
        void RequireIdentity()
        {
            if (!currentIdentity()) throw new IOException("Identity authority was withdrawn during response delivery.");
        }
    }
}
