using System.Collections.Immutable;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Workflows;

internal sealed partial class StockDraftPublication
{
    internal sealed record Selection(int Version, Guid Workspace, string RepositoryKey, string RepositoryId,
        string Repository, string TargetBranch, string ApiTransport, string ApiCredentialFile, string GitTransport,
        string? GitHttpsCredentialFile, string? GitHttpsPublicKeyPin, GitOpenSshProfile? Ssh, bool BranchContinuationApproved, bool RemoteBuildsOnly = false, GitAcquisitionLoopback? Fixture = null);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(Selection))]
    internal sealed partial class PublicationSelectionJson : JsonSerializerContext;

    internal static GitHubDraftPublisher Create(string file, string pin, StockEngineeringCatalog catalog,
        StockDraftArtifacts artifacts, Func<bool>? epochCurrent, bool rehearsalDatabase = false)
    {
        var binding = Bind(file, pin, catalog.Workspace, catalog.RepositoryKey, catalog.BareRepository, catalog.OutputDirectory,
            artifacts.ObjectDirectory, catalog.DraftTarget ?? throw new InvalidDataException("The catalog has no draft publication target."),
            epochCurrent, allowFixture: rehearsalDatabase && catalog.AllowsLoopbackSourceFixture);
        var fixture = binding.Target.ReviewTarget.Fixture;
        if (rehearsalDatabase != (fixture is not null))
            throw new InvalidDataException("Stock publication on test storage requires a pinned loopback fixture.");
        if (!binding.RemoteBuildsOnly && !catalog.HasCatalogDraftChecks)
            throw new InvalidDataException("Ordinary draft publication requires catalog checks.");
        HttpMessageHandler http = binding.ApiTransport == "hybrid-required" ? HybridCurlTransport.RequireConfigured().Handler(
            uri => uri.Scheme == Uri.UriSchemeHttps && uri.Host == "api.github.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0,
            maximumResponse: 1024 * 1024) : new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
                ConnectCallback = PendingTlsRecordsStream.ConnectAsync,
                SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
            };
        var target = binding.Target;
        if (binding.RemoteBuildsOnly)
        {
            if ((!catalog.IsOfflineRehearsal && !catalog.HasQualifiedGateway) || target.HttpsBranchCredential is null)
                throw new InvalidDataException("Remote Build drafts require the approved profile-bound execution and HTTPS publication policies.");
            catalog.ConfigureRemoteDrafts(target.ReviewTarget.RepositoryKey);
            target = target with { BranchSource = catalog.UseRemoteDraftObjectsAsync,
                OutstandingRisks = catalog.ReadOutstandingRisksAsync };
        }
        if (fixture is not null && !OperatingSystem.IsWindows())
        {
            using var leaf = GitFetchAuthorizedCommit.ReadFixtureCertificate(fixture);
            var leafPin = Convert.ToHexStringLower(leaf.GetCertHash(HashAlgorithmName.SHA256));
            var gitPin = "sha256//" + Convert.ToBase64String(SHA256.HashData(leaf.PublicKey.ExportSubjectPublicKeyInfo()));
            if (target.ReviewTarget.HttpsPublicKeyPin != gitPin)
                throw new InvalidDataException("The fixture's Git peer key differs from the pinned TLS leaf.");
            ((SocketsHttpHandler)http).SslOptions.RemoteCertificateValidationCallback = (_, presented, _, errors) =>
                presented is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                Convert.ToHexStringLower(presented.GetCertHash(HashAlgorithmName.SHA256)) == leafPin;
        }
        return new GitHubDraftPublisher([target], http, new GitCreateDraftBranch(catalog.GitExecutable),
            fixture?.Origin ?? new("https://api.github.com/"));
    }

    internal static (string ApiTransport, GitHubPublishTarget Target, bool RemoteBuildsOnly) Bind(string file, string pin, Guid workspace,
        string repositoryKey, string mirror, string output, string objects, StockDraftTarget catalog, Func<bool>? epochCurrent, bool allowFixture = false)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        void OutsideArtifacts(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || path != Path.GetFullPath(path) ||
                path.Any(char.IsControl) || new[] { mirror, output }.Any(directory => path.Equals(directory, comparison) ||
                    path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, comparison)))
                throw new InvalidDataException("Publication authority requires deployment-owned paths outside both artifact roots.");
        }
        OutsideArtifacts(file);
        if (pin.Length != 64 || !pin.All(char.IsAsciiHexDigit)) throw new InvalidDataException("Invalid publication selection digest.");
        byte[] ReadSelection()
        {
            using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(file) : PosixPrivateStorage.OpenDeploymentFile(file);
            if (input.Length is < 1 or > 32768) throw new InvalidDataException("Invalid publication selection size.");
            var payload = new byte[(int)input.Length];
            input.ReadExactly(payload);
            if (input.ReadByte() != -1 || !Convert.ToHexString(SHA256.HashData(payload)).Equals(pin, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Publication selection changed.");
            return payload;
        }
        bool Current()
        {
            if (epochCurrent?.Invoke() == false) return false;
            try { ReadSelection(); return true; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
        }
        var selection = JsonSerializer.Deserialize(ReadSelection(), PublicationSelectionJson.Default.Selection);
        if (selection is not { Version: 1, ApiTransport: "classical" or "hybrid-required" } || workspace == Guid.Empty ||
            selection.Workspace != workspace || selection.RepositoryKey != repositoryKey || selection.RepositoryId != catalog.RepositoryId ||
            selection.Repository != catalog.Repository || selection.TargetBranch != catalog.TargetBranch ||
            !GitCreateDraftBranch.ValidRepository(catalog.Repository) || !(epochCurrent?.Invoke() ?? true))
            throw new InvalidDataException("Publication selection and active catalog must match.");
        OutsideArtifacts(selection.ApiCredentialFile);
        var https = selection.GitTransport == "https-classical";
        var fixture = selection.Fixture;
        if (fixture is not null)
        {
            if (!allowFixture || OperatingSystem.IsWindows() || !selection.RemoteBuildsOnly ||
                selection.ApiTransport != "classical" || !https ||
                GitFetchAuthorizedCommit.LoopbackAddress(fixture.Origin) is null)
                throw new InvalidDataException("Remote draft fixtures require a private test catalog and loopback HTTPS.");
            OutsideArtifacts(fixture.CertificatePath);
        }
        if (https)
        {
            if (selection.Ssh != null || selection.GitHttpsPublicKeyPin == null || selection.GitHttpsCredentialFile == null)
                throw new InvalidDataException("Git HTTPS requires its own repository credential and public key pin.");
            OutsideArtifacts(selection.GitHttpsCredentialFile);
        }
        else
        {
            if (selection.GitTransport != "ssh-hybrid" || selection.Ssh == null || selection.GitHttpsPublicKeyPin != null ||
                selection.GitHttpsCredentialFile != null)
                throw new InvalidDataException("Unsupported or mixed Git publication transport.");
            OutsideArtifacts(selection.Ssh.IdentityPath);
            OutsideArtifacts(selection.Ssh.ClientPath);
            OutsideArtifacts(selection.Ssh.HostCheckPath);
        }
        var credentialPath = selection.GitHttpsCredentialFile ?? selection.Ssh!.IdentityPath;
        if (selection.ApiCredentialFile.Equals(credentialPath, comparison) || file.Equals(credentialPath, comparison) ||
            file.Equals(selection.ApiCredentialFile, comparison)) throw new InvalidDataException("Distinct publication credential custody is required.");
        var target = new LocalGitReviewTarget(workspace, repositoryKey, catalog.RepositoryId, catalog.Repository,
            catalog.TargetBranch, mirror, catalog.Reviewers.ToImmutableHashSet())
        {
            ScratchDirectory = output, ReviewedObjectDirectory = objects, Transport = https ? GitBranchTransport.Https : GitBranchTransport.Ssh,
            RequireHybridTransport = !https, HttpsPublicKeyPin = selection.GitHttpsPublicKeyPin, SshProfile = selection.Ssh,
            Fixture = fixture
        };
        if (!GitCreateDraftBranch.Supports(target)) throw new InvalidDataException("Selected Git transport is unavailable.");
        Task<string?> ReadToken(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Current()) return Task.FromResult<string?>(null);
            using var input = OpenSecret(path);
            if (input.Length is < 1 or > 4096) throw new IOException("Invalid repository credential.");
            var bytes = new byte[(int)input.Length];
            try
            {
                input.ReadExactly(bytes);
                var length = bytes.Length;
                if (bytes[^1] == (byte)'\n') length--;
                if (input.ReadByte() != -1 || length == 0 || bytes.AsSpan(0,length).ContainsAnyExceptInRange((byte)33, (byte)126))
                    throw new IOException("Invalid repository credential.");
                return Task.FromResult<string?>(Current() ? Encoding.ASCII.GetString(bytes,0,length) : null);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        return (selection.ApiTransport, new(target, token => ReadToken(selection.ApiCredentialFile, token))
        {
            HttpsBranchCredential = https ? token => ReadToken(credentialPath, token) : null,
            BranchContinuationApproved = selection.BranchContinuationApproved, Current = Current
        }, selection.RemoteBuildsOnly);
    }

    private static FileStream OpenSecret(string path)
    {
        if (OperatingSystem.IsWindows()) return WindowsManagementStorage.OpenPrivateFile(path);
        using var directory = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(path)!);
        var handle = PosixPrivateStorage.OpenReceipt(directory, Path.GetFileName(path))
            ?? throw new IOException("The selected repository credential is unavailable.");
        return new FileStream(handle, FileAccess.Read);
    }
}
