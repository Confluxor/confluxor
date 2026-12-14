using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Worker.Management;

const string credential = "CONFLUXOR_OBSERVABILITY_EXPORT_TOKEN";
var previous = Environment.GetEnvironmentVariable(credential);
Environment.SetEnvironmentVariable(credential, "offline-telemetry-fixture");
try
{
    await VerifyAsync("""{"partialSuccess":{"rejectedLogRecords":"1","rejectedLogRecords":"0"}}""", false);
    Console.WriteLine("PASS contradictory duplicate rejection count never advances production cursor");
    await VerifyAsync("""{"partialSuccess":{"rejectedLogRecords":"1"},"partialSuccess":{"rejectedLogRecords":"0"}}""", false);
    Console.WriteLine("PASS duplicate partial acknowledgement never advances production cursor");
    await VerifyAsync("""{"partialSuccess":""", false);
    await VerifyAsync("""{"partialSuccess":[]}""", false);
    Console.WriteLine("PASS malformed acknowledgement is a protocol failure and keeps the batch outstanding");
    await VerifyAsync("""{"partialSuccess":{"rejectedLogRecords":"0","errorMessage":"fixture warning"}}""", true);
    await VerifyAsync("{}", true);
    Console.WriteLine("PASS ordinary and zero-rejection acknowledgements commit the exact cursor");
    Console.WriteLine("V04 telemetry acknowledgement: 4 passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable(credential, previous);
}

static async Task VerifyAsync(string acknowledgement, bool confirmed)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var scratch = Directory.CreateTempSubdirectory("confluxor-acknowledgement-");
    try
    {
        var workspace = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var deployment = Guid.NewGuid();
        var settings = new RuntimeTelemetryConfiguration(1, 1, 4, 16, 1, 4, deployment,
            new(workspace, recipient, new Uri("https://receiver.invalid/")));
        var delivery = new Evidence(workspace, recipient);
        using var receiver = new Receiver(acknowledgement);
        using var runtime = new RuntimeTelemetry(settings, scratch.FullName, 1, null, delivery, () => [], receiver, () => true);
        var export = typeof(RuntimeTelemetry).GetMethod("ExportAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<CancellationToken, Task<bool>>>(runtime);
        var protocolFailed = false;
        try
        {
            await export(deadline.Token);
        }
        catch (InvalidDataException)
        {
            protocolFailed = true;
        }
        Need(receiver.Transmissions == 1 && receiver.Body is { Length: > 0 } body &&
            delivery.Decisions.All(row => row.Rule == GovernanceRule.DeliveryAuthority &&
                row.Workspace == workspace && row.Recipient == recipient && row.Deployment == deployment &&
                row.ArtifactDigest == Convert.ToHexStringLower(SHA256.HashData(body))) &&
            delivery.Decisions.Select(row => row.Request).Distinct().Count() == 1,
            "Export did not retain one correlated request and digest for the exact scoped transfer.");
        if (confirmed)
        {
            Need(!protocolFailed && delivery.Cursor == 7 && delivery.Advances == 1 &&
                delivery.Decisions.Select(row => row.Outcome).SequenceEqual(
                    [GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved]),
                "An unambiguous acceptance did not advance the exact cursor and resolve the transfer.");
        }
        else
        {
            Need(protocolFailed && delivery.Cursor == 4 && delivery.Advances == 0 &&
                delivery.Decisions.Select(row => row.Outcome).SequenceEqual(
                    [GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Unconfirmed]),
                $"Ambiguous acknowledgement did not remain unconfirmed. ProtocolFailure={protocolFailed}, " +
                $"cursor={delivery.Cursor}, advances={delivery.Advances}, " +
                $"outcome={delivery.Decisions.LastOrDefault()?.Outcome}.");
        }
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void Need(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class Evidence(Guid workspace, Guid recipient) : IOperationalEventDeliveryStore, IGovernanceDecisionJournal
{
    internal long Cursor { get; private set; } = 4;
    internal int Advances { get; private set; }
    internal List<GovernanceAttribution> Decisions { get; } = [];

    public Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid scope, Guid destination, int limit, CancellationToken token)
    {
        if (scope != workspace || destination != recipient)
            throw new InvalidOperationException("Unexpected delivery selection.");
        return Task.FromResult(new OperationalDeliveryBatch(Cursor, 0,
            [new(7, 1, "job", workspace, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
                null, null, 3, 2, null, DateTimeOffset.UnixEpoch.AddDays(1), DateTimeOffset.UnixEpoch.AddDays(2), null, null)]));
    }

    public Task<bool> AcknowledgeDeliveryAsync(Guid scope, Guid destination, long expected, long next, CancellationToken token)
    {
        if (scope != workspace || destination != recipient || expected != Cursor || next != 7)
            throw new InvalidOperationException("Unexpected cursor acknowledgement.");
        Advances++;
        Cursor = next;
        return Task.FromResult(true);
    }

    public Task<int> PruneEventsAsync(DateTimeOffset cutoff, int limit, CancellationToken token) => Task.FromResult(0);

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row, SecurityDecision decision, CancellationToken token)
    {
        Decisions.Add(row);
        return Task.CompletedTask;
    }
}

sealed class Receiver(string acknowledgement) : HttpMessageHandler
{
    internal byte[]? Body { get; private set; }
    internal int Transmissions { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri != new Uri("https://receiver.invalid/v1/logs") || request.Method != HttpMethod.Post ||
            request.Headers.Authorization?.Parameter != "offline-telemetry-fixture")
            throw new InvalidOperationException("Fixture exporter left its qualified receiver.");
        Body = await request.Content!.ReadAsByteArrayAsync(token);
        Transmissions++;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(acknowledgement, Encoding.UTF8, "application/json"),
        };
    }
}
