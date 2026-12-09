using System.Security.Cryptography;
using System.Text.Json;

namespace Orchestrix.Worker.Management;

/// <summary>Captures the operator-approved active epoch for one process lifetime.</summary>
internal sealed class CredentialEpochFence
{
    private readonly string path;
    private readonly byte[] exactDigest;
    private readonly Dictionary<string, byte[]> artifacts = new(StringComparer.Ordinal);
    private int fenced;

    internal CredentialEpochFence(string path, string digest)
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
        if (!value.TryGetProperty("artifacts", out var selected)) return;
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
    }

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
            if (Matches(Read())) return Volatile.Read(ref fenced) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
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
