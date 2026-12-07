using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Host;

internal interface ICredentialReader
{
    ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token);
}

internal sealed class EnvironmentCredentials(
    IEnumerable<DatabaseConnection> connections, Func<string, string?>? read = null) : ICredentialReader
{
    private const string Prefix = "ORCHESTRIX_SECRET_";
    private readonly Dictionary<PostgreSqlConnectionPurpose, string?> references =
        connections.ToDictionary(connection => connection.Purpose, connection => connection.CredentialReference);
    private readonly Func<string, string?> getVariable = read ?? Environment.GetEnvironmentVariable;

    internal static bool ValidReference(string? reference) =>
        reference is not null && reference.Length > Prefix.Length && reference.Length <= 80 &&
        reference.StartsWith(Prefix, StringComparison.Ordinal) &&
        reference[Prefix.Length..].All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    public ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!references.TryGetValue(purpose, out var reference) || !ValidReference(reference))
            throw Unavailable();

        var secret = getVariable(reference!);
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 4096 || secret.Contains('\0'))
            throw Unavailable();

        return ValueTask.FromResult(secret);
    }

    private static ConfigurationException Unavailable() =>
        new("The requested environment credential is unavailable.");
}

/// <summary>Read-only native Keychain compatibility for the four legacy deployment purposes.</summary>
internal sealed class LegacyKeychainCredentials(IEnumerable<DatabaseConnection> connections) : ICredentialReader
{
    private readonly HashSet<PostgreSqlConnectionPurpose> purposes = [.. connections.Select(item => item.Purpose)];
    private const string SecurityExecutable = "/usr/bin/security";

    public async ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS() || !File.Exists(SecurityExecutable) || !purposes.Contains(purpose))
            throw Unavailable();

        var (_, account) = PostgreSqlDeploymentIdentity.Legacy.GetConnectionIdentity(purpose);
        var suffix = purpose switch
        {
            PostgreSqlConnectionPurpose.ProductionRuntime => "app",
            PostgreSqlConnectionPurpose.ProductionMigration => "migrator",
            PostgreSqlConnectionPurpose.TestRuntime => "test",
            PostgreSqlConnectionPurpose.TestMigration => "test-migrator",
            _ => throw Unavailable()
        };

        var start = new ProcessStartInfo(SecurityExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "find-generic-password", "-a", account, "-s", "engineering-orchestrator.postgresql." + suffix, "-w" })
            start.ArgumentList.Add(argument);
        start.Environment.Clear();

        using var process = new Process { StartInfo = start };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var started = false;
        try
        {
            started = process.Start();
            if (!started)
                throw Unavailable();

            process.StandardInput.Close();
            // Read only the exact credential format and enough bytes to detect additional output.
            var output = new char[66];
            var error = new char[1];
            var readOutput = process.StandardOutput.ReadBlockAsync(output.AsMemory(), deadline.Token).AsTask();
            var readError = process.StandardError.ReadAsync(error.AsMemory(), deadline.Token).AsTask();
            var exited = process.WaitForExitAsync(deadline.Token);
            try
            {
                await Task.WhenAll(readOutput, readError, exited).WaitAsync(deadline.Token).ConfigureAwait(false);
                if (process.ExitCode != 0 || readError.Result != 0 || readOutput.Result != 65 ||
                    output[64] != '\n' || !output.Take(64).All(char.IsAsciiHexDigit))
                    throw Unavailable();

                token.ThrowIfCancellationRequested();
                return new string(output, 0, 64);
            }
            finally
            {
                // The readers own their buffers until they complete or the pipe is closed.
                if (!exited.IsCompletedSuccessfully)
                {
                    Stop(process);
                    process.StandardOutput.Dispose();
                    process.StandardError.Dispose();
                }
                await ((Task)Task.WhenAll(readOutput, readError)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                Array.Clear(output);
                Array.Clear(error);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw Unavailable();
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            throw Unavailable();
        }
        finally
        {
            if (started)
                Stop(process);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            // The lookup failed or was cancelled. There is no fallback credential.
        }
    }

    private static ConfigurationException Unavailable() =>
        new("The requested legacy Keychain credential is unavailable.");
}

internal sealed class MountedSecretCredentials(string directory, IEnumerable<DatabaseConnection> connections) : ICredentialReader
{
    private readonly Dictionary<PostgreSqlConnectionPurpose, string?> references =
        connections.ToDictionary(connection => connection.Purpose, connection => connection.CredentialReference);

    internal static bool Supports(HostPlatform host) =>
        host is HostPlatform.Macos or HostPlatform.Linux && RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64;

    internal static bool ValidDirectory(string? path) => PostgreSqlMountedCredential.ValidDirectory(path);
    internal static bool ValidReference(string? name) => PostgreSqlMountedCredential.ValidReference(name);

    public ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (references.TryGetValue(purpose, out var reference) && reference is not null)
        {
            try { return ValueTask.FromResult(PostgreSqlMountedCredential.Read(directory, reference, token)); }
            catch (InvalidOperationException) { }
        }
        throw new ConfigurationException("The requested mounted database credential is unavailable or could not be verified.");
    }
}
