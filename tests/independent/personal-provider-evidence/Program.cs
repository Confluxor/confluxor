using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

var store = new EvidenceStore();
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
PersonalGovernanceApi.Map(app, store, context => store.Identified &&
    context.Request.Headers.Authorization == "Bearer verified" ? new(store.Actor, ApiIdentityKind.User) : null);
app.MapGet("/api/v1/workspaces/{workspace:guid}/membership", (Guid workspace) =>
    workspace == store.Workspace ? Results.Json(new { workspace }) : Results.NotFound());
await app.StartAsync();
var origin = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = origin };
var route = $"/api/v1/workspaces/{store.Workspace}/self/provider-evidence";
var query = $"?task={store.Target.Task}&run={store.Target.Run}";
var checks = 0;
try
{
    await Expect(route + query, 401);
    http.DefaultRequestHeaders.Authorization = new("Bearer", "verified");
    await Expect(route, 400);
    await Expect(route + query + "&after=" + Guid.NewGuid(), 400);
    await Expect(route + query + "&limit=1", 400);
    await Expect(route + query + "&actor=" + store.Actor, 400);
    await Expect(route + query + "&run=" + store.Target.Run, 400);
    await Expect(route + $"?run={Guid.NewGuid()}&task={store.Target.Task}", 404);
    await Expect(route + $"?run={store.Target.Run}&task={Guid.NewGuid()}", 404);
    await Expect($"/api/v1/workspaces/{Guid.NewGuid()}/self/provider-evidence" + query, 404);
    var positive = await Expect(route + query, 200);
    store.WithdrawIdentityOnDelivery = true;
    await Expect(route + query, 404);
    store.Identified = true;
    store.WithdrawIdentityOnDelivery = false;
    store.ChangeBeforeDelivery = true;
    await Expect(route + query, 404);
    store.ChangeBeforeDelivery = false;
    await Expect(route + query, 200);
    store.ActiveMember = false;
    await Expect(route + query, 404);
    store.ActiveMember = true;
    store.Saturated = true;
    await Expect(route + query, 429);
    store.Saturated = false;
    store.Unavailable = true;
    await Expect(route + query, 503);
    store.Unavailable = false;

    using var bridge = new HttpClient(new Forward(origin));
    using var output = new StringWriter();
    var cli = new EngineerClient(bridge, new("https://provider-evidence.invalid/"), output);
    cli.SignIn("verified");
    if (!await cli.SelectWorkspaceAsync(store.Workspace)) throw new Exception("CLI workspace selection failed.");
    string[] cliCommand = ["observe", "run-provider-evidence", store.Target.Task.ToString(), store.Target.Run.ToString()];
    var cliExit = await cli.ExecuteAsync(cliCommand, true, true);
    using var cliResponse = JsonDocument.Parse(output.ToString());
    using var httpResponse = JsonDocument.Parse(positive);
    if (cliExit != 0 || !JsonElement.DeepEquals(cliResponse.RootElement.GetProperty("data"), httpResponse.RootElement))
        throw new Exception($"CLI did not return the same assigned-run evidence (exit {cliExit}).");
    checks++;
    if (await cli.ExecuteAsync([.. cliCommand, "--limit", "1"], true, true) == 0)
        throw new Exception("CLI accepted an unsupported page limit.");
    checks++;
    if (store.Denials != 4 || store.Writes != 3) throw new Exception("Unexpected disclosure decisions.");
    Console.WriteLine($"Personal provider evidence HTTP/CLI: {checks} passed, 0 failed, 0 skipped.");
}
finally
{
    await app.StopAsync();
}

