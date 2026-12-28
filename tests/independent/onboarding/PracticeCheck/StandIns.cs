using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;

namespace Confluxor.Host;

internal sealed class LocalSetupException(string message) : Exception(message);

// Mirrors the members of the real installation class that the practice setup uses.
internal sealed partial class MacLocalInstallation(string root, string release, string? profileName)
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;

    partial void AddPracticeArguments(bool rehearsal, Collection<string> arguments, ref bool answers);
    partial void TakePracticeAnswer(string output);
    partial void ComposeRequestedPractice(Guid deployment, CancellationToken token, ref Task<bool>? setup);
    partial void TakePracticeRestart(ref string[]? start, ref Func<CancellationToken, Task>? afterStart);

    private string FilePath(string name) => Path.Combine(root, "profile", name);

    // Like the real one, this refuses to replace a file.
    private static void WritePrivate(string path, string value)
    {
        using var file = new FileStream(path, new FileStreamOptions
        {
            Access = FileAccess.Write, Mode = FileMode.CreateNew, UnixCreateMode = PrivateFile
        });
        using var output = new StreamWriter(file, new UTF8Encoding(false));
        output.Write(value);
    }

    private static async Task<(int Code, string Output)> Process(string executable, string[] arguments, CancellationToken token,
        string? input = null, Dictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? []) start.Environment[name] = value;
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        await error;
        return (process.ExitCode, await output);
    }
}
