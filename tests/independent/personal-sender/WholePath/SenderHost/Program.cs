using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Builder;
using Host = Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// The real sender and the Worker's real side of a call, for test_whole_path.py. The scheduler's database and the TLS
// program in front of the receiver are replaced. Everything after that is real: the proof checks, the guard's client, the
// permit ledger, the pinned transport folder and the native HTTPS library.
// Usage: SenderHost install SETTINGS (writes what an installer would) or SenderHost serve SETTINGS
var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(args[1]), JsonSerializerOptions.Web)!;
if (args[0] == "install")
{
    Console.WriteLine(JsonSerializer.Serialize(Installer.Install(settings)));
    return 0;
}
await using var running = await Running.Start(settings);
Console.WriteLine("{\"ready\":true}");
var output = new Lock();
var work = new List<Task>();
while (await Console.In.ReadLineAsync() is { } line)
{
    var command = JsonSerializer.Deserialize<Command>(line, JsonSerializerOptions.Web)!;
    work.Add(Task.Run(async () =>
    {
        object answer;
        try { answer = await running.Do(command); }
        catch (Exception error) { answer = new { error = error.GetType().Name + ": " + error.Message }; }
        lock (output) Console.WriteLine(JsonSerializer.Serialize(new { command.Id, answer }, JsonSerializerOptions.Web));
    }));
}
await Task.WhenAll(work);
return 0;

internal sealed record Settings(string Installer, string Sender, string Ledger, string ReceiverSockets, string GuardSockets, Guid Deployment,
    string Profile, string Model, string? ProofKey, string? Account, string? Guard, string? Program, string? NetworkLimit, string TlsHelper,
    string Library, string Root, string Revocations, string? Pin, string? TransportPin);
internal sealed record Command(int Id, string Do, string? Proof, string? Prompt, int Seconds, Guid Dispatch);

internal static class Installer
{
    internal const string Handoff = "made-up-handoff-token";

