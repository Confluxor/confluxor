using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Inference;

internal sealed class ChatGptCredentialStore
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly string root;
    private readonly NativeInferenceRoute route;
    private string SessionPath => Path.Combine(root, route.CredentialVariable + ".json");
    private string PendingClientPath => SessionPath + ".issued-client-pending";
    private sealed record PendingClient(string Host, string Client);
    private sealed record CompletedRefresh(int Version, string PreviousSessionSha256, string ReplacementSessionSha256);

    internal ChatGptCredentialStore(string directory, NativeInferenceRoute route)
    {
        if (OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(directory) || Path.GetFullPath(directory) != directory ||
            route.Protocol != NativeInferenceRoute.ChatGpt) throw ChatGptRegistration.Invalid();
        for (var d = new DirectoryInfo(directory); d != null; d = d.Parent)
        {
            if (!d.Exists || d.LinkTarget != null || (d.Attributes & FileAttributes.ReparsePoint) != 0) throw ChatGptRegistration.Invalid();
            var mode = File.GetUnixFileMode(d.FullName);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0 && (mode & UnixFileMode.StickyBit) == 0)
                throw ChatGptRegistration.Invalid();
        }
        if (File.GetUnixFileMode(directory) != (PrivateFile | UnixFileMode.UserExecute)) throw ChatGptRegistration.Invalid();
        this.root = directory;
        this.route = route;
    }

    internal string? Credential()
    {
        var session = ReadSession();
        return session == null ? null : ProjectCredential(route, session);
    }

    internal static string ProjectCredential(NativeInferenceRoute route, ChatGptRegistration.Session session) =>
        JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri,
            model = route.Model, authentication = route.Authentication, token = session.AccessToken, expiresAt = session.ExpiresAt,
            issuedClientId = session.IssuedClientId, grantedScopes = session.GrantedScopes });

    internal ChatGptRegistration.Session? ReadSession()
    {
        if (!File.Exists(SessionPath)) return null;
        var s = JsonSerializer.Deserialize<ChatGptRegistration.Session>(Read(SessionPath, 65536), QualifiedGateway.Json);
        return s?.Provider == route.Id && s.Model == route.Model ? s : throw ChatGptRegistration.Invalid();
    }

    internal void Replace(ChatGptRegistration.Session session)
    {
        if (session.Model != route.Model || session.Provider != route.Id) throw ChatGptRegistration.Invalid();
        var current = ReadSession();
        if (current != null && (session.IssuedClientId != current.IssuedClientId || session.Subject != current.Subject ||
            session.HostId != current.HostId)) throw ChatGptRegistration.Invalid();
        Write(SessionPath, JsonSerializer.SerializeToUtf8Bytes(session, QualifiedGateway.Json), current != null);
    }

    internal void RetainIssuedClient(string host, string client)
    {
        if (!ChatGptRegistration.IsIssuedClient(client)) throw ChatGptRegistration.Invalid();
        Write(PendingClientPath, JsonSerializer.SerializeToUtf8Bytes(new PendingClient(host, client)), replace: false);
    }

    internal string? ReadPendingIssuedClient(string host)
    {
        if (!File.Exists(PendingClientPath) && new FileInfo(PendingClientPath).LinkTarget == null) return null;
        var pending = JsonSerializer.Deserialize<PendingClient>(Read(PendingClientPath, 1024));
        return pending != null && pending.Host == host && ChatGptRegistration.IsIssuedClient(pending.Client)
            ? pending.Client : throw ChatGptRegistration.Invalid();
    }

    private byte[] Read(string path, int limit)
    {
        var f = new FileInfo(path);
        if (OperatingSystem.IsWindows() || f.LinkTarget != null || (f.Attributes & FileAttributes.ReparsePoint) != 0 ||
            File.GetUnixFileMode(path) != PrivateFile) throw ChatGptRegistration.Invalid();
        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (reader.Length <= 0 || reader.Length > limit) throw ChatGptRegistration.Invalid();
        byte[] data = new byte[(int)reader.Length];
        reader.ReadExactly(data);
        if (reader.ReadByte() != -1) throw ChatGptRegistration.Invalid();
        return data;
    }

    private void Write(string path, byte[] data, bool replace)
    {
        if (OperatingSystem.IsWindows()) throw ChatGptRegistration.Invalid();
        string temporary = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, new FileStreamOptions { Mode = FileMode.CreateNew,
                Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = PrivateFile }))
            {
                output.Write(data);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, replace);
        }
        finally { File.Delete(temporary); }
    }

    // Catalogue evidence belongs to the exact active grant, not just to the
    // requested model. A refresh or a changed registration invalidates the read.
    internal sealed record CatalogueObservation(string GrantBindingSha256, string ActivatedCredentialSha256,
        DateTimeOffset ObservedUtc, DateTimeOffset GrantExpiresUtc);

    [UnsupportedOSPlatform("windows")]
    internal async Task<ChatGptRegistration.RegisteredModelResult> ObserveRegisteredModelAsync(
        TimeProvider clock, Func<Uri, HttpMessageHandler> transport, CancellationToken token,
        Action<CatalogueObservation>? observe = null, Func<CatalogueObservation, bool>? authorize = null)
    {
        using var directory = PosixPrivateStorage.OpenDirectory(root);
        PosixPrivateStorage.RequireExclusiveAcl(directory);
        var initial = ReadCurrent(directory);
        if (authorize is not null && !authorize(Describe(initial, clock)))
            throw ChatGptRegistration.Invalid();
        var result = await ChatGptRegistration.CheckRegisteredModelAsync(initial, clock, transport, token);
        if (result != ChatGptRegistration.RegisteredModelResult.Visible) return result;
        var current = ReadCurrent(directory);
        if (current.AccessToken != initial.AccessToken || current.IssuedClientId != initial.IssuedClientId ||
            current.Subject != initial.Subject || current.HostId != initial.HostId || current.ExpiresAt != initial.ExpiresAt ||
            !current.GrantedScopes.SequenceEqual(initial.GrantedScopes, StringComparer.Ordinal) ||
            current.ExpiresAt <= clock.GetUtcNow())
            throw ChatGptRegistration.Invalid();
        if (observe is not null || authorize is not null)
        {
            var observation = Describe(current, clock);
            if (authorize is not null && !authorize(observation))
                throw ChatGptRegistration.Invalid();
            observe?.Invoke(observation);
        }
        return result;

    }

    [UnsupportedOSPlatform("windows")]
    internal CatalogueObservation CurrentCatalogueGrant(TimeProvider clock)
    {
        using var directory = PosixPrivateStorage.OpenDirectory(root);
        PosixPrivateStorage.RequireExclusiveAcl(directory);
        return Describe(ReadCurrent(directory), clock);
    }

    [UnsupportedOSPlatform("windows")]
    private CatalogueObservation Describe(ChatGptRegistration.Session session, TimeProvider clock)
    {
        var projected = System.Text.Encoding.UTF8.GetBytes(ProjectCredential(route, session));
        try
        {
            return new(SenderSubscriptionActivation.Binding(session), DedicatedProviderSender.Digest(projected),
                clock.GetUtcNow(), session.ExpiresAt);
        }
        finally { CryptographicOperations.ZeroMemory(projected); }
    }

    [UnsupportedOSPlatform("windows")]
    private ChatGptRegistration.Session ReadCurrent(SafeFileHandle directory)
    {
        RequireSelectedRegistrationDirectory(directory);
        using var refresh = PosixPrivateStorage.OpenReceipt(directory, Path.GetFileName(SessionPath) + ".refresh-pending");
        if (refresh is not null) throw ChatGptRegistration.Invalid();
        var saved = JsonSerializer.Deserialize<ChatGptRegistration.Session>(
            DedicatedProviderSender.Read(directory, Path.GetFileName(SessionPath), 65536), QualifiedGateway.Json);
        var host = JsonSerializer.Deserialize<string>(DedicatedProviderSender.Read(directory, "host.json", 128));
        if (saved is null || saved.Provider != route.Id || saved.Model != route.Model ||
            string.IsNullOrWhiteSpace(host) || saved.HostId != host || string.IsNullOrWhiteSpace(saved.Subject) ||
            saved.GrantedScopes is null)
            throw ChatGptRegistration.Invalid();
        return saved;
    }

    /// <summary>Runs an OAuth credential command from the command line, or returns null for another command.
    /// A misspelled form of one of these commands is refused, so that it never starts the Worker host.</summary>
    internal static Task<int>? Dispatch(string[] arguments, Func<string, string?> environment,
        Func<Func<string, string?>, Func<Uri, HttpMessageHandler>>? configure = null)
    {
        if (arguments is not ["provider-login" or "provider-reauthorize" or "provider-refresh" or
            "provider-check-registered-model", ..] &&
            !arguments.Any(argument => argument.StartsWith("--revocation-download", StringComparison.Ordinal)))
            return null;
        var (command, setting) = ChatGptOAuthTransport.Command(arguments, environment);
        // Apart from the one form that takes Build policies, no remaining argument may look like an option.
        var positional = command is ["provider-refresh", _, _, _, "--build-policies", _, _]
            ? command.Where((_, index) => index != 4) : command;
        if (positional.Any(argument => argument.StartsWith("--", StringComparison.Ordinal)))
            return Refuse();
        if (command is ["provider-check-registered-model", var checkedDirectory, var checkedProvider, var checkedModel])
            return CheckModelAsync(checkedDirectory, checkedProvider, checkedModel, setting, configure);
        if (command is not [("provider-login" or "provider-reauthorize" or "provider-refresh") and var action,
                var directory, var provider, var model, .. var rest] ||
            !(rest is [] || action == "provider-refresh" && rest is ["--build-policies", _, _]))
            return Refuse();
        return Run(action, directory, provider, model, setting: setting, configure: configure,
            buildPolicyInventory: rest is [_, var path, var pin] ? (path, pin) : null);

        static Task<int> Refuse()
        {
            Console.Error.WriteLine("The command arguments are not accepted. --revocation-download may be given once, as the last argument.");
            return Task.FromResult(2);
        }
    }

    internal static async Task<int> CheckModelAsync(string directory, string provider, string model,
        Func<string, string?>? setting = null,
        Func<Func<string, string?>, Func<Uri, HttpMessageHandler>>? configure = null)
    {
        try
        {
            if (OperatingSystem.IsWindows()) throw ChatGptRegistration.Invalid();
            var route = new NativeInferenceRoute(provider, NativeInferenceRoute.ChatGpt, model, "registered-oauth", 65536, 8192, 30);
            var store = new ChatGptCredentialStore(directory, route);
            var transport = (configure ?? (chosen => ChatGptOAuthTransport.Configure(chosen)))(setting ?? Environment.GetEnvironmentVariable);
            var result = await store.ObserveRegisteredModelAsync(TimeProvider.System, transport, CancellationToken.None);
            if (result != ChatGptRegistration.RegisteredModelResult.Visible)
            {
                Console.Error.WriteLine(result switch
                {
                    ChatGptRegistration.RegisteredModelResult.InvalidGrant => "The registered grant is invalid or expired.",
                    ChatGptRegistration.RegisteredModelResult.UnrecognizedCatalog => "The registered model endpoint returned an unrecognized catalog.",
                    _ => "The configured model is not uniquely listed in this registration's catalog."
                });
                return 1;
            }
            Console.WriteLine("The configured model appears in the current registration's model catalogue.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            HttpRequestException or OperationCanceledException or CryptographicException or JsonException or
            ArgumentException or InvalidOperationException or NotSupportedException)
        {
            var reason = error switch
            {
                HttpRequestException { StatusCode: { } status } => $"endpoint HTTP {(int)status}",
                HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "verified TLS connection failed",
                HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => "HTTPS response exceeded its limit",
                Confluxor.Worker.Transport.HybridCurlTransport.HybridTransferException failure => $"strict HTTPS native code {failure.NativeCode}",
                HttpRequestException => "HTTPS request failed",
                JsonException => "invalid JSON catalog or grant",
                OperationCanceledException => "timed out or canceled",
                _ => "local custody, configuration, or response rejected"
            };
            Console.Error.WriteLine($"Registered model verification was unavailable: {reason}.");
            return 1;
        }
    }

    /// <summary>Local sign-out: removes the saved grant from this custody directory. It contacts no provider,
    /// keeps the host identity and issued client for a later sign-in, and cannot withdraw copies already activated.</summary>
    internal static int Logout(string directory, string id, string model)
    {
        try
        {
            if (OperatingSystem.IsWindows()) throw ChatGptRegistration.Invalid();
            var route = new NativeInferenceRoute(id, NativeInferenceRoute.ChatGpt, model, "registered-oauth", 65536, 8192, 30);
            route.Validate();
            var store = new ChatGptCredentialStore(directory, route);
            // Do not report a clean sign-out, or leave a lock behind, in a directory that never held a registration.
            if (!File.Exists(Path.Combine(directory, "host.json")) && !GrantEntries(directory).Any())
                throw ChatGptRegistration.Invalid();
            var lockPath = Path.Combine(directory, ".registration.lock");
            if (new FileInfo(lockPath).LinkTarget != null) throw ChatGptRegistration.Invalid();
            // The same exclusive lock as sign-in and refresh, so no other command can save a grant meanwhile.
            using var exclusive = new FileStream(lockPath, new FileStreamOptions { Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = PrivateFile });
            var (removed, others, notes) = store.RemoveGrant();
            Console.WriteLine((removed
                ? "Removed the saved credential files for this provider and model. Access at the provider is not revoked, and an activated sender holds its own copy and can keep making requests with it until it expires."
                : "No saved credential files were present for this provider and model.") +
                (others ? " This directory still holds a saved grant for another provider or model." : "") +
                string.Concat(notes));
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Console.Error.WriteLine(FormatFailure(ChatGptOAuthStage.CredentialStore, error));
            return 1;
        }
    }

    private static IEnumerable<string> GrantEntries(string directory) =>
        Directory.EnumerateFiles(directory).Select(path => Path.GetFileName(path))
            .Where(name => name.TrimStart('.').StartsWith("CONFLUXOR_INFERENCE_", StringComparison.Ordinal));

    [UnsupportedOSPlatform("windows")]
    private (bool Removed, bool OtherGrants, List<string> Notes) RemoveGrant()
    {
        using var directory = PosixPrivateStorage.OpenDirectory(root);
        PosixPrivateStorage.RequireExclusiveAcl(directory);
        var sessionName = Path.GetFileName(SessionPath);
        bool Own(string name) => name.TrimStart('.').StartsWith(sessionName, StringComparison.Ordinal);
        var entries = GrantEntries(root).ToArray();
        // File names derive from the provider and model. A mistyped value must not report a clean sign-out.
        if (!entries.Any(Own) && entries.Length != 0) throw ChatGptRegistration.Invalid();

        // Opening refuses a linked, shared or foreign-owned file.
        bool present;
        using (var saved = PosixPrivateStorage.OpenReceipt(directory, sessionName)) present = saved is not null;
        ChatGptRegistration.Session? session = null;
        string? host = null;
        var notes = new List<string>();
        var hostPath = Path.Combine(root, "host.json");
        var hostFile = new FileInfo(hostPath);
        // A host file with the wrong permissions or type may still be valid, so it is kept for repair.
        var hostBlocked = hostFile.LinkTarget != null || hostFile.Exists && File.GetUnixFileMode(hostPath) != PrivateFile;
        // Empty or oversized content can never be a host identity.
        var hostDamaged = !hostBlocked && hostFile.Exists && hostFile.Length is 0 or > 128;
        // A damaged registration must still be removable, so unreadable content does not block it.
        if (!hostBlocked && !hostDamaged && hostFile.Exists)
        {
            try { host = JsonSerializer.Deserialize<string>(DedicatedProviderSender.Read(directory, "host.json", 128)); }
            catch (Exception error) when (error is JsonException) { hostDamaged = true; }
            catch (Exception error) when (error is IOException or InvalidDataException) { hostBlocked = true; }
            hostDamaged |= !hostBlocked && host is null;
        }
        if (hostBlocked)
            notes.Add(" host.json could not be read and was kept. Set it to a private regular file (mode 0600) before the next sign-in.");
        if (present)
        {
            try { session = JsonSerializer.Deserialize<ChatGptRegistration.Session>(
                DedicatedProviderSender.Read(directory, sessionName, 65536), QualifiedGateway.Json); }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException) { }
            // A readable grant that belongs to another registration, model or host is refused.
            if (session?.Provider is not null && (session.Provider != route.Id || session.Model != route.Model ||
                host is not null && session.HostId != host))
                throw ChatGptRegistration.Invalid();
        }

        // Keep only a checkpoint that the next sign-in can read with this host. Any other one would block it.
        var usable = false;
        if (host is not null)
        {
            try { usable = ReadPendingIssuedClient(host) is not null; }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or
                UnauthorizedAccessException or ArgumentException) { }
        }
        if (hostBlocked) usable = File.Exists(PendingClientPath);
        else if (!usable) PosixPrivateStorage.RemoveReceipt(directory, Path.GetFileName(PendingClientPath));
        // The issued client identifier is not a secret. Keeping it avoids a second dynamic registration,
        // but failing to keep it must not leave the secret on disk.
        var forgotten = false;
        if (!usable && present)
        {
            forgotten = true;
            var bound = hostBlocked ? session?.HostId : host;
            if (bound is not null && session?.HostId == bound)
            {
                try
                {
                    RetainIssuedClient(bound, session.IssuedClientId);
                    forgotten = false;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or
                    UnauthorizedAccessException or ArgumentException) { }
            }
        }
        if (forgotten)
            notes.Add(" The issued client identifier could not be kept, so the next sign-in may register a new client.");
        PosixPrivateStorage.Sync(directory);

        var removed = false;
        void Remove(string name)
        {
            removed |= File.Exists(Path.Combine(root, name));
            PosixPrivateStorage.RemoveReceipt(directory, name);
        }
        // A staged replacement or an unfinished temporary file can also hold a grant.
        Remove(sessionName);
        Remove("." + sessionName + ".stage");
        foreach (var name in Directory.EnumerateFiles(root, "*.tmp").Select(path => Path.GetFileName(path)).ToArray())
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _)) Remove(name);
        PosixPrivateStorage.Sync(directory);
        // Cleared only after the old grant is gone, so it can never be replayed.
        // The record holds no token. It is kept for reconciliation under a name that sign-in does not read.
        var refresh = Path.Combine(root, sessionName + ".refresh-pending");
        if (File.Exists(refresh))
        {
            var kept = sessionName + ".refresh-signed-out-" + Guid.NewGuid().ToString("N");
            File.Move(refresh, Path.Combine(root, kept), overwrite: false);
            removed = true;
            notes.Add(" An unfinished token refresh record was kept as " + kept +
                ". The provider may hold a newer grant that this host never saved.");
        }
        Remove("." + sessionName + ".refresh-pending.stage");
        PosixPrivateStorage.Sync(directory);
        RequireSelectedRegistrationDirectory(directory);
        var others = GrantEntries(root).Any(name => !Own(name) &&
            (name.EndsWith(".json", StringComparison.Ordinal) || name.EndsWith(".json.stage", StringComparison.Ordinal)));
        // An unreadable host identity would block every later sign-in. Remove it only when no other grant relies on it.
        if (hostDamaged && others)
            notes.Add(" The damaged host.json was kept while another grant remains. Sign that one out too before signing in again.");
        if (hostDamaged && !others)
        {
            PosixPrivateStorage.RemoveReceipt(directory, "host.json");
            PosixPrivateStorage.Sync(directory);
            notes.Add(" The damaged host.json was removed, so the next sign-in creates a new host identity.");
        }
        return (removed, others, notes);
    }

    internal static async Task<int> Run(string action, string directory, string id, string model,
        Func<Uri, HttpMessageHandler>? testTransport = null, Func<Uri, CancellationToken, Task>? testBrowser = null,
        (string Path, string Pin)? buildPolicyInventory = null, TimeProvider? clock = null,
        Func<string, string?>? setting = null,
        Func<Func<string, string?>, Func<Uri, HttpMessageHandler>>? configure = null)
    {
        var stage = ChatGptOAuthStage.CredentialStore;
        void Progress(ChatGptOAuthStage current) => stage = current;
        try
        {
            if (OperatingSystem.IsWindows()) throw ChatGptRegistration.Invalid();
            clock ??= TimeProvider.System;
            var maximumBuildExecutionSeconds = buildPolicyInventory is { } inventory
                ? EngineeringProfilePolicies.LoadForInstallation(inventory.Path, inventory.Pin,
                    personalPreSubmit: false, managedPersonal: true).MaximumBuildProviderExecutionSeconds()
                : 0;
            var r = new NativeInferenceRoute(id, NativeInferenceRoute.ChatGpt, model, "registered-oauth", 65536, 8192, 30);
            r.Validate();
            var store = new ChatGptCredentialStore(directory, r);
            stage = ChatGptOAuthStage.TransportConfiguration;
            var transport = testTransport ??
                (configure ?? (chosen => ChatGptOAuthTransport.Configure(chosen)))(setting ?? Environment.GetEnvironmentVariable);
            stage = ChatGptOAuthStage.CredentialStore;
            var lockPath = Path.Combine(directory, ".registration.lock");
            if (new FileInfo(lockPath).LinkTarget != null) throw ChatGptRegistration.Invalid();
            using var exclusive = new FileStream(lockPath, new FileStreamOptions { Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = PrivateFile });
            var hostPath = Path.Combine(directory, "host.json");
            if (!File.Exists(hostPath))
            {
                if (action == "provider-reauthorize") throw ChatGptRegistration.Invalid();
                store.Write(hostPath, JsonSerializer.SerializeToUtf8Bytes("urn:uuid:" + Guid.NewGuid().ToString("D")), false);
            }
            var host = JsonSerializer.Deserialize<string>(store.Read(hostPath, 128)) ?? throw ChatGptRegistration.Invalid();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            string pending = store.SessionPath + ".refresh-pending";
            using var durableRefresh = action == "provider-refresh" || File.Exists(pending)
                ? PosixPrivateStorage.OpenDirectory(directory) : null;
            if (durableRefresh is not null)
            {
                PosixPrivateStorage.RequireExclusiveAcl(durableRefresh);
                using var expectedLock = PosixPrivateStorage.OpenReceipt(durableRefresh, ".registration.lock")
                    ?? throw ChatGptRegistration.Invalid();
                PosixPrivateStorage.RequireExclusiveAcl(expectedLock);
                if (PosixPrivateStorage.Identity(expectedLock) != PosixPrivateStorage.Identity(exclusive.SafeFileHandle))
                    throw ChatGptRegistration.Invalid();
            }
            string pendingName = Path.GetFileName(pending);
            var prior = durableRefresh is null
                ? store.ReadSession()
                : JsonSerializer.Deserialize<ChatGptRegistration.Session>(
                    DedicatedProviderSender.Read(durableRefresh, Path.GetFileName(store.SessionPath), 65536), QualifiedGateway.Json);
            if (durableRefresh is not null)
            {
                host = JsonSerializer.Deserialize<string>(DedicatedProviderSender.Read(durableRefresh, "host.json", 128))
                    ?? throw ChatGptRegistration.Invalid();
                if (prior is null || prior.Provider != r.Id || prior.Model != r.Model || prior.HostId != host)
                    throw ChatGptRegistration.Invalid();
            }
            ChatGptRegistration.Session session;
            if (action == "provider-refresh")
            {
                // If the process dies after a rotated grant is issued, a later refresh must not replay the old secret.
                using var unresolved = PosixPrivateStorage.OpenReceipt(durableRefresh!, pendingName);
                if (unresolved is not null)
                {
                    if (!store.RecoverCommittedRefresh(durableRefresh!, pendingName)) throw ChatGptRegistration.Invalid();
                    Console.WriteLine("Recovered the exact committed subscription credential without another token request.");
                    return 0;
                }
                if (prior == null || !ChatGptRegistration.RefreshDue(prior, clock.GetUtcNow(), maximumBuildExecutionSeconds))
                    throw ChatGptRegistration.Invalid();
                PosixPrivateStorage.PublishReceipt(durableRefresh!, pendingName, "pending"u8);
                PosixPrivateStorage.Sync(durableRefresh!);
                store.RequireSelectedRegistrationDirectory(durableRefresh!);
                var refresh = new ChatGptRegistration(r, new("http://127.0.0.1:1/auth/callback"), host, prior, transport, clock);
                session = await refresh.RefreshAsync(deadline.Token, Progress, maximumBuildExecutionSeconds);
            }
            else
            {
                var pendingClient = store.ReadPendingIssuedClient(host);
                if (action == "provider-reauthorize" && prior == null && pendingClient == null)
                    throw ChatGptRegistration.Invalid();
                session = await Interactive(r, host, prior, pendingClient, transport, deadline.Token, Progress,
                    client => store.RetainIssuedClient(host, client), testBrowser);
            }
            stage = ChatGptOAuthStage.CredentialPersistence;
            if (durableRefresh is null)
            {
                store.Replace(session);
                File.Delete(store.PendingClientPath);
            }
            else
                store.CompleteDurableRefresh(durableRefresh, pendingName, prior, session);
            Console.WriteLine("Saved scoped subscription credentials in the operator credential directory.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or
            CryptographicException or JsonException or ArgumentException or InvalidOperationException or FormatException or
            KeyNotFoundException or System.ComponentModel.Win32Exception or NotSupportedException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine(FormatFailure(stage, error));
            return 1;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private void CompleteDurableRefresh(SafeFileHandle directory, string pendingName,
        ChatGptRegistration.Session? prior, ChatGptRegistration.Session session)
    {
        if (prior is null || session.Provider != route.Id || session.Model != route.Model ||
            session.IssuedClientId != prior.IssuedClientId || session.Subject != prior.Subject || session.HostId != prior.HostId)
            throw ChatGptRegistration.Invalid();

        var sessionName = Path.GetFileName(SessionPath);
        var priorBytes = DedicatedProviderSender.Read(directory, sessionName, 65536);
        var replacement = JsonSerializer.SerializeToUtf8Bytes(session, QualifiedGateway.Json);
        try
        {
            var proof = new CompletedRefresh(1, DedicatedProviderSender.Digest(priorBytes), DedicatedProviderSender.Digest(replacement));
            if (proof.PreviousSessionSha256 == proof.ReplacementSessionSha256) throw ChatGptRegistration.Invalid();
            // Keep a returned grant on the already verified private descriptor even if the configured path moved.
            // Recovery clears the marker only if the saved directory is still selected.
            PosixPrivateStorage.PublishReceipt(directory, pendingName, JsonSerializer.SerializeToUtf8Bytes(proof, QualifiedGateway.Json));
            PosixPrivateStorage.Sync(directory);
            PosixPrivateStorage.PublishReceipt(directory, sessionName, replacement);
            PosixPrivateStorage.Sync(directory);
            if (!RecoverCommittedRefresh(directory, pendingName)) throw ChatGptRegistration.Invalid();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(priorBytes);
            CryptographicOperations.ZeroMemory(replacement);
        }
    }

    [UnsupportedOSPlatform("windows")]
    private bool RecoverCommittedRefresh(SafeFileHandle directory, string pendingName)
    {
        RequireSelectedRegistrationDirectory(directory);
        var pending = DedicatedProviderSender.Read(directory, pendingName, 1024);
        if (pending.AsSpan().SequenceEqual("pending"u8)) return false;
        var proof = JsonSerializer.Deserialize<CompletedRefresh>(pending, QualifiedGateway.Json);
        if (proof is not { Version: 1 } || !QualifiedGateway.ValidDigest(proof.PreviousSessionSha256) ||
            !QualifiedGateway.ValidDigest(proof.ReplacementSessionSha256) || proof.PreviousSessionSha256 == proof.ReplacementSessionSha256)
            return false;
        var saved = DedicatedProviderSender.Read(directory, Path.GetFileName(SessionPath), 65536);
        try
        {
            if (DedicatedProviderSender.Digest(saved) != proof.ReplacementSessionSha256) return false;
        }
        finally { CryptographicOperations.ZeroMemory(saved); }
        PosixPrivateStorage.RemoveReceipt(directory, Path.GetFileName(PendingClientPath));
        PosixPrivateStorage.RemoveReceipt(directory, pendingName);
        PosixPrivateStorage.Sync(directory);
        RequireSelectedRegistrationDirectory(directory);
        return true;
    }

    [UnsupportedOSPlatform("windows")]
    private void RequireSelectedRegistrationDirectory(SafeFileHandle directory)
    {
        using var selected = PosixPrivateStorage.OpenDirectory(root);
        PosixPrivateStorage.RequireExclusiveAcl(selected);
        if (PosixPrivateStorage.Identity(selected) != PosixPrivateStorage.Identity(directory))
            throw ChatGptRegistration.Invalid();
    }

    internal static string FormatFailure(ChatGptOAuthStage stage, Exception error)
    {
        var reason = error switch
        {
            HttpRequestException { StatusCode: { } status } => $"endpoint HTTP {(int)status}",
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "verified TLS connection failed",
            HttpRequestException => "HTTPS request failed",
            OperationCanceledException => "timed out or canceled",
            _ when stage == ChatGptOAuthStage.AuthorizationResponse => "authorization was declined or returned an error",
            _ => "operation rejected"
        };
        // Never include exception messages, headers, URLs, payloads, identity or token fields.
        return $"Subscription credential operation stopped at {stage}: {reason}.";
    }

    private static async Task<ChatGptRegistration.Session> Interactive(NativeInferenceRoute route, string host,
        ChatGptRegistration.Session? prior, string? pendingClient, Func<Uri, HttpMessageHandler> transport,
        CancellationToken token, Action<ChatGptOAuthStage> progress, Action<string> retainIssuedClient,
        Func<Uri, CancellationToken, Task>? testBrowser)
    {
        progress(ChatGptOAuthStage.CallbackListenerStart);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestBodySize = 0;
            options.Limits.MaxRequestLineSize = 8192;
        });
        await using var listener = builder.Build();
        var returned = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        Uri? callback = null;
        ChatGptRegistration? attempt = null;
        listener.MapGet("/auth/callback", async (HttpContext context) =>
        {
            if (callback == null || context.Request.Host.Value != callback.Authority ||
                !string.Equals(context.Request.Path.Value, callback.AbsolutePath, StringComparison.Ordinal) ||
                context.Connection.RemoteIpAddress == null || !IPAddress.IsLoopback(context.Connection.RemoteIpAddress))
            { context.Response.StatusCode = 400; return; }
            if (attempt is not { } active ||
                !Uri.TryCreate(callback.AbsoluteUri + context.Request.QueryString.Value, UriKind.Absolute, out var redirect) ||
                !active.AcceptsCallback(redirect))
            { context.Response.StatusCode = 400; return; }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'";
            await context.Response.WriteAsync("Return to Confluxor to see whether sign-in completed.");
            returned.TrySetResult(redirect);
        });
        await listener.StartAsync(token);
        callback = new Uri(new Uri(listener.Urls.Single()), "/auth/callback");
        attempt = new ChatGptRegistration(route, callback, host, prior, transport, pendingClient: pendingClient);
        progress(ChatGptOAuthStage.BrowserLaunch);
        using var browser = testBrowser == null
            ? Process.Start(new ProcessStartInfo(attempt.Authorization.AbsoluteUri) { UseShellExecute = true })
            : null;
        progress(ChatGptOAuthStage.CallbackWait);
        if (testBrowser != null) await testBrowser(attempt.Authorization, token);
        var redirect = await returned.Task.WaitAsync(token);
        progress(ChatGptOAuthStage.CallbackListenerStop);
        await listener.StopAsync(token);
        return await attempt.CompleteAsync(redirect, token, progress, retainIssuedClient);
    }
}

internal enum ChatGptOAuthStage
{
    CredentialStore,
    TransportConfiguration,
    CallbackListenerStart,
    BrowserLaunch,
    CallbackWait,
    CallbackListenerStop,
    CallbackValidation,
    RegistrationCustody,
    AuthorizationResponse,
    TokenExchange,
    TokenRefresh,
    SigningKeys,
    IdentityToken,
    IdentityTokenHeader,
    IdentityTokenKey,
    IdentityTokenSignature,
    IdentityTokenIssuer,
    IdentityTokenAudience,
    IdentityTokenNonce,
    IdentityTokenLifetime,
    IdentityTokenSubject,
    GrantedPermissions,
    CredentialPersistence
}
