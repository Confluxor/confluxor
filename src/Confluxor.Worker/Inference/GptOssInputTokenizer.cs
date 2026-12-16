using System.Security.Cryptography;
using System.Text;
using Microsoft.ML.Tokenizers;

namespace Confluxor.Worker.Inference;

internal static class GptOssInputTokenizer
{
    internal const string Model = "openai.gpt-oss-20b-1:0";
    internal const string Revision = "6cee5e81ee83917806bbde320786a8fb61efebee";
    internal const string Mechanism = "gpt-oss-20b-harmony-single-turn-v1";
    internal const string VocabularySha256 = "446A9538CB6C348E3516120D7C08B09F57C36495E2ACFFFE59A5BF8B0CFB1A2D";
    internal const string TemplateSha256 = "141FD5216E0FC40D99362C7F929037453C4018D8EECE1321E3D5AB0E8B2789E1";
    private const string SystemText = "You are ChatGPT, a large language model trained by OpenAI.\n" +
        "Knowledge cutoff: 2024-06\n\nReasoning: medium\n\n" +
        "# Valid channels: analysis, commentary, final. Channel must be included for every message.";
    private const string Template = "<|start|>system<|message|>" + SystemText +
        "<|end|><|start|>user<|message|>{prompt}<|end|><|start|>assistant";
    private const int VocabularyLength = 3613922;

    private static readonly object Gate = new();
    private static TiktokenTokenizer? tokenizer;

    internal static bool Matches(LocalTokenQualification evidence) => evidence.Model == Model && evidence.ModelRevision == Revision &&
        evidence.FramingTokens == 0 && evidence.VocabularySha256 == VocabularySha256 && evidence.TemplateSha256 == TemplateSha256 &&
        evidence.VocabularyPath is { Length: > 0 } path && Path.IsPathFullyQualified(path) &&
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Template))) == TemplateSha256;

    internal static bool Ready(string path) => Load(path) is not null;

    internal static int? Count(string path, string text, int utf8Bytes)
    {
        if (text.Contains("<|", StringComparison.Ordinal) || Load(path) is not { } native)
            return null;
        // Harmony encodes ordinary text within each control-token boundary, including the roles.
        // The two complete messages have three control tokens each. The assistant prefix has one.
        int frame = 7 + native.CountTokens("system") + native.CountTokens(SystemText) +
            native.CountTokens("user") + native.CountTokens("assistant");
        // Restrict exact matching to the ASCII regex domain shared by the pinned implementations.
        // Other valid Unicode still has a byte-partition upper bound under this wire contract.
        return frame + (text.All(char.IsAscii) ? native.CountTokens(text) : utf8Bytes);
    }

    private static TiktokenTokenizer? Load(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.FullName != path || file.LinkTarget is not null || file.Length != VocabularyLength)
                return null;
            for (var directory = file.Directory; directory is not null; directory = directory.Parent)
                if (directory.LinkTarget is not null) return null;
            using var stream = file.OpenRead();
            if (stream.Length != VocabularyLength)
                return null;
            // Hash the same snapshot used to initialize the native tokenizer. Reuse only parsed
            // state for this single compiled-in vocabulary, regardless of the configured path.
            var bytes = new byte[VocabularyLength];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || Convert.ToHexString(SHA256.HashData(bytes)) != VocabularySha256)
                return null;
            using var snapshot = new MemoryStream(bytes, writable: false);
            lock (Gate)
                return tokenizer ??= TiktokenTokenizer.CreateForModel("gpt-oss-20b", snapshot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
