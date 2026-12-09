using System.Text.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Orchestrix.Worker.Management;

internal sealed record RuntimeTelemetryConfiguration(int Version, int SampleSeconds, int HistorySamples,
    int TraceCapacity, int RetentionDays, int BatchSize, Guid Deployment, OperationalDestination? Export)
{
    public int TraceSamplePercent { get; init; } = 100;
    public string NotificationDestination { get; init; } = "local-inbox";
    public int LocalHistoryBytes { get; init; } = 4 * 1024 * 1024;
    public int QuerySnapshotRows { get; init; } = 25_000;
    public int QuerySnapshotBytes { get; init; } = 16 * 1024 * 1024;
    public Guid? OperationsWorkspace { get; init; }

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 12,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal static RuntimeTelemetryConfiguration Load(string file) => Load(file, out _);

    internal static RuntimeTelemetryConfiguration Load(string file, out Func<bool> current)
    {
        if (!Path.IsPathFullyQualified(file)) throw new InvalidDataException("Observability requires an absolute profile path.");
        byte[] ReadProfile()
        {
            using var input = File.OpenRead(file);
            if (input.Length is < 1 or > 8192) throw new InvalidDataException("Observability profile size is invalid.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new InvalidDataException("Observability profile changed during read.");
            return bytes;
        }
        var original = ReadProfile();
        var digest = SHA256.HashData(original);
        var retired = 0;
        current = () =>
        {
            if (Volatile.Read(ref retired) != 0) return false;
            try
            {
                if (CryptographicOperations.FixedTimeEquals(digest,SHA256.HashData(ReadProfile()))) return Volatile.Read(ref retired)==0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            Interlocked.Exchange(ref retired,1);
            return false;
        };
        return Parse(original);
    }

    internal static RuntimeTelemetryConfiguration Parse(ReadOnlySpan<byte> bytes)
    {
        var cfg = JsonSerializer.Deserialize<RuntimeTelemetryConfiguration>(bytes, Json);
        if (cfg is not { Version: 1, SampleSeconds: >= 1 and <= 3600, HistorySamples: >= 2 and <= 1024,
            TraceCapacity: >= 16 and <= 4096, RetentionDays: >= 1 and <= 365, BatchSize: >= 1 and <= 512 } ||
            cfg.TraceSamplePercent is < 0 or > 100 || cfg.NotificationDestination is not ("local-inbox" or "local-log") ||
            cfg.LocalHistoryBytes is < 65_536 or > 16_777_216 || cfg.QuerySnapshotRows is < 256 or > 100_000 || cfg.QuerySnapshotBytes is < 1_048_576 or > 67_108_864 ||
            cfg.Deployment == Guid.Empty || cfg.OperationsWorkspace == Guid.Empty || cfg.Export is { Valid: false })
            throw new InvalidDataException("Invalid bounded observability profile.");
        return cfg;
    }
}

internal sealed record OperationalDestination(Guid Workspace, Guid Destination, Uri Endpoint)
{
    public string? LoopbackTrustRootPem { get; init; }

    [JsonIgnore]
    internal bool Valid => Workspace != Guid.Empty && Destination != Guid.Empty && Endpoint is
        { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 }
        && Endpoint.AbsolutePath == "/" && (LoopbackTrustRootPem is null ||
            Endpoint.Host == "127.0.0.1" && Path.IsPathFullyQualified(LoopbackTrustRootPem));
}
