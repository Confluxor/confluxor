using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal sealed class FundingWaiterMaintenance(PostgreSqlOrchestrationPersistence storage) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var progressed = false;
            try { progressed = await storage.AdvanceFundingWaitersAsync(stoppingToken); }
            catch (PostgreSqlPersistenceException) when (!stoppingToken.IsCancellationRequested)
            {
                // The transaction either committed the page and cursor together or will be retried.
                Console.Error.WriteLine("Financial waiter maintenance deferred after database refusal.");
            }
            await Task.Delay(TimeSpan.FromSeconds(progressed ? 1 : 10), stoppingToken);
        }
    }
}
