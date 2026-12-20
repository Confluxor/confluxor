using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Worker.Management;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Inference;

[UnsupportedOSPlatform("windows")]
internal static class SenderSubscriptionActivation
{
    internal const string PendingFile = "subscription-activation-pending.json";

    internal sealed record Activation(string PriorConfiguration, string NextConfiguration, string? FencedConfiguration = null, int? OutputTokenLimit = null, string? OutputPolicyDigest = null);

    internal static int Run(string directory, string grantDirectory, string expectedConfiguration, int? outputTokenLimit = null,
        string? outputPolicyPath = null, string? outputPolicyPin = null)
    {
        try
        {
            var policyBytes = outputPolicyPath is not null && outputPolicyPin is not null
                ? ChatGptOAuthTransport.ReadPinned(outputPolicyPath, outputPolicyPin, PersonalOutputAdmission.MaximumDocumentBytes) : null;
            if (outputPolicyPath is not null && outputPolicyPath != Path.Combine(
                Path.GetDirectoryName(Path.GetDirectoryName(directory))!, "personal-output.json"))
                throw Refused();
            var activated = Activate(directory, grantDirectory, expectedConfiguration, TimeProvider.System, outputTokenLimit, policyBytes);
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

    internal static string Activate(string directory, string grantDirectory, string expectedConfiguration, TimeProvider clock, int? outputTokenLimit = null, byte[]? outputPolicy = null)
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
            route.RegistrationDirectory is not null ||
            !PersonalSenderInstallation.Allows(configuration, configuration.PersonalInstallation, directory) ||
            configuration.PermitLedgerDirectory is not { } ledgerPath ||
            PosixPrivateStorage.DirectoryTreesOverlap(directory, grantDirectory) ||
            PosixPrivateStorage.DirectoryTreesOverlap(directory, ledgerPath) ||
            PosixPrivateStorage.DirectoryTreesOverlap(grantDirectory, ledgerPath))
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

        if (outputTokenLimit is { } limit)
        {
            if (configuration.PersonalInstallation is not { Profile: { } profile } ||
                limit < 1 || limit > route.MaximumDedicatedOutputTokens)
                throw Refused();
            var personalProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".confluxor-local-profiles", profile, "profile");
            if (directory != Path.Combine(personalProfile, "engineering", "senders", "subscription") ||
                grantDirectory != Path.Combine(personalProfile, "chatgpt-registration"))
                throw Refused();
            if (outputPolicy is not null)
            {
                if (outputPolicy.Length > PersonalOutputAdmission.MaximumDocumentBytes) throw Refused();
                var policy = JsonSerializer.Deserialize<PersonalOutputAdmission>(outputPolicy,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false,
                        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
                if (policy is not { Valid: true } || policy.Owner != configuration.PersonalInstallation.Deployment ||
                    policy.Provider != route.Id || limit != policy.MaximumResponseTokens || limit < route.OutputTokens ||
                    policy.Version == 2 && route.PersonalBuildBudget is null)
                    throw Refused();
            }
            else if (limit > route.OutputTokens)
                throw Refused();
            route = route with { OutputTokens = limit };
            route.Validate();
        }
        PosixPrivateStorage.Sync(grant);
        byte[] snapshot = Encoding.UTF8.GetBytes(ChatGptCredentialStore.ProjectCredential(route, session));
        if (snapshot.Length > 16384)
            throw Refused();
        var policyDigest = outputPolicy is null ? null : DedicatedProviderSender.Digest(outputPolicy);
        var nextBytes = JsonSerializer.SerializeToUtf8Bytes(configuration with
        {
            Route = route,
            SubscriptionCredentialSha256 = DedicatedProviderSender.Digest(snapshot)
        }, QualifiedGateway.Json);
        string current = DedicatedProviderSender.Digest(configurationBytes);
        string next = DedicatedProviderSender.Digest(nextBytes);

        using var pending = PosixPrivateStorage.OpenReceipt(root, PendingFile);
        if (pending is null)
        {
            if (current != expectedConfiguration || outputTokenLimit == configuration.Route.OutputTokens)
                throw Refused();
        }
        else
        {
            var attempt = JsonSerializer.Deserialize<Activation>(DedicatedProviderSender.Read(root, PendingFile, 1024),
                QualifiedGateway.Json) ?? throw Refused();
            if (attempt.PriorConfiguration != expectedConfiguration || attempt.OutputTokenLimit != outputTokenLimit ||
                attempt.OutputPolicyDigest != policyDigest ||
                current != (attempt.FencedConfiguration ?? attempt.PriorConfiguration) && current != attempt.NextConfiguration)
                throw Refused();
        }

        // Re-anchor the pending fence to the exact configuration still on disk.
        // A newer grant may advance the bearer digest. A pending limit change retains its exact requested value.
        PosixPrivateStorage.PublishReceipt(root, PendingFile,
            JsonSerializer.SerializeToUtf8Bytes(new Activation(expectedConfiguration, next, current, outputTokenLimit, policyDigest), QualifiedGateway.Json));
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

    private static InvalidDataException Refused() => new("The subscription sender activation was refused.");
}
