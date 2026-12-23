using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Confluxor.Core;

/// <summary>
/// Minimal JSON text for model-bound requests and their transport envelope. The default encoder escapes
/// HTML-sensitive and all non-ASCII characters as \uXXXX, so nested JSON can grow sevenfold per byte. RFC 8259
/// requires escaping only quotation marks, reverse solidi and control characters. This writer keeps HTML-sensitive
/// characters and non-ASCII Basic Multilingual Plane text literal and still escapes controls, U+2028, U+2029,
/// supplementary-plane, private-use and unassigned code points. The parsed value is identical. Never embed this
/// text in HTML or script.
/// </summary>
public static class CompactJson
{
    public static JsonWriterOptions WriterOptions { get; } = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize(JsonNode node) => Encoding.UTF8.GetString(SerializeToUtf8Bytes(node));

    public static byte[] SerializeToUtf8Bytes(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions)) node.WriteTo(writer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The single-message subscription Responses request, in its historical member order.</summary>
    public static byte[] SubscriptionRequest(string model, string content)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(content);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model);
            writer.WriteStartArray("input");
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", content);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteBoolean("store", false);
            writer.WriteBoolean("stream", true);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}
