using Microsoft.Extensions.Hosting;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

await RunAsync(graceful: true);
await RunAsync(graceful: false);
Console.WriteLine("Engineering drain: 2 passed, 0 failed, 0 skipped.");
return;

static async Task RunAsync(bool graceful)
{
    const int workers = 2;
    var storage = new BlockingProbe(workers);
    var workflow = new EngineeringWorkflowService(storage, null!, null!, null!, null!, TimeProvider.System);
    var type = typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.EngineeringPump", true)!;
    using var pump = (BackgroundService)Activator.CreateInstance(type, workflow, TimeSpan.FromMilliseconds(1), workers, null)!;
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    await pump.StartAsync(deadline.Token);
    await storage.Entered.Task.WaitAsync(deadline.Token);
    var stop = pump.StopAsync(deadline.Token);
    Require(!workflow.Controls.AdmissionEnabled && !workflow.Controls.DispatchEnabled &&
        !workflow.Controls.PublicationEnabled, "stop fences all new engineering effects");
    Require(!stop.IsCompleted && storage.Cancelled == 0, "existing iterations receive a grace window");
    if (graceful) storage.Complete.TrySetResult();
    await stop.WaitAsync(deadline.Token);
    await pump.ExecuteTask!.WaitAsync(deadline.Token);
    Require(storage.Calls == workers, "stopping never starts another engineering iteration");
    Require(storage.Cancelled == (graceful ? 0 : workers), "both workers drain or both are cancelled at the bound");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class BlockingProbe(int workers) : IAtomicSchedulingStorage, IEngineeringPollReader
{
    private int calls, cancelled;
    public int Calls => Volatile.Read(ref calls);
    public int Cancelled => Volatile.Read(ref cancelled);
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<(bool Expired, bool Eligible)> ProbeEngineeringPollAsync(CancellationToken token)
    {
        if (Interlocked.Increment(ref calls) == workers) Entered.TrySetResult();
        try { await Complete.Task.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref cancelled);
            throw;
        }
        return (false, false);
    }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This storage has only a blocked discovery probe.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This storage has only a blocked discovery probe.");
}
