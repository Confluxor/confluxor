using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

var workspace=Guid.NewGuid();
var destination=Guid.NewGuid();
var cfg=new RuntimeTelemetryConfiguration(1,1,4,16,1,4,Guid.NewGuid(),
    new(workspace,destination,new Uri("https://synthetic.invalid/")));
var root=Directory.CreateTempSubdirectory("private-export-check-");
const string credential="ORCHESTRIX_OBSERVABILITY_EXPORT_TOKEN";
var old=Environment.GetEnvironmentVariable(credential);
try
{
    Environment.SetEnvironmentVariable(credential,"loopback-only-synthetic-fixture");
    if (!OperatingSystem.IsWindows())
        await ExportEpochHeaderChecks.VerifyAsync(root.FullName, cfg);
    var profile=Path.Combine(root.FullName,"observability.json");
    var declaration=JsonSerializer.SerializeToUtf8Bytes(cfg,RuntimeTelemetryConfiguration.Json);
    File.WriteAllBytes(profile,declaration);
    var approved=RuntimeTelemetryConfiguration.Load(profile,out var current);
    Check(current(),"exact startup declaration is current");
    using var receiver=new Receiver();
    var evidence=new Evidence();
    using var runtime=new RuntimeTelemetry(approved,root.FullName,1,null,evidence,()=>[],receiver,current);
    Task Send(object body) => (Task)typeof(RuntimeTelemetry).GetMethod("SendAsync",BindingFlags.Instance|BindingFlags.NonPublic)!
        .Invoke(runtime,["logs","rejectedLogRecords",body,CancellationToken.None])!;
    var sample=new { resourceLogs=new[]{new { text="synthetic bounded observation & Ω" }} };
    await Send(sample);
    var expected=Convert.ToHexStringLower(SHA256.HashData(receiver.Bytes!));
    Check(evidence.Rows.Select(r=>r.Outcome).SequenceEqual([GovernanceOutcome.Allowed,GovernanceOutcome.Unconfirmed,GovernanceOutcome.Resolved]) &&
        evidence.Rows.All(r=>r.ArtifactDigest==expected && r.Deployment==cfg.Deployment && r.Workspace==workspace && r.Recipient==destination) &&
        evidence.Rows.Select(r=>r.Request).Distinct().Count()==1,"journal matches actual receiver bytes, destination and sequence");
    Check(receiver.Media=="application/json; charset=utf-8" && receiver.Path=="/v1/logs","bounded OTLP preserves HTTP representation");
    evidence.Batch=new(0,0,[new(1,1,"job",workspace,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),1,null,null,1,2,null,
        DateTimeOffset.UnixEpoch.AddDays(1),DateTimeOffset.UnixEpoch.AddDays(2),null,null)]);
    async Task Export() => await (Task<bool>)typeof(RuntimeTelemetry).GetMethod("ExportAsync",BindingFlags.Instance|BindingFlags.NonPublic)!
        .Invoke(runtime,[CancellationToken.None])!;
    await Export();
    var first=receiver.Bytes!.ToArray();
    await Export();
    Check(evidence.Acknowledgements==2 && receiver.Bytes!.SequenceEqual(first),"lost cursor acknowledgment reuses identical OTLP business-event bytes");
    evidence.Rows.Clear();
    evidence.Refuse=true;
    var before=receiver.Calls;
    try {await Send(sample); throw new Exception("Missing journal accepted.");} catch(InvalidDataException) {}
    Check(receiver.Calls==before,"journal refusal precedes every receiver request");
    evidence.Refuse=false;
    receiver.BeforeBody=()=>File.WriteAllText(profile,"{}");
    receiver.Bytes=null;
    try { await Send(sample); throw new Exception("Revoked export accepted."); } catch(Exception e) when(e is HttpRequestException or IOException) {}
    Check(receiver.Bytes==null && evidence.Rows.All(r=>r.Outcome!=GovernanceOutcome.Resolved) &&
        evidence.Rows.Any(r=>r.Outcome==GovernanceOutcome.Unconfirmed),"declaration withdrawal at the HTTP content boundary withholds payload");
    File.WriteAllBytes(profile,declaration);
    Check(!current(),"restoring old bytes cannot revive a process after observed withdrawal");
    evidence.Rows.Clear();before=receiver.Calls;
    try { await Send(sample); throw new Exception("Retired exporter started."); } catch(InvalidOperationException) {}
    Check(receiver.Calls==before && evidence.Rows is [{Outcome:GovernanceOutcome.Denied}],"retired exporter records denial without transmission");
    try
    {
        using var missing=new RuntimeTelemetry(approved,root.FullName,1,null,new Delivery(),()=>[],new Receiver(),()=>true);
        throw new Exception("Stock composition opened a receiver without a governance journal.");
    }
    catch(InvalidDataException){Check(true,"stock composition requires durable export decisions");}
}
finally {Environment.SetEnvironmentVariable(credential,old);root.Delete(true);}
static void Check(bool test,string label){if(!test)throw new Exception(label);Console.WriteLine("PASS "+label);}
class Delivery : IOperationalEventDeliveryStore
{
    public virtual Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid workspace,Guid destination,int limit,CancellationToken token)=>throw new NotSupportedException();
    public virtual Task<bool> AcknowledgeDeliveryAsync(Guid workspace,Guid destination,long expected,long next,CancellationToken token)=>throw new NotSupportedException();
    public Task<int> PruneEventsAsync(DateTimeOffset cutoff,int limit,CancellationToken token)=>throw new NotSupportedException();
}
sealed class Evidence : Delivery,IGovernanceDecisionJournal
{
    internal readonly List<GovernanceAttribution> Rows=[];
    internal bool Refuse;
    internal OperationalDeliveryBatch? Batch;
    internal int Acknowledgements;
    public override Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid workspace,Guid destination,int limit,CancellationToken token) =>
        Task.FromResult(Batch!);
    public override Task<bool> AcknowledgeDeliveryAsync(Guid workspace,Guid destination,long expected,long next,CancellationToken token)
    { Acknowledgements++; return Task.FromResult(false); }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row,SecurityDecision decision,CancellationToken token)
    {if(Refuse)throw new InvalidDataException("Synthetic journal unavailable.");Rows.Add(row);return Task.CompletedTask;}
}
sealed class Receiver : HttpMessageHandler
{
    internal byte[]? Bytes;
    internal Action? BeforeBody;
    internal int Calls;
    internal string? Media,Path;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg,CancellationToken ct)
    {
        Calls++;BeforeBody?.Invoke();
        Bytes=await msg.Content!.ReadAsByteArrayAsync(ct);
        Media=msg.Content.Headers.ContentType?.ToString();Path=msg.RequestUri?.AbsolutePath;
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{}",Encoding.UTF8,"application/json")};
    }
}
