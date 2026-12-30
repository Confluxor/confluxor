using System.ComponentModel;
using System.Diagnostics;

namespace Confluxor.SenderSetup;

/// <summary>Runs macOS's own tools. What a tool writes to its error stream is dropped, so nothing may depend on it.</summary>
internal static class MacTools
{
    internal static (int Code, string Output) Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        // sudo may pass on settings of the caller. The tools get only these.
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin";
        start.Environment["LC_ALL"] = "C";
        try
        {
            using var process = Process.Start(start)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            var output = process.StandardOutput.ReadToEndAsync();
            if (process.WaitForExit(TimeSpan.FromMinutes(2)) && output.Wait(TimeSpan.FromSeconds(5))) return (process.ExitCode, output.Result);
            process.Kill();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        return (-1, "");
    }
}
