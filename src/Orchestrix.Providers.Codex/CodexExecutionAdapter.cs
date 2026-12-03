using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrix.Core;

namespace Orchestrix.Providers.Codex;

public sealed class CodexExecutionAdapter : IAgentExecution
{
    private readonly CodexOptions options;
    private readonly ILogger logger;

    public CodexExecutionAdapter(CodexOptions? options = null, ILogger? logger = null)
    {
        this.options = options ?? new CodexOptions();
        this.options.Validate();
        this.logger = logger ?? NullLogger.Instance;
    }

    public async Task<ExecutionResult> ExecuteAsync(
        ExecutionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CodexProvider.Descriptor.SupportsExecutionMode(request.Mode))
            return new(ExecutionStatus.UnsupportedExecutionMode, null, null, null, TimeSpan.Zero, null);

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Model);
        ArgumentNullException.ThrowIfNull(request.ReasoningEffort);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.WorkingDirectory);
        var workingDirectory = Path.GetFullPath(request.WorkingDirectory);
        var sandbox = request.Sandbox switch
        {
            ExecutionSandbox.ReadOnly => "read-only",
            ExecutionSandbox.WorkspaceWrite => "workspace-write",
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };

        var timeout = request.Timeout ?? options.ExecutionTimeout;
        CodexOptions.ValidateTimeout(timeout, nameof(request.Timeout));
        using var deadline = new CancellationTokenSource(timeout);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);

        var startedAt = Stopwatch.GetTimestamp();
        var output = new CodexExecOutput();
        int? exitCode = null;
        ExecutionStatus status;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            if (!CodexProcess.CanPreserveProjectRules(workingDirectory, cancellation.Token))
            {
                status = ExecutionStatus.PolicyUnavailable;
            }
            else if (await IsChatGptLoginAsync(workingDirectory, cancellation.Token).ConfigureAwait(false))
            {
                var execution = await ExecuteProcessAsync(request, request.ReasoningEffort, workingDirectory, sandbox, output, cancellation.Token)
                    .ConfigureAwait(false);
                exitCode = execution.ExitCode;
                status = execution.Interrupted ? InterruptedStatus(cancellationToken) : output.Classify(exitCode!.Value);
                if (status == ExecutionStatus.Succeeded && !execution.PromptSent)
                    status = ExecutionStatus.ProcessFailed;
            }
            else
            {
                status = ExecutionStatus.AuthenticationUnavailable;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            status = InterruptedStatus(cancellationToken);
        }
        catch (CodexProtocolException error) when (error.Kind == CodexProtocolError.StartFailed)
        {
            status = ExecutionStatus.StartFailed;
        }
        catch (IOException)
        {
            status = ExecutionStatus.ProcessFailed;
        }

        var duration = Stopwatch.GetElapsedTime(startedAt);
        logger.LogInformation("Codex exec ended with {Status}, exit code {ExitCode}, duration {DurationMs} ms",
            status, exitCode, duration.TotalMilliseconds);
        return new(status, output.SessionId, status == ExecutionStatus.Succeeded ? output.FinalResponse : null,
            output.Usage, duration, exitCode)
        {
            ToolActivity = output.GetToolActivity(status)
        };
    }

    private async Task<bool> IsChatGptLoginAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var startInfo = CodexProcess.CreateStartInfo(options.ExecutablePath, workingDirectory);
        CodexProcess.AddSubscriptionConfiguration(startInfo);
        startInfo.ArgumentList.Add("login");
        startInfo.ArgumentList.Add("status");
        cancellationToken.ThrowIfCancellationRequested();
        using var process = CodexProcess.Start(startInfo);
        CodexProcess.CloseInput(process.StandardInput);
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        var stdoutDrain = CodexProcess.DrainAsync(stdout, cancellationToken);
        var loginStatus = ReadLoginStatusAsync(stderr, cancellationToken);
        await WaitForProcessAsync(process, [stdoutDrain, loginStatus], cancellationToken).ConfigureAwait(false);
        return process.ExitCode == 0 && await loginStatus.ConfigureAwait(false);
    }

    private async Task<(int? ExitCode, bool Interrupted, bool PromptSent)> ExecuteProcessAsync(
        ExecutionRequest request, ReasoningEffort reasoningEffort, string workingDirectory, string sandbox,
        CodexExecOutput output, CancellationToken cancellationToken)
    {
        var startInfo = CodexProcess.CreateStartInfo(options.ExecutablePath, workingDirectory);
        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add("--json");
        startInfo.ArgumentList.Add("--ignore-user-config");
        startInfo.ArgumentList.Add("--ephemeral");
        startInfo.ArgumentList.Add("--sandbox");
        startInfo.ArgumentList.Add(sandbox);
        startInfo.ArgumentList.Add("--skip-git-repo-check");
        startInfo.ArgumentList.Add($"--model={request.Model}");
        CodexProcess.AddSubscriptionConfiguration(startInfo);
        CodexProcess.AddConfig(startInfo, $"model_reasoning_effort={JsonSerializer.Serialize(reasoningEffort.Id)}");
        CodexProcess.AddConfig(startInfo, "service_tier=\"default\"");
        CodexProcess.AddConfig(startInfo, "features.fast_mode=false");
        CodexProcess.AddConfig(startInfo, "features.ultrafast_mode=false");
        // These host integrations can invoke tools outside the shell sandbox.
        CodexProcess.AddConfig(startInfo, "features.hooks=false");
        CodexProcess.AddConfig(startInfo, "features.plugins=false");
        CodexProcess.AddConfig(startInfo, "features.apps=false");
        CodexProcess.AddConfig(startInfo, "features.browser_use=false");
        CodexProcess.AddConfig(startInfo, "features.browser_use_external=false");
        CodexProcess.AddConfig(startInfo, "features.browser_use_full_cdp_access=false");
        CodexProcess.AddConfig(startInfo, "features.computer_use=false");
        CodexProcess.AddConfig(startInfo, "features.in_app_browser=false");
        CodexProcess.AddConfig(startInfo, "features.image_generation=false");
        CodexProcess.AddConfig(startInfo, "web_search=\"disabled\"");
        CodexProcess.AddConfig(startInfo, "approval_policy=\"never\"");
        CodexProcess.AddConfig(startInfo, "approvals_reviewer=\"user\"");
        CodexProcess.AddConfig(startInfo, "sandbox_workspace_write.network_access=false");
        CodexProcess.AddConfig(startInfo, "sandbox_workspace_write.writable_roots=[]");
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add("-");

        cancellationToken.ThrowIfCancellationRequested();
        using var process = CodexProcess.Start(startInfo);
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        var events = ReadOutputAsync(stdout, output, cancellationToken);
        var stderrDrain = CodexProcess.DrainAsync(stderr, cancellationToken);
        var prompt = SendPromptAsync(process.StandardInput, request.Prompt, cancellationToken);
        try
        {
            await WaitForProcessAsync(process, [events, stderrDrain, prompt], cancellationToken).ConfigureAwait(false);
            return (process.ExitCode, false, await prompt.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (process.HasExited ? process.ExitCode : null, true, false);
        }
    }

    private static ExecutionStatus InterruptedStatus(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut;

    private async Task WaitForProcessAsync(Process process, Task[] streams, CancellationToken cancellationToken)
    {
        var exit = process.WaitForExitAsync();
        var finished = Task.WhenAll(streams.Append(exit));
        try
        {
            await finished.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CodexProcess.Kill(process);
            try
            {
                await finished.WaitAsync(options.ShutdownTimeout).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException)
            {
            }
            catch (TimeoutException)
            {
                logger.LogWarning("Codex child process cleanup exceeded {ShutdownTimeoutMs} ms",
                    options.ShutdownTimeout.TotalMilliseconds);
            }

            throw;
        }
    }

    private static async Task<bool> ReadLoginStatusAsync(StreamReader stderr, CancellationToken cancellationToken)
    {
        var chatGpt = false;
        while (await stderr.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            // Match only the CLI's status marker and discard all diagnostics.
            chatGpt |= line == "Logged in using ChatGPT";
        }

        return chatGpt;
    }

    private static async Task ReadOutputAsync(
        StreamReader stdout, CodexExecOutput output, CancellationToken cancellationToken)
    {
        while (await stdout.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            output.Observe(line);
    }

    private static async Task<bool> SendPromptAsync(StreamWriter stdin, string prompt, CancellationToken cancellationToken)
    {
        try
        {
            await stdin.WriteAsync(prompt.AsMemory(), cancellationToken).ConfigureAwait(false);
            await stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            // Keep reading the exit code and output even when stdin closes before the prompt is sent.
            return false;
        }
        finally
        {
            CodexProcess.CloseInput(stdin);
        }
    }
}
