using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

var fixtureOrder = Environment.GetEnvironmentVariable("CONFLUXOR_QUALIFIED_INTENT_FIXTURE") ?? "default";
if (fixtureOrder is not ("default" or "management-first" or "scheduler-first"))
    throw new InvalidDataException("Unknown native outcome recovery fixture variant.");
var sharedReceipt = fixtureOrder != "default";
await using var postgres = args.Length == 0 ? null : await PostgreSqlOutcomeFixture.OpenAsync(args);
var root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(), $"v091-outcome-{Guid.NewGuid():N}");
if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
else Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var observedTime = DateTimeOffset.UtcNow;
    var now = observedTime.AddTicks(-(observedTime.Ticks % TimeSpan.TicksPerMicrosecond));
    var clock = new FixtureClock(now);
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Responses,
        "fixture-model-v1", "api-key", 16384, 4096, 30);
    var fixture = QualifiedGatewayFixture.Write(root, now, change: data =>
    {
        data["version"] = 4;
        data["contract"] = "bounded-native-inference-v1";
        data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        data["instrumentPublicKey"] = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
    });
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
    var workspace = Guid.NewGuid();
    var member = Guid.NewGuid();
    var administrator = Guid.NewGuid();
    var job = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    const string revision = "frozen-revision";
    const string task = "task";
    const string prompt = "disposable synthetic prompt";
    const string output = "private native response excluded from evidence";
    const string instrument = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    const string providerToken = "never-retained-one-use-token";
    var row = new ResourceKey(ResourceKind.MonetarySpend, "USD");
    var tokens = new ResourceKey(ResourceKind.OutputTokens);
    var definitions = new[] { new CapacityDefinition(Guid.NewGuid(), CapacityScope.Provider, route.Id, row, 2),
        new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, tokens, 100) };
    decimal Reserved(CapacityDefinition definition) => definition.Resource == row ? 0.5m : 10m;
    using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    fingerprint.AppendData("orchestrix-provider-reservations-v1\n"u8);
    foreach (var definition in definitions.OrderBy(definition => definition.Id))
        fingerprint.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{definition.Id:N}:{(int)definition.Resource.Kind}:{definition.Resource.Currency}:{definition.Resource.QuotaWindow}:{Reserved(definition):G29}\n")));
    var binding = new ProviderDispatchBinding(workspace, member, job, dispatch, 1, route.Id, route.Model, gateway.Funding,
        gateway.EvidenceDigest, gateway.EvidenceDigest, revision, Convert.ToHexString(fingerprint.GetHashAndReset()));
    var work = new ScheduledWork(job, route.Id, task, null, "fixture", revision, gateway.Funding,
        [new(row, 0.5m), new(tokens, 10)], now.AddSeconds(-5));
    var inputs = new ScheduledStepInputs(null, new(new(workspace.ToString("D"), task, revision), member, member, []), "checkpoint", [])
        { MembershipRevision = 2 };
    if (postgres is not null) binding = await postgres.DispatchAsync(binding, work, inputs, administrator, definitions, now, sharedReceipt);
    var scope = new ScheduledProviderScope(dispatch, workspace, member, job, task, revision);
    var request = ExecutionRequest.ForPureInference(prompt, route.Model, TimeSpan.FromSeconds(3))
        with { AuthorityExpiresAt = now.AddSeconds(30) };
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.DurableProviderDispatch))!.SetValue(request, binding);
    var grant = new MonetaryRouteAuthorisation(workspace, member, job, task, revision,
        gateway.Route, gateway.Funding, gateway.PriceVersion, new(0.5m, "USD"), now, now.AddSeconds(30));
    var limit = new MonetaryInvocationLimit(dispatch, grant, gateway.EvidenceDigest);
    var issued = new List<string>();
    string? intentDigest = null;
    ECDsa finalSigner = foreign;
    var activeDispatch = Guid.NewGuid();
    HttpMessageHandler Issuer() => new FixtureHandler(async (message, token) =>
    {
        if (message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint)
        {
            issued.Add("mandate");
            intentDigest = Convert.ToHexString(SHA256.HashData(await message.Content!.ReadAsByteArrayAsync(token)));
            string credentials = JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
                model = route.Model, authentication = route.Authentication, token = providerToken, expiresAt = now.AddSeconds(30) });
            return Json(Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", intentDigest,
                instrument, now, now.AddSeconds(3), credentials), signer));
        }
        Need(message.Method == HttpMethod.Get && message.RequestUri == NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, activeDispatch),
            "exact issuer GET");
        issued.Add("debit");
        return Json(Sign(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", intentDigest!, instrument,
            "metered", gateway.PriceVersion, "USD", 0.23m, true), finalSigner));
    });
    HttpMessageHandler Native(Uri endpoint) => new FixtureHandler((message, _) =>
    {
        Need(endpoint == route.Endpoint && message.RequestUri == endpoint && message.Method == HttpMethod.Post &&
            message.Headers.Authorization?.Parameter == providerToken, "one exact native effect with its mandate");
        issued.Add("native");
        return Task.FromResult(Json(new { @object = "response", model = route.Model, status = "completed",
            output = new[] { new { type = "message", role = "assistant", status = "completed",
                content = new[] { new { type = "output_text", text = output } } } },
            usage = new { input_tokens = 5, output_tokens = 4, total_tokens = 9,
                input_tokens_details = new { cached_tokens = 0 } } }));
    });

    var artifacts = new FileEngineeringCandidateStore(root, workspace);
    await using var registry = new ProviderRegistry();
    gateway.Register(registry, null, artifacts);
    var registration = registry.ListEnabled().Single();
    if (registration.OutcomeAuthority is not NativeOutcomeJournal journal)
        throw new InvalidOperationException("A stock signed native route has no durable provider outcome authority.");
    var provider = new GatewayInferenceProvider(gateway, registration.Capabilities, Issuer, () => fixture.Credential, Native)
        { OutcomeJournal = journal };

    // Each invocation fixture uses its own dispatch. Rejected evidence is captured first under a separate storage namespace.
    var rejectedRoot = Path.Combine(root, "separate-denial");
    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(rejectedRoot);
    else Directory.CreateDirectory(rejectedRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var rejectedJournal = new NativeOutcomeJournal(gateway, new FileEngineeringCandidateStore(rejectedRoot, workspace));
    var rejectedProvider = new GatewayInferenceProvider(gateway, registration.Capabilities, Issuer, () => fixture.Credential, Native)
        { OutcomeJournal = rejectedJournal };
    var rejectedBinding = binding with { Dispatch = activeDispatch, Job = Guid.NewGuid() };
    var rejectedRequest = request with { };
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(rejectedRequest,
        scope with { Dispatch = activeDispatch, WorkId = rejectedBinding.Job });
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.DurableProviderDispatch))!.SetValue(rejectedRequest, rejectedBinding);
    var rejected = await rejectedProvider.ExecuteWithMonetaryLimitAsync(rejectedRequest, new(ExecutionMode.PureInference),
        null, limit with { Dispatch = activeDispatch, Authorisation = grant with { WorkId = rejectedBinding.Job } }, default);
    Check(rejected.ChargeReceipt is null && await rejectedJournal.LookupAsync(rejectedBinding, default) is null,
        "foreign signature leaves the effect uncertain");
    issued.Clear();
    finalSigner = signer;
    activeDispatch = dispatch;
    var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
    Check(result.Status == ExecutionStatus.Succeeded && issued.SequenceEqual(["mandate", "native", "debit"]),
        "one qualified effect with one final read");
    await using var restarted = new ProviderRegistry();
    QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock)
        .Register(restarted, null, new FileEngineeringCandidateStore(root, workspace));
    var authority = restarted.ListEnabled().Single().OutcomeAuthority!;
    var evidence = await authority.LookupAsync(binding, default);
    Check(evidence is { Outcome: ProviderTerminalOutcome.Succeeded } && evidence.Dispatch == binding && evidence.Receipt == dispatch &&
        evidence.Observations.Contains(new ResourceObservation(row, 0.23m)) &&
        evidence.Observations.Contains(new ResourceObservation(tokens, 4)), "restart reconstructs exact observed usage and signed debit");
    Check(await authority.LookupAsync(binding with { Workspace = Guid.NewGuid() }, default) is null &&
        await authority.LookupAsync(binding with { Principal = administrator }, default) is null &&
        await authority.LookupAsync(binding with { LeaseEpoch = 2 }, default) is null &&
        await authority.LookupAsync(binding with { ReservationDigest = new string('F', 64) }, default) is null &&
        await authority.LookupAsync(binding with { Dispatch = Guid.NewGuid() }, default) is null, "foreign binding and missing evidence refused");
    var evidencePath = Directory.GetFiles(root, "*.native-outcome", SearchOption.TopDirectoryOnly).Single();
    var artifact = await File.ReadAllTextAsync(evidencePath);
    Check(!artifact.Contains(prompt, StringComparison.Ordinal) && !artifact.Contains(output, StringComparison.Ordinal) &&
        !artifact.Contains(providerToken, StringComparison.Ordinal), "stored evidence excludes prompt, output and credentials");

    var lease = new LeaseIdentity(job, "fixture-worker", Guid.NewGuid(), 1);
    var scheduled = new ScheduledJob(work, ScheduledState.ReconciliationRequired, now.AddSeconds(-15), null, 1, 3,
        lease, now.AddSeconds(-5), dispatch, Reason: SchedulingReason.UncertainDispatch, Governed: true);
    var initial = new SchedulingSnapshot(
        definitions.Select(definition => new CapacityAccount(definition, 0, Reserved(definition))).ToImmutableArray(),
        [scheduled], definitions.Select(definition => new ResourceReservation(job, 1, definition.Id,
            Reserved(definition), Reserved(definition), null)).ToImmutableArray(), [])
    {
        MembershipEvents =
        [
            new(new(workspace, administrator, 1, WorkspaceRole.Administrator, MembershipStatus.Active), null, now.AddSeconds(-30)),
            new(new(workspace, member, 1, WorkspaceRole.Engineer, MembershipStatus.Invited), administrator, now.AddSeconds(-29)),
            new(new(workspace, member, 2, WorkspaceRole.Engineer, MembershipStatus.Active), member, now.AddSeconds(-28))
        ],
        Clarifications = [new(Guid.NewGuid(), job, 1, ClarificationEventKind.Registered, now.AddSeconds(-15), null, inputs, []),
            new(Guid.NewGuid(), job, 3, ClarificationEventKind.Dispatched, now.AddSeconds(-10), null, inputs, [])
                { ProviderDispatch = binding, RetainsEngineeringOutput = sharedReceipt }]
    };
    var cancelled = postgres is null ? null : await postgres.InterruptAsync(job);
    var version = cancelled?.Version ?? 3;
    IAtomicSchedulingStorage storage = (IAtomicSchedulingStorage?)postgres?.Restart() ??
        new FixtureStorage(initial, now.AddTicks(-(now.Ticks % 10)));
    var heldBefore = (await storage.ReadAsync()).Reservations.Sum(entry => entry.Held);
    Need(heldBefore >= 10.5m, "exact dispatched usage and debit stay held after recovery restart");
    await using var dedicated = new ProviderRegistry();
    if (sharedReceipt)
        dedicated.Register(restarted.ListEnabled().Single().Capabilities, false,
            _ => throw new InvalidOperationException("Outcome recovery must not invoke the provider."),
            monetaryEvidence: null, outcomeAuthority: new ExternalReceiptAuthority(authority, Guid.NewGuid()));
    var recovery = new WorkspaceReconciliation(storage, (_, _) => Task.FromResult<ExecutionRecord?>(null), clock)
        { Providers = sharedReceipt ? dedicated : restarted };
    Task<ReceiptResolution> Resolve(Guid actor, long version, bool current = true) =>
        recovery.ResolveAsync(workspace, actor, job, dispatch, version, () => current, default);
    Check((await Resolve(member, version)).Status == SchedulingStatus.NotFound &&
        (await Resolve(administrator, version, false)).Status == SchedulingStatus.NotFound &&
        (await Resolve(administrator, version - 1)).Status == SchedulingStatus.Conflict &&
        (await storage.ReadAsync()).Reservations.Sum(entry => entry.Held) == heldBefore,
        "unauthorized and stale recovery retain all holds");
    await File.WriteAllTextAsync(evidencePath, artifact.Replace("\"outputTokens\":4", "\"outputTokens\":5", StringComparison.Ordinal));
    Check(await authority.LookupAsync(binding, default) is null && (await Resolve(administrator, version)).Status == SchedulingStatus.Conflict &&
        (await storage.ReadAsync()).Reservations.Sum(entry => entry.Held) == heldBefore, "corrupted observed usage preserves all holds");
    await File.WriteAllTextAsync(evidencePath, artifact);
    var schedulerClient = new DurableScheduling(storage);
    if (fixtureOrder == "scheduler-first")
        Check(await schedulerClient.ReconcileProviderOutcomeAsync(workspace, job, dispatch, dedicated) == SchedulingStatus.Applied &&
            (await Resolve(administrator, version)).Status == SchedulingStatus.AlreadyApplied,
            "management reuses the scheduler-first terminal receipt");
    else
        Check((await Resolve(administrator, version)) is { Status: SchedulingStatus.Applied, State: ScheduledState.Completed } &&
            (await Resolve(administrator, version)).Status == SchedulingStatus.AlreadyApplied, "trusted recovery applies and exact replay is idempotent");
    var settled = await storage.ReadAsync();
    Check(settled.Settlements.Length == 1 && settled.Reservations.All(entry => entry.Held == 0) &&
        settled.Accounts.Where(entry => entry.Definition.Resource == row).All(entry => entry.Consumed == 0.23m) && issued.Count == 3,
        "only one attributed debit and no additional provider effect");
    if (sharedReceipt)
    {
        var engineering = storage is IEngineeringSchedulingReads databaseReads
            ? await databaseReads.ReadEngineeringRunAsync(job, default)
            : EngineeringRunEvidence.FromSnapshot(settled, job);
        Check(engineering.HasExactReceipt && !engineering.HasConflictingReceipt &&
            engineering.LastTerminalReference == $"execution:{dispatch:N}",
            "the single terminal event preserves the exact engineering receipt");
        Check(await schedulerClient.ReconcileProviderOutcomeAsync(workspace, job, dispatch, dedicated) == SchedulingStatus.AlreadyApplied &&
            (await storage.ReadAsync()).Settlements.Length == 1, "subsequent recovery cannot append a second terminal event");
        Check((await Resolve(administrator, version - 1)).Status == SchedulingStatus.Conflict &&
            (await Resolve(member, version)).Status == SchedulingStatus.NotFound, "stale and unauthorized callers cannot read the settled case");
    }
    var location = postgres is null ? "" : " PostgreSQL VerifyFull";
    Console.WriteLine($"V09.1 durable native outcome{location}: {(sharedReceipt ? 12 : 9)} passed, 0 failed, 0 skipped.");
}
finally { Directory.Delete(root, true); }

