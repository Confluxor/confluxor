using System.Security.Cryptography;
using System.Text.Json;

namespace Orchestrix.Worker.Management;

/// <summary>Captures the operator-approved active epoch for one process lifetime.</summary>
internal sealed class CredentialEpochFence
{
    private readonly string path;
    private readonly byte[] exactDigest;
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

internal sealed class CredentialEpochMonitor(CredentialEpochFence fence, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (fence.Current() && await timer.WaitForNextTickAsync(stoppingToken)) { }
        if (!stoppingToken.IsCancellationRequested) lifetime.StopApplication();
    }
}
