using System.Globalization;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Orchestrix.Worker.Management;

/// <summary>Accepts per-request transport evidence only from the pinned Envoy mTLS identity.</summary>
internal sealed class HybridIngress : IDisposable
{
    private const string Prefix = "X-Orchestrix-Ingress-";
    private const int WindowSeconds = 20;
    private const int MaximumNonces = 4096;
    private readonly object sync = new();
    private readonly FileStream journal;
    private readonly Dictionary<Guid, long> nonces = [];
    private readonly X509Certificate2 trustRoot;
    private readonly byte[] clientPin;
    private readonly CredentialEpochFence? trustEpoch;
    private bool unavailable;

    internal int Port { get; }

    internal HybridIngress(int port, string state, string rootPath, string pin) : this(port, state, rootPath, pin, null) { }

    internal HybridIngress(int port, string state, string rootPath, string pin, CredentialEpochFence? epoch)
    {
        if (!Path.IsPathFullyQualified(rootPath) || pin.Length != 64 || !pin.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("The ingress requires a trusted root and exact client certificate pin.");
        Port = port;
        trustEpoch = epoch;
        clientPin = Convert.FromHexString(pin);
        trustRoot = X509Certificate2.CreateFromPem(File.ReadAllText(rootPath));
        try
        {
            if (epoch != null)
            {
                // Bind the actual root object used by the chain engine and the exact forwarding peer.
                var descriptor = System.Text.Encoding.ASCII.GetBytes("orchestrix-ingress-trust-v1\n" +
                    Convert.ToHexStringLower(SHA256.HashData(trustRoot.RawData)) + "\n" +
                    Convert.ToHexStringLower(clientPin) + "\n");
                epoch.RequireArtifact("ingress-trust", descriptor);
            }
            journal = OpenJournal(Path.Combine(state, "ingress-nonces-v1"));
            try
            {
                if (journal.Length > 2 * 1024 * 1024)
                    throw new IOException("The ingress nonce journal exceeds its bound.");
                using var reader = new StreamReader(journal, leaveOpen: true);
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length != 48 || line[36] != ' ' || !Guid.TryParseExact(line[..36], "D", out var nonce) ||
                        !long.TryParse(line.AsSpan(37), NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
                        throw new IOException("The ingress nonce journal is malformed.");
                    if (expires >= now && (!nonces.TryAdd(nonce, expires) || nonces.Count > MaximumNonces))
                        throw new IOException("The ingress nonce journal contains invalid active entries.");
                }
                // An append is always acknowledged before any request reaches an application handler.
            }
            catch
            {
                journal.Dispose();
                throw;
            }
        }
        catch
        {
            trustRoot.Dispose();
            throw;
        }
    }

    internal void Configure(HttpsConnectionAdapterOptions tls, X509Certificate2 server, CredentialEpochFence? epoch)
    {
        tls.ServerCertificate = server;
        tls.SslProtocols = SslProtocols.Tls13;
        tls.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
        tls.OnAuthenticate = (_, settings) =>
        {
            if (epoch?.Current() == false) throw new AuthenticationException("The TLS credential epoch was fenced.");
            settings.AllowTlsResume = false;
        };
        tls.ClientCertificateValidation = (client, _, _) => AuthenticateClient(client);
    }

    private bool AuthenticateClient(X509Certificate2 client)
    {
        if (trustEpoch?.Current() == false || !CryptographicOperations.FixedTimeEquals(client.GetCertHash(HashAlgorithmName.SHA256), clientPin))
            return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(trustRoot);
        chain.ChainPolicy.DisableCertificateDownloads = true;
        // The dedicated hop certificate is withdrawn by replacing its exact deployment pin.
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        return chain.Build(client);
    }

    internal static bool HasHeaders(HttpContext context) =>
        context.Request.Headers.Keys.Any(name => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase));

    internal bool Admit(HttpContext context)
    {
        if (context.Connection.LocalPort != Port || !context.Request.IsHttps ||
            context.Connection.ClientCertificate is not { } client || !AuthenticateClient(client))
            return false;
        var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (target is null || !ValidEvidence(Header("Version"), Header("Group"), Header("Time"),
            Header("Nonce"), Header("Method"), Header("Target"), context.Request.Method, target,
            DateTimeOffset.UtcNow, out var nonce, out var expiry))
            return false;

        lock (sync)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (unavailable || expiry < now || nonces.ContainsKey(nonce))
                return false;
            foreach (var expired in nonces.Where(entry => entry.Value < now).Select(entry => entry.Key).ToArray())
                nonces.Remove(expired);
            if (nonces.Count == MaximumNonces) return false;
            try
            {
                // A fail-closed rolling log. Compact only with no nonce still eligible for replay.
                if (journal.Length > 2 * 1024 * 1024 - 49)
                {
                    if (nonces.Count != 0) return false;
                    journal.SetLength(0);
                }
                Span<byte> entry = stackalloc byte[49];
                if (!System.Text.Encoding.ASCII.TryGetBytes(FormattableString.Invariant($"{nonce:D} {expiry:D11}\n"), entry, out var written)
                    || written != entry.Length)
                    return false;
                journal.Position = journal.Length;
                journal.Write(entry);
                journal.Flush(flushToDisk: true);
                nonces.Add(nonce, expiry);
            }
            catch (IOException)
            {
                unavailable = true;
                return false;
            }
        }
        context.Features.Set<HybridIngress>(this);
        return true;

        string? Header(string name) => context.Request.Headers.TryGetValue(Prefix + name, out var values)
            && values.Count == 1 ? values[0] : null;
    }

    internal static bool ValidEvidence(string? version, string? group, string? time, string? id,
        string? method, string? target, string actualMethod, string actualTarget, DateTimeOffset now,
        out Guid nonce, out long expiry)
    {
        nonce = Guid.Empty;
        expiry = 0;
        if (version != "1" || group != "X25519MLKEM768" || method != actualMethod || target != actualTarget ||
            !Guid.TryParseExact(id, "D", out nonce) || nonce == Guid.Empty ||
            !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out long timestamp) ||
            timestamp > now.ToUnixTimeSeconds() + 2 || timestamp < now.ToUnixTimeSeconds() - WindowSeconds)
            return false;
        expiry = timestamp + WindowSeconds;
        return true;
    }

    private static FileStream OpenJournal(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("The ingress nonce journal is not a private file.");
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(path, options);
        try
        {
            if (OperatingSystem.IsWindows())
                WindowsManagementStorage.VerifyFile(stream);
            else if (File.GetUnixFileMode(stream.SafeFileHandle) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
                throw new IOException("The ingress nonce journal requires mode 0600.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        journal.Dispose();
        trustRoot.Dispose();
    }
}
