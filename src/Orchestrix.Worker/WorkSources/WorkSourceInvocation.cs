using System.Diagnostics;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.WorkSources;

internal sealed class WorkSourceInvocationDenied : Exception;
internal sealed class WorkSourceInvocationUnconfirmed(Exception cause) : Exception("Source transport handoff was not confirmed.", cause);

internal sealed class WorkSourceInvocation(IWorkSourceInvocationStorage storage, WorkSourceDecision decision,
    WorkSourceCheckpoint checkpoint, Func<bool> current, Func<IDisposable>? holdEpoch)
{
    private int sends;
    private int startedEffect;

    internal bool HasStarted => Volatile.Read(ref startedEffect) != 0;

    internal void PrepareRequest()
    {
        // GitHub can make three separately fenced requests per page.
        if (Interlocked.Increment(ref sends) > 3 || !current()) throw new WorkSourceInvocationDenied();
    }

    internal async Task WriteAsync(Action write, CancellationToken token)
    {
        var custodyStart = Stopwatch.GetTimestamp();
        try
        {
            if (!await storage.WriteWorkSourceInvocationAsync(decision, checkpoint, current, ct =>
            {
                using var lease = HoldEpoch();
                ct.ThrowIfCancellationRequested();
                if (!current() || Stopwatch.GetElapsedTime(custodyStart) >= WorkSourceDecision.InvocationWindow)
                    throw new WorkSourceInvocationDenied();
                Volatile.Write(ref startedEffect, 1);
                write();
            }, token))
                throw new WorkSourceInvocationDenied();
        }
        catch (Exception error) when (error is not WorkSourceInvocationDenied)
        {
            throw new WorkSourceInvocationUnconfirmed(error);
        }
    }

    internal async Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> send, CancellationToken token)
    {
        PrepareRequest();
        var used = 0;
        var abandoned = 0;
        Task<T>? started = null;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<T>? pending;
        try
        {
            pending = await storage.BeginWorkSourceInvocationAsync(decision, checkpoint, current, Launch, token);
        }
        catch (Exception error) when (error is not WorkSourceInvocationDenied)
        {
            // If the scheduler connection drops after launch, retain uncertain evidence and
            // cancel the in-flight request. Never invoke the callback a second time.
            Volatile.Write(ref abandoned, 1);
            await operation.CancelAsync();
            Discard();
            throw new WorkSourceInvocationUnconfirmed(error);
        }
        return await (pending ?? throw new WorkSourceInvocationDenied());

        Task<T> Launch(CancellationToken launch)
        {
            using var cutoff = launch.UnsafeRegister(static state => _ = ((CancellationTokenSource)state!).CancelAsync(), operation);
            using var lease = HoldEpoch();
            launch.ThrowIfCancellationRequested();
            operation.Token.ThrowIfCancellationRequested();
            if (!current() || Interlocked.Exchange(ref used, 1) != 0) throw new WorkSourceInvocationDenied();
            Volatile.Write(ref startedEffect, 1);
            var pending = send(operation.Token);
            Volatile.Write(ref started, pending);
            if (Volatile.Read(ref abandoned) != 0) Discard();
            return pending;
        }

        void Discard()
        {
            var pending = Interlocked.Exchange(ref started, null);
            if (pending != null) _ = ReleaseAsync(pending);
        }
    }

    private IDisposable? HoldEpoch()
    {
        try { return holdEpoch?.Invoke(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new WorkSourceInvocationDenied();
        }
    }

    private static async Task ReleaseAsync<T>(Task<T> pending)
    {
        try
        {
            if (await pending is IDisposable result) result.Dispose();
        }
        catch { /* The operation's owner records the failure; this path only reclaims a late response. */ }
    }
}
