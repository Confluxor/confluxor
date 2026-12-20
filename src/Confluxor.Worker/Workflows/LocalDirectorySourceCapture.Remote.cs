using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Workflows;

internal sealed partial class LocalDirectorySourceCapture
{
    internal sealed record RemoteSource(long RepositoryId, string RepositoryName, string Branch, string Commit, string Tree,
        Dictionary<string, string> Blobs);

    private sealed record RemotePolicy(
        [property: JsonRequired] int Version, [property: JsonRequired] Guid Repository,
        [property: JsonRequired] long RepositoryId, [property: JsonRequired] string RepositoryName,
        [property: JsonRequired] Guid Principal, [property: JsonRequired] long ScmActorId,
        [property: JsonRequired] string Branch, [property: JsonRequired] string Commit,
        [property: JsonRequired] string[] Files, [property: JsonRequired] string GitExecutable,
        [property: JsonRequired] string ApiCredential, [property: JsonRequired] string GitCredential,
        [property: JsonRequired] DateTimeOffset CredentialExpiresAt, [property: JsonRequired] string GitPublicKeyPin,
        string[]? AbsentPaths = null, Uri? FixtureApiOrigin = null, Uri? FixtureGitOrigin = null, string? FixtureCa = null, string? FixtureCaSha256 = null);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(RemotePolicy))]
    private sealed partial class RemoteSourceWire : JsonSerializerContext;

    [UnsupportedOSPlatform("windows")]
    internal async Task<EngineeringSourceBaseline?> CaptureRemoteAsync(EngineeringRunIntent intent, bool allowLoopbackFixture,
        Func<CancellationToken, Task<bool>> currentAuthority, CancellationToken token, BuildSourceInstruction? instruction = null)
    {
        if (intent.Policy.SourceKind != "remote-git") return null;
        var useCallerDeadline = intent is { Mode: WorkflowMode.Build, Policy.BuildPolicy: not null };
        if (intent is { Imported: true, Mode: WorkflowMode.Build, Policy.BuildPolicy: not null } &&
            (instruction is not { Valid: true } || instruction.ContentRevision != intent.TaskContentRevision)) return null;
        try
        {
            if (!HasCaptureCapacity()) return null;
            var policy = ReadRemotePolicy(intent.Policy.SourcePolicy, intent.Policy.Repository, intent.Principal, allowLoopbackFixture);
            if (!await Current(token)) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (!useCallerDeadline) deadline.CancelAfter(TimeSpan.FromMinutes(2));
            return await new GitFetchAuthorizedCommit(policy.GitExecutable, useCallerDeadline).WithFetchedCommitAsync(
                Target(policy), new(intent.Workspace, intent.Run, "acquire-remote-source", intent.Policy.SourcePolicy),
                (_, ct) => VerifyRemoteAuthorityAsync(policy, Current, ct, useCallerDeadline: useCallerDeadline),
                async ct => await Current(ct) ? ReadRemoteCredential(policy.GitCredential) : null,
                async (acquired, ct) =>
                {
                    if (policy.AbsentPaths is { Length: > 0 } creations &&
                        (!await Current(ct) ||
                            await acquired.Repository.RunAsync(ct, "ls-tree", "-r", "-t", "-z", "--full-tree", acquired.Commit)
                                is not { } listing || !GitTreePaths.AllowsCreations(listing, creations)))
                        return null;

                    var entries = new List<Entry>(policy.Files.Length);
                    var oids = new Dictionary<string, string>(StringComparer.Ordinal);
                    var total = 0;
                    foreach (var path in policy.Files.Order(StringComparer.Ordinal))
                    {
                        if (!await Current(ct) || await acquired.Repository.ReadOrdinaryTextBlobAsync(acquired.Commit, path,
                            0, Math.Min(MaxFileBytes, MaxSourceBytes - total), ct) is not { } blob) return null;
                        var content = Encoding.UTF8.GetBytes(blob.Text);
                        total += content.Length;
                        oids.Add(path, blob.ObjectId);
                        entries.Add(new(path, false, Digest(content), content));
                    }
                    if (!await VerifyRemoteAuthorityAsync(policy, Current, ct, useCallerDeadline: useCallerDeadline)) return null;
                    var remote = new RemoteSource(policy.RepositoryId, policy.RepositoryName, policy.Branch, acquired.Commit, acquired.Tree, oids);
                    var provenance = Digest(Encoding.UTF8.GetBytes($"{policy.RepositoryId.ToString(CultureInfo.InvariantCulture)}\n{remote.Commit}\n{remote.Tree}"));
                    var artifact = new Snapshot(1, intent.Workspace, intent.Run, policy.Repository,
                        intent.Policy.SourcePolicy, provenance, DateTimeOffset.UtcNow, entries.ToArray(),
                        AbsentPaths: policy.AbsentPaths?.Order(StringComparer.Ordinal).ToArray(), Remote: remote,
                        Instruction: instruction);
                    return await WriteSnapshotAsync(artifact, "stage-remote-source-baseline", Current, ct);
                }, deadline.Token);

            async Task<bool> Current(CancellationToken ct) =>
                RemotePolicyCurrent(intent, allowLoopbackFixture) && await currentAuthority(ct);
        }
        catch (Exception error) when (RemoteUnavailable(error) || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    // Operator-side readback of an exact deployment policy. Scratch objects
    // are discarded by the protected fetch; no intent or source artifact is created.
    [UnsupportedOSPlatform("windows")]
    internal async Task<bool> VerifyProtectedRemoteSourceAsync(string pin, Guid workspace, Guid repository,
        Guid principal, string expectedTree, CancellationToken token, bool allowLoopbackFixture = false, Action<string, int>? observeStatus = null)
    {
        if (!EngineeringGenerationInventory.Digest(pin) || workspace == Guid.Empty ||
            repository == Guid.Empty || principal == Guid.Empty || !Oid(expectedTree)) return false;
        try
        {
            if (!HasCaptureCapacity()) return false;
            var policy = ReadRemotePolicy(pin, repository, principal, allowLoopbackFixture);
            if (expectedTree.Length != policy.Commit.Length) return false;
            var result = await new GitFetchAuthorizedCommit(policy.GitExecutable).WithFetchedCommitAsync(
                Target(policy), new(workspace, Guid.NewGuid(), "verify-remote-source", pin),
                (_, ct) => VerifyRemoteAuthorityAsync(policy, Current, ct, observeStatus: observeStatus),
                async ct => await Current(ct) ? ReadRemoteCredential(policy.GitCredential) : null,
                async (acquired, ct) => acquired.Commit == policy.Commit && acquired.Tree == expectedTree &&
                    await VerifyRemoteAuthorityAsync(policy, Current, ct, observeStatus: observeStatus) ? expectedTree : null, token);
            return result is not null;

            Task<bool> Current(CancellationToken ct) => Task.FromResult(!ct.IsCancellationRequested &&
                ReadRemotePolicy(pin, repository, principal, allowLoopbackFixture).Commit == policy.Commit);
        }
        catch (Exception error) when (RemoteUnavailable(error) || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return false;
        }
    }

    [UnsupportedOSPlatform("windows")]
    internal bool RemoteTriggerRepositoryMatches(EngineeringProfilePolicy profile, Guid principal, long repositoryId,
        string repositoryName, bool allowLoopbackFixture)
    {
        try
        {
            var policy = ReadRemotePolicy(profile.SourcePolicy, profile.Repository, principal, allowLoopbackFixture);
            return profile.SourceKind == "remote-git" && policy.RepositoryId == repositoryId && policy.RepositoryName == repositoryName;
        }
        catch (Exception error) when (RemoteUnavailable(error)) { return false; }
    }

    [UnsupportedOSPlatform("windows")]
    internal bool RemotePolicyCurrent(EngineeringRunIntent intent, bool allowLoopbackFixture) =>
        MatchesRemotePolicy(intent, allowLoopbackFixture, requireUnexpiredCredential: true);

    [UnsupportedOSPlatform("windows")]
    internal bool MatchesRecordedRemotePolicy(EngineeringRunIntent intent, bool allowLoopbackFixture) =>
        MatchesRemotePolicy(intent, allowLoopbackFixture, requireUnexpiredCredential: false);

    [UnsupportedOSPlatform("windows")]
    private bool MatchesRemotePolicy(EngineeringRunIntent intent, bool allowLoopbackFixture, bool requireUnexpiredCredential)
    {
        try
        {
            if (intent.Policy.SourceKind != "remote-git") return false;
            _ = ReadRemotePolicy(intent.Policy.SourcePolicy, intent.Policy.Repository, intent.Principal, allowLoopbackFixture,
                requireUnexpiredCredential);
            return true;
        }
        catch (Exception error) when (RemoteUnavailable(error)) { return false; }
    }

    [UnsupportedOSPlatform("windows")]
    internal async Task<bool> RemoteSourceCurrentAsync(EngineeringRunIntent intent, Snapshot snapshot, bool allowLoopbackFixture,
        CancellationToken token)
    {
        try
        {
            if (snapshot.Remote is not { } remote || intent.Policy.SourceKind != "remote-git") return false;
            var policy = ReadRemotePolicy(intent.Policy.SourcePolicy, intent.Policy.Repository, intent.Principal, allowLoopbackFixture);
            return remote.RepositoryId == policy.RepositoryId && remote.RepositoryName == policy.RepositoryName &&
                remote.Branch == policy.Branch && remote.Commit == policy.Commit &&
                await VerifyRemoteAuthorityAsync(policy, _ => Task.FromResult(RemotePolicyCurrent(intent, allowLoopbackFixture)), token);
        }
        catch (Exception error) when (RemoteUnavailable(error) || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return false;
        }
    }

    [UnsupportedOSPlatform("windows")]
    internal async Task<bool> RemoteRepositoryCurrentAsync(EngineeringIntentExecution binding, bool allowLoopbackFixture,
        CancellationToken token, bool useCallerDeadline = false)
    {
        var intent = binding.Intent;
        try
        {
            var policy = ReadRemotePolicy(intent.Policy.SourcePolicy, intent.Policy.Repository, intent.Principal, allowLoopbackFixture);
            return await VerifyRemoteAuthorityAsync(policy, _ => Task.FromResult(RemotePolicyCurrent(intent, allowLoopbackFixture)),
                token, requireCurrentBase: false, useCallerDeadline: useCallerDeadline);
        }
        catch (Exception error) when (RemoteUnavailable(error) || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return false;
        }
    }

    // Read grants are used only for reacquisition. The consumer owns any independently
    // authorized effect and must finish using the private Git objects before it returns.
    [UnsupportedOSPlatform("windows")]
    internal async Task<T?> WithReviewedRemoteSourceAsync<T>(EngineeringIntentExecution binding,
        bool allowLoopbackFixture, Func<CancellationToken, Task<bool>> currentAuthority,
        Func<GitAcquiredCommit, RemoteSource, CancellationToken, Task<T?>> consume, CancellationToken token,
        bool useCallerDeadline = false)
        where T : class
    {
        var intent = binding.Intent;
        try
        {
            if (await ReadAsync(binding.Source, token) is not { Remote: { } source }) return null;
            var policy = ReadRemotePolicy(intent.Policy.SourcePolicy, intent.Policy.Repository, intent.Principal, allowLoopbackFixture);
            if (policy.RepositoryId != source.RepositoryId || policy.RepositoryName != source.RepositoryName ||
                policy.Branch != source.Branch || policy.Commit != source.Commit || !await Current(token)) return null;

            return await new GitFetchAuthorizedCommit(policy.GitExecutable, useCallerDeadline).WithFetchedCommitAsync(
                Target(policy), new(intent.Workspace, intent.Run, "reacquire-reviewed-source", binding.Source.Digest),
                (_, ct) => VerifyRemoteAuthorityAsync(policy, Current, ct, useCallerDeadline: useCallerDeadline),
                async ct => await Current(ct) ? ReadRemoteCredential(policy.GitCredential) : null,
                async (acquired, ct) => acquired.Commit == source.Commit && acquired.Tree == source.Tree &&
                    await VerifyRemoteAuthorityAsync(policy, Current, ct, useCallerDeadline: useCallerDeadline)
                        ? await consume(acquired, source, ct) : null, token);

            async Task<bool> Current(CancellationToken ct) =>
                RemotePolicyCurrent(intent, allowLoopbackFixture) && await currentAuthority(ct);
        }
        catch (Exception error) when (RemoteUnavailable(error) || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private RemotePolicy ReadRemotePolicy(string pin, Guid repository, Guid principal, bool allowLoopbackFixture,
        bool requireUnexpiredCredential = true)
    {
        if (!EngineeringGenerationInventory.Digest(pin)) throw new InvalidDataException("Invalid remote source policy pin.");
        using var input = PosixPrivateStorage.OpenDeploymentFile(Path.Combine(policyDirectory, pin + ".json"));
        var byteLength = input.Length;
        if (byteLength is < 1 or > 65536) throw new InvalidDataException("Remote source policy size is invalid.");
        var bytes = new byte[(int)byteLength];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Digest(bytes) != pin) throw new InvalidDataException("Remote source policy changed.");
        var policy = JsonSerializer.Deserialize(bytes, RemoteSourceWire.Default.RemotePolicy);
        if (policy is not { Version: 1, RepositoryId: > 0, ScmActorId: > 0, Files.Length: > 0, RepositoryName.Length: > 0,
                GitExecutable.Length: > 0, ApiCredential.Length: > 0, GitCredential.Length: > 0 } ||
            policy.Repository != repository || principal == Guid.Empty || policy.Principal != principal ||
            !GitCreateDraftBranch.ValidRepository(policy.RepositoryName) || !ValidRemoteBranch(policy.Branch) || !Oid(policy.Commit) ||
            !ValidSelection(policy.Files.Concat(policy.AbsentPaths ?? [])) || !Path.IsPathFullyQualified(policy.GitExecutable) ||
            !CredentialPath(policy.ApiCredential) || !CredentialPath(policy.GitCredential) ||
            policy.ApiCredential == policy.GitCredential || policy.CredentialExpiresAt.Offset != TimeSpan.Zero ||
            (requireUnexpiredCredential && policy.CredentialExpiresAt <= DateTimeOffset.UtcNow) ||
            policy.GitPublicKeyPin is not { Length: 52 } ||
            (policy.FixtureApiOrigin is not null || policy.FixtureGitOrigin is not null || policy.FixtureCa is not null || policy.FixtureCaSha256 is not null) &&
                (!allowLoopbackFixture || !FixtureOrigin(policy.FixtureApiOrigin) || !FixtureOrigin(policy.FixtureGitOrigin) ||
                 policy.FixtureCa is null || !CredentialPath(policy.FixtureCa) ||
                 !EngineeringGenerationInventory.Digest(policy.FixtureCaSha256!)))
            throw new InvalidDataException("Invalid or expired remote repository grant.");
        return policy;

        bool CredentialPath(string path) => Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path &&
            !Within(policyDirectory, path) && !Within(artifactDirectory, path);
    }

    private GitCommitAcquisitionTarget Target(RemotePolicy policy) =>
        new(policy.RepositoryName, policy.RepositoryId, policy.Branch, policy.Commit, artifactDirectory,
            policy.GitPublicKeyPin, policy.FixtureGitOrigin is { } fixture ? new(fixture, policy.FixtureCa!, policy.FixtureCaSha256!) : null);

    private static bool RemoteSnapshotValid(RemoteSource remote, Entry[] files) =>
        remote.RepositoryId > 0 && remote.RepositoryName is { Length: > 0 } name && GitCreateDraftBranch.ValidRepository(name) &&
        ValidRemoteBranch(remote.Branch) && Oid(remote.Commit) && Oid(remote.Tree) && remote.Commit.Length == remote.Tree.Length &&
        remote.Blobs is not null && remote.Blobs.Count == files.Length &&
        files.All(file => !file.Executable && remote.Blobs.TryGetValue(file.Path, out var oid) && Oid(oid) && oid.Length == remote.Commit.Length);

    private static bool FixtureOrigin(Uri? origin) =>
        origin is { IsAbsoluteUri: true, Scheme: "https", Host: "127.0.0.1", UserInfo.Length: 0,
            AbsolutePath: "/", Query.Length: 0, Fragment.Length: 0, IsDefaultPort: false };

    private static bool ValidRemoteBranch(string? branch) =>
        branch is { Length: > 0 and <= 160 } && AllowedPath(branch) && !branch.Contains("..", StringComparison.Ordinal) &&
        !branch.EndsWith(".lock", StringComparison.Ordinal);

    private static bool Oid(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigitLower);

    private static bool RemoteUnavailable(Exception error) =>
        error is IOException or HttpRequestException or JsonException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or CryptographicException or KeyNotFoundException or
            System.ComponentModel.Win32Exception;

    [UnsupportedOSPlatform("windows")]
    private static async Task<bool> VerifyRemoteAuthorityAsync(RemotePolicy policy, Func<CancellationToken, Task<bool>> current,
        CancellationToken token, bool requireCurrentBase = true, Action<string, int>? observeStatus = null,
        bool useCallerDeadline = false)
    {
        using var legacyDeadline = useCallerDeadline ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
        legacyDeadline?.CancelAfter(TimeSpan.FromSeconds(20));
        token = legacyDeadline?.Token ?? token;
        if (!await current(token)) return false;
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            ConnectCallback = PendingTlsRecordsStream.ConnectAsync,
            SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
        };
        using var fixtureRoot = policy.FixtureCa is { } ca ? ReadFixtureRoot(ca, policy.FixtureCaSha256!) : null;
        if (fixtureRoot is not null) handler.SslOptions.CertificateChainPolicy = new()
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { fixtureRoot },
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.Offline
        };
        using var http = new HttpClient(handler) { BaseAddress = policy.FixtureApiOrigin ?? new("https://api.github.com/"),
            Timeout = useCallerDeadline ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(15) };
        // Distinct read credentials must belong to the exact enrolled SCM actor.
        using var apiActor = await ReadAsync("user", policy.ApiCredential, "issues-actor");
        using var gitActor = await ReadAsync("user", policy.GitCredential, "contents-actor");
        if (!MatchesActor(apiActor) || !MatchesActor(gitActor)) return false;
        var root = "repos/" + policy.RepositoryName;
        using var repository = await ReadAsync(root, policy.ApiCredential, "repository");
        if (repository is null || !repository.RootElement.GetProperty("id").TryGetInt64(out var id) || id != policy.RepositoryId ||
            repository.RootElement.GetProperty("full_name").GetString() != policy.RepositoryName)
            return false;
        if (!requireCurrentBase) return await current(token);
        using var branch = await ReadAsync(root + "/git/ref/heads/" + string.Join("/", policy.Branch.Split('/').Select(Uri.EscapeDataString)),
            BranchRefCredential(policy.FixtureApiOrigin, policy.ApiCredential, policy.GitCredential), "branch-ref");
        if (branch is null) return false;
        var reference = branch.RootElement;
        var target = reference.GetProperty("object");
        return reference.GetProperty("ref").GetString() == "refs/heads/" + policy.Branch &&
            target.GetProperty("type").GetString() == "commit" && target.GetProperty("sha").GetString() == policy.Commit &&
            await current(token);

        bool MatchesActor(JsonDocument? evidence) => evidence is not null &&
            evidence.RootElement.GetProperty("id").TryGetInt64(out var id) && id == policy.ScmActorId;

        async Task<JsonDocument?> ReadAsync(string path, string credential, string operation)
        {
            if (!await current(token)) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.UserAgent.ParseAdd("Confluxor");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ReadRemoteCredential(credential));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            observeStatus?.Invoke(operation, (int)response.StatusCode);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 262144 || !await current(token))
                return null;
            await response.Content.LoadIntoBufferAsync(262144, token);
            var data = await response.Content.ReadAsByteArrayAsync(token);
            return JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        }
    }

    // Production GitHub branch refs require Contents access. The explicitly enabled
    // loopback fixture retains its separate, synthetic API permission contract.
    internal static string BranchRefCredential(Uri? fixtureOrigin, string issuesCredential, string contentsCredential) =>
        fixtureOrigin is null ? contentsCredential : issuesCredential;

    [UnsupportedOSPlatform("windows")]
    private static X509Certificate2 ReadFixtureRoot(string path, string pin)
    {
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        var length = input.Length;
        if (length is < 1 or > 16384) throw new IOException("Remote fixture TLS anchor size.");
        var pem = new byte[(int)length];
        input.ReadExactly(pem);
        using var certificate = X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(pem));
        if (input.ReadByte() != -1 || Digest(certificate.RawData) != pin)
            throw new IOException("Remote fixture TLS anchor pin changed.");
        return new X509Certificate2(certificate);
    }

    [UnsupportedOSPlatform("windows")]
    private static string ReadRemoteCredential(string path)
    {
        using var directory = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(path)!);
        using var handle = PosixPrivateStorage.OpenReceipt(directory, Path.GetFileName(path)) ??
            throw new IOException("Repository acquisition credential is unavailable.");
        using var input = new FileStream(handle, FileAccess.Read);
        var length = input.Length;
        if (length is < 1 or > 4096) throw new InvalidDataException("Repository acquisition credential size.");
        var bytes = new byte[(int)length];
        try
        {
            input.ReadExactly(bytes);
            var end = bytes[^1] == (byte)'\n' ? bytes.Length - 1 : bytes.Length;
            if (input.ReadByte() != -1 || end == 0 || bytes.AsSpan(0, end).ContainsAnyExceptInRange((byte)33, (byte)126))
                throw new InvalidDataException("Repository acquisition credential format.");
            return Encoding.ASCII.GetString(bytes, 0, end);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
