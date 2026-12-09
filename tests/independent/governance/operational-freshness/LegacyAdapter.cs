using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

internal sealed class LegacyAdapter : IPersonalGovernanceReader
{
    private readonly Guid workspace = Guid.NewGuid();
    private readonly Guid actor = Guid.NewGuid();
    private readonly OperationalRunTarget target = new(Guid.NewGuid(), Guid.NewGuid(), "revision");
    private int reads;
    private int legacyDeliveries;

    internal async Task ExerciseAsync(Action<bool, string> check)
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        PersonalGovernanceApi.Map(app, this, _ => new ApiActor(actor, ApiIdentityKind.User));
        await app.StartAsync();
        try
        {
            var origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new(origin) };
            using var response = await client.GetAsync($"/api/v1/workspaces/{workspace}/self/governance?task={target.Task}&run={target.Run}");
            check(response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.CacheControl?.NoStore == true,
                "personal endpoint refuses an adapter without current task authority at delivery");
            check((await response.Content.ReadAsByteArrayAsync()).Length == 0 && reads == 1 && legacyDeliveries == 0,
                "a successful legacy projection cannot invoke the identity-only writer or disclose bytes");
        }
        finally { await app.StopAsync(); }
    }

    public Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid requestedWorkspace, Guid principal, Guid task, Guid run,
        Guid after, int limit, CancellationToken token)
    {
        if (requestedWorkspace != workspace || principal != actor || task != target.Task || run != target.Run)
            throw new InvalidDataException("Wrong fixture scope");
        reads++;
        return Task.FromResult<PersonalGovernancePage?>(new(target, [], DateTimeOffset.UnixEpoch, null));
    }

    public async Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure scope, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken, Task> write, CancellationToken token)
    {
        legacyDeliveries++;
        await write(token);
        return true;
    }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification,
        CancellationToken token) => throw new InvalidOperationException("Unexpected synthetic journal call.");
}
