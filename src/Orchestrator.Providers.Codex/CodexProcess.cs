using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Orchestrator.Providers.Codex;

internal static class CodexProcess
{
    internal static ProcessStartInfo CreateStartInfo(string executable, string? workingDirectory = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };
        if (workingDirectory is not null)
            startInfo.WorkingDirectory = workingDirectory;

        startInfo.Environment.Remove("OPENAI_API_KEY");
        startInfo.Environment.Remove("CODEX_API_KEY");
        startInfo.Environment.Remove("CODEX_ACCESS_TOKEN");
        startInfo.Environment.Remove("OPENAI_BASE_URL");

        return startInfo;
    }

    internal static void AddSubscriptionConfiguration(ProcessStartInfo startInfo)
    {
        AddConfig(startInfo, "model_provider=\"openai\"");
        AddConfig(startInfo, "openai_base_url=\"https://chatgpt.com/backend-api/codex\"");
        AddConfig(startInfo, "chatgpt_base_url=\"https://chatgpt.com/backend-api/\"");
    }

    internal static void AddConfig(ProcessStartInfo startInfo, string value)
    {
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(value);
    }

    internal static Process Start(ProcessStartInfo startInfo)
    {
        var process = new Process { StartInfo = startInfo };
        try
        {
            if (process.Start())
                return process;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            process.Dispose();
            throw StartFailed();
        }

        process.Dispose();
        throw StartFailed();
    }

    private static CodexProtocolException StartFailed() =>
        new(CodexProtocolError.StartFailed, "Could not start the configured Codex executable.");

    internal static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            // The process exited between the status check and the kill.
        }
        catch (Win32Exception) when (process.HasExited)
        {
            // The process exited between the status check and the kill.
        }
    }

    internal static async Task WaitForExitAsync(Process process, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
    }

    internal static Task DrainAsync(StreamReader reader, CancellationToken cancellationToken) =>
        reader.BaseStream.CopyToAsync(Stream.Null, cancellationToken);

    internal static void CloseInput(StreamWriter writer)
    {
        // Close the pipe directly so shutdown cannot flush a cancelled write synchronously.
        writer.BaseStream.Dispose();
        try
        {
            writer.Dispose();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
        }
    }
}
