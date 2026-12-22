using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Http;

[assembly: SupportedOSPlatform("macos")]

if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0)
    return 2;

const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
var profileName = $"cx-test-{Guid.NewGuid():N}"[..24];
var profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".confluxor-local-profiles", profileName);
var profile = Path.Combine(profileRoot, "profile");
var grants = Path.Combine(profile, "chatgpt-registration");
var engineering = Path.Combine(profile, "engineering");
var senders = Path.Combine(engineering, "senders");
var receiver = Path.Combine(senders, "subscription");
var installation = new PersonalSenderInstallation(Guid.NewGuid(), profileName);
var clock = new TestClock(DateTimeOffset.UtcNow);
var socket = Path.Combine(profileRoot, "s");
var ledger = Path.Combine(profileRoot, "l");
Directory.CreateDirectory(profileRoot, privateDirectory);

try
{
    foreach (var directory in new[] { profile, grants, engineering, senders, receiver, socket, ledger })
        Directory.CreateDirectory(directory, privateDirectory);

    Write(profileRoot, "installation", Encoding.ASCII.GetBytes($"named-v1:{profileName}:{installation.Deployment:D}\n"));
    var route = new NativeInferenceRoute("fixture-provider", NativeInferenceRoute.ChatGpt, "fixture-model",
        "registered-oauth", 32768, 1024, 30)
        { SubscriptionInputLimits = new SubscriptionInputLimits(2000, 32768) };
    var session = new ChatGptRegistration.Session(route.Id, route.Model, "fixture-host", "fixture-client",
        "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(10),
        ["offline_access", "resource.invoke", "chatgpt.tokens.use.direct"]);
    Write(grants, "host.json", JsonSerializer.SerializeToUtf8Bytes(session.HostId));
    var store = new ChatGptCredentialStore(grants, route);
    store.Replace(session);

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var ledgerRoot = PosixPrivateStorage.OpenDirectory(ledger);
    var tlsRequest = new CertificateRequest("CN=fixture", key, HashAlgorithmName.SHA256);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName("localhost");
    tlsRequest.CertificateExtensions.Add(names.Build());
    using var certificate = tlsRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-1), clock.GetUtcNow().AddMinutes(15));
    Write(receiver, "listener.pem", Encoding.UTF8.GetBytes(certificate.ExportCertificatePem()));
    var publicKey = key.ExportSubjectPublicKeyInfo();
    var keyDigest = DedicatedProviderSender.Digest(publicKey);
    var activated = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(route, session));
    var activatedDigest = DedicatedProviderSender.Digest(activated);
    Write(receiver, "authorization.der", publicKey);
    Write(receiver, "subscription.json", activated);
    var sender = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        route, keyDigest, 4096, null, "fixture-price", null, null, SubscriptionCredentialSha256: activatedDigest,
        PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerRoot),
        SubscriptionGrantBindingSha256: SenderSubscriptionActivation.Binding(session), RequireCommittedHandoff: true)
        { PersonalInstallation = installation };
    var senderSettings = JsonSerializer.SerializeToUtf8Bytes(sender, QualifiedGateway.Json);
    Write(receiver, "configuration.json", senderSettings);
    var settings = new DedicatedSubscriptionNativeHost.Settings(1, 41234, installation.Deployment, null,
        null, DedicatedProviderSender.Digest(certificate.RawData), clock.GetUtcNow().AddSeconds(-1),
        "127.0.0.1", 41235, "fixture", "fixture", keyDigest, Guid.NewGuid(),
        MacTlsIngressPath: "/usr/bin/true", MacTlsIngressSha256: keyDigest, MacSocketDirectory: socket)
        { PersonalInstallation = installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind };
    var pin = Settings(settings);
    await Observe(pin);
    var launch = new Dictionary<string, string> {
        ["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = receiver,
        ["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = pin,
        ["CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY"] = profile
    };
    var workerSelection = PersonalCatalogueSelection.ReadLaunch(launch.GetValueOrDefault, installation.Deployment)
        ?? throw new InvalidOperationException("Personal launch selection missing.");
    using var native = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: pin);
    var epoch = native.LoadQualification().EvidenceDigest;
    var configuration = new EngineeringGatewaySettings([], []) { DirectIntents = true, PersonalCatalogueEpoch = epoch };
    var selected = new EngineeringGatewayRoutes(configuration, null, clock, personalInstallation: true, personalCatalogue: workerSelection);
    var gateway = selected.FindService(route.Id) ?? throw new InvalidOperationException("Worker route missing.");
    Require(gateway.EvidenceDigest == epoch && gateway.ModelQualificationCurrent &&
        !gateway.RequiresIndependentReview && selected.RegistrationCurrent(route.Id, clock.Now, hasDirectPolicy: true),
        "Worker admission and native receiver use the same personal epoch");
    Require(!selected.RegistrationCurrent(route.Id, clock.Now), "catalogue alone does not grant direct admission");
    await using var registry = new ProviderRegistry();
    gateway.Register(registry, null, personalInstallation: true);
    var workspace = Guid.NewGuid();
    var work = new ScheduledWork(Guid.NewGuid(), route.Id, "fixture-task", null, "fixture-work",
        "fixture-revision", ExecutionFunding.Subscription, [], clock.Now);
    var grant = new EngineeringRunGrant(work.Id, Guid.NewGuid(), Guid.NewGuid(), work.WorkVersion, "Build",
        route.Id, route.Model, nameof(ExecutionFunding.Subscription), gateway.Recipient, epoch, 0, session.ExpiresAt);
    var request = new GrantedEngineeringGateway(gateway, grant).RoutingFor(work, workspace, clock.Now);
    var decision = EvidenceRouter.Evaluate(registry, request);
    Require(decision.ProposedRoute == gateway.Route && decision.Rationale == RoutingRationale.PinnedPersonalSubscription &&
        decision.Assessments.Single().Coverage == RouteEvidenceCoverage.Unavailable,
        "explicit personal routing applies policy without manufacturing reviewed quality");
    var wrongEpoch = request with { Spending = request.Spending with { PersonalSubscriptionQualification = new string('0', 64) } };
    Require(EvidenceRouter.Evaluate(registry, wrongEpoch).ProposedRoute is null, "routing refuses a mismatched funding qualification");
    try
    {
        EvidenceRouter.Evaluate(registry, request with { PinnedPersonalSubscription = false });
        throw new InvalidOperationException("Ordinary route accepted absent review evidence.");
    }
    catch (ArgumentException)
    {
        Console.WriteLine("PASS ordinary routing still requires review fixtures");
    }
    Refuse(() => new EngineeringGatewayRoutes(configuration, null, clock, personalCatalogue: workerSelection),
        "managed Worker cannot select the personal route");
    Refuse(() => new EngineeringGatewayRoutes(configuration with { PersonalCatalogueEpoch = new string('0', 64) },
        null, clock, personalInstallation: true, personalCatalogue: workerSelection), "Worker refuses mismatched epoch");
    Refuse(() => PersonalCatalogueSelection.ReadLaunch(launch.GetValueOrDefault, Guid.NewGuid()),
        "Worker refuses a different enrolled installation");
    clock.Now = clock.Now.AddSeconds(12);
    await Observe(pin);
    Require(gateway.ModelQualificationCurrent && gateway.VerifiedAt == clock.Now &&
        gateway.StatusExpiresAt == clock.Now.AddSeconds(60) && gateway.EvidenceDigest == epoch,
        "Worker sees a renewed observation without changing the committed epoch");
    clock.Now = clock.Now.AddSeconds(61);
    Require(!selected.RegistrationCurrent(route.Id, clock.Now, hasDirectPolicy: true),
        "Worker registration refuses an expired catalogue observation");
    Refuse(() => PersonalSubscriptionQualification.Read(receiver, pin, installation, clock, clock.Now,
            allowExpiredCatalogue: true, localRecovery: true),
        "a route without a personal Build budget has no local recovery read");
    Refuse(() => (workerSelection with { LocalRecoveryOnly = true }).Open(epoch, clock, null),
        "a closed Worker cannot open an unbudgeted route after its catalogue expired");
    await Observe(pin);
    store.Replace(session with { AccessToken = "rotated-fixture-access" });
    Require(!gateway.ModelQualificationCurrent, "Worker effect-time qualification rejects rotated credentials");
    store.Replace(session);

    var budgetedSender = sender with { Route = route with { PersonalBuildBudget = new(32768, 8192, 262144, 60, 60) } };
    Write(receiver, "configuration.json", JsonSerializer.SerializeToUtf8Bytes(budgetedSender, QualifiedGateway.Json));
    await Observe(pin);
    using var budgetedNative = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: pin);
    var budgetedEpoch = budgetedNative.LoadQualification().EvidenceDigest;
    var stable = budgetedNative.LoadQualification().StableBuildRoute ??
        throw new InvalidOperationException("The policy-bound receiver must identify its stable route.");
    var stableConfiguration = configuration with { PersonalCatalogueEpoch = null, PersonalBuildRoute = stable };
    var beforeRotation = new EngineeringGatewayRoutes(stableConfiguration, null, clock, personalInstallation: true,
        personalCatalogue: workerSelection);
    Require(beforeRotation.FindService(route.Id)?.EvidenceDigest == budgetedEpoch,
        "the pinned stable configuration uses the exact currently activated receiver epoch");
    Refuse(() => new EngineeringGatewayRoutes(stableConfiguration with { PersonalCatalogueEpoch = budgetedEpoch },
        null, clock, personalInstallation: true, personalCatalogue: workerSelection),
        "Worker refuses ambiguous stable and epoch catalogue selectors");
    int catalogueReads = 0;
    bool rejectCatalogue = false;
    var enteredCatalogue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseCatalogue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var renewSelection = workerSelection with { CatalogueTransport = _ =>
        new Catalogue(async token =>
        {
            if (Interlocked.Increment(ref catalogueReads) == 1)
            {
                enteredCatalogue.SetResult();
                await releaseCatalogue.Task.WaitAsync(token);
            }
            return !rejectCatalogue;
        }) };
    var renewable = renewSelection.Open(budgetedEpoch, clock, null);
    clock.Now = clock.Now.AddSeconds(35);
    var firstRenewal = renewable.EnsureCatalogueLaunchWindowAsync(default);
    await enteredCatalogue.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var secondRenewal = renewable.EnsureCatalogueLaunchWindowAsync(default);
    Require(!secondRenewal.IsCompleted && catalogueReads == 1, "the second launch waits for the in-flight catalogue read");
    releaseCatalogue.SetResult();
    var renewed = await Task.WhenAll(firstRenewal, secondRenewal);
    Require(renewed.All(value => value) && catalogueReads == 1 && renewable.ModelQualificationCurrent,
        "near expiry, concurrent eligible stages share one catalogue refresh");

    clock.Now = clock.Now.AddSeconds(61);
    var reopened = renewSelection.Open(budgetedEpoch, clock, null);
    Require(!reopened.ModelQualificationCurrent &&
        !budgetedNative.LoadQualification(allowExpiredCatalogue: true).ModelQualificationCurrent,
        "expired catalogue permits custody startup with dispatch closed");
    var budgetedConfiguration = configuration with { PersonalCatalogueEpoch = budgetedEpoch };
    Refuse(() => new EngineeringGatewayRoutes(budgetedConfiguration, null, clock, personalInstallation: true,
        personalCatalogue: renewSelection), "strict Worker startup refuses an expired catalogue observation");
    var coldRoutes = new EngineeringGatewayRoutes(budgetedConfiguration, null, clock, personalInstallation: true,
        personalCatalogue: renewSelection, retainExpiredMetadata: true);
    await using var coldRegistry = new ProviderRegistry();
    coldRoutes.Register(coldRegistry);
    var coldGateway = coldRoutes.FindService(route.Id) ?? throw new InvalidOperationException("Cold route missing.");
    Require(!coldRegistry.ListRegistered().Single().Enabled &&
        !coldRoutes.RegistrationCurrent(route.Id, clock.Now, hasDirectPolicy: true) && catalogueReads == 1 &&
        LocalExecutionProvisioning.MatchesProviders(coldRegistry, [new(route.Id, ExecutionFunding.Subscription)],
            coldRoutes.RetainsProvisioningMetadata) &&
        !LocalExecutionProvisioning.MatchesProviders(coldRegistry, [new(route.Id, ExecutionFunding.MeteredMonetary)],
            coldRoutes.RetainsProvisioningMetadata),
        "cold Worker accepts exact funding provisioning while the route is disabled without a catalogue read");
    Refuse(() => budgetedNative.LoadQualification(), "expired catalogue cannot authorize a native handoff");

    const string handoffToken = "synthetic-outcome-capability";
    Write(receiver, "handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoffToken)));
    var committed = new ProviderDispatchBinding(workspace, grant.Member, work.Id, Guid.NewGuid(), 1,
        route.Id, route.Model, ExecutionFunding.Subscription, budgetedEpoch, null, work.WorkVersion, keyDigest)
        { PersonalProviderManagedSubscription = true, StableBuildRoute = stable };
    var wire = "synthetic sender input"u8.ToArray();
    var exactPermit = new ExclusiveProviderDispatch(ledger, clock);
    await exactPermit.SendAsync(work.Id, clock.Now.AddSeconds(30), wire, () => true, _ => Task.FromResult(true), default);
    var receipt = new DedicatedSubscriptionHandoff.Receipt(committed.Dispatch, DedicatedProviderSender.Digest("permit"u8.ToArray()),
        ExecutionStatus.Succeeded, "synthetic retained result", new(8, 0, null, 6, null));
    ExclusiveProviderDispatch.RecordSubscriptionOutcome(budgetedSender, committed, DedicatedProviderSender.Digest(wire), receipt, 8192);
    var reader = new DedicatedSubscriptionAuthority(receiver, budgetedNative.LoadQualification(allowExpiredCatalogue: true),
        installation.Deployment, new UnreachableDispatch()) { PersonalInstallation = installation };
    Require(await ReadOutcome(handoffToken, committed) is IValueHttpResult { Value: DedicatedSubscriptionHandoff.Outcome exact } &&
        exact.Binding == committed && exact.Receipt == receipt,
        "authenticated readback returns the exact original journal receipt while the catalogue is expired");
    Require(await ReadOutcome(handoffToken, committed with { LeaseEpoch = 2 }) is IStatusCodeHttpResult { StatusCode: 404 } &&
        await ReadOutcome("wrong-token", committed) is IStatusCodeHttpResult { StatusCode: 403 },
        "outcome readback refuses mismatched dispatch identity and incorrect receiver authority");

    var outputDirectory = Path.Combine(profileRoot, "output");
    Directory.CreateDirectory(outputDirectory, privateDirectory);
    IEngineeringOutputStore outputs = new FileEngineeringCandidateStore(outputDirectory, workspace);
    var workerCredential = JsonSerializer.Serialize(new GatewayInferenceProvider.Credential(reopened.Endpoint.AbsoluteUri,
        reopened.Evidence.CertificateSha256, route.Id, handoffToken), QualifiedGateway.Json);
    var reads = 0;
    var mismatch = false;
    var journal = new DedicatedSubscriptionOutcomeJournal(reopened, outputs, () => workerCredential,
        () => new FixtureOutcomeTransport(async (request, token) =>
        {
            reads++;
            Require(request.Method == HttpMethod.Post && request.RequestUri == reopened.Endpoint &&
                request.Content!.Headers.ContentType?.MediaType == DedicatedSubscriptionHandoff.OutcomeMediaType &&
                request.Headers.Authorization?.Parameter == handoffToken, "the Worker uses only the authenticated readback operation");
            var original = JsonSerializer.Deserialize<ProviderDispatchBinding>(await request.Content!.ReadAsByteArrayAsync(token), QualifiedGateway.Json)!;
            var response = await ReadOutcome(handoffToken, original);
            if (response is not IValueHttpResult { Value: DedicatedSubscriptionHandoff.Outcome outcome })
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (mismatch) outcome = outcome with { Binding = outcome.Binding with { LeaseEpoch = 2 } };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(outcome, QualifiedGateway.Json), Encoding.UTF8, "application/json")
            };
        }));
    mismatch = true;
    Require(await journal.LookupAsync(committed, default) is null && await outputs.ReadAsync(committed.Dispatch, default) is null,
        "a mismatched readback cannot create usage evidence or a retained artifact");
    mismatch = false;
    var recovered = await journal.LookupAsync(committed, default);
    Require(recovered is { RetainedEngineeringOutputVerified: true, Outcome: ProviderTerminalOutcome.Succeeded } &&
        recovered.Dispatch == committed && recovered.Observations.Single(item => item.Resource.Kind == ResourceKind.OutputTokens).Amount == 6 &&
        await outputs.ReadAsync(committed.Dispatch, default) == receipt.Text,
        "the Worker retains exact sender output and reports observed usage before reconciliation");
    Require(await journal.ReadRetainedEngineeringOutputAsync(committed, default) == receipt.Text && reads == 2,
        "a verified output can be read locally without another receiver request");

    var fenced = committed with { Job = Guid.NewGuid(), Dispatch = Guid.NewGuid() };
    var notSent = new DedicatedSubscriptionHandoff.Receipt(fenced.Dispatch, receipt.PermitSha256,
        ExecutionStatus.PolicyUnavailable, null, null) { NotSent = true };
    int authorityChecks = 0;
    int sends = 0;
    int attestations = 0;
    var deadline = clock.Now.AddSeconds(30);
    RefuseSend(() => _ = exactPermit.SendAsync(fenced.Job, deadline, wire, () => ++authorityChecks == 1,
        _ => Task.FromResult(++sends), default, () =>
        {
            ++attestations;
            ExclusiveProviderDispatch.RecordSubscriptionOutcome(budgetedSender, fenced, DedicatedProviderSender.Digest(wire), notSent, 8192);
        }), "a final authority failure after the durable claim prevents transport");
    RefuseSend(() => _ = exactPermit.SendAsync(fenced.Job, deadline, wire, () => true,
        _ => Task.FromResult(++sends), default, () => ++attestations), "the same permit stays fenced after a proven non-send");
    Require(sends == 0 && attestations == 1 &&
        await journal.LookupAsync(fenced, default) is { SenderAttestedNotSent: true, Observations.IsEmpty: true } &&
        await outputs.ReadAsync(fenced.Dispatch, default) is null, "authenticated non-send proof carries no fabricated usage or artifact");

    var interrupted = committed with { Job = Guid.NewGuid(), Dispatch = Guid.NewGuid() };
    RefuseSend(() => _ = exactPermit.SendAsync<int>(interrupted.Job, deadline, wire, () => true,
        _ => throw new InvalidOperationException("synthetic interruption"), default, () => ++attestations),
        "an interruption after the transport boundary remains uncertain");
    Require(attestations == 1 && await journal.LookupAsync(interrupted, default) is null,
        "a transport failure cannot create non-send proof");

    Require(await coldGateway.EnsureCatalogueLaunchWindowAsync(default) && catalogueReads == 2 &&
        budgetedNative.LoadQualification().ModelQualificationCurrent &&
        coldRoutes.RegistrationCurrent(route.Id, clock.Now, hasDirectPolicy: true) && coldRegistry.ListEnabled().Count == 1,
        "the cold Worker registry and receiver become current after one authenticated renewal");

    clock.Now = clock.Now.AddSeconds(61);
    rejectCatalogue = true;
    Require(!await coldGateway.EnsureCatalogueLaunchWindowAsync(default) && !coldGateway.ModelQualificationCurrent &&
        coldRegistry.ListEnabled().Count == 0,
        "failed renewal leaves dispatch closed");
    rejectCatalogue = false;
    store.Replace(session with { AccessToken = "rotated-fixture-access" });
    Require(!await reopened.EnsureCatalogueLaunchWindowAsync(default) && catalogueReads == 3,
        "Worker refuses a changed credential without even attempting a catalogue read");

    var lockFile = Path.Combine(grants, ".registration.lock");
    if (!File.Exists(lockFile)) Write(grants, ".registration.lock", []);
    var pinnedSender = DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(budgetedSender, QualifiedGateway.Json));
    _ = SenderSubscriptionActivation.Activate(receiver, grants, pinnedSender, clock);
    var rotatedEpoch = await PersonalSubscriptionQualification.ObserveAsync(receiver, pin, clock,
        _ => new Catalogue(expectedAccess: "rotated-fixture-access"), default);
    var rotated = workerSelection.Open(rotatedEpoch, clock, null);
    Require(rotated.EvidenceDigest != budgetedEpoch && rotated.StableBuildRoute == stable && rotated.ModelQualificationCurrent &&
        await journal.ReadRetainedEngineeringOutputAsync(committed, default) == receipt.Text,
        "rotation changes the exact sender epoch and preserves the pinned route and completed artifact");
    Require(beforeRotation.FindService(route.Id)?.ModelQualificationCurrent == false,
        "the prior Worker cannot continue under its old receiver epoch after rotation");
    var afterRotation = new EngineeringGatewayRoutes(stableConfiguration, null, clock, personalInstallation: true,
        personalCatalogue: workerSelection);
    Require(afterRotation.FindService(route.Id) is { ModelQualificationCurrent: true } current &&
        current.EvidenceDigest == rotatedEpoch && current.StableBuildRoute == stable,
        "an unchanged stable configuration opens the renewed exact receiver epoch after restart");
    var rotatedReader = new DedicatedSubscriptionAuthority(receiver, rotated, installation.Deployment, new UnreachableDispatch())
        { PersonalInstallation = installation };
    Require(await ReadOutcome(handoffToken, committed, rotatedReader) is IValueHttpResult
        { Value: DedicatedSubscriptionHandoff.Outcome copied } && copied.Binding == committed && copied.Receipt == receipt &&
        await ReadOutcome(handoffToken, committed with { StableBuildRoute = null }, rotatedReader) is
            IStatusCodeHttpResult { StatusCode: 404 },
        "the renewed receiver can read an original pinned outcome and refuses an unbound predecessor epoch");

    // An expired provider grant (ACT-01) must not prevent authenticated local recovery,
    // and must keep refusing every path that can admit, route or send inference.
    var recoveryInstant = clock.Now;
    clock.Now = session.ExpiresAt.AddSeconds(1);
    Refuse(() => PersonalSubscriptionQualification.Read(receiver, pin, installation, clock, clock.Now, allowExpiredCatalogue: true),
        "an expired provider grant refuses the ordinary expired-catalogue read");
    Refuse(() => PersonalSubscriptionQualification.Read(receiver, pin, installation, clock, clock.Now, localRecovery: true),
        "local recovery cannot relax a read that requires a fresh catalogue");
    Require(PersonalSubscriptionQualification.Read(receiver, pin, installation, clock, clock.Now,
            allowExpiredCatalogue: true, localRecovery: true).EpochSha256 == rotatedEpoch,
        "authenticated local recovery reads the exact selected epoch after the provider grant expired");
    using var expiredNative = new DedicatedSubscriptionNativeHost.Selection(receiver, clock, personalSettingsPin: pin);
    Refuse(() => expiredNative.LoadQualification(), "an expired provider grant cannot authorize a native send");
    Refuse(() => expiredNative.LoadQualification(allowExpiredCatalogue: true),
        "an expired provider grant refuses ordinary closed startup without the explicit recovery check");
    var recoveryGateway = expiredNative.LoadQualification(allowExpiredCatalogue: true, localRecovery: true);
    Require(!recoveryGateway.ModelQualificationCurrent && recoveryGateway.EvidenceDigest == rotatedEpoch,
        "the receiver opens the exact epoch for recovery only, never as a current qualification");
    var recoveryReader = new DedicatedSubscriptionAuthority(receiver, recoveryGateway, installation.Deployment,
        new UnreachableDispatch()) { PersonalInstallation = installation };
    Require(await ReadOutcome(handoffToken, committed, recoveryReader) is IValueHttpResult
        { Value: DedicatedSubscriptionHandoff.Outcome expiredRead } && expiredRead.Receipt == receipt &&
        await ReadOutcome("wrong-token", committed, recoveryReader) is IStatusCodeHttpResult { StatusCode: 403 },
        "authenticated outcome readback continues after the provider grant expired and still refuses wrong authority");
    Refuse(() => workerSelection.Open(rotatedEpoch, clock, null),
        "a Worker that can admit or dispatch refuses the expired provider grant");
    var recoveryWorker = (workerSelection with { LocalRecoveryOnly = true }).Open(rotatedEpoch, clock, null);
    await using var recoveryRegistry = new ProviderRegistry();
    recoveryWorker.Register(recoveryRegistry, null, personalInstallation: true);
    Require(recoveryWorker.LocalRecoveryOnly && !recoveryWorker.ModelQualificationCurrent &&
        !recoveryRegistry.ListRegistered().Single().Enabled && recoveryRegistry.ListEnabled().Count == 0 &&
        EvidenceRouter.Evaluate(recoveryRegistry, request with { Spending = request.Spending with
            { PersonalSubscriptionQualification = rotatedEpoch } }).ProposedRoute is null,
        "a closed recovery Worker registers the expired route disabled and routes no inference");
    Refuse(() => new EngineeringGatewayRoutes(stableConfiguration, null, clock, personalInstallation: true,
        personalCatalogue: workerSelection, retainExpiredMetadata: true),
        "installed Worker startup that can admit or dispatch refuses the expired provider grant");
    var recoveryRoutes = new EngineeringGatewayRoutes(stableConfiguration, null, clock, personalInstallation: true,
        personalCatalogue: workerSelection with { LocalRecoveryOnly = true }, retainExpiredMetadata: true);
    await using var installedRecovery = new ProviderRegistry();
    recoveryRoutes.Register(installedRecovery);
    Require(recoveryRoutes.FindService(route.Id)?.EvidenceDigest == rotatedEpoch &&
        installedRecovery.ListEnabled().Count == 0 && !recoveryRoutes.RegistrationCurrent(route.Id, clock.Now, hasDirectPolicy: true) &&
        LocalExecutionProvisioning.MatchesProviders(installedRecovery, [new(route.Id, ExecutionFunding.Subscription)],
            recoveryRoutes.RetainsProvisioningMetadata),
        "installed closed startup keeps exact funding provisioning while the expired route stays disabled");
    // C7c-1: the pilot's provisioning grants an output-token baseline (5120) below the route's need and
    // depends on its pinned v2 personal output policy. A closed recovery start of the current epoch keeps
    // that pinned baseline while the grant and catalogue are expired; nothing else may.
    var installedRecoveryService = recoveryRoutes.FindService(route.Id)!;
    Require(recoveryWorker.CredentialEpochCurrent && recoveryWorker.RetainsPersonalOutputProvisioning &&
        installedRecoveryService.LocalRecoveryOnly && installedRecoveryService.RetainsPersonalOutputProvisioning &&
        !installedRecoveryService.ModelQualificationCurrent,
        "closed recovery startup of the current epoch keeps the pinned personal output provisioning");
    var fencedRecovery = (workerSelection with { LocalRecoveryOnly = true }).Open(rotatedEpoch, clock, () => false);
    Require(fencedRecovery.LocalRecoveryOnly && !fencedRecovery.CredentialEpochCurrent &&
        !fencedRecovery.RetainsPersonalOutputProvisioning && !fencedRecovery.ModelQualificationCurrent,
        "a fenced or withdrawn provider epoch cannot keep personal output provisioning, even closed");
    Require(!new GatewayInferenceProvider(recoveryWorker, recoveryRegistry.ListRegistered().Single().Capabilities)
            .PermitsIssuerInvocation(recoveryWorker.Endpoint),
        "the closed recovery route still refuses inference to the provider");
    var pilotQuarantine = new PersonalQualificationQuarantine(1, installation.Deployment, Guid.NewGuid(), route.Id,
        Guid.NewGuid(), Guid.NewGuid(), rotatedEpoch, new string('a', 64));
    var pilotOutput = new PersonalOutputAdmission(2, installation.Deployment, pilotQuarantine.Workspace, route.Id,
        Guid.NewGuid(), Guid.NewGuid(), OriginalLimit: 5120, OutputLimit: 288781, MaximumResponseTokens: 45056)
        { Quarantines = [pilotQuarantine] };
    var pilotRequired = checked(45056 * EngineeringStageGraph.Roles(false).Length);
    var pilotBaseline = new CapacityDefinition(pilotOutput.GlobalAccount, CapacityScope.Global, null,
        new ResourceKey(ResourceKind.OutputTokens), 5120);
    Require(pilotOutput.Valid && pilotBaseline.Limit < pilotRequired &&
        pilotOutput.AllowsProvisionedBaseline(pilotBaseline, pilotRequired, CapacityScope.Global, null) &&
        pilotOutput.AllowsProvisionedBaseline(pilotBaseline with { Id = pilotOutput.ProviderAccount,
            Scope = CapacityScope.Provider, ScopeId = route.Id }, pilotRequired, CapacityScope.Provider, route.Id),
        "the pilot's 5120 baseline satisfies the route only through its pinned v2 output policy");
    Require(await DedicatedSubscriptionNativeHost.RunAsync(receiver, checkOnly: false, personalSettingsPin: pin, recoveryCheck: true) == 1 &&
        await DedicatedSubscriptionNativeHost.RunAsync(receiver, checkOnly: true, metered: true, personalSettingsPin: pin,
            recoveryCheck: true) == 1,
        "the recovery check cannot start a serving or metered sender");
    clock.Now = recoveryInstant;
    var openWorker = workerSelection.Open(rotatedEpoch, clock, null);
    var openWhileCurrent = !openWorker.LocalRecoveryOnly && openWorker.ModelQualificationCurrent &&
        openWorker.RetainsPersonalOutputProvisioning;
    clock.Now = session.ExpiresAt.AddSeconds(1);
    Require(openWhileCurrent && !openWorker.ModelQualificationCurrent && !openWorker.RetainsPersonalOutputProvisioning,
        "an open process keeps personal output provisioning only while its qualification is current");
    clock.Now = recoveryInstant;

    var verified = PersonalSubscriptionQualification.Read(receiver, pin, installation, clock, clock.Now);
    var differentAccount = verified with { Evidence = verified.Evidence with { GrantBindingSha256 = new string('D', 64) } };
    var differentListener = verified with { Evidence = verified.Evidence with { ListenerCertificateSha256 = new string('E', 64) } };
    var differentAuthority = verified with { Evidence = verified.Evidence with { AuthorityEpoch = Guid.NewGuid() } };
    Require(differentListener.StableBuildRoute() == stable && differentAccount.StableBuildRoute() != stable &&
        differentAuthority.StableBuildRoute() != stable,
        "stable route binding tolerates listener rotation and distinguishes account and sender authority changes");
    return 0;

    Task<IResult> ReadOutcome(string token, ProviderDispatchBinding binding, DedicatedSubscriptionAuthority? authority = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.ContentType = DedicatedSubscriptionHandoff.OutcomeMediaType;
        context.Request.Headers.Authorization = "Bearer " + token;
        context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(binding, QualifiedGateway.Json));
        context.Request.ContentLength = context.Request.Body.Length;
        return (authority ?? reader).HandleAsync(context);
    }

    string Settings(DedicatedSubscriptionNativeHost.Settings value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        Write(receiver, "native-receiver.json", bytes);
        return DedicatedProviderSender.Digest(bytes);
    }

    Task Observe(string settingsPin) => PersonalSubscriptionQualification.ObserveAsync(receiver, settingsPin,
        clock, _ => new Catalogue(), default);

    static void Refuse(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { Console.WriteLine($"PASS {message}"); return; }
        throw new InvalidOperationException(message);
    }

    static void RefuseSend(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { Console.WriteLine($"PASS {message}"); return; }
        throw new InvalidOperationException(message);
    }

}
finally
{
    Directory.Delete(profileRoot, recursive: true);
}