static QualifiedGateway.Envelope Sign<T>(T payload, ECDsa signer)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, QualifiedGateway.Json);
    return new(1, "ES256", bytes, signer.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
}

static HttpResponseMessage Json<T>(T payload) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(payload, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};

static void Check(bool value, string label)
{
    Need(value, label);
    Console.WriteLine("PASS " + label);
}

static void Need(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
}

sealed class FixtureStorage(SchedulingSnapshot snapshot, DateTimeOffset now) : IAtomicSchedulingStorage, IReconciliationDecisionStore
{
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> apply, CancellationToken token = default)
    {
        var transaction = new SchedulingTransaction(snapshot, now);
        var result = apply(transaction);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }

    public Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision, ExecutionRecord? receipt,
        Func<bool> currentIdentity, CancellationToken token) =>
        TransactAsync(transaction => decision.Evaluate(transaction, currentIdentity(), receipt), token);
}

sealed class ExternalReceiptAuthority(IProviderOutcomeAuthority source, Guid receipt) : IProviderOutcomeAuthority
{
    public string Qualification => source.Qualification;

    public async Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding dispatch, CancellationToken token) =>
        await source.LookupAsync(dispatch, token) is { } outcome
            ? outcome with { Receipt = receipt, RetainedEngineeringOutputVerified = true }
            : null;
}
