using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

var portable = args[0] == "portable";
var action = args[1];
var password = Console.ReadLine() ?? throw new Exception("Synthetic credential missing");
var identity = portable ? new PostgreSqlDeploymentIdentity(
    new("t05_portable_unused", "t05_unused_owner", "t05_unused_migrator", "t05_unused_runtime"),
    new("t05_portable_test", "t05_portable_owner", "t05_portable_migrator", "t05_portable_runtime")) : PostgreSqlDeploymentIdentity.Legacy;
var options = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, identity, portable ? PostgreSqlMigrationLineage.PortableV1 : PostgreSqlMigrationLineage.Legacy)
    { Host="127.0.0.1", Port=int.Parse(args[2]), Database=identity.Test.Database, Username=identity.Test.Runtime };
await using var source = new PostgreSqlConnectionSource(options, password);
var store = new PostgreSqlOrchestrationPersistence(source);
var workspace = Guid.Parse("20000000-0000-0000-0000-000000000001");
var admin = Guid.Parse("20000000-0000-0000-0000-000000000002");
var member = Guid.Parse("20000000-0000-0000-0000-000000000003");
var logical = Guid.Parse("20000000-0000-0000-0000-000000000004");
var eventId = Guid.Parse("20000000-0000-0000-0000-000000000005");
var at = new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
var entry = new ReportingEntry(workspace,eventId,ReportingEntryKind.Signal,logical,1,at,"{\"version\":1,\"synthetic\":true}");
var count=0;
void Check(bool value, string reason) { if(!value) throw new Exception(reason); count++; }
bool Allowed(SchedulingTransaction tx) => tx.IsActiveMember(workspace,member);
Check(!JsonSerializer.IsReflectionEnabledByDefault,"Reflection default enabled");
if(action=="reject-boundary") {
    var rejected=false;
    try { await using var connection=await source.OpenConnectionAsync(); }
    catch(InvalidOperationException) { rejected=true; }
    Check(rejected,"Unsafe runtime privileges accepted");
} else if(action=="write") {
    Check(await store.TransactAsync(tx=>tx.BootstrapWorkspace(workspace,admin))==SchedulingStatus.Applied,"Bootstrap");
    Check(await store.TransactAsync(tx=>tx.ChangeMembership(workspace,admin,member,0,MembershipChange.Invite))==SchedulingStatus.Applied,"Invite");
    Check(await store.TransactAsync(tx=>tx.ChangeMembership(workspace,member,member,1,MembershipChange.Accept))==SchedulingStatus.Applied,"Accept");
    Check(await store.AppendReportingAsync(entry,0,Allowed,default)==ReportingWriteStatus.Applied,"Append");
    Check(await store.AppendReportingAsync(entry,0,Allowed,default)==ReportingWriteStatus.AlreadyApplied,"Replay");
    Check(await store.AppendReportingAsync(entry with {PayloadJson="{\"version\":2}"},0,Allowed,default)==ReportingWriteStatus.Conflict,"Payload conflict");
    Check(await store.AppendReportingAsync(entry with {EventId=Guid.NewGuid()},0,Allowed,default)==ReportingWriteStatus.Conflict,"Revision conflict");
    Check((await store.ReadReportingAsync(Guid.NewGuid(),default)).IsEmpty,"Workspace isolation");
    var concurrentId=Guid.NewGuid();
    var results=await Task.WhenAll(Enumerable.Range(0,12).Select(_=>store.AppendReportingAsync(
        entry with {EventId=Guid.NewGuid(),LogicalId=concurrentId},0,Allowed,default)));
    Check(results.Count(x=>x==ReportingWriteStatus.Applied)==1 && results.Count(x=>x==ReportingWriteStatus.Conflict)==11,"Concurrent logical revision");
    Check((await store.ReadReportingAsync(workspace,default)).Length==2,"Cardinality");
    var redactedTask=Guid.NewGuid();
    var redaction=entry with {EventId=Guid.NewGuid(),Kind=ReportingEntryKind.Redaction,LogicalId=redactedTask,PayloadJson="{}"};
    Check(await store.AppendReportingAsync(redaction,0,Allowed,default)==ReportingWriteStatus.Applied,"Durable redaction");
    var afterRedaction=entry with {EventId=Guid.NewGuid(),LogicalId=Guid.NewGuid(),PayloadJson="{\"signal\":{\"task\":\""+redactedTask+"\"}}"};
    Check(await store.AppendReportingAsync(afterRedaction,0,Allowed,default)==ReportingWriteStatus.Denied,"Redaction fenced under scheduler lock");

} else if(action=="restart") {
    var entries=await store.ReadReportingAsync(workspace,default);
    Check(entries.Length==3 && entries.Any(e=>e.EventId==eventId && e.Revision==1),"Restart durability");
    Check(await store.AppendReportingAsync(entry,0,Allowed,default)==ReportingWriteStatus.AlreadyApplied,"Restart replay");
    Check(await store.TransactAsync(tx=>tx.ChangeMembership(workspace,admin,member,2,MembershipChange.Disable))==SchedulingStatus.Applied,"Disable");
    Check(await store.AppendReportingAsync(entry,0,Allowed,default)==ReportingWriteStatus.Denied,"Revoked replay denied");
    Check(await store.AppendReportingAsync(entry with {EventId=Guid.NewGuid(),LogicalId=Guid.NewGuid()},0,Allowed,default)==ReportingWriteStatus.Denied,"Revoked append denied");
    Check((await store.ReadReportingAsync(workspace,default)).Length==3,"Denied write unchanged");
    var schedulingBefore=await store.ReadAsync();
    Check(await store.PruneReportingAsync(workspace,at.AddDays(1),default)==3,"Expired metadata pruned");
    Check((await store.ReadReportingAsync(workspace,default)).IsEmpty,"Pruned metadata absent");
    var after=await store.ReadAsync();
    Check(JsonSerializer.SerializeToUtf8Bytes(schedulingBefore, ReportingFixtureJson.Default.SchedulingSnapshot).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(after, ReportingFixtureJson.Default.SchedulingSnapshot)),"Reporting prune preserves runtime history");
} else throw new Exception("Unknown phase");
Console.WriteLine($"REPORTING {args[0]} {action}: {count} passed, 0 failed, 0 skipped");

[JsonSerializable(typeof(SchedulingSnapshot))]
internal partial class ReportingFixtureJson : JsonSerializerContext;
