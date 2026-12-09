using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

var clock = new ManualClock();
var databaseTime = DateTimeOffset.Parse("2030-01-01T12:00:00Z");
var window = new OperationalDisclosureWindow(databaseTime.AddSeconds(2),databaseTime,clock.GetTimestamp(),clock);
var cases=0;
void Check(bool observed, string label)
{
    if (!observed) throw new InvalidOperationException(label);
    cases++;
    Console.WriteLine("PASS " + label);
}
Check(window.Open && window.Remaining()==TimeSpan.FromSeconds(2),"database clock anchors the grant");
clock.Advance(TimeSpan.FromSeconds(1));
Check(window.Open && window.Remaining()==TimeSpan.FromSeconds(1),"query and audit latency reduce the remaining grant");
clock.Advance(TimeSpan.FromSeconds(1));
Check(!window.Open && window.Remaining()==TimeSpan.Zero,"authority ends at the exact database deadline");
Check((window with {ExpiresAt=null}).Open && (window with {ExpiresAt=null}).Remaining()==null,"workspace-only grants have no task expiry");
Check(!(window with {MeasurementStarted=clock.GetTimestamp()+1}).Open,"invalid monotonic observation fails closed");

var context = new DefaultHttpContext();
using var stream = new MemoryStream();
context.Response.Body=stream;
var bytes = new byte[150_000];
Array.Fill<byte>(bytes,0x41);
var active = window with {MeasurementStarted=clock.GetTimestamp()};
bool Current()
{
    // The first successful flush has transferred one actual chunk to the local response stream.
    if (stream.Length>0) clock.Advance(TimeSpan.FromSeconds(3));
    return active.Open;
}
var outcomes = new List<GovernanceOutcome>();
Task<bool> Mediate(GovernanceOutcome outcome,Func<Func<bool>,Task>? write)
{
    outcomes.Add(outcome);
    return write is null ? Task.FromResult(true) : Execute(write);
}
async Task<bool> Execute(Func<Func<bool>,Task> write)
{
    await write(Current);
    return true;
}
try
{
    await OperationalResponseDelivery.RunWithGrantAsync<Func<bool>>(Mediate,
        guard => BoundedResponseHandoff.WriteAsync(context,bytes,guard),
        () => {outcomes.Add(GovernanceOutcome.Resolved);return Task.CompletedTask;});
    throw new InvalidOperationException("Expected expiry during local response.");
}
catch(IOException)
{
    Check(stream.Length==64*1024,"expiry after one flush prevents the second chunk from advancing");
    Check(outcomes.SequenceEqual([GovernanceOutcome.Unconfirmed,GovernanceOutcome.Allowed]),
        "partial local disclosure retains intent and omits completion");
}

var empty = new DefaultHttpContext();
using var refused = new MemoryStream();
empty.Response.Body=refused;
try
{
    await BoundedResponseHandoff.WriteAsync(empty,bytes,()=>window.Open);
    throw new InvalidOperationException("Expected pre-write refusal.");
}
catch(IOException) { Check(refused.Length==0,"already expired source produces no response bytes"); }

var complete = new DefaultHttpContext();
using var accepted = new MemoryStream();
complete.Response.Body=accepted;
await BoundedResponseHandoff.WriteAsync(complete,bytes,()=>true);
Check(accepted.ToArray().SequenceEqual(bytes),"authorized recipient receives every expected byte");
await new LegacyAdapter().ExerciseAsync(Check);
Console.WriteLine($"Operational freshness checks: {cases} passed, 0 failed, 0 skipped.");

sealed class ManualClock : TimeProvider
{
    private long ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => ticks;
    public void Advance(TimeSpan elapsed) => ticks+=elapsed.Ticks;
}
