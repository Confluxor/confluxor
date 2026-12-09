using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Worker.Management;

const string reader = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const string submitter = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const string prefix = "/api/v1/observability/";
var checks = 0;
var root = Directory.CreateTempSubdirectory("runtime-reader-");
try
{
    var authority = true;
    var calls = 0;
    var mode = "available";
    var deployment = Guid.NewGuid();
    var workspace = Guid.NewGuid();
    using var queue = new QueueState(root.FullName, 4);
    queue.Start();
    var current = new ManagementApi(queue, new ManagementAccess(reader,submitter));
    var config = new RuntimeTelemetryConfiguration(1, 1, 8, 16, 1, 1, deployment, null) { OperationsWorkspace = workspace };
    using var sampler = new RuntimeTelemetry(config, root.FullName, 0, null, null, () => [],
        currentExport: () => Volatile.Read(ref authority));
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback,0));
    builder.Services.AddRouting();
    await using var app = builder.Build();
    RuntimeObservationApi.Map(app,current,sampler,queue,false,(resource, _) =>
    {
        if (resource != workspace) throw new InvalidOperationException("Incorrect operations workspace.");
        calls++;
        if (mode == "withdraw") Volatile.Write(ref authority,false);
        if (mode == "unavailable") throw new OperationCanceledException();
        return Task.FromResult(0);
    });
    await app.StartAsync();
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(6) };
    using var anonymous = await client.GetAsync(prefix + "operations");
    Check(anonymous.StatusCode == HttpStatusCode.Unauthorized && calls == 0, "anonymous reader cannot query incident storage");
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
    using var unsupported = await client.GetAsync(prefix + "operations?workspace=" + Guid.NewGuid());
    Check(unsupported.StatusCode == HttpStatusCode.BadRequest && calls == 0, "caller cannot substitute a workspace selector");
    using var known = await client.GetAsync(prefix+"operations");
    known.EnsureSuccessStatusCode();
    using var sample = JsonDocument.Parse(await known.Content.ReadAsByteArrayAsync());
    var view = sample.RootElement;
    Check(view.GetProperty("version").GetInt32() == 1 && view.GetProperty("deployment").GetGuid()==deployment &&
        view.GetProperty("source").GetString()=="Deployment" && view.GetProperty("ready").GetBoolean(),
        "current machine reader sees exact configured installation and ready state");
    Check(view.GetProperty("activeAlerts").GetInt32()==0 && calls==1 && view.GetProperty("freshness").GetString()=="Unknown" &&
        view.GetProperty("latest").ValueKind==JsonValueKind.Null && view.GetProperty("history").GetArrayLength()==0 &&
        view.GetProperty("timings").GetArrayLength()==0, "known zero alerts remain distinct from unknown measurements");
    using var metrics = await client.GetAsync(prefix+"metrics");
    Check(metrics.IsSuccessStatusCode && metrics.Content.Headers.ContentType?.ToString().Contains("text/plain; version=0.0.4") == true &&
        (await metrics.Content.ReadAsByteArrayAsync()).Length==0, "empty Prometheus series retains its exposition type");
    mode = "unavailable";
    using var unavailable = await client.GetAsync(prefix+"operations");
    using var unknown = JsonDocument.Parse(await unavailable.Content.ReadAsByteArrayAsync());
    Check(unknown.RootElement.GetProperty("activeAlerts").ValueKind==JsonValueKind.Null, "failed incident query returns unknown");
    mode = "withdraw";
    using var denied = await client.GetAsync(prefix+"operations");
    Check(denied.StatusCode == HttpStatusCode.ServiceUnavailable && (await denied.Content.ReadAsByteArrayAsync()).Length == 0,
        "withdrawn observation profile releases no bytes after incident lookup");
    using var blocked = await client.GetAsync(prefix+"metrics");
    Check(blocked.StatusCode == HttpStatusCode.ServiceUnavailable && (await blocked.Content.ReadAsByteArrayAsync()).Length == 0,
        "retired observation profile cannot disclose machine metrics");
    await app.StopAsync();
}
finally { root.Delete(recursive:true); }
Console.WriteLine($"Runtime machine reader checks: {checks} passed, 0 failed, 0 skipped.");
void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
    checks++;
}
