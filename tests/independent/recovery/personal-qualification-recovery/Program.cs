using System.Net;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;

await CheckStreaming();
await CheckQuarantines();

static async Task CheckStreaming()
{
    var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "model", "registered-oauth", 4096, 1024, 30);
    var credential = JsonSerializer.Serialize(new
    {
        provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, model = route.Model,
        authentication = route.Authentication, token = "fixture-only", expiresAt = DateTimeOffset.UtcNow.AddHours(1),
        issuedClientId = "fixture-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" }
    });
    var completed = """
        {"type":"response.completed","response":{"object":"response","model":"model","status":"completed","usage":{"input_tokens":8,"output_tokens":2,"total_tokens":10,"input_tokens_details":{"cached_tokens":0}},"output":[{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"READY"}]}]}}
        """;
    var framed = "\uFEFF: heartbeat\r\revent: response.completed\rdata: " + completed + "\r\rdata: [DONE]\r\r";
    Require(await Invoke(framed) is { Status: ExecutionStatus.Succeeded, FinalResponse: "READY", Usage.TotalTokens: 10 },
        "accepts valid CR-only SSE with a BOM and completion marker");
    Require(await Invoke(framed, "application/json") is { Status: ExecutionStatus.InvalidOutput, Usage: null },
        "rejects the wrong media type without trusting usage");
    Require(await Invoke("event: response.failed\ndata: " + completed + "\n\n") is { Status: ExecutionStatus.InvalidOutput, Usage: null },
        "rejects an SSE event inconsistent with the response");
    Require(await Invoke("data: " + completed) is { Status: ExecutionStatus.InvalidOutput, Usage: null },
        "withholds an unterminated event");
    Require(await Invoke(framed + "data: " + completed + "\n\n") is { Status: ExecutionStatus.InvalidOutput, Usage: null },
        "rejects additional events after completion");
    Require(await Invoke(framed.Replace("\"model\":\"model\"", "\"model\":\"other\"")) is { Status: ExecutionStatus.InvalidOutput, Usage: null },
        "rejects usage attributed to an unexpected model");
    Require(await Invoke(framed.Replace("\"total_tokens\":10", "\"total_tokens\":0")) is { Status: ExecutionStatus.InvalidOutput, Usage: null },
        "does not fabricate usage on inconsistent counters");
    Require(await Invoke(framed.Replace("\"content\":[", "\"unexpected\":[")) is { Status: ExecutionStatus.InvalidOutput, Usage.TotalTokens: 10, FinalResponse: null },
        "preserves verified usage on invalid output shape");

    Task<ExecutionResult> Invoke(string body, string media = "text/event-stream")
    {
        var provider = new OpenAiResponsesProvider(route, _ => new Fixture(body, media), _ => credential);
        return provider.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", route.Model));
    }
}

