using Microsoft.Extensions.Hosting;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

internal static class EnrolledCheckout
{
    internal static async Task<int> Run(string action, PostgreSqlConnectionOptions options, string password)
    {
        var marker = Environment.GetEnvironmentVariable("ORX_FIXTURE_EPOCH") ?? throw new InvalidOperationException();
        var approved = Environment.GetEnvironmentVariable("ORX_FIXTURE_EPOCH_SHA256") ?? throw new InvalidOperationException();
        var epoch = new CredentialEpochFence(marker, approved);
        await using var source = PostgreSqlRuntimeEpoch.Create(options, password, epoch);
        var store = new PostgreSqlOrchestrationPersistence(source);
        try { await using var raw = await source.OpenConnectionAsync(); return 3; }
        catch (InvalidOperationException) { }
        using var lifetime = new FixtureLifetime();
        using var monitor = PostgreSqlRuntimeEpoch.Monitor(epoch,lifetime,source);
        await monitor.StartAsync(default);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        if(action=="handshake")
        {
            try { await RuntimeHealthReader.ReadAsync(source,[],deadline.Token); return 3; }
            catch(Npgsql.NpgsqlException) { }
            Say("failed checkout released");
        }
        else if (action == "owned")
        {
            // This is the stock scheduler transaction. Pin its actual connector while the
            // separate Python process attempts the real operator fence and observes its PID.
            if (!await store.TransactAsync(_ =>
            {
                Say("checkout held");
                return Console.ReadLine() == "release checkout";
            },deadline.Token)) return 3;
            Say("returned");
        }
        else { await store.ReadAsync(deadline.Token); Say("returned"); }
        if(Console.ReadLine() != "observe fence") return 2;
        await lifetime.Stopped.Task.WaitAsync(deadline.Token);
        try { await RuntimeHealthReader.ReadAsync(source,[],deadline.Token); return 3; }
        catch (InvalidOperationException) { }
        Say("retired");
        if(Console.ReadLine()!="finish") return 2;
        // Keep this *same* process and source alive across repeated activation/rollback.
        try { await RuntimeHealthReader.ReadAsync(source,[],deadline.Token); return 3; }
        catch (InvalidOperationException) { }
        await monitor.StopAsync(deadline.Token);
        return 0;
    }
    private static void Say(string value){Console.WriteLine(value);Console.Out.Flush();}
    private sealed class FixtureLifetime : IHostApplicationLifetime, IDisposable
    {
        internal readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => Stopped.TrySetResult();
        public void Dispose(){ }
    }
}
