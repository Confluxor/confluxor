using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

[UnsupportedOSPlatform("windows")]
internal static class SenderSubscriptionActivation
{
    internal const string PendingFile = "subscription-activation-pending.json";

    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal sealed record Activation(string PriorConfiguration, string NextConfiguration);

    internal static int Run(string directory, string grantDirectory, string expectedConfiguration)
    {
        try
        {
            var activated = Activate(directory, grantDirectory, expectedConfiguration, TimeProvider.System);
            Console.WriteLine(activated);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or JsonException or ArgumentException or CryptographicException)
        {
            Console.Error.WriteLine("Subscription sender activation refused.");
            return 1;
        }
    }

    internal static string Activate(string directory, string grantDirectory, string expectedConfiguration, TimeProvider clock)
    {
        using var root = PosixPrivateStorage.OpenDirectory(directory);
        using var grant = PosixPrivateStorage.OpenDirectory(grantDirectory);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        PosixPrivateStorage.RequireExclusiveAcl(grant);
        var configurationBytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
        var configuration = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configurationBytes, QualifiedGateway.Json)
            ?? throw Refused();
        var route = configuration.Route;
        route.Validate();
        if (configuration.Version != 1 || route.Protocol != NativeInferenceRoute.ChatGpt ||
            route.RegistrationDirectory is not null || configuration.SenderUid != PosixPrivateStorage.User ||
            configuration.SenderUid == 0 || configuration.WorkerUid == 0 || configuration.SenderUid == configuration.WorkerUid ||
            configuration.PermitLedgerDirectory is not { } ledgerPath ||
            Overlaps(directory, grantDirectory) || Overlaps(directory, ledgerPath) || Overlaps(grantDirectory, ledgerPath))
            throw Refused();

        using var ledger = PosixPrivateStorage.OpenDirectory(ledgerPath);
        PosixPrivateStorage.RequireExclusiveAcl(ledger);
        PosixPrivateStorage.Lock(ledger);
        if (new[] { PosixPrivateStorage.Identity(root), PosixPrivateStorage.Identity(grant), PosixPrivateStorage.Identity(ledger) }
                .Distinct(StringComparer.Ordinal).Count() != 3 ||
            configuration.PermitLedgerIdentity != PosixPrivateStorage.Identity(ledger) ||
            DedicatedProviderSender.Digest(DedicatedProviderSender.Read(root, "configuration.json", 16384)) !=
                DedicatedProviderSender.Digest(configurationBytes))
            throw Refused();

        using var withdrawal = PosixPrivateStorage.OpenReceipt(root, "withdrawn");
        if (withdrawal is not null)
            throw Refused();

        const string registrationLock = ".registration.lock";
        using var checkedLock = PosixPrivateStorage.OpenReceipt(grant, registrationLock) ?? throw Refused();
        PosixPrivateStorage.RequireExclusiveAcl(checkedLock);
        using var grantLock = new FileStream(Path.Combine(grantDirectory, registrationLock), FileMode.Open,
            FileAccess.ReadWrite, FileShare.None);
        var sessionName = route.CredentialVariable + ".json";
        using var refreshPending = PosixPrivateStorage.OpenReceipt(grant, sessionName + ".refresh-pending");
        if (refreshPending is not null)
            throw Refused();
        var session = JsonSerializer.Deserialize<ChatGptRegistration.Session>(
            DedicatedProviderSender.Read(grant, sessionName, 65536), QualifiedGateway.Json) ?? throw Refused();
        var host = JsonSerializer.Deserialize<string>(DedicatedProviderSender.Read(grant, "host.json", 128));
        if (session.Provider != route.Id || session.Model != route.Model || session.HostId != host ||
            !ChatGptRegistration.IsIssuedClient(session.IssuedClientId) || string.IsNullOrWhiteSpace(session.Subject) ||
            session.ExpiresAt <= clock.GetUtcNow().AddSeconds(route.TimeoutSeconds) ||
            !GatewayInferenceProvider.ValidToken(session.AccessToken) ||
            session.GrantedScopes is null || !session.GrantedScopes.Contains("offline_access") ||
            !session.GrantedScopes.Contains("resource.invoke") || !session.GrantedScopes.Contains("chatgpt.tokens.use.direct") ||
            configuration.SubscriptionGrantBindingSha256 != Binding(session))
            throw Refused();

        PosixPrivateStorage.Sync(grant);
        byte[] snapshot = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(route, session));
        if (snapshot.Length > 16384)
            throw Refused();
        var nextBytes = JsonSerializer.SerializeToUtf8Bytes(configuration with
        {
            SubscriptionCredentialSha256 = DedicatedProviderSender.Digest(snapshot)
        }, QualifiedGateway.Json);
        string current = DedicatedProviderSender.Digest(configurationBytes);
        string next = DedicatedProviderSender.Digest(nextBytes);

        using var pending = PosixPrivateStorage.OpenReceipt(root, PendingFile);
        if (pending is null)
        {
            if (current != expectedConfiguration)
                throw Refused();
            Publish(directory, PendingFile,
                JsonSerializer.SerializeToUtf8Bytes(new Activation(current, next), QualifiedGateway.Json), overwrite: false);
            PosixPrivateStorage.Sync(root);
        }
        else
        {
            var attempt = JsonSerializer.Deserialize<Activation>(DedicatedProviderSender.Read(root, PendingFile, 1024),
                QualifiedGateway.Json) ?? throw Refused();
            if (attempt.PriorConfiguration != expectedConfiguration || attempt.NextConfiguration != next ||
                (current != attempt.PriorConfiguration && current != next))
                throw Refused();
        }

        Publish(directory, "subscription.json", snapshot, overwrite: true);
        Publish(directory, "configuration.json", nextBytes, overwrite: true);
        PosixPrivateStorage.Sync(root);
        File.Delete(Path.Combine(directory, PendingFile));
        PosixPrivateStorage.Sync(root);
        return next;
    }

    internal static string Binding(ChatGptRegistration.Session session) =>
        DedicatedProviderSender.Digest(JsonSerializer.SerializeToUtf8Bytes(
            new[] { session.Provider, session.Model, session.HostId, session.IssuedClientId, session.Subject }));

    private static bool Overlaps(string x, string y)
    {
        if (OperatingSystem.IsMacOS())
        {
            x = x.Normalize(NormalizationForm.FormD).ToUpperInvariant();
            y = y.Normalize(NormalizationForm.FormD).ToUpperInvariant();
        }
        return x == y || x.StartsWith(y + "/", StringComparison.Ordinal) || y.StartsWith(x + "/", StringComparison.Ordinal);
    }

    private static void Publish(string directory, string name, byte[] bytes, bool overwrite)
    {
        string staged = Path.Combine(directory, "." + name + ".activation");
        try
        {
            // A process may have stopped while writing the previous private staging file.
            File.Delete(staged);
            WriteNew(staged, bytes);
            File.Move(staged, Path.Combine(directory, name), overwrite);
        }
        finally { File.Delete(staged); }
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = PrivateFile
        });
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }

    private static InvalidDataException Refused() => new("The subscription sender activation was refused.");
}