static async Task CheckQuarantines()
{
    var store = new Store { Now = DateTimeOffset.FromUnixTimeSeconds(1790000000) };
    var scheduler = new DurableScheduling(store);
    var owner = Guid.NewGuid();
    var workspace = Guid.NewGuid();
    var route = new RouteIdentity("fixture", "model");
    var duration = TimeSpan.FromSeconds(45);
    var output = new ResourceKey(ResourceKind.OutputTokens);
    bool Current() => true;
    PersonalProviderQualification Probe(int tokens = 64) =>
        new(Guid.NewGuid(), workspace, owner, route, new('a', 64), store.Now, store.Now.AddMinutes(5), tokens);

    await store.TransactAsync(tx =>
    {
        tx.BootstrapWorkspace(workspace, owner);
        tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, null, "fixture"));
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        {
            var id = scope == CapacityScope.Provider ? route.ProviderId : null;
            tx.Configure(new(Guid.NewGuid(), scope, id, new ResourceKey(ResourceKind.ConcurrentExecutions), 1));
            tx.Configure(new(Guid.NewGuid(), scope, id, output, 192));
        }
        return true;
    });
    var original = Probe();
    var first = await Interrupt(original);
    store.Now += TimeSpan.FromSeconds(46);
    store.First = first;
    var successor = Probe();
    var second = await Interrupt(successor);
    var third = Probe();
    await Enqueue(third);
    store.Second = second;
    var baseline = store.Snapshot;
    Require((await Acquire(third)).Status == SchedulingStatus.Deferred, "keeps an unexpired second lease occupied");
    store.Snapshot = baseline;
    store.Now += TimeSpan.FromSeconds(46);
    store.Second = second with { Dispatch = first.Dispatch };
    Require((await Acquire(third)).Status == SchedulingStatus.Deferred, "refuses duplicated dispatch selection");
    store.Snapshot = baseline;
    store.Second = second;
    store.PinsMatch = false;
    Require((await Acquire(third)).Status == SchedulingStatus.Deferred, "refuses isolation if either pinned plan changes");
    store.Snapshot = baseline;
    store.PinsMatch = true;
    var oversized = Probe(65);
    await Enqueue(oversized);
    Require((await Acquire(oversized)).RefusedResource == output, "both historical token reservations continue counting");
    var historic = store.Snapshot.Reservations.Where(r => r.JobId == first.Operation || r.JobId == second.Operation).ToArray();
    Require((await Acquire(third)).Status == SchedulingStatus.Applied &&
        store.Snapshot.Reservations.Where(r => r.JobId == first.Operation || r.JobId == second.Operation).SequenceEqual(historic),
        "admits a distinct operation while preserving both original reservation records");
    Require((await Acquire(original)).Status == SchedulingStatus.Denied && (await Acquire(successor)).Status == SchedulingStatus.Denied,
        "never replays either quarantined operation");

    var beforeSupplement = baseline;
    store.Snapshot = beforeSupplement;
    var global = store.Snapshot.Accounts.Single(item => item.Definition is { Scope: CapacityScope.Global, Resource.Kind: ResourceKind.OutputTokens });
    var provider = store.Snapshot.Accounts.Single(item => item.Definition is { Scope: CapacityScope.Provider, Resource.Kind: ResourceKind.OutputTokens });
    var extra = Probe(65);
    await Enqueue(extra);
    var pending = store.Snapshot;
    var policy = new PersonalOutputAdmission(1, owner, workspace, route.ProviderId,
        global.Definition.Id, provider.Definition.Id, 192, 320);
    store.OutputPolicy = policy with { Workspace = Guid.NewGuid() };
    Require((await Acquire(extra)).RefusedResource == output, "wrong workspace cannot consume the supplemental output allowance");
    store.Snapshot = pending;
    store.OutputPolicy = policy with { GlobalAccount = Guid.NewGuid() };
    Require((await Acquire(extra)).RefusedResource == output, "wrong original account cannot consume the supplemental output allowance");
    store.Snapshot = pending;
    store.OutputPolicy = policy;
    var excess = Probe(193);
    await Enqueue(excess);
    Require((await Acquire(excess)).RefusedResource == output, "supplement still counts all original reservations");
    var restarted = new DurableScheduling(store);
    Require((await restarted.AcquirePersonalQualificationAsync(extra, "worker", Guid.NewGuid(), duration, Current)).Status ==
        SchedulingStatus.Applied, "exact pinned personal output allowance works after restart");
    Require(store.Snapshot.Accounts.Single(item => item.Definition.Id == global.Definition.Id).Definition == global.Definition &&
        store.Snapshot.Reservations.Where(r => r.JobId == first.Operation || r.JobId == second.Operation).SequenceEqual(historic),
        "supplement leaves the original definitions, historical identities and reservation amounts unchanged");

    async Task Enqueue(PersonalProviderQualification probe)
    {
        if ((await scheduler.EnqueuePersonalQualificationAsync(probe, Current)).Status != SchedulingStatus.Applied)
            throw new InvalidOperationException("Could not enqueue fixture.");
    }

    Task<SchedulingResult> Acquire(PersonalProviderQualification probe) =>
        scheduler.AcquirePersonalQualificationAsync(probe, "worker", Guid.NewGuid(), duration, Current);

    async Task<PersonalQualificationQuarantine> Interrupt(PersonalProviderQualification probe)
    {
        await Enqueue(probe);
        var lease = (await Acquire(probe)).Job!;
        var dispatch = Guid.NewGuid();
        var binding = new ProviderDispatchBinding(workspace, owner, probe.Operation, dispatch,
            lease.Lease!.Epoch, route.ProviderId, route.Model, ExecutionFunding.Subscription,
            probe.Qualification, null, lease.Work.WorkVersion, "") { PersonalProviderManagedSubscription = true };
        var inputs = store.Snapshot.Clarifications.Single(e => e.JobId == probe.Operation).Inputs;
        var send = typeof(SchedulingTransaction).GetMethod("DispatchGoverned",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        if ((await store.TransactAsync(tx => (SchedulingResult)send.Invoke(tx, [lease, dispatch, inputs, binding, false, false])!)).Status != SchedulingStatus.Applied ||
            (await store.TransactAsync(tx => tx.Cancel(probe.Operation))).Job?.State != ScheduledState.ReconciliationRequired)
            throw new InvalidOperationException("Could not record interrupted fixture.");
        return new(1, owner, workspace, route.ProviderId, probe.Operation, dispatch, probe.Qualification, new('c', 64));
    }
}

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}

sealed class Fixture(string body, string media) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (!request.Headers.Accept.Any(h => h.MediaType == "text/event-stream"))
            throw new InvalidOperationException("Missing SSE Accept header.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(body, Encoding.UTF8, media) });
    }
}

sealed class Store : IAtomicSchedulingStorage
{
    public DateTimeOffset Now { get; set; }
    public SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
    public PersonalQualificationQuarantine? First { get; set; }
    public PersonalQualificationQuarantine? Second { get; set; }
    public bool PinsMatch { get; set; } = true;
    public PersonalOutputAdmission? OutputPolicy { get; set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(Snapshot, Now)
            { QualificationQuarantine = First, AdditionalQualificationQuarantine = Second, QualificationQuarantineCurrent = () => PinsMatch, PersonalOutputPolicy = OutputPolicy };
        var result = action(tx);
        Snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
}
