using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;

internal static class AccountSessionChecks
{
    internal static void VerifyNativeListener(string parent, Action<string, Func<bool>> check)
    {
        if (!OperatingSystem.IsMacOS() || !Path.IsPathFullyQualified(parent) || !Directory.Exists(parent))
            throw new ArgumentException("Use an existing private scratch parent on macOS.");
        var scratch = Path.Combine(parent, "native-listener-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Confluxor local fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(15), RandomNumberGenerator.GetBytes(16));
        var certPath = Path.Combine(scratch, "listener.pem");
        var keyPath = Path.Combine(scratch, "listener.key");
        const string certSetting = "CONFLUXOR_MANAGEMENT_CERT_PEM";
        const string keySetting = "CONFLUXOR_MANAGEMENT_KEY_PEM";
        foreach (var setting in new[] { certSetting, keySetting, "CONFLUXOR_MANAGEMENT_TLS_VERSIONS", "CONFLUXOR_MANAGEMENT_WINDOWS_CERT_SHA256" })
            if (Environment.GetEnvironmentVariable(setting) is not null)
                throw new InvalidOperationException("Run the listener fixture without inherited management TLS settings.");
        try
        {
            File.WriteAllText(certPath, certificate.ExportCertificatePem());
            File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
            File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Environment.SetEnvironmentVariable(certSetting, certPath);
            Environment.SetEnvironmentVariable(keySetting, keyPath);
            using var listener = ManagementHost.LoadEpochListener(null);
            check("the production native listener imports its verified private key", () => listener.HasPrivateKey &&
                listener.RawData.AsSpan().SequenceEqual(certificate.RawData));
        }
        finally
        {
            Environment.SetEnvironmentVariable(certSetting, null);
            Environment.SetEnvironmentVariable(keySetting, null);
            File.Delete(keyPath);
        }
    }

    internal static async Task Run(string parent, Action<string, Func<bool>> check)
    {
        if (!OperatingSystem.IsMacOS() || !Path.IsPathFullyQualified(parent) || !Directory.Exists(parent))
            throw new ArgumentException("Use an existing private scratch parent on macOS.");
        var scratch = Path.Combine(parent, "account-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var principal = Guid.NewGuid();
        var proof = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var declaration = Path.Combine(scratch, LocalPersonalIdentity.AccountCredentialFile);
        File.WriteAllText(declaration, proof);
        File.SetUnixFileMode(declaration, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var durable = new Journal();

        var identity = LocalPersonalIdentity.Load(scratch, principal, accountBacked: true);
        check("the real private credential reader binds the current account and installation",
            () => identity.AccountBacked && identity.Principal == principal);
        const int port = 40443;
        const string origin = "https://127.0.0.1:40443";
        var request = new DefaultHttpContext();
        request.Request.Scheme = "https";
        request.Request.Host = new("127.0.0.1", port);
        request.Connection.RemoteIpAddress = IPAddress.Loopback;
        request.Connection.LocalPort = port;
        check("unverified transport cannot use the account endpoint",
            () => !LocalPersonalIdentityApi.IsPrivateRequest(request, port, origin));
        request.Features.Set<ITlsHandshakeFeature>(new FixtureHandshake());
        check("raw loopback does not establish account proof",
            () => LocalPersonalIdentityApi.IsPrivateRequest(request, port, origin) &&
                !LocalPersonalIdentityApi.ReadAccountProof(request.Request, out _));
        request.Request.Headers["X-Confluxor-Account-Proof"] = proof;
        request.Request.Headers.Origin = "https://foreign.invalid";
        check("a foreign browser origin cannot exchange even a valid proof",
            () => !LocalPersonalIdentityApi.IsPrivateRequest(request, port, origin));
        request.Request.Headers.Origin = origin;
        check("a browser origin cannot directly exchange an account proof",
            () => !LocalPersonalIdentityApi.ReadAccountProof(request.Request, out _));
        request.Request.Headers.Remove("Origin");
        request.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
        check("the personal endpoint refuses a remote peer",
            () => !LocalPersonalIdentityApi.IsPrivateRequest(request, port, origin));
        request.Connection.RemoteIpAddress = IPAddress.Loopback;
        check("the protected native request carries exactly one proof",
            () => LocalPersonalIdentityApi.IsPrivateRequest(request, port, origin) &&
                LocalPersonalIdentityApi.ReadAccountProof(request.Request, out var credential) && credential == proof);

        var denied = await identity.AuthorizeAccountAsync("session", null, durable, durable, CancellationToken.None);
        check("no credential cannot advance the owner fence", () => denied is null && durable.Fence is null);
        denied = await identity.AuthorizeAccountAsync("session", new string('0', 64), durable, durable, CancellationToken.None);
        check("an incorrect account proof denies and records no owner fence", () =>
            denied is null && durable.Last == SecurityDecision.AuthenticationDenied && durable.Fence is null);
        denied = await identity.AuthorizeAccountAsync("exception", proof, durable, durable, CancellationToken.None);
        check("a personal bootstrap proof cannot mint exception authority", () => denied is null);

        var session = await identity.AuthorizeAccountAsync("session", proof, durable, durable, CancellationToken.None, engineeringEnabled: true);
        var bearer = session?.AccessToken ?? throw new InvalidOperationException("No account session was issued.");
        var criteria = identity.Identity.Authorize("Bearer " + bearer, "workflow:run", ApiIdentityKind.User, CryptoEvidence.VerifiedClassical);
        check("protected account proof obtains a scoped engineering session after durable audit", () =>
            criteria?.PrincipalId == principal && durable.Fence?.Owner == principal && durable.Last == SecurityDecision.AuthorityAllowed);
        check("ordinary sessions do not gain publication or owner-bootstrap scopes", () =>
            identity.Identity.Authorize("Bearer " + bearer, "workflow:approve-publication", ApiIdentityKind.User, CryptoEvidence.VerifiedClassical) is null &&
            identity.Identity.Authorize("Bearer " + bearer, "installation:bootstrap", ApiIdentityKind.User, CryptoEvidence.VerifiedClassical) is null);

        var restarted = LocalPersonalIdentity.Load(scratch, principal, accountBacked: true);
        check("a previous bearer does not survive a Worker restart", () => restarted.VerifyAccessToken(bearer) is null);
        var afterRestart = await restarted.AuthorizeAccountAsync("session", proof, durable, durable, CancellationToken.None);
        check("the same durable installation principal can establish a new session after restart", () =>
            afterRestart is not null && restarted.FindVerified(restarted.Issuer, principal.ToString("D"))?.PrincipalId == principal);
        check("withdrawal ends the exact ordinary session", () => identity.EndSession(bearer) &&
            identity.VerifyAccessToken(bearer) is null);
        var detached = await identity.AuthorizeAccountAsync("session", proof, durable, durable, CancellationToken.None);
        var detachedBearer = detached?.AccessToken ?? throw new InvalidOperationException("No account session was issued.");
        File.Move(declaration, Path.Combine(scratch, "proof-withdrawn"));
        check("withdrawn proof invalidates outstanding sessions", () => identity.VerifyAccessToken(detachedBearer) is null);
    }

    // The platform interface requires these obsolete members. The endpoint only reads Protocol.
#pragma warning disable SYSLIB0058
    private sealed class FixtureHandshake : ITlsHandshakeFeature
    {
        public SslProtocols Protocol => SslProtocols.Tls12;
        public CipherAlgorithmType CipherAlgorithm => CipherAlgorithmType.None;
        public int CipherStrength => 0;
        public HashAlgorithmType HashAlgorithm => HashAlgorithmType.None;
        public int HashStrength => 0;
        public ExchangeAlgorithmType KeyExchangeAlgorithm => ExchangeAlgorithmType.None;
        public int KeyExchangeStrength => 0;
    }

#pragma warning restore SYSLIB0058

    private sealed class Journal : IOwnerBootstrapFenceStore, IGovernanceDecisionJournal
    {
        internal OwnerBootstrapFence? Fence;
        internal SecurityDecision Last;
        public Task<Guid?> CurrentOwnerFenceAsync(Guid owner, CancellationToken token) => Task.FromResult(Fence?.Receipt);
        public Task<bool> AdvanceOwnerFenceAsync(OwnerBootstrapFence fence, CancellationToken token)
        {
            if (Fence?.Receipt != fence.Previous && Fence?.Receipt != fence.Receipt) return Task.FromResult(false);
            Fence = fence;
            return Task.FromResult(true);
        }

        public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
        {
            Last = classification;
            return Task.CompletedTask;
        }
    }
}
