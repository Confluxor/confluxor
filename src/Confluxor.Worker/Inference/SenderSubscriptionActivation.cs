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

    internal sealed record Activation(string PriorConfiguration, string NextConfiguration, string? FencedConfiguration = null);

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
        PosixPrivateStorage.Lock(checkedLock);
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
        }
        else
        {
            var attempt = JsonSerializer.Deserialize<Activation>(DedicatedProviderSender.Read(root, PendingFile, 1024),
                QualifiedGateway.Json) ?? throw Refused();
            if (attempt.PriorConfiguration != expectedConfiguration ||
                current != (attempt.FencedConfiguration ?? attempt.PriorConfiguration) && current != attempt.NextConfiguration)
                throw Refused();
        }

        // Re-anchor the pending fence to the exact configuration still on disk.
        // A newer grant may advance only the bearer digest of that configuration.
        PosixPrivateStorage.PublishReceipt(root, PendingFile,
            JsonSerializer.SerializeToUtf8Bytes(new Activation(expectedConfiguration, next, current), QualifiedGateway.Json));
        PosixPrivateStorage.Sync(root);
        PosixPrivateStorage.PublishReceipt(root, "subscription.json", snapshot);
        PosixPrivateStorage.PublishReceipt(root, "configuration.json", nextBytes);
        PosixPrivateStorage.Sync(root);
        // A replacement directory cannot inherit an activation performed against detached storage.
        using var selectedRoot = PosixPrivateStorage.OpenDirectory(directory);
        using var selectedLedger = PosixPrivateStorage.OpenDirectory(ledgerPath);
        using var selectedGrant = PosixPrivateStorage.OpenDirectory(grantDirectory);
        if (PosixPrivateStorage.Identity(root) != PosixPrivateStorage.Identity(selectedRoot) ||
            PosixPrivateStorage.Identity(ledger) != PosixPrivateStorage.Identity(selectedLedger) ||
            PosixPrivateStorage.Identity(grant) != PosixPrivateStorage.Identity(selectedGrant))
            throw Refused();
        PosixPrivateStorage.RemoveReceipt(root, PendingFile);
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

    private static InvalidDataException Refused() => new("The subscription sender activation was refused.");
}
