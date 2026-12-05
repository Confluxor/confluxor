using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orchestrix.Worker.Management;

// Retained observations and spans are immutable after capture. Each gets one JSON encoding.
// Weak keys release those bytes with the observation, including after count/age/byte eviction.
internal sealed class RuntimeHistoryCache(Guid deployment)
{
    private readonly ConditionalWeakTable<RuntimeObservation, byte[]> samples = new();
    private readonly ConditionalWeakTable<RuntimeSpan, byte[]> spans = new();
    // Version 1's fixed envelope has a GUID as its only variable. The serializer owns all payload encoding.
    private readonly byte[] prefix = Encoding.UTF8.GetBytes($"{{\"version\":1,\"deployment\":\"{deployment:D}\",\"samples\":[");

    internal Snapshot Encode(RuntimeHistory history) => new(prefix,
        Array.ConvertAll(history.Samples, row => samples.GetValue(row, static item =>
            JsonSerializer.SerializeToUtf8Bytes(item, RuntimeHistoryPayload.Default.RuntimeObservation))),
        Array.ConvertAll(history.Spans, row => spans.GetValue(row, static item =>
            JsonSerializer.SerializeToUtf8Bytes(item, RuntimeHistoryPayload.Default.RuntimeSpan))));

    internal sealed class Snapshot(byte[] prefix, byte[][] samples, byte[][] spans)
    {
        private static ReadOnlySpan<byte> Between => "],\"spans\":["u8;
        private static ReadOnlySpan<byte> End => "]}"u8;

        internal long Length => prefix.Length + Between.Length + End.Length + Size(samples) + Size(spans);

        private static long Size(byte[][] items)
        {
            long size = Math.Max(0, items.Length - 1); // commas
            foreach (var item in items) size += item.Length;
            return size;
        }

        internal void WriteTo(Stream output)
        {
            output.Write(prefix);
            WriteItems(output, samples);
            output.Write(Between);
            WriteItems(output, spans);
            output.Write(End);
        }

        private static void WriteItems(Stream output, byte[][] items)
        {
            for (int i = 0; i < items.Length; i++)
            {
                if (i > 0) output.WriteByte((byte)',');
                output.Write(items[i]);
            }
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Serialization, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(RuntimeObservation))]
[JsonSerializable(typeof(RuntimeSpan))]
internal partial class RuntimeHistoryPayload : JsonSerializerContext;
