using System.Collections.Immutable;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Worker.Management;

const string variable = "CONFLUXOR_OBSERVABILITY_EXPORT_TOKEN";
const string credential = "synthetic-export-proof";
var previous = Environment.GetEnvironmentVariable(variable);
Environment.SetEnvironmentVariable(variable, credential);
try
{
    await VerifyAsync(Scenario.Allowed);
    Console.WriteLine("PASS scoped telemetry sends only its redacted envelope under a held credential epoch and exact journal seal");
    await VerifyAsync(Scenario.Foreign);
    Console.WriteLine("PASS foreign workspace item prevents all telemetry HTTP and cannot advance the cursor");
    await VerifyAsync(Scenario.BeforeHeaders);
    Console.WriteLine("PASS withdrawn telemetry profile after the journal but before HTTP retires the active epoch");
    await VerifyAsync(Scenario.BeforePayload);
    Console.WriteLine("PASS withdrawal after HTTP handoff stops payload bytes and retains unconfirmed evidence");
    Console.WriteLine("PASS V06 telemetry effect-time authority (4 checks)");
}
finally { Environment.SetEnvironmentVariable(variable, previous); }

static async Task VerifyAsync(Scenario scenario)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var scratch = Directory.CreateTempSubdirectory("confluxor-v06-export-authority-");
    try
    {
        var workspace = Guid.NewGuid();
        var destination = Guid.NewGuid();
        var deployment = Guid.NewGuid();
        var member = Guid.NewGuid();
        var request = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        const string privateDigest = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        const string trace = "0123456789abcdef0123456789abcdef";
        const string span = "0123456789abcdef";
        var endpoint = new Uri("https://receiver.invalid/");
        var path = Path.Combine(scratch.FullName, "telemetry.json");
        var declared = new RuntimeTelemetryConfiguration(1, 1, 4, 16, 1, 10, deployment, new(workspace, destination, endpoint));
        var originalProfile = JsonSerializer.SerializeToUtf8Bytes(declared, RuntimeTelemetryConfiguration.Json);
        File.WriteAllBytes(path, originalProfile);
        var activeProfile = RuntimeTelemetryConfiguration.Load(path, out var current);
        void Withdraw()
        {
            var changed = declared with { Export = new(workspace, Guid.NewGuid(), endpoint) };
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(changed, RuntimeTelemetryConfiguration.Json));
        }

        var row = new OperationalEvent(7, 1, "membership", scenario == Scenario.Foreign ? Guid.NewGuid() : workspace,
            null, null, null, null, null, member, 2, 1, null, now, now, trace, span)
        {
            Governance = new(GovernanceRule.MembershipAuthority, GovernanceOutcome.Allowed, request,
                Actor: member, PolicyDigest: privateDigest) { Workspace = workspace },
        };
        var store = new Journal(workspace, destination, [row], scenario == Scenario.BeforeHeaders ? Withdraw : null);
        var epoch = new Epoch();
        using var receiver = new Receiver(epoch, scenario == Scenario.BeforePayload ? Withdraw : null);
        using var runtime = new RuntimeTelemetry(activeProfile, scratch.FullName, 1, null, store, () => [],
            receiver, current, epoch.Hold);

        var export = typeof(RuntimeTelemetry).GetMethod("ExportAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<CancellationToken, Task<bool>>>(runtime);
        Exception? failure = null;
        try { await export(deadline.Token); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or IOException or HttpRequestException)
        { failure = error; }

        Require(epoch.Active == 0 && epoch.Entered == epoch.Disposed,
            "The scoped credential hold must be released exactly once on completion or refusal.");
        Require(store.Decisions.All(decision => decision.Rule == GovernanceRule.DeliveryAuthority &&
            decision.Workspace == workspace && decision.Recipient == destination && decision.Deployment == deployment &&
            decision.ArtifactDigest is { Length: 64 } && decision.PolicyDigest is { Length: 64 }) &&
            store.Decisions.Select(decision => decision.Request).Distinct().Count() <= 1,
            "Journal requests bind exact workspace, destination, deployment and digest.");

        if (scenario == Scenario.Allowed)
        {
            Require(failure is null && receiver.Sends == 1 && receiver.Body.Length > 0 && store.Cursor == 7 &&
                store.Decisions.Select(decision => decision.Outcome).SequenceEqual(
                    [GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved]) &&
                store.Decisions.All(decision => decision.ArtifactDigest == Convert.ToHexStringLower(SHA256.HashData(receiver.Body))),
                "Only a completed exact approved export can acknowledge the cursor and record its serialized digest.");
            var json = Encoding.UTF8.GetString(receiver.Body);
            Require(!new[] { member.ToString("D"), request.ToString("D"), privateDigest, credential, "governance", "confluxor.source" }
                    .Any(value => json.Contains(value, StringComparison.OrdinalIgnoreCase)) &&
                new[] { workspace.ToString("D"), trace, span, "membership" }.All(value => json.Contains(value, StringComparison.Ordinal)),
                "Only permitted scope and correlation fields may leave; the member and internal decision stay private.");
            return;
        }

        Require(failure is not null && store.Cursor == 4 && receiver.Body.Length == 0,
            $"Failure must leave the cursor and application payload unchanged. Scenario {scenario}, result {failure?.GetType().Name}.");
        if (scenario == Scenario.Foreign)
        {
            Require(failure is InvalidDataException && receiver.Sends == 0 && epoch.Entered == 0 && store.Decisions.Count == 0,
                "Foreign events must fail closed before credential admission and HTTP.");
            return;
        }

        Require(epoch.Entered == 1, "Withdrawal during handoff must unwind exactly one acquired epoch.");
        File.WriteAllBytes(path, originalProfile);
        Require(!current(), "Restoring original bytes cannot revive a retired running export profile.");
        if (scenario == Scenario.BeforeHeaders)
            Require(receiver.Sends == 0 && store.Decisions.Select(decision => decision.Outcome).SequenceEqual(
                [GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Denied]),
                "After-journal withdrawal must stop before HTTP and append the exact denial.");
        else
            Require(receiver.Sends == 1 && store.Decisions.Select(decision => decision.Outcome).SequenceEqual(
                [GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Unconfirmed]),
                "A possible header effect may remain unconfirmed, but must not send revoked application bytes.");
    }
    finally { scratch.Delete(recursive: true); }
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

