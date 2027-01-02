using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;
using static Checks;

/// <summary>How the Worker selects the route of a sender under its own account when it starts.</summary>
internal static class LaunchChecks
{
    private const string Folder = "CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY";
    private const string Settings = "CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256";
    private const string Predecessor = "CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_INGRESS_PREDECESSOR_SHA256";
    private const string Identity = "CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY";

    internal static async Task Run(Checks checks)
    {
        var me = PosixPrivateStorage.User;
        using var guardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = new SendingChecks.MovableClock();
        var example = WorkerChecks.Example(guardKey, clock.Now);
        var route = example with { Sender = example.Sender with { WorkerUid = me, SenderUid = me + 1 } };
        var principal = route.Installation.Deployment;
        // A made-up home with the installation marks of two named profiles. The real home is not touched.
        var home = checks.Folder(0b111_000_000);
        Environment.SetEnvironmentVariable("HOME", home);
        foreach (var profile in new[] { "second", "other" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(home, ".confluxor-local-profiles", profile), (UnixFileMode)0b111_000_000).FullName;
            File.WriteAllText(Path.Combine(folder, "installation"), $"named-v1:{profile}:{principal:D}\n");
            File.SetUnixFileMode(Path.Combine(folder, "installation"), (UnixFileMode)0b110_000_000);
        }
        File.SetUnixFileMode(Path.Combine(home, ".confluxor-local-profiles"), (UnixFileMode)0b111_000_000);
        var root = Path.Combine(home, ".confluxor-local-profiles", "second");
        var identity = Path.Combine(root, "profile");
        var subscription = Path.Combine(identity, "engineering", "senders", "subscription");

        string Written(PersonalSenderRoute value)
        {
            var path = Path.Combine(checks.Folder(), "route.json");
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json));
            File.SetUnixFileMode(path, (UnixFileMode)0b110_100_100);
            return path;
        }
        Dictionary<string, string> Launch(PersonalSenderRoute value) => new()
            { [PersonalCatalogueSelection.SenderRouteVariable] = Written(value), [Settings] = Hex('1'), [Identity] = identity };
        PersonalCatalogueSelection? Read(Dictionary<string, string> environment, Guid? enrolled = null, uint? installer = null) =>
            PersonalCatalogueSelection.ReadLaunch(environment.GetValueOrDefault, enrolled ?? principal, installer ?? me);

        await checks.Check("without the new setting nothing changes", () =>
        {
            Require(Read([]) is null, "selected without settings");
            var today = Read(new() { [Folder] = subscription, [Settings] = Hex('A'), [Identity] = identity });
            Require(today is { SenderRoute: null } && today.Directory == subscription && today.SettingsPin == Hex('A'), "changed");
        }, macOnly: true);
        await checks.Check("the installed route is selected without reading the sender's folder", () =>
        {
            var selection = Read(Launch(route))!;
            Require(selection.SenderRoute is not null && selection.Installation == route.Installation && selection.Directory == subscription &&
                OperatingSystem.IsMacOS() && selection.MatchesEnrolledReceiver(Hex('1')) && !selection.MatchesEnrolledReceiver(Hex('B')), selection.Directory);
        }, macOnly: true);

        var refused = new (string Name, Action<Dictionary<string, string>> Change)[]
        {
            ("the old folder setting too", e => e[Folder] = subscription), ("an ingress predecessor too", e => e[Predecessor] = Hex('B')),
            ("no receiver pin", e => e.Remove(Settings)), ("a damaged receiver pin", e => e[Settings] = "x"),
            ("another receiver pin than the installed one", e => e[Settings] = Hex('A')),
            ("another installation's mark", _ => File.WriteAllText(Path.Combine(root, "installation"), $"named-v1:second:{Guid.NewGuid():D}\n")),
            ("no identity folder", e => e.Remove(Identity)), ("another profile's identity folder", e => e[Identity] = identity.Replace("second", "other")),
            ("a missing file", e => e[PersonalCatalogueSelection.SenderRouteVariable] += "x"),
            ("an empty file name", e => e[PersonalCatalogueSelection.SenderRouteVariable] = "")
        };
        foreach (var (name, change) in refused)
            await checks.Check("a start with " + name + " is refused", () =>
            {
                var environment = Launch(route);
                change(environment);
                try { Refused(() => Read(environment), name); }
                finally { File.WriteAllText(Path.Combine(root, "installation"), $"named-v1:second:{principal:D}\n"); }
            }, macOnly: true);
        await checks.Check("a route for another installation or owner is refused", () =>
        {
            Refused(() => Read(Launch(route), Guid.NewGuid()), "another installation");
            Refused(() => Read(Launch(route), Guid.Empty), "no installation");
            Refused(() => Read(Launch(route with { Sender = route.Sender with { WorkerUid = me + 2 } })), "another owner");
        }, macOnly: true);
        await checks.Check("a route file that root did not install is refused", () =>
            Refused(() => PersonalCatalogueSelection.ReadLaunch(Launch(route).GetValueOrDefault, principal), "the user's own file"), macOnly: true);

        // ---- the Worker's own enrolment, without the sender's folder and without a proof

        const string token = "made-up-handoff-token-made-up-handoff-token";
        var engineering = Path.Combine(identity, "engineering");
        var handoff = Path.Combine(engineering, PersonalProviderEnrollment.RelativeRoot);
        var enrolledRoute = route with { HandoffTokenSha256 = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))) };
        (string Inventory, string Selection) Prepare(string selection = """{"version":1,"installation":"ID","admission":false,"dispatch":false}""")
        {
            if (Directory.Exists(identity)) Directory.Delete(identity, recursive: true);
            var versions = Path.Combine(handoff, "versions");
            foreach (var folder in new[] { identity, engineering, handoff, versions }) Directory.CreateDirectory(folder, (UnixFileMode)0b111_000_000);
            var gateway = new PersonalProofSource(enrolledRoute, clock).Open(enrolledRoute.StableRoute, null);
            var version = Guid.NewGuid();
            var commitment = ProviderCredentialVersion.Stage(versions, version, new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
                new GatewayInferenceProvider.Credential(gateway.Endpoint.AbsoluteUri, enrolledRoute.EnrolledCertificateSha256, gateway.Route.ProviderId, token), QualifiedGateway.Json)));
            return (Store(Path.Combine(handoff, "provider-inventory.json"), JsonSerializer.SerializeToUtf8Bytes(new ProviderEpochCredentials.Manifest(1,
                    [new(gateway.Route.ProviderId, gateway.Route.Model, QualifiedGateway.CredentialBinding(gateway.Route.ProviderId, gateway.Endpoint.AbsoluteUri,
                        enrolledRoute.EnrolledCertificateSha256), version, commitment)]), QualifiedGateway.Json)),
                Store(Path.Combine(engineering, "selection.json"), Encoding.UTF8.GetBytes(selection.Replace("ID", principal.ToString("D")))));
        }
        string Store(string path, byte[] contents)
        {
            File.WriteAllBytes(path, contents);
            File.SetUnixFileMode(path, (UnixFileMode)0b110_000_000);
            return DedicatedProviderSender.Digest(contents);
        }
        string Enroll(PersonalSenderRoute value, (string Inventory, string Selection) pins, string? settingsPin = null, uint? installer = null) =>
            !OperatingSystem.IsMacOS() ? throw new PlatformNotSupportedException() : PersonalProviderEnrollment.EnrollGuarded(Written(value), settingsPin ?? value.EnrolledReceiverSettingsSha256, pins.Inventory, pins.Selection, installer ?? me);
        ProviderEpochCredentials Load(PersonalSenderRoute value, string pin) => new(CredentialEpochFence.LoadProviderOnly(
            Path.Combine(handoff, PersonalProviderEnrollment.Marker), pin, Read(Launch(value))), Path.Combine(handoff, "provider-inventory.json"), Path.Combine(handoff, "versions"));

        await checks.Check("the Worker enrols from the route file, without a proof and without the sender's folder", () =>
        {
            var pins = Prepare();
            Require(!Directory.Exists(subscription), "the sender's folder exists");
            var pin = Enroll(enrolledRoute, pins);
            Require(Enroll(enrolledRoute, pins) == pin, "a repeated enrolment differs");
            var gateway = Read(Launch(enrolledRoute))!.Open(enrolledRoute.StableRoute, clock, null, stableBuildRoute: true);
            var credentials = Load(enrolledRoute, pin);
            credentials.RequireCoverage([gateway]);
            Require(credentials.Read(gateway.Route.ProviderId, gateway.Route.Model, gateway.CredentialVariable).Contains(token, StringComparison.Ordinal), "another token");
        }, macOnly: true);
        await checks.Check("the enrolment stays valid after a renewed certificate, a new helper and new settings", () =>
        {
            var pin = Enroll(enrolledRoute, Prepare());
            var renewed = enrolledRoute with { ListenerCertificate = WorkerChecks.Example(guardKey, clock.Now.AddDays(1)).ListenerCertificate, TlsHelperSha256 = Hex('0'),
                Sender = enrolledRoute.Sender with { Route = enrolledRoute.Sender.Route with { TimeoutSeconds = 119 } } };
            Load(renewed, pin).RequireCoverage([Read(Launch(renewed))!.Open(enrolledRoute.StableRoute, clock, null, stableBuildRoute: true)]);
        }, macOnly: true);
        var enrolments = new (string Name, Func<PersonalSenderRoute, PersonalSenderRoute> Change)[]
        {
            ("another token hash", r => r with { HandoffTokenSha256 = Hex('3') }), ("another enrolled certificate", r => r with { EnrolledCertificateSha256 = Hex('4') }),
            ("another port", r => r with { Port = 4322 }), ("another owner", r => r with { Sender = r.Sender with { WorkerUid = me + 2 } }),
            ("another installation", r => { var other = r.Installation with { Deployment = Guid.NewGuid() }; return r with { Installation = other, Sender = r.Sender with { PersonalInstallation = other } }; }),
            ("no profile", r => { var other = r.Installation with { Profile = null }; return r with { Installation = other, Sender = r.Sender with { PersonalInstallation = other } }; }),
            ("another model", r => r with { Sender = r.Sender with { Route = r.Sender.Route with { Model = "model-2" } } })
        };
        void NotEnrolled(Action enroll, string name)
        {
            Refused(enroll, name);
            Require(!File.Exists(Path.Combine(handoff, PersonalProviderEnrollment.Marker)), "enrolled with " + name);
        }
        foreach (var (name, change) in enrolments)
            await checks.Check("an enrolment is refused when the route names " + name, () =>
            {
                var pins = Prepare();
                NotEnrolled(() => Enroll(change(enrolledRoute), pins), name);
            }, macOnly: true);
        await checks.Check("an enrolment is refused with another settings hash, inventory, selection or installer", () =>
        {
            var pins = Prepare();
            NotEnrolled(() => Enroll(enrolledRoute, pins, settingsPin: Hex('A')), "another settings hash");
            NotEnrolled(() => Enroll(enrolledRoute, (Hex('0'), pins.Selection)), "another inventory");
            NotEnrolled(() => Enroll(enrolledRoute, (pins.Inventory, Hex('0'))), "another selection");
            NotEnrolled(() => Enroll(enrolledRoute, pins, installer: 0), "the user's own route file");
        }, macOnly: true);
        await checks.Check("an enrolment is refused while admission or dispatch is open", () =>
        {
            foreach (var open in new[] { "admission", "dispatch" })
            {
                var pins = Prepare("""{"version":1,"installation":"ID","admission":false,"dispatch":false}""".Replace($"\"{open}\":false", $"\"{open}\":true"));
                NotEnrolled(() => Enroll(enrolledRoute, pins), open);
            }
        }, macOnly: true);

        // ---- the gateway that the catalogue opens

        PersonalCatalogueSelection Selection() => new(subscription, Hex('1'), route.Installation) { SenderRoute = route };
        await checks.Check("only the lasting route can be opened", () =>
        {
            Require(!Selection().Open(route.StableRoute, clock, null, stableBuildRoute: true).Current, "current without a proof");
            Refused(() => Selection().Open(route.Verified.EpochSha256, clock, null), "an epoch");
            Refused(() => Selection().Open(Hex('0').ToLowerInvariant(), clock, null, stableBuildRoute: true), "another route");
        }, macOnly: true);
        await checks.Check("without anyone who asks for proofs, no call can start", async () =>
        {
            var gateway = Selection().Open(route.StableRoute, clock, null, stableBuildRoute: true);
            Require(!await gateway.EnsureCatalogueLaunchWindowAsync(default) && !gateway.Current, "open");
        }, macOnly: true);
        await checks.Check("whoever asks for proofs makes the route current", async () =>
        {
            var now = clock.Now.ToUnixTimeMilliseconds();
            var selection = Selection() with { RenewProof = (source, duration, _) => Task.FromResult(duration == TimeSpan.FromSeconds(120) &&
                source.Accept(SenderProof.Sign(new(1, SenderProof.Purpose, route.Trust.Binding, now - 1000, 1, now, now + 60_000, null), guardKey)) == SenderProof.Refusal.None) };
            var gateway = selection.Open(route.StableRoute, clock, null, stableBuildRoute: true);
            Require(await gateway.EnsureCatalogueLaunchWindowAsync(default) && gateway.ModelQualificationCurrent, "not current");
        }, macOnly: true);
        await checks.Check("one accepted proof serves every gateway of the Worker, and an older one serves none", async () =>
        {
            var now = clock.Now.ToUnixTimeMilliseconds();
            var sequence = 2;
            var selection = Selection() with { RenewProof = (source, _, _) => Task.FromResult(source.Accept(SenderProof.Sign(new(1, SenderProof.Purpose,
                route.Trust.Binding, now - 1000, sequence, now, now + 60_000, null), guardKey)) == SenderProof.Refusal.None) };
            var first = selection.Open(route.StableRoute, clock, null, stableBuildRoute: true);
            var second = selection.Open(route.StableRoute, clock, () => true, stableBuildRoute: true);
            Require(await first.EnsureCatalogueLaunchWindowAsync(default) && second.Current, "two separate proofs");
            sequence = 1;
            Require(!await second.EnsureCatalogueLaunchWindowAsync(default), "an older proof");
        }, macOnly: true);
        await checks.Check("the credential fence closes the selected route", () =>
        {
            var selection = Selection() with { RenewProof = (source, _, _) => Task.FromResult(true) };
            var gateway = selection.Open(route.StableRoute, clock, () => false, stableBuildRoute: true);
            Require(!gateway.CredentialEpochCurrent, "open");
        }, macOnly: true);
        await checks.Check("a recovery start keeps its closed route", () =>
            Require((Selection() with { LocalRecoveryOnly = true }).Open(route.StableRoute, clock, null, stableBuildRoute: true).LocalRecoveryOnly, "lost"), macOnly: true);

        var settings = new EngineeringGatewaySettings([], []) { DirectIntents = true, PersonalBuildRoute = route.StableRoute };
        await checks.Check("the Worker can start before the first proof, and refuses calls until then", () =>
        {
            var routes = new EngineeringGatewayRoutes(settings, null, clock, personalInstallation: true, personalCatalogue: Selection(), retainExpiredMetadata: true);
            Require(routes.PersonalInstallation, "no route");
            var refusedStart = false;
            try { _ = new EngineeringGatewayRoutes(settings, null, clock, personalInstallation: true, personalCatalogue: Selection()); }
            catch (InvalidDataException) { refusedStart = true; }
            Require(refusedStart, "a strict start without a proof");
        }, macOnly: true);
    }

    private static string Hex(char value) => new(value, 64);
}
