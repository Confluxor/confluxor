using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Recovery;

/// <summary>Windows adapter for the existing authenticated OpenSSL CMS archive profile.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsArchive
{
    private const string Profile = "cms-rsa-oaep-sha256-aes256gcm-v1";

    internal static async Task<int> RunAsync(string[] arguments)
    {
        if (arguments is not [var action, "--profile", Profile,
            "--input", var input, "--output", var output, "--key-material", var key,
            "--approved-sha256", var approved, "--openssl", var openssl, "--openssl-sha256", var executableDigest] ||
            action is not ("protect" or "recover") || !ValidDigest(approved) || !ValidDigest(executableDigest))
        {
            Console.Error.WriteLine("Invalid Windows CMS archive arguments.");
            return 2;
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            Console.WriteLine(await TransformAsync(action, input, output, key, approved, openssl, executableDigest,
                deadline.Token));
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or System.ComponentModel.Win32Exception or OperationCanceledException or TimeoutException)
        {
            Console.Error.WriteLine(error is OperationCanceledException or TimeoutException
                ? "Windows CMS archive operation exceeded its time limit or was cancelled."
                : "Windows CMS archive operation was refused or could not be confirmed.");
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static async Task<string> TransformAsync(string action, string input, string output, string key,
        string approved, string openssl, string executableDigest, CancellationToken token)
    {
        var outputDirectory = Parent(output);
        var toolDirectory = Parent(openssl);
        var keyDirectory = Parent(key);
        // Keep these paths stable for the entire external process and publication.
        using var destinationAuthority = WindowsManagementStorage.HoldPrivateDirectory(outputDirectory);
        using var toolAuthority = WindowsManagementStorage.HoldPrivateDirectory(toolDirectory);
        using var keyAuthority = WindowsManagementStorage.HoldPrivateDirectory(keyDirectory);
        // Tool dependencies and any OpenSSL provider modules must also be in a private install tree.
        WindowsManagementStorage.VerifyPrivateTree(toolDirectory, token);
        await using var tool = WindowsManagementStorage.OpenPrivateFile(openssl);
        await using var archive = WindowsManagementStorage.OpenPrivateFile(input);
        await using var keyMaterial = WindowsManagementStorage.OpenPrivateFile(key);
        if (keyMaterial.Length is <= 0 or > 65536)
            throw new InvalidDataException("Invalid key material size.");
        await VerifyDigestAsync(tool, executableDigest, token);
        var protect = action == "protect";
        await VerifyDigestAsync(protect ? keyMaterial : archive, approved, token);

        var start = new ProcessStartInfo(openssl)
        {
            WorkingDirectory = toolDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.Environment.Clear();
        start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["PATH"] = toolDirectory + ";" + Environment.SystemDirectory;
        start.Environment["OPENSSL_CONF"] = "NUL";
        start.Environment["OPENSSL_MODULES"] = toolDirectory;
        string[] command = protect ?
            ["cms", "-binary", "-provider", "default", "-encrypt", "-stream", "-outform", "DER", "-aes-256-gcm",
             "-recip", key, "-keyopt", "rsa_padding_mode:oaep", "-keyopt", "rsa_oaep_md:sha256"] :
            ["cms", "-binary", "-provider", "default", "-decrypt", "-inform", "DER", "-inkey", key, "-passin", "pass:"];
        foreach (var argument in command) start.ArgumentList.Add(argument);

        var temporary = Path.Combine(outputDirectory, Guid.NewGuid().ToString("N") + ".cms-stage");
        var created = false;
        try
        {
            await using (var staged = WindowsManagementStorage.CreatePrivateFile(temporary))
            {
                created = true;
                await RunCmsAsync(start, archive, staged, token);
                staged.Flush(flushToDisk: true);
            }
            string digest;
            await using (var staged = WindowsManagementStorage.OpenPrivateFile(temporary))
            {
                if (protect && staged.Length == 0) throw new InvalidDataException("CMS output is empty.");
                digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(staged, token));
            }
            token.ThrowIfCancellationRequested();
            WindowsManagementStorage.PublishPrivateFile(temporary, output);
            created = false;
            return digest;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    private static async Task RunCmsAsync(ProcessStartInfo start, Stream archive, Stream staged, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = WindowsTrustedProcess.Start(start);
        var output = Task.WhenAll(WriteInputAsync(),
            process.Output.CopyToAsync(staged, token),
            process.Error.CopyToAsync(Stream.Null, token),
            process.Completion);
        try
        {
            await output.WaitAsync(token);
            if (await process.Completion != 0) throw new InvalidDataException("CMS rejected the operation.");
        }
        finally
        {
            process.Stop();
            await process.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            if (!output.IsCompleted)
            {
                try { await output.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
            }
        }

        async Task WriteInputAsync()
        {
            try { await archive.CopyToAsync(process.Input, token); }
            finally { process.Input.Close(); }
        }
    }

    private static async Task VerifyDigestAsync(Stream source, string expected, CancellationToken token)
    {
        var actual = await SHA256.HashDataAsync(source, token);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(expected)))
            throw new InvalidDataException("CMS input digest check failed.");
        source.Position = 0;
    }

    private static bool ValidDigest(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static string Parent(string path)
    {
        WindowsManagementStorage.RequireCanonicalPath(path);
        return Path.GetDirectoryName(path) ?? throw new ArgumentException("A leaf path is required.");
    }
}
