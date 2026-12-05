using System.Buffers.Binary;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core;

namespace Orchestrix.Worker.Inference;

/// <summary>Single-turn on-device inference. Admission remains disabled pending device acceptance.</summary>
public sealed class AppleFoundationModelsProvider : IExecutionProvider, IProviderCapabilitySource
{
    public const string ProviderId = "apple-foundation-models";
    public const string Model = "system-language-model-general";
    private const CapabilitySupport No = CapabilitySupport.Unsupported;
    private const CapabilitySupport Pending = CapabilitySupport.Unverified;
    private static readonly ProviderCapabilities Descriptor = new(ProviderId,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
            .Add(ExecutionMode.PureInference, Pending).Add(ExecutionMode.AgentExecution, No),
        No, No, Pending, No, No, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksAllToolExecution, Pending)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, Pending)
            .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, Pending))
    {
        Funding = ExecutionFunding.Local, PreventsAdditionalUsageCredits = Pending,
        PolicyBoundExecution = No, StructuredOutput = No
    };
    public ProviderCapabilities Capabilities => Descriptor;

    public static void RegisterDisabled(ProviderRegistry registry) =>
        registry.Register(Descriptor, false, _ => throw new InvalidOperationException("Device acceptance required."));

    private readonly string helper, osBuild, variant;
    private readonly byte[] digest;

    internal AppleFoundationModelsProvider(string helper, string sha256, string osBuild, string variant)
    {
        if (!Path.IsPathFullyQualified(helper) || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit)
            || variant is not ("core3" or "coreAdvanced3") || osBuild.Length is < 3 or > 32 || !osBuild.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Invalid native helper or operating system build pin.");
        this.helper = helper;
        digest = Convert.FromHexString(sha256);
        this.osBuild = osBuild;
        this.variant = variant;
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
    {
        var start = Stopwatch.GetTimestamp();
        ExecutionResult Result(ExecutionStatus status, string? text = null, TokenUsage? usage = null, int? exit = null) =>
            new(status, null, text, usage, Stopwatch.GetElapsedTime(start), exit)
            { LocalComputeSlotsUsed = usage is null ? null : 1 };

        if (request.Mode != ExecutionMode.PureInference) return Result(ExecutionStatus.UnsupportedExecutionMode);
        if (!OperatingSystem.IsMacOSVersionAtLeast(27) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ||
            request.Model != Model || request.WorkingDirectory != null ||
            request.Sandbox != null || request.ReasoningEffort != null || string.IsNullOrWhiteSpace(request.Prompt) ||
            request.Prompt.Length > 4096 || Encoding.UTF8.GetByteCount(request.Prompt) > 4096 || request.Timeout <= TimeSpan.Zero)
            return Result(ExecutionStatus.PolicyUnavailable);

        var limit = TimeSpan.FromSeconds(30);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(request.Timeout is { } timeout && timeout < limit ? timeout : limit);
        var token = deadline.Token;
        // Use a private copy of the bytes actually hashed. An update to the configured path
        // between the digest check and exec cannot substitute its contents.
        DirectoryInfo? scratch = null;
        string? executable = null;
        try
        {
            token.ThrowIfCancellationRequested();
            scratch = Directory.CreateTempSubdirectory("orchestrix-model-");
            executable = Path.Combine(scratch.FullName, "helper");
            await using (var source = File.OpenRead(helper))
            {
                if (source.Length is < 1 or > 4 * 1024 * 1024) return Result(ExecutionStatus.PolicyUnavailable);
                var bytes = new byte[(int)source.Length];
                await source.ReadExactlyAsync(bytes, token);
                if (source.ReadByte() != -1 || !SHA256.HashData(bytes).AsSpan().SequenceEqual(digest))
                    return Result(ExecutionStatus.PolicyUnavailable);
                await File.WriteAllBytesAsync(executable, bytes, token);
            }
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var info = new ProcessStartInfo(executable)
            {
                WorkingDirectory = "/", UseShellExecute = false, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.Environment.Clear();
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(info);
            if (process is null) return Result(ExecutionStatus.StartFailed);
            try
            {
                var id = Guid.NewGuid().ToString("D");
                var body = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, model = Model, osBuild, variant, requestID = id, prompt = request.Prompt });
                var frame = new byte[4 + body.Length];
                BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
                body.CopyTo(frame, 4);
                var output = ReadBoundedAsync(process.StandardOutput.BaseStream, 128 * 1024, token);
                List<Task> pending = [output, ReadBoundedAsync(process.StandardError.BaseStream, 8192, token),
                    process.StandardInput.BaseStream.WriteAsync(frame, token).AsTask(), process.WaitForExitAsync(token)];
                while (pending.Count > 0)
                {
                    var finished = await Task.WhenAny(pending).WaitAsync(token);
                    pending.Remove(finished);
                    await finished;
                }
                if (process.ExitCode != 0) return Result(ExecutionStatus.ProcessFailed, exit: process.ExitCode);
                using var doc = JsonDocument.Parse(await output, new() { AllowDuplicateProperties = false, MaxDepth = 4 });
                var reply = doc.RootElement;
                if (reply.ValueKind != JsonValueKind.Object || reply.EnumerateObject().Count() != 10 ||
                    reply.GetProperty("version").GetInt32() != 1 || reply.GetProperty("requestID").GetString() != id ||
                    reply.GetProperty("model").GetString() != Model || reply.GetProperty("variant").GetString() != variant || reply.GetProperty("osBuild").GetString() != osBuild)
                    return Result(ExecutionStatus.InvalidOutput, exit: process.ExitCode);
                var input = reply.GetProperty("inputTokens").GetInt32();
                var cached = reply.GetProperty("cachedInputTokens").GetInt32();
                var completion = reply.GetProperty("outputTokens").GetInt32();
                var reasoning = reply.GetProperty("reasoningTokens").GetInt32();
                if (input <= 0 || cached < 0 || cached > input || completion <= 0 || reasoning < 0 || reasoning > completion)
                    return Result(ExecutionStatus.InvalidOutput, exit: process.ExitCode);
                var usage = new TokenUsage(input, cached, null, completion, reasoning);
                var text = reply.GetProperty("text").GetString();
                token.ThrowIfCancellationRequested();
                // Include actual usage even when the response exceeds the accepted envelope.
                if (input > 2048 || completion > 512 || string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > 16384)
                    return Result(ExecutionStatus.InvalidOutput, usage: usage, exit: process.ExitCode);
                return Result(ExecutionStatus.Succeeded, text, usage, process.ExitCode);
            }
            finally
            {
                // EOF signals Swift Task.cancel(). A nonresponsive helper gets a bounded grace period.
                process.StandardInput.Close();
                if (!process.HasExited)
                {
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)); }
                    catch (TimeoutException)
                    {
                        try { process.Kill(entireProcessTree: true); }
                        catch (InvalidOperationException) when (process.HasExited) { }
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            return Result(cancellationToken.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidDataException or FormatException or InvalidOperationException)
        {
            return Result(ExecutionStatus.InvalidOutput);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or TimeoutException)
        {
            return Result(ExecutionStatus.ProcessFailed);
        }
        finally
        {
            if (executable != null) File.Delete(executable);
            scratch?.Delete();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximum, CancellationToken token)
    {
        var buffer = new byte[maximum + 1];
        var offset = 0;
        while (offset <= maximum)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(offset), token);
            if (count == 0) return buffer[..offset];
            offset += count;
        }
        throw new InvalidDataException("Native response exceeded its byte limit.");
    }
}
