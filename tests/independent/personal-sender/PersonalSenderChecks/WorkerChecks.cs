using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using static Checks;

/// <summary>The Worker's side: it reads the installer's public route and the signed proof, and nothing of the sender's.</summary>
internal static class WorkerChecks
{
    internal static async Task Run(Checks checks)
    {
        var me = PosixPrivateStorage.User;
        using var guardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = new SendingChecks.MovableClock();
        var start = clock.Now;
        var route = Example(guardKey, start);
        long Now() => clock.Now.ToUnixTimeMilliseconds();
        SenderProof.Payload Proof(long sequence = 1) => new(1, SenderProof.Purpose, route.Trust.Binding, start.ToUnixTimeMilliseconds() - 1000,
            sequence, Now(), Now() + 60_000, null);
        byte[] Sign(SenderProof.Payload proof) => SenderProof.Sign(proof, guardKey);
        void Reset() { clock.Now = start; clock.Elapsed = TimeSpan.Zero; }

        // ---- the installer's file

        string Written(PersonalSenderRoute value, Func<string, string>? change = null)
        {
            var path = Path.Combine(checks.Folder(), "route.json");
            var text = Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json));
            File.WriteAllText(path, change?.Invoke(text) ?? text);
            File.SetUnixFileMode(path, (UnixFileMode)0b110_100_100);
            return path;
        }
        await checks.Check("the installed route is read back unchanged", () =>
            Require(JsonSerializer.Serialize(PersonalSenderRoute.Load(Written(route), me), QualifiedGateway.Json) ==
                JsonSerializer.Serialize(route, QualifiedGateway.Json), "changed"), macOnly: true);
        await checks.Check("a route file of another account is refused", () => Refused(() => PersonalSenderRoute.Load(Written(route), me + 1), "another owner"));
        await checks.Check("a route file that others can change is refused", () =>
        {
            var path = Written(route);
            File.SetUnixFileMode(path, (UnixFileMode)0b110_110_100);
            Refused(() => PersonalSenderRoute.Load(path, me), "writable");
        });
        await checks.Check("a missing, damaged or longer route file is refused", () =>
        {
            Refused(() => PersonalSenderRoute.Load(Path.Combine(checks.Folder(), "route.json"), me), "missing");
            Refused(() => PersonalSenderRoute.Load(Written(route, _ => "{}"), me), "empty");
            Refused(() => PersonalSenderRoute.Load(Written(route, text => text[..^1] + ",\"token\":\"x\"}"), me), "an extra field");
            Refused(() => PersonalSenderRoute.Load(Written(route, text => text + new string(' ', PersonalSenderRoute.MaximumBytes)), me), "too long");
        });

        var sender = route.Sender;
        var wrong = new (string Name, PersonalSenderRoute Route)[]
        {
            ("another version", route with { Version = 2 }), ("another purpose", route with { Purpose = "other" }),
            ("no installation", route with { Installation = route.Installation with { Deployment = Guid.Empty } }),
            ("another installation than its sender", route with { Installation = route.Installation with { Deployment = Guid.NewGuid() } }),
            ("an invalid profile", Profile("Not Valid")), ("no authority", route with { AuthorityEpoch = Guid.Empty }),
            ("a system port", route with { Port = 443 }), ("no such port", route with { Port = 65536 }),
            ("no start", route with { QualifiedSince = default }),
            ("a proof key that differs from its pin", route with { ProofKeySha256 = Hex('0') }),
            ("a damaged proof key", route with { ProofKey = [1, 2, 3], ProofKeySha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })) }),
            ("no guard hash", route with { GuardSha256 = "" }), ("a lowercase hash", route with { SenderSha256 = Hex('d').ToLowerInvariant() }),
            ("no TLS helper hash", route with { TlsHelperSha256 = "x" }), ("no network limit hash", route with { NetworkLimitSha256 = "x" }),
            ("no enrolled receiver settings", route with { EnrolledReceiverSettingsSha256 = "" }),
            ("no enrolled certificate", route with { EnrolledCertificateSha256 = "x" }),
            ("a lowercase token hash", route with { HandoffTokenSha256 = Hex('a') }),
            ("a damaged certificate", route with { ListenerCertificate = [1] }),
            ("a certificate for another name", route with { ListenerCertificate = Certificate(start, "example.invalid") }),
            ("a certificate of another issuer", route with { ListenerCertificate = Issued(start) }),
            ("a sender with a saved token", Sender(sender with { SubscriptionCredentialSha256 = Hex('9') })),
            ("a sender without an account", Sender(sender with { SubscriptionGrantBindingSha256 = null })),
            ("a sender without a permit key", Sender(sender with { AuthorizationKeySha256 = "" })),
            ("a sender without the committed handoff", Sender(sender with { RequireCommittedHandoff = false })),
            ("one account for owner and sender", Sender(sender with { WorkerUid = sender.SenderUid })),
            ("a sender that is root", Sender(sender with { SenderUid = 0 })), ("an owner that is root", Sender(sender with { WorkerUid = 0 })),
            ("a shared system account", Sender(sender with { SenderUid = uint.MaxValue - 1 })),
            ("another transport", Sender(sender with { TransportPolicy = "hybrid-required" })),
            ("another sender version", Sender(sender with { Version = 2 })),
            ("no input tokens", Sender(sender with { InputTokens = 0 })), ("too many input tokens", Sender(sender with { InputTokens = 4097 })),
            ("no price", Sender(sender with { PriceVersion = "" })), ("no ledger", Sender(sender with { PermitLedgerIdentity = null })),
            ("no ledger folder", Sender(sender with { PermitLedgerDirectory = null })),
            ("a route without a Build budget", Sender(sender with { Route = sender.Route with { PersonalBuildBudget = null, TimeoutSeconds = 30 } })),
            ("an API key route", Sender(sender with { Route = sender.Route with { Protocol = NativeInferenceRoute.Responses, Authentication = "api-key" } })),
            ("a registration folder", Sender(sender with { Route = sender.Route with { RegistrationDirectory = "/private/tmp/x" } })),
            ("too many output tokens", Sender(sender with { Route = sender.Route with { OutputTokens = 1_000_000 } }))
        };
        foreach (var (name, value) in wrong)
            await checks.Check("a route with " + name + " is refused", () =>
            {
                Refused(() => PersonalSenderRoute.Load(Written(value), me), name);
                Refused(() => _ = new PersonalProofSource(value, clock), name);
            });
        PersonalSenderRoute Sender(DedicatedProviderSender.Configuration value) => route with { Sender = value };
        PersonalSenderRoute Profile(string name)
        {
            var installation = route.Installation with { Profile = name };
            return route with { Installation = installation, Sender = sender with { PersonalInstallation = installation } };
        }

        // ---- the lasting identity

        await checks.Check("a proof names this route, account, model and address", () =>
        {
            var binding = route.Trust.Binding;
            Require(binding.RouteSha256 == route.StableRoute.ToUpperInvariant() && binding.AccountSha256 == sender.SubscriptionGrantBindingSha256 &&
                binding.Model == sender.Route.Model && binding.Destination == sender.Route.Endpoint.AbsoluteUri &&
                binding.Deployment == route.Installation.Deployment && binding.Profile == route.Installation.Profile &&
                binding.GuardSha256 == route.GuardSha256 && binding.SenderSha256 == route.SenderSha256 &&
                binding.TlsHelperSha256 == route.TlsHelperSha256 && binding.NetworkLimitSha256 == route.NetworkLimitSha256, binding.ToString());
        });
        await checks.Check("new programs, a new key or certificate keep the route's identity, another account or permit key does not", () =>
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            foreach (var same in new[] { route with { GuardSha256 = Hex('0') }, Example(other, start) with { Installation = route.Installation,
                Sender = sender, AuthorityEpoch = route.AuthorityEpoch }, route with { ListenerCertificate = Certificate(start, "localhost") } })
                Require(same.StableRoute == route.StableRoute, "changed");
            foreach (var another in new[] { Sender(sender with { SubscriptionGrantBindingSha256 = Hex('0') }),
                Sender(sender with { AuthorizationKeySha256 = Hex('0') }), Sender(sender with { PermitLedgerIdentity = "other" }),
                route with { AuthorityEpoch = Guid.NewGuid() } })
                Require(another.StableRoute != route.StableRoute, "unchanged");
        });
        await checks.Check("calls name the lasting route, so a renewal or a new setting needs no database change", () =>
        {
            QualifiedGateway Open(PersonalSenderRoute value) => new PersonalProofSource(value, clock).Open(value.StableRoute, null);
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var key = other.ExportSubjectPublicKeyInfo();
            var gateway = Open(route);
            Require(gateway.EvidenceDigest == route.Trust.Binding.RouteSha256 && gateway.EvidenceDigest == route.StableRoute.ToUpperInvariant(), gateway.EvidenceDigest);
            foreach (var same in new[] { route with { ListenerCertificate = Certificate(start, "localhost") }, route with { TlsHelperSha256 = Hex('0') },
                route with { SenderSha256 = Hex('0'), GuardSha256 = Hex('0'), NetworkLimitSha256 = Hex('0') },
                route with { ProofKey = key, ProofKeySha256 = Convert.ToHexString(SHA256.HashData(key)) },
                Sender(sender with { Route = sender.Route with { TimeoutSeconds = 119, OutputTokens = 1000 } }) })
            {
                var changed = Open(same);
                Require(changed.EvidenceDigest == gateway.EvidenceDigest && changed.StableBuildRoute == gateway.StableBuildRoute, "changed");
                Require(changed.CredentialVariable == gateway.CredentialVariable, "the Worker's token no longer fits");
            }
            foreach (var another in new[] { Sender(sender with { SubscriptionGrantBindingSha256 = Hex('0') }), route with { AuthorityEpoch = Guid.NewGuid() },
                route with { Port = 4322 }, Sender(sender with { AuthorizationKeySha256 = Hex('0') }) })
                Require(Open(another).EvidenceDigest != gateway.EvidenceDigest, "unchanged");
        });
        await checks.Check("new settings change the hash that a permit must name", () => Require(
            new PersonalProofSource(Sender(sender with { Route = sender.Route with { TimeoutSeconds = 119 } }), clock).Open(route.StableRoute, null)
                .Evidence.DedicatedSubscription!.ConfigurationSha256 !=
            new PersonalProofSource(route, clock).Open(route.StableRoute, null).Evidence.DedicatedSubscription!.ConfigurationSha256, "unchanged"));
        await checks.Check("the Worker's token belongs to the enrolled certificate, and TLS to the current one", () =>
        {
            var gateway = new PersonalProofSource(route, clock).Open(route.StableRoute, null);
            Require(gateway.CredentialCertificateSha256 == Hex('2') && gateway.Evidence.CertificateSha256 == DedicatedProviderSender.Digest(route.ListenerCertificate),
                gateway.CredentialCertificateSha256);
        });

        // ---- the gateway and its proofs

        async Task Case(string name, Func<PersonalProofSource, QualifiedGateway, Task> body) => await checks.Check(name, async () =>
        {
            Reset();
            var source = new PersonalProofSource(route, clock);
            await body(source, source.Open(route.StableRoute, null));
        });
        Task Quick(string name, Action<PersonalProofSource, QualifiedGateway> body) =>
            Case(name, (source, gateway) => { body(source, gateway); return Task.CompletedTask; });

        await Quick("without a proof the route is not current", (_, gateway) =>
            Require(!gateway.Current && !gateway.ModelQualificationCurrent && gateway.SenderProof?.Invoke() is null && gateway.SenderProof is not null, "current"));
        await Quick("a proof makes the route current for as long as it lasts", (source, gateway) =>
        {
            var proof = Sign(Proof());
            Require(source.Accept(proof) == SenderProof.Refusal.None, "refused");
            Require(gateway.ModelQualificationCurrent && gateway.SenderProof!()!.AsSpan().SequenceEqual(proof) &&
                gateway.VerifiedAt == start && gateway.StatusExpiresAt == start.AddSeconds(60), $"{gateway.VerifiedAt} {gateway.StatusExpiresAt}");
            clock.Now += TimeSpan.FromMilliseconds(59_999);
            Require(gateway.ModelQualificationCurrent, "ended early");
            clock.Now += TimeSpan.FromMilliseconds(1);
            Require(!gateway.Current && gateway.SenderProof!() is null, "still current");
        });
        await Quick("setting the clock back does not make the proof last longer", (source, gateway) =>
        {
            source.Accept(Sign(Proof()));
            clock.Elapsed += TimeSpan.FromSeconds(60);
            clock.Now += TimeSpan.FromSeconds(1);
            Require(!gateway.Current && gateway.SenderProof!() is null, "still current");
        });
        await Quick("a new proof keeps the route's identity and evidence", (source, gateway) =>
        {
            source.Accept(Sign(Proof()));
            var (evidence, stable) = (gateway.EvidenceDigest, gateway.StableBuildRoute);
            clock.Now += TimeSpan.FromSeconds(50);
            Require(source.Accept(Sign(Proof(2))) == SenderProof.Refusal.None && gateway.EvidenceDigest == evidence &&
                gateway.StableBuildRoute == stable && stable == route.StableRoute && gateway.StatusExpiresAt == clock.Now.AddSeconds(60), "changed");
        });
        await Quick("a refused proof leaves the last good one in place", (source, gateway) =>
        {
            var good = Sign(Proof(5));
            source.Accept(good);
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Require(source.Accept(SenderProof.Sign(Proof(6), other)) == SenderProof.Refusal.Signature, "another key");
            Require(source.Accept(Sign(Proof(4))) == SenderProof.Refusal.Sequence, "an older proof");
            Require(source.Accept(Sign(Proof(6) with { Binding = route.Trust.Binding with { AccountSha256 = Hex('0') } })) == SenderProof.Refusal.Binding, "another account");
            Require(source.Accept(Sign(Proof(6) with { Call = new(Guid.NewGuid(), Hex('1'), Now() + 100_000) })) == SenderProof.Refusal.Call, "a call proof");
            Require(gateway.SenderProof!()!.AsSpan().SequenceEqual(good) && gateway.Current, "lost");
        });
        await Quick("a proof that cannot be a header is refused", (source, gateway) =>
        {
            byte[] spaced = [.. "{\n"u8, .. Sign(Proof())[1..]];
            Require(source.Accept(spaced) == SenderProof.Refusal.Malformed && !gateway.Current, "accepted");
        });
        await Quick("changing the caller's bytes later changes nothing", (source, gateway) =>
        {
            var proof = Sign(Proof());
            source.Accept(proof);
            Array.Clear(proof);
            Require(gateway.Current && gateway.SenderProof!()![0] == '{', "changed");
            Array.Clear(gateway.SenderProof!()!);
            Require(gateway.Current && gateway.SenderProof!()![0] == '{', "changed through the gateway");
        });
        await Quick("the owner's confirmation bounds the route for 30 days", (source, gateway) =>
        {
            source.Accept(Sign(Proof()));
            Require(gateway.ExpiresAt == start.AddSeconds(-1).AddDays(30), gateway.ExpiresAt.ToString("O"));
        });
        await checks.Check("the sender's certificate bounds the route when it ends sooner", () =>
        {
            Reset();
            clock.Now = start.AddDays(299).AddHours(23);
            var source = new PersonalProofSource(route, clock);
            var gateway = source.Open(route.StableRoute, null);
            source.Accept(Sign(Proof() with { OwnerConfirmedUnixMs = Now() - 1000 }));
            Require(gateway.Current && gateway.ExpiresAt == start.AddDays(300), gateway.ExpiresAt.ToString("O"));
            Reset();
        });
        await checks.Check("a fenced credential epoch closes the route", () =>
        {
            Reset();
            var open = true;
            var source = new PersonalProofSource(route, clock);
            var gateway = source.Open(route.StableRoute, () => open);
            source.Accept(Sign(Proof()));
            Require(gateway.Current, "closed");
            open = false;
            Require(!gateway.Current, "open");
        });
        await checks.Check("a Build pinned to another route is refused", () =>
        {
            Refused(() => new PersonalProofSource(route, clock).Open(Hex('0').ToLowerInvariant(), null), "another route");
            Refused(() => new PersonalProofSource(route, clock).Open(route.StableRoute.ToUpperInvariant(), null), "another spelling");
        });
        await checks.Check("an expired sender certificate closes the route", () =>
        {
            Reset();
            var source = new PersonalProofSource(route, clock);
            var gateway = source.Open(route.StableRoute, null);
            clock.Now += TimeSpan.FromDays(400);
            source.Accept(Sign(Proof() with { OwnerConfirmedUnixMs = Now() - 1000 }));
            Require(!gateway.Current && gateway.SenderProof!() is null, "still current");
            Reset();
        });
        await checks.Check("the gateway keeps the renewal that its owner supplies", async () =>
        {
            Reset();
            var asked = TimeSpan.Zero;
            var gateway = new PersonalProofSource(route, clock).Open(route.StableRoute, null, (duration, _) => { asked = duration; return Task.FromResult(false); });
            Require(!await gateway.EnsureCatalogueLaunchWindowAsync(default) && asked == TimeSpan.FromSeconds(120), asked.ToString());
        });

        // ---- the request to the sender

        await Case("the Worker sends the current proof beside the permit", async (source, gateway) =>
        {
            var proof = Sign(Proof());
            source.Accept(proof);
            string[]? sent = null;
            await Send(gateway, request => sent = [.. request.Headers.GetValues(PersonalGuardedRoute.ProofHeader)]);
            Require(sent is [var one] && one == Encoding.ASCII.GetString(proof), "another header");
        });
        await Case("without a current proof the Worker sends nothing", async (source, gateway) =>
        {
            source.Accept(Sign(Proof()));
            clock.Now += TimeSpan.FromSeconds(60);
            var sent = false;
            var result = await Send(gateway, _ => sent = true);
            Require(!sent && result.Status == ExecutionStatus.PolicyUnavailable, "sent");
        });
        await checks.Check("today's personal route sends no such header", async () =>
        {
            Reset();
            var gateway = QualifiedGateway.FromPersonalCatalogue(route.Verified with { GrantExpiresAt = start.AddHours(1) }, clock, () => true,
                () => (start, start.AddMinutes(1)));
            var (sent, named) = (false, true);
            await Send(gateway, request => (sent, named) = (true, request.Headers.Contains(PersonalGuardedRoute.ProofHeader)));
            Require(sent && !named && gateway.SenderProof is null && gateway.ExpiresAt == start.AddHours(1), "changed");
        });

        async Task<ExecutionResult> Send(QualifiedGateway gateway, Action<HttpRequestMessage> see)
        {
            var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision");
            var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1, sender.Route.Id, sender.Route.Model,
                ExecutionFunding.Subscription, gateway.EvidenceDigest, null, scope.Revision, Hex('5')) { PersonalProviderManagedSubscription = true };
            var permit = new DedicatedProviderSender.Permit(1, "exclusive-provider-send-v1", scope, Hex('1'), sender.Route.Endpoint.AbsoluteUri,
                sender.Route.Model, "Made-up request.", Hex('2'), 4096, 1024, "included", 0, clock.Now, clock.Now.AddSeconds(50), binding);
            return await DedicatedSubscriptionHandoff.SendAsync(gateway, ExecutionRequest.ForPureInference("Made-up request.", sender.Route.Model),
                permit, "made-up-handoff-token", () => new Seen(see), new(sender.Route.Id, SubscriptionInputLimits.Default, 1, 1), default);
        }
    }

    private sealed class Seen(Action<HttpRequestMessage> see) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            see(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        }
    }

    internal static PersonalSenderRoute Example(ECDsa guardKey, DateTimeOffset now)
    {
        var installation = new PersonalSenderInstallation(Guid.NewGuid(), "second");
        var limits = PersonalBuildLimits.PilotCeilings;
        var native = new NativeInferenceRoute("chatgpt-direct", NativeInferenceRoute.ChatGpt, "model-1", "registered-oauth", 4096, 1024, 120)
        {
            SubscriptionInputLimits = SubscriptionInputLimits.Default,
            PersonalBuildBudget = new(limits.FinalUtf8Bytes, limits.WritableExcerptBytes, limits.RawStreamBytes,
                limits.CoordinationSeconds, limits.CatalogueValiditySeconds)
        };
        var key = guardKey.ExportSubjectPublicKeyInfo();
        return new(1, PersonalSenderRoute.ExpectedPurpose, installation, Guid.NewGuid(), 4321, now.AddDays(-1), Certificate(now, "localhost"),
            new(1, 451, 501, native, Hex('A'), 4096, null, "included", null, null, PermitLedgerDirectory: "/private/var/made-up/ledger",
                PermitLedgerIdentity: "made-up", SubscriptionGrantBindingSha256: Hex('B'), RequireCommittedHandoff: true) { PersonalInstallation = installation },
            key, Convert.ToHexString(SHA256.HashData(key)), Hex('C'), Hex('D'), Hex('E'), Hex('F'), Hex('1'), Hex('2'), Hex('3'));
    }

    private static byte[] Certificate(DateTimeOffset now, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Request(key, name).CreateSelfSigned(now.AddDays(-1), now.AddDays(300)).RawData;
    }

    private static byte[] Issued(DateTimeOffset now)
    {
        using ECDsa parentKey = ECDsa.Create(ECCurve.NamedCurves.nistP256), key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authority = new CertificateRequest("CN=made-up issuer", parentKey, HashAlgorithmName.SHA256);
        authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var parent = authority.CreateSelfSigned(now.AddDays(-2), now.AddDays(301));
        return Request(key, "localhost").Create(parent, now.AddDays(-1), now.AddDays(300), [1, 2, 3]).RawData;
    }

    private static CertificateRequest Request(ECDsa key, string name)
    {
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        return request;
    }

    private static string Hex(char value) => new(value, 64);
}