enum Scenario { Allowed, Foreign, BeforeHeaders, BeforePayload }

sealed class Journal(Guid workspace, Guid recipient, ImmutableArray<OperationalEvent> rows, Action? afterIntent)
    : IOperationalEventDeliveryStore, IGovernanceDecisionJournal
{
    internal long Cursor { get; private set; } = 4;
    internal List<GovernanceAttribution> Decisions { get; } = [];

    public Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid scope, Guid destination, int limit, CancellationToken token)
    {
        if (scope != workspace || destination != recipient || rows.Length > limit)
            throw new InvalidOperationException("Unexpected delivery selection.");
        return Task.FromResult(new OperationalDeliveryBatch(Cursor, 0, rows));
    }

    public Task<bool> AcknowledgeDeliveryAsync(Guid scope, Guid destination, long expected, long next, CancellationToken token)
    {
        if (scope != workspace || destination != recipient || expected != Cursor || next != rows[^1].Sequence)
            throw new InvalidOperationException("Unexpected cursor acknowledgement.");
        Cursor = next;
        return Task.FromResult(true);
    }

    public Task<int> PruneEventsAsync(DateTimeOffset cutoff, int limit, CancellationToken token) => Task.FromResult(0);

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row, SecurityDecision decision, CancellationToken token)
    {
        Decisions.Add(row);
        if (row.Outcome == GovernanceOutcome.Unconfirmed && Decisions.Count == 2) afterIntent?.Invoke();
        return Task.CompletedTask;
    }
}

sealed class Receiver(Epoch epoch, Action? beforeBody) : HttpMessageHandler
{
    internal int Sends { get; private set; }
    internal byte[] Body { get; private set; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (epoch.Active != 1 || request.RequestUri != new Uri("https://receiver.invalid/v1/logs") ||
            request.Method != HttpMethod.Post || request.Headers.Authorization?.Parameter != "synthetic-export-proof")
            throw new InvalidOperationException("The request did not retain its exact receiver and held credential epoch.");
        Sends++;
        beforeBody?.Invoke();
        using var received = new MemoryStream();
        try { await request.Content!.CopyToAsync(received, token); }
        finally { Body = received.ToArray(); }
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
    }
}

sealed class Epoch
{
    internal int Active => Entered - Disposed;
    internal int Entered { get; private set; }
    internal int Disposed { get; private set; }
    internal IDisposable Hold()
    {
        Entered++;
        return new Exit(() => Disposed++);
    }

    private sealed class Exit(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}
