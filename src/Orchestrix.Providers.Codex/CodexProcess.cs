using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Orchestrix.Providers.Codex;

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
        foreach (var key in startInfo.Environment.Keys
            .Where(key => key.StartsWith("ORCHESTRIX_SECRET_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);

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

    internal static bool CanPreserveProjectRules(string workingDirectory, CancellationToken cancellationToken)
    {
        // User rules load separately from user config. Project rules require a trusted
        // project layer, and --ignore-user-config may discard the saved trust grant.
        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(codexHome))
            codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var pathComparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var userConfigDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(codexHome, workingDirectory));
        var inspected = new HashSet<string>(pathComparison);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(workingDirectory));

        try
        {
            while (pending.TryPop(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!inspected.Add(directory.FullName))
                    continue;

                var configDirectory = Path.Combine(directory.FullName, ".codex");
                if (!pathComparison.Equals(configDirectory, userConfigDirectory) && HasRules(configDirectory))
                    return false;

                if (directory.Parent is { } parent)
                    pending.Push(parent);
                if (directory.LinkTarget is not null && directory.ResolveLinkTarget(true) is DirectoryInfo target)
                    pending.Push(target);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasRules(string configDirectory)
    {
        try
        {
            return Directory.EnumerateFiles(Path.Combine(configDirectory, "rules"), "*.rules").Any();
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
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
