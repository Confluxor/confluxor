using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

internal sealed record GitCommitAcquisitionTarget(string Repository, long RepositoryId, string Branch, string Commit,
    string CustodyDirectory, string? HttpsPublicKeyPin = null, GitAcquisitionLoopback? Loopback = null);

internal sealed record GitAcquisitionLoopback(Uri Origin, string CertificatePath, string CertificateSha256);
internal sealed record GitAcquiredCommit(string Commit, string Tree, IsolatedGitRepository Repository);

/// <summary>Fetch one exact authorized branch tip in disposable bare custody, then consume it locally.</summary>
internal sealed class GitFetchAuthorizedCommit(string gitExecutable, bool useCallerDeadline = false)
{
    internal async Task<T?> WithFetchedCommitAsync<T>(GitCommitAcquisitionTarget target, GitOperation operation,
        Func<GitCommitAcquisitionTarget, CancellationToken, Task<bool>> authorize,
        Func<CancellationToken, Task<string?>> getCredential,
        Func<GitAcquiredCommit, CancellationToken, Task<T?>> consume, CancellationToken token) where T : class
    {
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) || !ValidTarget(target) ||
            !AbsolutePath(gitExecutable) || operation.Workspace == Guid.Empty || operation.Run == Guid.Empty)
            return null;
        return await FetchPosixAsync(target, operation, authorize, getCredential, consume, token);
    }

    internal static bool ValidTarget(GitCommitAcquisitionTarget target) =>
        target.RepositoryId > 0 && target.Repository is not null && GitCreateDraftBranch.ValidRepository(target.Repository) &&
        ValidBranch(target.Branch) && target.Commit is { Length: 40 or 64 } && target.Commit.All(char.IsAsciiHexDigitLower) &&
        AbsolutePath(target.CustodyDirectory) &&
        (target.Loopback is { } loopback
            ? LoopbackAddress(loopback.Origin) is not null && AbsolutePath(loopback.CertificatePath) &&
                IsDigest(loopback.CertificateSha256) && (target.HttpsPublicKeyPin is null || ValidPin(target.HttpsPublicKeyPin))
            : target.Commit.Length == 40 && ValidPin(target.HttpsPublicKeyPin));

    [UnsupportedOSPlatform("windows")]
    private async Task<T?> FetchPosixAsync<T>(GitCommitAcquisitionTarget target, GitOperation operation,
        Func<GitCommitAcquisitionTarget, CancellationToken, Task<bool>> authorize,
        Func<CancellationToken, Task<string?>> getCredential,
        Func<GitAcquiredCommit, CancellationToken, Task<T?>> consume, CancellationToken token) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!useCallerDeadline) timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        try
        {
            if (!await authorize(target, ct)) return null;
            using var custody = PosixPrivateStorage.OpenDirectory(target.CustodyDirectory);
            var executable = PosixPrivateStorage.VerifyTool(gitExecutable);
            var url = target.Loopback is { } loopback
                ? new Uri(loopback.Origin, target.Repository + ".git").AbsoluteUri
                : "https://github.com/" + target.Repository + ".git";

            var pin = target.HttpsPublicKeyPin;
            string? fixturePem = null;
            if (target.Loopback is { } fixture)
            {
                using var certificate = ReadFixtureCertificate(fixture);
                var fixturePin = "sha256//" + Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
                if (pin is not null && pin != fixturePin) return null;
                pin = fixturePin;
                if (!await authorize(target, ct) || !await ConfirmLoopbackCertificateAsync(fixture, ct)) return null;
                fixturePem = certificate.ExportCertificatePem();
            }
            if (!ValidPin(pin)) return null;

            using var emptySource = GitScratchScope.Create(target.CustodyDirectory, operation, executable, url);
            Directory.CreateDirectory(Path.Combine(emptySource.Metadata, "objects"), UnixFileMode.UserRead |
                UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var repository = await IsolatedGitRepository.OpenAsync(executable, emptySource.Metadata,
                target.Commit.Length, ct, operation, target.CustodyDirectory);

            const string acquiredRef = "refs/confluxor/acquired";
            var branch = "refs/heads/" + target.Branch;
            var start = repository.Start("-c", "http.followRedirects=false", "-c", "http.proxy=",
                "-c", "http.sslVerify=true", "-c", "http.sslVersion=tlsv1.2", "-c", "credential.helper=",
                "-c", "credential.interactive=false", "-c", "core.hooksPath=/dev/null", "-c", "fetch.fsckObjects=true",
                "-c", "fetch.unpackLimit=1", "-c", "fetch.writeCommitGraph=false", "-c", "core.fsync=all",
                "fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--no-write-fetch-head", "--no-auto-maintenance",
                "--depth=1", "--", url, branch + ":" + acquiredRef);
            if (fixturePem is not null)
            {
                var fixtureCa = Path.Combine(emptySource.Metadata, "fixture-certificate.pem");
                await File.WriteAllTextAsync(fixtureCa, fixturePem, ct);
                start.Environment["GIT_SSL_CAINFO"] = fixtureCa;
            }
            start.Environment.Remove("GIT_ALTERNATE_OBJECT_DIRECTORIES");
            start.Environment["GIT_ALLOW_PROTOCOL"] = "https";
            // The isolated Git supervisor bounds the downloaded pack on disk.
            start.Environment["CONFLUXOR_GIT_ACQUISITION_PACK_LIMIT"] = "134217728";
            start.Environment["GIT_CONFIG_COUNT"] = "1";
            start.Environment["GIT_CONFIG_KEY_0"] = $"http.{url}.pinnedPubkey";
            start.Environment["GIT_CONFIG_VALUE_0"] = pin!;
            if (!await authorize(target, ct)) return null;
            var credential = await getCredential(ct);
            if (credential is not null)
            {
                if (credential.Length is < 1 or > 4096 || credential.Any(c => c < '!' || c > '~')) return null;
                start.Environment["GIT_CONFIG_COUNT"] = "2";
                start.Environment["GIT_CONFIG_KEY_1"] = $"http.{url}.extraHeader";
                var secret = Encoding.ASCII.GetBytes("x-access-token:" + credential);
                try { start.Environment["GIT_CONFIG_VALUE_1"] = "Authorization: Basic " + Convert.ToBase64String(secret); }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
            else if (target.Loopback is null) return null;

            try
            {
                if (await repository.RunStartAsync(start, default, ct, current => authorize(target, current)) is null) return null;
            }
            finally
            {
                start.Environment.Remove("GIT_CONFIG_VALUE_1");
            }

            // Probe only the engine-owned store, without any remote configuration or credential.
            if (await repository.RunAsync(ct, "rev-parse", "--verify", "--end-of-options", acquiredRef) != target.Commit + "\n" ||
                await repository.RunAsync(ct, "cat-file", "-t", target.Commit) != "commit\n" ||
                await repository.RunAsync(ct, "rev-parse", "--verify", "--end-of-options", target.Commit + "^{tree}") is not { } output)
                return null;
            var tree = output.EndsWith('\n') ? output[..^1] : "";
            if (tree.Length != target.Commit.Length || !tree.All(char.IsAsciiHexDigitLower) ||
                await repository.RunAsync(ct, "cat-file", "-t", tree) != "tree\n" || !await authorize(target, ct))
                return null;
            return await consume(new(target.Commit, tree, repository), ct);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or System.ComponentModel.Win32Exception or CryptographicException or SocketException or AuthenticationException)
        {
            return null;
        }
    }

    [UnsupportedOSPlatform("windows")]
    internal static X509Certificate2 ReadFixtureCertificate(GitAcquisitionLoopback fixture)
    {
        using var file = PosixPrivateStorage.OpenDeploymentFile(fixture.CertificatePath);
        var size = file.Length;
        if (size is < 1 or > 8192) throw new InvalidDataException("Invalid fixture certificate size.");
        var bytes = new byte[(int)size];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("Fixture certificate changed while reading.");
        var pem = Encoding.ASCII.GetString(bytes).Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("CERTIFICATE"))
            throw new InvalidDataException("Fixture certificate must hold one PEM leaf.");
        var certificate = X509Certificate2.CreateFromPem(pem);
        var valid = Convert.ToHexStringLower(certificate.GetCertHash(HashAlgorithmName.SHA256)) == fixture.CertificateSha256 &&
            certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) &&
            !certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority);
        if (valid) return certificate;
        certificate.Dispose();
        throw new InvalidDataException("Fixture certificate differs from its approved leaf pin.");
    }

    private static async Task<bool> ConfirmLoopbackCertificateAsync(GitAcquisitionLoopback fixture, CancellationToken token)
    {
        var address = LoopbackAddress(fixture.Origin) ?? throw new InvalidDataException("Unsupported fixture origin.");
        using var socket = new TcpClient(address.AddressFamily);
        await socket.ConnectAsync(address, fixture.Origin.Port, token);
        using var tls = new SslStream(socket.GetStream(), leaveInnerStreamOpen: false, (_, presented, _, errors) =>
            presented is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
            Convert.ToHexStringLower(presented.GetCertHash(HashAlgorithmName.SHA256)) == fixture.CertificateSha256);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = address.ToString(),
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            CertificateChainPolicy = new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck }
        }, token);
        return true;
    }

    internal static IPAddress? LoopbackAddress(Uri? origin) =>
        origin is { IsAbsoluteUri: true } && origin.Scheme == Uri.UriSchemeHttps && origin.Port is >= 1024 and <= 65535 &&
        origin.UserInfo.Length == 0 && origin.Query.Length == 0 && origin.Fragment.Length == 0 && origin.AbsolutePath == "/" &&
        IPAddress.TryParse(origin.IdnHost, out var address) &&
        (address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback)) ? address : null;

    private static bool ValidBranch(string? branch) =>
        branch is { Length: > 0 and <= 200 } && !branch.StartsWith("refs/", StringComparison.Ordinal) &&
        !branch.Contains("..", StringComparison.Ordinal) && branch.Split('/').All(part =>
            part.Length is > 0 and <= 100 && char.IsAsciiLetterOrDigit(part[0]) &&
            !part.EndsWith('.') && !part.EndsWith(".lock", StringComparison.Ordinal) &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'));

    private static bool ValidPin(string? value)
    {
        if (value is not { Length: 52 } || !value.StartsWith("sha256//", StringComparison.Ordinal)) return false;
        Span<byte> bytes = stackalloc byte[32];
        return Convert.TryFromBase64Chars(value.AsSpan(8), bytes, out var size) && size == bytes.Length &&
            value.AsSpan(8).SequenceEqual(Convert.ToBase64String(bytes));
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    private static bool AbsolutePath(string? path) =>
        path is not null && Path.IsPathFullyQualified(path) && !path.Any(char.IsControl);
}