static void Write(string directory, string name, byte[] contents)
{
    using var output = new FileStream(Path.Combine(directory, name), new FileStreamOptions
    {
        Mode = FileMode.Create, Access = FileAccess.Write,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
    output.Write(contents);
}

static void Require(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
    Console.WriteLine($"PASS {message}");
}

sealed class Catalogue(Func<CancellationToken, Task<bool>>? visible = null, string expectedAccess = "fixture-access") : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri != ChatGptRegistration.ModelsEndpoint ||
            request.Headers.Authorization?.Parameter != expectedAccess)
            throw new InvalidOperationException("Catalogue did not use the activated grant and fixed endpoint.");
        if (visible is not null && !await visible(cancellationToken)) return new(HttpStatusCode.ServiceUnavailable);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"models":[{"slug":"fixture-model","visibility":"list"}]}""",
                Encoding.UTF8, "application/json")
        };
    }
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    internal DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class UnreachableDispatch : ISenderDispatchAuthority
{
    public Task<Task<T>?> BeginAsync<T>(ProviderDispatchBinding binding, string task, SubscriptionInputDispatchCheck check,
        DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        throw new Exception("An outcome read must never enter sender dispatch authority.");
}

sealed class FixtureOutcomeTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> read) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        read(request, cancellationToken);
}