async Task<string> Expect(string address, int status)
{
    using var response = await http.GetAsync(address);
    var bytes = await response.Content.ReadAsByteArrayAsync();
    if ((int)response.StatusCode != status || response.Headers.CacheControl?.NoStore != true)
        throw new Exception($"Expected HTTP {status}, received {(int)response.StatusCode}.");
    if (status == 200)
    {
        using var document = JsonDocument.Parse(bytes);
        var page = document.RootElement;
        var rows = page.GetProperty("rows");
        if (!bytes.AsSpan().SequenceEqual(store.Sealed) ||
            page.GetProperty("workspace").GetGuid() != store.Workspace ||
            page.GetProperty("task").GetGuid() != store.Target.Task || page.GetProperty("run").GetGuid() != store.Target.Run ||
            page.GetProperty("coverage").GetString() != "operational-window-personal-run-provider-evidence" ||
            page.GetProperty("suppression").GetString() != "unattributed-and-other-recipients-excluded" ||
            page.GetProperty("nextAfter").ValueKind != JsonValueKind.Null ||
            page.GetProperty("watermark").GetDateTimeOffset() != DateTimeOffset.UnixEpoch ||
            rows.GetArrayLength() != 2 || rows.EnumerateArray().Any(row => row.EnumerateObject().Count() != 7) ||
            rows[0].GetProperty("job").GetGuid() != store.Rows[0].Job ||
            rows[0].GetProperty("dispatch").GetGuid() != store.Rows[0].Dispatch ||
            rows[0].GetProperty("observedAtUtc").GetDateTimeOffset() != DateTimeOffset.UnixEpoch ||
            rows[0].GetProperty("provider").GetString() != "qualified-fixture" ||
            rows[0].GetProperty("model").GetString() != "qualified-model" ||
            rows[0].GetProperty("modelRevision").GetString() != "qualified-revision" ||
            rows[0].GetProperty("providerOutcome").GetString() != "Succeeded" ||
            new[] { "provider", "model", "modelRevision", "providerOutcome" }.Any(key => rows[1].GetProperty(key).ValueKind != JsonValueKind.Null))
            throw new Exception("The HTTP reply did not preserve the scope, closed field set or explicit unknowns.");
    }
    else if (bytes.Length != 0) throw new Exception("Refusal disclosed a body.");
    checks++;
    return System.Text.Encoding.UTF8.GetString(bytes);
}

sealed class Forward(Uri destination) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        request.RequestUri = new(destination, request.RequestUri!.PathAndQuery);
        return base.SendAsync(request, token);
    }
}

sealed class EvidenceStore : IPersonalProviderEvidenceReader
{
    public Guid Actor { get; } = Guid.NewGuid();
    public Guid Workspace { get; } = Guid.NewGuid();
    public OperationalRunTarget Target { get; } = new(Guid.NewGuid(), Guid.NewGuid(), "registered-revision");
    public IReadOnlyList<PersonalProviderEvidence> Rows { get; }
    public bool Identified = true, ActiveMember = true, WithdrawIdentityOnDelivery, ChangeBeforeDelivery, Saturated, Unavailable;
    public int Denials, Writes;
    public byte[] Sealed = [];

    public EvidenceStore() => Rows = [
        new(Target.Run, Guid.NewGuid(), "qualified-fixture", "qualified-model", "qualified-revision",
            ExecutionStatus.Succeeded, DateTimeOffset.UnixEpoch),
        new(Guid.NewGuid(), Guid.NewGuid(), null, null, null, null, DateTimeOffset.UnixEpoch)
    ];

    public Task<PersonalProviderEvidencePage?> ReadPersonalProviderEvidenceAsync(Guid workspace, Guid actor, Guid task,
        Guid run, CancellationToken token)
    {
        if (Saturated) throw new OperationalQueryCapacityException();
        if (Unavailable) throw new IOException("Synthetic unavailable persistence.");
        return Task.FromResult<PersonalProviderEvidencePage?>(ActiveMember && workspace == Workspace && actor == Actor &&
            task == Target.Task && run == Target.Run ? new(Target, Rows, DateTimeOffset.UnixEpoch) : null);
    }

    public Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid workspace, Guid actor, Guid task, Guid run,
        Guid after, int limit, CancellationToken token) => throw new InvalidOperationException("Wrong projection.");

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        if (decision is not { Rule: GovernanceRule.EngineeringDisclosure, Outcome: GovernanceOutcome.Denied, Workspace: null } ||
            decision.Actor != Actor || classification != SecurityDecision.AuthorizationDenied)
            throw new Exception("Unexpected denial evidence.");
        Denials++;
        return Task.CompletedTask;
    }

    public Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token) =>
        DeliverOperationalResponseAsync(disclosure, payload, current, ct => write(() => current() && ActiveMember && Rows.SequenceEqual(disclosure.ExpectedProviderEvidence!), ct), token);

    public async Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<CancellationToken, Task> write, CancellationToken token)
    {
        var query = $"task={Target.Task:D}&run={Target.Run:D}";
        if (!disclosure.Valid || disclosure.View != "self-provider-evidence" || disclosure.Query != query ||
            disclosure.RequiresAdministrator || disclosure.Actor != Actor || disclosure.Workspace != Workspace ||
            disclosure.Runs.Single() != Target || disclosure.ExpectedProviderEvidence is null)
            throw new Exception("Incorrect bounded-disclosure grant.");
        if (WithdrawIdentityOnDelivery) Identified = false;
        var snapshot = ChangeBeforeDelivery ? [] : Rows;
        if (!current() || !snapshot.SequenceEqual(disclosure.ExpectedProviderEvidence)) return false;
        Sealed = payload.ToArray();
        await write(token);
        Writes++;
        return true;
    }
}
