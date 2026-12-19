using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Inference;

namespace Confluxor.Worker.Management;

/// <summary>Captures the operator-approved active epoch for one process lifetime.</summary>
internal sealed class CredentialEpochFence
{
    private readonly string path;
    private readonly byte[] exactDigest;
    private readonly Dictionary<string, byte[]> artifacts = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> retiredProviderVersions = [];
    private readonly PersonalCatalogueSelection? ingressTransition;
    private int fenced;
    private readonly ManagedListener? listener;

    private sealed record ManagedListener(int Port, string MinimumTls, string Versions);

    internal CredentialEpochFence(string path, string digest, PersonalCatalogueSelection? personalCatalogue = null)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            digest.Length != 64 || !digest.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("An exact operator-controlled credential epoch is required.");
        this.path = path;
        exactDigest = Convert.FromHexString(digest);
        var bytes = Read();
        if (!Matches(bytes)) throw new InvalidOperationException("The configured credential epoch differs from its approval.");
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
        var value = json.RootElement;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("version", out var version) ||
            version.GetInt32() != 1 || !value.TryGetProperty("generation", out var generation) || generation.GetInt64() <= 0 ||
            !value.TryGetProperty("phase", out var phase) || phase.GetString() != "active")
            throw new InvalidOperationException("The credential epoch is fenced or invalid.");
        // Early v1 markers fence a process without activating a named backend.
        if (!value.TryGetProperty("artifacts", out var selected) && !value.TryGetProperty("managementListener", out _) &&
            !value.TryGetProperty("managementOidc", out _) && !value.TryGetProperty("retiredProviderVersions", out _) &&
            !value.TryGetProperty("personalEnrollment", out _)) return;
        if (selected.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The credential epoch has invalid artifacts.");
        foreach (var artifact in selected.EnumerateObject())
        {
            if (artifact.Name is not ("postgres-login" or "postgres-trust" or "management-tls" or "ingress-trust" or "oidc" or "provider") ||
                artifact.Value.ValueKind != JsonValueKind.String ||
                artifact.Value.GetString() is not { Length: 64 } pin || !pin.All(char.IsAsciiHexDigit))
                throw new InvalidOperationException("The credential epoch has an invalid artifact.");
            artifacts.Add(artifact.Name, Convert.FromHexString(pin));
        }
        if (artifacts.Count == 0) throw new InvalidOperationException("The credential epoch has no selected artifacts.");
        if (value.TryGetProperty("personalEnrollment", out var enrollment))
        {
            if (!OperatingSystem.IsMacOS() || personalCatalogue is null ||
                personalCatalogue.Installation.Profile is not { } profile || artifacts.Count != 1 ||
                !Selects("provider") || generation.GetInt64() != 1 ||
                !value.TryGetProperty("approval", out var approval) || approval.ValueKind != JsonValueKind.Null ||
                !value.TryGetProperty("proof", out var proof) || proof.ValueKind != JsonValueKind.Null ||
                path != Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(personalCatalogue.Directory))!,
                    PersonalProviderEnrollment.RelativeRoot, PersonalProviderEnrollment.Marker))
                throw PersonalProviderEnrollment.Refused();
            var evidence = enrollment.Deserialize<PersonalProviderEnrollment.Evidence>(QualifiedGateway.Json);
            if (evidence is null || evidence.Kind != PersonalProviderEnrollment.Kind ||
                evidence.Installation != personalCatalogue.Installation.Deployment || evidence.Profile != profile ||
                !personalCatalogue.MatchesEnrolledReceiver(evidence.ReceiverSettingsSha256) ||
                !QualifiedGateway.ValidDigest(evidence.CatalogueObservationSha256) ||
                !QualifiedGateway.ValidDigest(evidence.ClosedSelectionSha256))
                throw PersonalProviderEnrollment.Refused();
            using var parent = PosixPrivateStorage.OpenDirectory(Root);
            PosixPrivateStorage.RequireExclusiveAcl(parent);
            if (!CryptographicOperations.FixedTimeEquals(bytes,
                    DedicatedProviderSender.Read(parent, "personal-enrollment.json", 65536)))
                throw PersonalProviderEnrollment.Refused();
            PersonalEnrollment = evidence;
            if (personalCatalogue.IngressPredecessorPin is not null)
                ingressTransition = personalCatalogue;
        }
        if (value.TryGetProperty("retiredProviderVersions", out var retired))
        {
            if (!Selects("provider") || retired.ValueKind != JsonValueKind.Array || retired.GetArrayLength() is < 1 or > 1024)
                throw new InvalidOperationException("Invalid retired provider credential floor.");
            foreach (var item in retired.EnumerateArray())
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParseExact(item.GetString(), "D", out var providerVersion) ||
                    providerVersion == Guid.Empty || !retiredProviderVersions.Add(providerVersion))
                    throw new InvalidOperationException("Invalid retired provider credential version.");
        }
        if (value.TryGetProperty("managementOidc", out var oidc))
        {
            if (!Selects("oidc") || OperatingSystem.IsWindows() || Path.GetFileName(path) != "credential-epoch.json")
                throw new InvalidOperationException("The approved managed identity requires its POSIX credential coordinator.");
            ManagedOidc = ManagedOidcConfiguration.Read(oidc);
            OidcRevocations = ManagedOidcConfiguration.Digest(value.GetProperty("oidcRevocations").GetString());
        }
        if (value.TryGetProperty("managementListener", out var configuration))
        {
            var port = configuration.GetProperty("port").GetInt32();
            var minimumTls = configuration.GetProperty("minimumTls").GetString();
            var versions = configuration.GetProperty("versions").GetString();
            if (configuration.EnumerateObject().Count() != 3 || port is < 1024 or > 65535 ||
                minimumTls is not ("1.2" or "1.3") || versions is null ||
                !Path.IsPathFullyQualified(versions) || versions != Path.TrimEndingDirectorySeparator(Path.GetFullPath(versions)) ||
                !Selects("management-tls") || Selects("ingress-trust"))
                throw new InvalidOperationException("Invalid managed TLS listener configuration.");
            listener = new(port, minimumTls, versions);
        }
    }

    internal ManagedOidcConfiguration? ManagedOidc { get; }
    internal string? OidcRevocations { get; }
    internal string Root => Path.GetDirectoryName(path)!;
    internal PersonalProviderEnrollment.Evidence? PersonalEnrollment { get; }

    internal IDisposable? HoldManagementListener(int port, string minimumTls, bool directEnabled, int ingressPort)
    {
        if (listener is null) return null;
        if (OperatingSystem.IsWindows() || !directEnabled || ingressPort != 0 || listener.Port != port ||
            listener.MinimumTls != minimumTls || listener.Versions != Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_TLS_VERSIONS"))
            throw new InvalidOperationException("The configured listeners differ from the managed TLS epoch.");

        // Admit listener startup while the epoch is active. Hold a separate exclusive lease
        // through host disposal so the operator can fence first, then wait for actual drain.
        using var admission = HoldActiveEpoch();
        var lease = PosixPrivateStorage.OpenLockFile(Path.GetDirectoryName(path)!, "management-listener.lock");
        try
        {
            PosixPrivateStorage.Lock(lease);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    // Direct managed listeners use the same interprocess gate as the rotation command.
    // Earlier marker-only profiles still recheck the approved marker at each boundary.
    internal IDisposable? HoldDiagnosticOperation() => listener is null ? null : HoldActiveEpoch();

    internal IDisposable HoldProviderInvocation()
    {
        if (!Selects("provider"))
            throw new InvalidOperationException("A provider invocation requires the supported credential epoch coordinator.");
        return HoldActiveEpoch();
    }

    internal IDisposable HoldActiveEpoch()
    {
        if (OperatingSystem.IsWindows() || Path.GetFileName(path) != "credential-epoch.json")
            throw new InvalidOperationException("This effect requires the supported credential epoch coordinator.");
        using var parent = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(path)!);
        var gate = PosixPrivateStorage.OpenReceipt(parent, "rotation.lock") ?? throw new IOException("Missing credential rotation lease.");
        try
        {
            if (!PosixPrivateStorage.TryLock(gate, shared:true) || !Current())
                throw new InvalidOperationException("Credential cutover or withdrawal is active.");
            return gate;
        }
        catch { gate.Dispose(); throw; }
    }

    internal string ApprovalReceipt => Convert.ToHexStringLower(exactDigest);

    internal bool Selects(string backend) => artifacts.ContainsKey(backend);

    internal static CredentialEpochFence LoadProviderOnly(string path, string pin, PersonalCatalogueSelection? personalCatalogue = null)
    {
        var epoch = new CredentialEpochFence(path, pin, personalCatalogue);
        if (epoch.artifacts.Count != 1 || !epoch.Selects("provider"))
            throw new InvalidDataException("A personal receiver credential epoch must select only the provider artifact.");
        return epoch;
    }

    internal bool ProviderVersionRetired(Guid version) => retiredProviderVersions.Contains(version);

    internal string ArtifactPin(string backend)
    {
        if (!Current() || !artifacts.TryGetValue(backend, out var pin))
            throw new InvalidOperationException("The selected credential epoch is unavailable.");
        return Convert.ToHexStringLower(pin);
    }

    internal void RequireArtifact(string backend, ReadOnlySpan<byte> bytes)
    {
        if (!Current() || !artifacts.TryGetValue(backend, out var pin) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), pin))
            throw new InvalidOperationException("The selected backend artifact differs from the active credential epoch.");
    }

    internal Stream OpenApprovedPublicArtifact(string backend, string path, int limit)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidOperationException("An exact regular backend artifact is required.");
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) :
            backend == "oidc" ? PosixPrivateStorage.OpenDeploymentFile(path) : File.OpenRead(path);
        if (input.Length < 1 || input.Length > limit)
            throw new InvalidOperationException("The backend artifact length is invalid.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidOperationException("The backend artifact changed while reading.");
        RequireArtifact(backend, bytes);
        return new MemoryStream(bytes, writable: false);
    }

    internal bool Current()
    {
        if (Volatile.Read(ref fenced) != 0) return false;
        try
        {
            if (Matches(Read()) && ingressTransition?.CurrentIngressPredecessor() != false)
                return Volatile.Read(ref fenced) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException) { }
        Interlocked.Exchange(ref fenced, 1);
        return false;
    }

    private bool Matches(byte[] bytes) => CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), exactDigest);

    private byte[] Read()
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("The credential epoch must use a regular file.");
        using var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) : File.OpenRead(path);
        if (file.Length is < 1 or > 65536) throw new IOException("Invalid credential epoch size.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new IOException("Credential epoch changed while reading.");
        return bytes;
    }
}

internal sealed class CredentialEpochMonitor(CredentialEpochFence fence, IHostApplicationLifetime lifetime, Action? withdrawPool) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (fence.Current() && await timer.WaitForNextTickAsync(stoppingToken)) { }
        if (stoppingToken.IsCancellationRequested) return;
        try { withdrawPool?.Invoke(); }
        finally { lifetime.StopApplication(); }
    }
}
