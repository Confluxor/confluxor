using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CertificateLists;
using Confluxor.Core;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

/// <summary>
/// The sender's and the Worker's own code read what the setup writes at the first sign-in. The setup may not load that code, so
/// it writes the same formats itself. Here every one of them meets the real reader, and one changed value must be refused.
/// </summary>
internal sealed class RouteChecks(string fixture, Action<string, bool> check)
{
    private static readonly string Hash = new('A', 64);
    private readonly uint me = PosixPrivateStorage.User;
    private int folders;

    private sealed record Written(SetupLayout At, SetupRequest Request, SenderFiles Files);

    private Written Write()
    {
        var at = new SetupLayout(Path.Combine(fixture, $"{++folders}"));
        const UnixFileMode open = (UnixFileMode)0b111_101_101, closed = (UnixFileMode)0b111_000_000;
        foreach (var folder in new[] { at.Library, at.Base, at.Root, at.Programs, at.SenderPrograms, at.Settings, at.GuardSocketFolder, at.Lists }) Directory.CreateDirectory(folder, open);
        foreach (var folder in new[] { at.SenderHome, Path.Combine(at.SenderHome, "transport"), at.SenderSocketFolder, at.SenderLedger }) Directory.CreateDirectory(folder, closed);
        File.Copy("/usr/bin/true", at.TlsHelper);
        File.SetUnixFileMode(at.TlsHelper, open);
        var request = new SetupRequest(me + 1, Guid.NewGuid(), "chatgpt", "chatgpt-direct", "model-1", "", 5001, 5002);
        using var guardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ledger = PosixPrivateStorage.OpenDirectory(at.SenderLedger);
        var files = SenderFiles.Make(new(at, request, me, Hash, PosixPrivateStorage.Identity(ledger), guardKey.ExportSubjectPublicKeyInfo(), Hash, Hash,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(at.TlsHelper))), Hash, Authority("database"), [1], [2], DateTimeOffset.UtcNow));
        foreach (var (name, contents) in files.Private) Put(Path.Combine(at.SenderHome, name), contents, 0b110_000_000);
        Put(at.Route, files.Route, 0b110_100_100);
        Put(at.SenderSettings, SetupFiles.SenderSettings(at, request, me, me + 2), 0b110_100_100);
        return new(at, request, files);
    }

    internal void Run()
    {
        Written all;
        try { all = Write(); }
        catch (NotImplementedException) { check("the setup writes the sender's files", false); return; }
        var (at, request, files) = all;
        var route = PersonalSenderRoute.Load(at.Route, me);
        check("the Worker accepts the route file", route.Installation == new PersonalSenderInstallation(request.Deployment, request.Profile) && route.Port == request.SenderPort);
        check("the guard gets exactly the Worker's hash of the route", files.RouteSha256 == route.StableRoute.ToUpperInvariant() && files.RouteSha256 == route.Trust.Binding.RouteSha256);
        check("the route names the proof's account, model and address", route.Trust.Binding is { AccountSha256: var account, Model: "model-1", Destination: SetupFiles.Destination, Profile: "chatgpt" } && account == Hash);
        check("the sender's configuration has the Worker's exact form", files.Private.Single(file => file.Name == "configuration.json").Contents.AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(route.Sender, QualifiedGateway.Json)));
        var budget = PersonalBuildLimits.PilotCeilings;
        check("the limits are the agreed ones", route.Sender.Route.PersonalBuildBudget == new PersonalBuildTransportBudget(budget.FinalUtf8Bytes, budget.WritableExcerptBytes, budget.RawStreamBytes,
            budget.CoordinationSeconds, budget.CatalogueValiditySeconds) && route.Sender.Route is { InputBytes: 4096, OutputTokens: 1024, TimeoutSeconds: 120 } && route.Sender.Route.SubscriptionInputLimits == SubscriptionInputLimits.Default);
        check("the Worker's token fits the route", Convert.ToHexString(SHA256.HashData(files.HandoffToken)) == route.HandoffTokenSha256 && files.HandoffToken.Length == 64);
        check("the certificate is valid now and for almost a year", route.ListenerCurrent(DateTimeOffset.UtcNow) && route.ListenerCurrent(DateTimeOffset.UtcNow.AddDays(360)) && !route.ListenerCurrent(DateTimeOffset.UtcNow.AddDays(370)));
        using (var opened = X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(Path.Combine(at.SenderHome, "listener.p12")), File.ReadAllText(Path.Combine(at.SenderHome, "listener-password"))))
            check("the TLS helper's file holds this certificate and its key", opened.HasPrivateKey && opened.RawData.AsSpan().SequenceEqual(route.ListenerCertificate));
        check("the sender starts with the files", Accepts(all));
        check("two setups share no secret", Write() is var second && !second.Files.HandoffToken.AsSpan().SequenceEqual(files.HandoffToken) && second.Files.RouteSha256 != files.RouteSha256);

        check("two setups have different database verifiers", !files.DatabaseVerifier.AsSpan().SequenceEqual(second.Files.DatabaseVerifier));
        check("two setups have different database salts", Encoding.ASCII.GetString(files.DatabaseVerifier).Split('$', ':') is [_, _, var salt, _, _] &&
            Encoding.ASCII.GetString(second.Files.DatabaseVerifier).Split('$', ':') is [_, _, var other, _, _] && salt != other);

        foreach (var (name, change) in new (string, Action<Written>)[]
        {
            ("capital letters of the route's hash", to => Edit(to.At.Route, json => json["proofKeySha256"] = json["proofKeySha256"]!.GetValue<string>().ToLowerInvariant())),
            ("the guard's hash", to => Edit(to.At.Route, json => json["guardSha256"] = "x")), ("the model", to => Edit(to.At.Route, json => json["sender"]!["route"]!["model"] = "model-2")),
            ("the port", to => Edit(to.At.Route, json => json["port"] = 5003)), ("the installation", to => Edit(to.At.Route, json => json["installation"]!["deployment"] = Guid.NewGuid())),
            ("the authority epoch", to => Edit(to.At.Route, json => json["authorityEpoch"] = Guid.NewGuid())), ("the TLS helper's hash", to => Edit(to.At.Route, json => json["tlsHelperSha256"] = Hash)),
            ("the token's hash", to => Edit(to.At.Route, json => json["handoffTokenSha256"] = Hash)), ("the owner's account", to => Edit(to.At.SenderSettings, json => json["ownerUserId"] = me + 3)),
            ("the sender's folder", to => Edit(to.At.SenderSettings, json => json["senderDirectory"] = to.At.SenderLedger)),
            ("the socket's folder", to => Edit(Path.Combine(to.At.SenderHome, "native-receiver.json"), json => json["macSocketDirectory"] = to.At.SenderHome)),
            ("the sender's configuration", to => Edit(Path.Combine(to.At.SenderHome, "configuration.json"), json => json["inputTokens"] = 4095)),
            ("the TLS helper", to => File.AppendAllText(to.At.TlsHelper, "x")),
            ("the database's certificate", to => { File.Delete(Path.Combine(to.At.SenderHome, "database-ca.pem")); Put(Path.Combine(to.At.SenderHome, "database-ca.pem"), Authority("other"), 0b110_000_000); }),
            ("a file that others can read", to => File.SetUnixFileMode(Path.Combine(to.At.SenderHome, "permit-authority.pkcs8"), (UnixFileMode)0b110_100_100))
        })
        {
            var changed = Write();
            change(changed);
            check("the sender refuses another value for " + name, !Accepts(changed));
        }
    }

    // As in RunGuardedAsync, up to the native HTTPS library.
    private bool Accepts(Written written)
    {
        try
        {
            var start = PersonalSenderStart.Load(written.At.SenderSettings, written.At.Route, TimeProvider.System, me);
            using var state = new DedicatedSubscriptionNativeHost.Selection(start.Service.SenderDirectory, TimeProvider.System, personalSettingsPin: written.Files.SettingsSha256, guarded: start);
            state.RequirePrivateFiles(state.LoadQualification(allowExpiredCatalogue: true, localRecovery: true));
            _ = state.DatabaseOptions;
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { return false; }
    }

    /// <summary>The sender's whole check command, with the real HTTPS library.</summary>
    internal async Task RunCommand(string library)
    {
        var (at, request, files) = Write();
        using var guardKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = RSA.Create(2048);
        var made = new CertificateRequest("CN=made-up root", root, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        made.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        made.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        made.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(made.PublicKey, false));
        using var authority = made.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        var list = new CertificateRevocationListBuilder().Build(authority, 1, DateTimeOffset.UtcNow.AddDays(1), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var bridge = File.ReadAllBytes(library);
        // The refresh program's own code saves the list, and the sender's own code reads it.
        var lists = new PersonalRevocationLists(at.Lists, authority.SubjectName.RawData, TimeProvider.System, me);
        check("the sender refuses a call without a list", Reads(lists) is null);
        new StoredCertificateLists(at.Lists).Save(new("http://lists.example/root.crl"), list, CancellationToken.None);
        check("the sender reads a list that the refresh program has saved", Reads(lists) == PemEncoding.WriteString("X509 CRL", list) + "\n");
        using var ledger = PosixPrivateStorage.OpenDirectory(at.SenderLedger);
        files = SenderFiles.Make(new(at, request, me, Hash, PosixPrivateStorage.Identity(ledger), guardKey.ExportSubjectPublicKeyInfo(), Hash, Hash,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(at.TlsHelper))), Hash, Authority("database"), bridge, authority.RawData, DateTimeOffset.UtcNow));
        foreach (var (name, contents) in files.Private.Append((at.Route, files.Route)))
        {
            File.Delete(Path.Combine(at.SenderHome, name));
            Put(Path.Combine(at.SenderHome, name), contents, name == at.Route ? 0b110_100_100 : 0b110_000_000);
        }
        check("the sender's own check command accepts everything", await DedicatedSubscriptionNativeHost.RunGuardedAsync(at.SenderSettings, at.Route, files.SettingsSha256, files.TransportSha256, checkOnly: true, me) == 0);
        if (OperatingSystem.IsMacOS()) check("the same command accepts everything inside the network limit", NetworkLimitChecks.Starts(at, request, files));
        check("the check command refuses another selection of the HTTPS library", await DedicatedSubscriptionNativeHost.RunGuardedAsync(at.SenderSettings, at.Route, files.SettingsSha256, Hash, checkOnly: true, me) == 1);
    }

    private static string? Reads(PersonalRevocationLists lists)
    {
        try { return Encoding.ASCII.GetString(lists.Read()); }
        catch (PersonalGuardRefusal) { return null; }
    }

    private static void Edit(string path, Action<JsonNode> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        change(json);
        File.WriteAllText(path, json.ToJsonString());
    }

    private static void Put(string path, byte[] contents, int mode)
    {
        File.WriteAllBytes(path, contents);
        File.SetUnixFileMode(path, (UnixFileMode)mode);
    }

    private static byte[] Authority(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=made-up " + name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return Encoding.ASCII.GetBytes(made.ExportCertificatePem() + "\n");
    }
}