    internal static object Install(Settings settings)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var me = PosixPrivateStorage.User;
        using ECDsa permitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256), listenerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256),
            databaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authority = permitKey.ExportSubjectPublicKeyInfo();
        using var ledger = PosixPrivateStorage.OpenDirectory(settings.Ledger);
        var installation = new PersonalSenderInstallation(settings.Deployment, settings.Profile);
        var limits = PersonalBuildLimits.PilotCeilings;
        var native = new NativeInferenceRoute("chatgpt-direct", NativeInferenceRoute.ChatGpt, settings.Model, "registered-oauth", 4096, 1024, 120)
        {
            SubscriptionInputLimits = SubscriptionInputLimits.Default,
            PersonalBuildBudget = new(limits.FinalUtf8Bytes, limits.WritableExcerptBytes, limits.RawStreamBytes, limits.CoordinationSeconds, limits.CatalogueValiditySeconds)
        };
        var sender = new DedicatedProviderSender.Configuration(1, me, me + 1, native, DedicatedProviderSender.Digest(authority), 4096, null, "included", null, null,
            PermitLedgerDirectory: settings.Ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledger),
            SubscriptionGrantBindingSha256: settings.Account, RequireCommittedHandoff: true) { PersonalInstallation = installation };
        var certificate = Certificate(listenerKey, "localhost", authority: false, now);
        var database = Encoding.ASCII.GetBytes(X509CertificateLoader.LoadCertificate(Certificate(databaseKey, "made-up database root", authority: true, now)).ExportCertificatePem());
        var helper = DedicatedProviderSender.Digest(File.ReadAllBytes(settings.TlsHelper));
        var key = Convert.FromBase64String(settings.ProofKey!);
        var hex = new string('1', 64);
        var route = new PersonalSenderRoute(1, PersonalSenderRoute.ExpectedPurpose, installation, Guid.NewGuid(), 4321, now.AddDays(-1), certificate, sender, key,
            Convert.ToHexString(SHA256.HashData(key)), settings.Guard!, settings.Program!, helper, settings.NetworkLimit!, hex, hex,
            Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(Handoff))));
        Write(Path.Combine(settings.Installer, "service.json"), Json(new PersonalSenderService(1, PersonalSenderService.ExpectedPurpose, settings.Deployment, settings.Profile,
            me + 1, me, me + 2, settings.Sender, settings.GuardSockets)), 0b110_100_100);
        Write(Path.Combine(settings.Installer, "route.json"), Json(route), 0b110_100_100);

        var receiver = Json(new Host.Settings(1, route.Port, settings.Deployment, null, null, DedicatedProviderSender.Digest(certificate), route.QualifiedSince,
            "localhost", 5432, "made_up", "made_up", DedicatedProviderSender.Digest(database), route.AuthorityEpoch, settings.TlsHelper, helper, settings.ReceiverSockets)
            { PersonalInstallation = installation, QualificationMode = PersonalSubscriptionQualification.EvidenceKind });
        byte[] library = File.ReadAllBytes(settings.Library), root = File.ReadAllBytes(settings.Root), revocations = File.ReadAllBytes(settings.Revocations);
        var selection = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, librarySha256 = DedicatedProviderSender.Digest(library),
            rootSha256 = DedicatedProviderSender.Digest(root), revocationsSha256 = DedicatedProviderSender.Digest(revocations) });
        Directory.CreateDirectory(Path.Combine(settings.Sender, "transport"), (UnixFileMode)0b111_000_000);
        foreach (var (name, content) in new (string, byte[])[] {
            ("native-receiver.json", receiver), ("configuration.json", Json(sender)),
            ("listener.pem", Encoding.ASCII.GetBytes(X509CertificateLoader.LoadCertificate(certificate).ExportCertificatePem())),
            ("listener.p12", [1]), ("listener-password", [1]), ("authorization.der", authority), ("permit-authority.pkcs8", permitKey.ExportPkcs8PrivateKey()),
            ("handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(Handoff))), ("database-password", "made-up"u8.ToArray()), ("database-ca.pem", database),
            ("transport/bridge.dylib", library), ("transport/root.der", root), ("transport/revocations.pem", revocations), ("transport/selection.json", selection) })
            Write(Path.Combine(settings.Sender, name), content, 0b110_000_000);
        return new { pin = DedicatedProviderSender.Digest(receiver), transportPin = DedicatedProviderSender.Digest(selection), routeSha256 = route.StableRoute.ToUpperInvariant() };
    }

    private static byte[] Json<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);

    private static void Write(string path, byte[] content, int mode)
    {
        using (var stream = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = (UnixFileMode)0b110_000_000 }))
            stream.Write(content);
        File.SetUnixFileMode(path, (UnixFileMode)mode);
    }

    private static byte[] Certificate(ECDsa key, string name, bool authority, DateTimeOffset now)
    {
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        if (authority) request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        else
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(name);
            request.CertificateExtensions.Add(names.Build());
        }
        using var made = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(300));
        return made.RawData;
    }
}

/// <summary>The receiver on its private socket, and the Worker's view of the same installed route.</summary>
internal sealed class Running : ISenderDispatchAuthority, IAsyncDisposable
{
    private readonly Dictionary<Guid, DedicatedProviderSender.Permit> permits = [];
    private readonly PersonalProofSource worker;
    private readonly QualifiedGateway gateway;
    private readonly PersonalSenderRoute route;
    private readonly Host.Selection state;
    private readonly WebApplication app;

    private Running(Settings settings)
    {
        string service = Path.Combine(settings.Installer, "service.json"), installed = Path.Combine(settings.Installer, "route.json");
        // As in RunGuardedAsync. Only the installer's account, the database and the guard's account are replaced.
        var start = PersonalSenderStart.Load(service, installed, TimeProvider.System, PosixPrivateStorage.User);
        state = new(start.Service.SenderDirectory, TimeProvider.System, personalSettingsPin: settings.Pin, guarded: start);
        var opened = state.LoadQualification(allowExpiredCatalogue: true, localRecovery: true);
        state.RequirePrivateFiles(opened);
        var native = opened.DedicatedSubscriptionRoute;
        var transport = PersonalSubscriptionTransport.LoadConnected(state.Directory, settings.TransportPin!, native.Endpoint, native.MaximumResponseStreamBytes,
            native.TimeoutSeconds, opened.LocalSubscriptionLimits!.MaximumSerializedBytes);
        app = Host.Build(state, this, start, start.Guard(transport, new PersonalGuardClient(start.Service.GuardSocket, PosixPrivateStorage.User)));

        route = PersonalSenderRoute.Load(installed, PosixPrivateStorage.User);
        worker = new(route, TimeProvider.System);
        gateway = worker.Open(route.StableRoute, null);
    }

    internal static async Task<Running> Start(Settings settings)
    {
        var running = new Running(settings);
        await running.app.StartAsync();
        return running;
    }

