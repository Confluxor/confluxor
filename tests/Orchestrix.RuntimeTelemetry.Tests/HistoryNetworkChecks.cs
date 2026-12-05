using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

internal static class HistoryNetworkChecks
{
    internal static void Network(Action<bool, string> check)
    {
        // Darwin SDK if_msghdr2 followed by sockaddr_dl. Deliberately exceed 32-bit counters.
        var a = Interface("z0", (1L << 36) + 7, 61);
        var b = Interface("a1", 22, 70);
        byte[] message = [..a, ..Interface("lo0", 99, 99, type: 24), ..b,
            ..Interface("down", 99, 99, flags: 0), ..Interface("nolink", 99, 99)];
        var totals = MacNetworkCounters.Parse(message, name => !name.SequenceEqual("nolink"u8));
        check(totals == new HostNetworkCounters((1L << 36) + 29, 131, "a1|z0"),
            "one route snapshot aggregates 64-bit counters for exactly the up non-loopback links");
        var unsupported = (byte[])a.Clone();
        unsupported[2]++;
        check(MacNetworkCounters.Parse(a[..^1], _ => true) == null &&
            MacNetworkCounters.Parse(unsupported, _ => true) == null &&
            MacNetworkCounters.Parse(a, _ => null) == null,
            "truncated messages, unknown route version and unverified link state require fallback");
        var last = new HostNetworkCounters(120, 240, "a");
        check(last.RateSince(new(100, 220, "a"), 2.5) == (8d, 8d) &&
            last.RateSince(null, 1) == (null, null) && last.RateSince(new(0, 0, "b"), 1) == (null, null) &&
            last.RateSince(new(140, 230, "a"), 1) == (null, null) &&
            last.RateSince(new(110, 250, "a"), 1) == (null, null),
            "network rates use elapsed time and reset on missing observations, link changes or either counter decrease");
    }

    private static byte[] Interface(string name, long received, long sent, int flags = 1, byte type = 6)
    {
        var key = Encoding.ASCII.GetBytes(name);
        var message = new byte[160 + 8 + key.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(message, (ushort)message.Length);
        message[2] = 5;
        message[3] = 0x12;
        message[4] = 0x10;
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(8), flags);
        message[32] = type;
        BinaryPrimitives.WriteInt64LittleEndian(message.AsSpan(96), received);
        BinaryPrimitives.WriteInt64LittleEndian(message.AsSpan(104), sent);
        message[160] = (byte)(8 + key.Length);
        message[161] = 18;
        message[165] = (byte)key.Length;
        key.CopyTo(message.AsSpan(168));
        return message;
    }

    internal static void History(RuntimeHistory captured, Action<bool, string> check)
    {
        // Exercise installed-db branches even on machines running only the deterministic suite.
        var sample = captured.Samples[^1] with
        {
            Scheduler = new SchedulerHealth(1, 2, 3, 4, 5, 6, 7, 8.5, 9, 10, 11, true)
                { ProviderLeases = new Dictionary<string, long> { ["adapter"] = 2 } },
            DatabasePool = new(2, 3, 5),
            Providers = [new ProviderObservation("adapter", "qualified", DateTimeOffset.UnixEpoch, null)
                { ObservedOutcomes = new Dictionary<string, int> { ["Succeeded"] = 2 } }]
        };
        var history = captured with { Samples = [..captured.Samples, sample] };
        var cache = new RuntimeHistoryCache(history.Deployment);
        foreach (var view in new[] { history, history with { Samples = [sample], Spans = [] } })
        {
            using var output = new MemoryStream();
            var encoded = cache.Encode(view);
            encoded.WriteTo(output);
            var original = JsonSerializer.SerializeToUtf8Bytes(view, RuntimeTelemetryConfiguration.Json);
            var actual = output.ToArray();
            check(encoded.Length == actual.Length && JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(actual)),
                "cached history preserves version-one fields and exact byte accounting across retained snapshots");
        }
    }
}
