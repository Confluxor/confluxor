using System.Diagnostics;

namespace Orchestrix.Providers.Codex;

internal static class CodexChildEnvironment
{
    // Codex uses the service identity's profile to find its subscription login and rules.
    // PATH is needed by installations with a node launcher. Both must be operator-controlled.
    internal static void Apply(ProcessStartInfo start)
    {
        start.Environment.Clear();
        Copy("PATH");
        Copy("CODEX_HOME");
        if (OperatingSystem.IsWindows())
        {
            Copy("USERPROFILE");
            Copy("SystemRoot");
        }
        else
        {
            Copy("HOME");
        }

        void Copy(string name)
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
                start.Environment[name] = value;
        }
    }
}