    internal async Task<object> Do(Command command)
    {
        DedicatedProviderSender.Permit? permit;
        lock (permits) permits.TryGetValue(command.Dispatch, out permit);
        switch (command.Do)
        {
            case "prove": return new { refusal = worker.Accept(Encoding.ASCII.GetBytes(command.Proof!)).ToString() };
            // With a dispatch, a second permit for the same work.
            case "prepare": return Prepare(command.Prompt!, command.Seconds, permit?.Scope.WorkId ?? Guid.NewGuid());
            case "send":
                var sent = 0;
                var result = await DedicatedSubscriptionHandoff.SendAsync(gateway, ExecutionRequest.ForPureInference(permit!.Prompt, route.Sender.Route.Model), permit,
                    Installer.Handoff, () => new Plain(state.MacSocket!, () => sent++), new(route.Sender.Route.Id, SubscriptionInputLimits.Default, 1, 1), default);
                return new { status = result.Status.ToString(), text = result.FinalResponse, input = result.Usage?.InputTokens, sent };
            // Past the Worker's own check, with any proof or none.
            case "raw": return await Post(DedicatedSubscriptionHandoff.SerializePermit(permit!), "application/json", command.Proof);
            case "outcome": return await Post(JsonSerializer.SerializeToUtf8Bytes(permit!.DispatchBinding, QualifiedGateway.Json), DedicatedSubscriptionHandoff.OutcomeMediaType, null);
            default: throw new InvalidOperationException("unknown command");
        }
    }

    private object Prepare(string prompt, int seconds, Guid job)
    {
        var (sender, now) = (route.Sender, DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var scope = new ScheduledProviderScope(Dispatch: Guid.NewGuid(), Workspace: Guid.NewGuid(), Member: Guid.NewGuid(), WorkId: job, "task", "revision");
        var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1, sender.Route.Id, sender.Route.Model,
            ExecutionFunding.Subscription, gateway.EvidenceDigest, null, scope.Revision, new('5', 64)) { PersonalProviderManagedSubscription = true };
        var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope, gateway.Evidence.DedicatedSubscription!.ConfigurationSha256,
            sender.Route.Endpoint.AbsoluteUri, sender.Route.Model, prompt, DedicatedProviderSender.Digest(OpenAiResponsesProvider.SubscriptionPayload(sender.Route.Model, prompt)),
            sender.InputTokens, sender.Route.OutputTokens, sender.PriceVersion, 0, now, now.AddSeconds(seconds), binding)
            { WorkspaceSubscriptionInputLimits = SubscriptionInputLimits.Default };
        lock (permits) permits.Add(scope.Dispatch, permit);
        return new { dispatch = scope.Dispatch, work = scope.WorkId, permitSha256 = DedicatedProviderSender.Digest(DedicatedSubscriptionHandoff.SerializePermit(permit)),
            permitDeadlineUnixMs = permit.Deadline.ToUnixTimeMilliseconds() };
    }

    private async Task<object> Post(byte[] body, string type, string? proof)
    {
        using var client = new HttpClient(new Plain(state.MacSocket!)) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint) { Content = new ByteArrayContent(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Installer.Handoff);
        if (proof is not null) request.Headers.Add(PersonalGuardedRoute.ProofHeader, proof);
        request.Content.Headers.ContentType = new(type);
        using var response = await client.SendAsync(request);
        return new { status = (int)response.StatusCode, body = await response.Content.ReadAsStringAsync() };
    }

    async Task<Task<T>?> ISenderDispatchAuthority.BeginAsync<T>(ProviderDispatchBinding binding, string task, SubscriptionInputDispatchCheck check,
        DateTimeOffset deadline, Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        await Task.Yield();
        return begin(token);
    }

    // The TLS program normally ends the encrypted hop and passes the request to this socket.
    private sealed class Plain(string socket, Action? asked = null) : DelegatingHandler(new SocketsHttpHandler
    {
        ConnectCallback = async (_, token) =>
        {
            var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), token);
            return new NetworkStream(connection, ownsSocket: true);
        }
    })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            asked?.Invoke();
            request.RequestUri = new UriBuilder(request.RequestUri!) { Scheme = "http" }.Uri;
            return base.SendAsync(request, token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var soon = new CancellationTokenSource(1000);
        await app.StopAsync(soon.Token);
        await app.DisposeAsync();
        state.Dispose();
    }
}
