using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Confluxor.Host;

// A normal start does not include project setup. The window can ask to restart this installation with it, which is
// what "local start --engineering-setup" does from Terminal or Local Setup. Admission and dispatch stay disabled.
internal sealed partial class MacLocalInstallation
{
    private bool projectSetupOffered;
    private bool projectSetupRequested;

    partial void AddProjectSetupArguments(bool rehearsal, Collection<string> arguments, ref bool answers)
    {
        // A rehearsal profile already needs an engineering start, and a diagnostics start would lose its mode.
        projectSetupOffered = !rehearsal && !ProfileSetting("ENGINEERING_PROJECTS", "personal-and-shared")
            && !ProfileSetting("LOCAL_DIAGNOSTICS", "enabled");
        if (!projectSetupOffered) return;
        arguments.Add("--project-setup");
        answers = true;
    }

    partial void TakeProjectSetupAnswer(string output) =>
        projectSetupRequested = projectSetupOffered && output.Trim() == "project-setup";

    partial void RestartForProjectSetup(Func<string[], Task> run, ref Task? restart)
    {
        if (!projectSetupRequested) return;
        projectSetupRequested = false;
        restart = Restart();

        async Task Restart()
        {
            // The reopened window can ask again, for example after a start that did not succeed.
            do
            {
                projectSetupRequested = false;
                Console.WriteLine("Restarting with project setup. If it does not start, run local start --engineering-setup.");
                await run(["stop"]);
                try
                {
                    await run(["start", "--engineering-setup"]);
                }
                catch (Exception error) when (error is LocalSetupException or IOException or UnauthorizedAccessException
                    or InvalidOperationException or Win32Exception)
                {
                    // Leave the installation as it was, so the window can open again.
                    if (error is LocalSetupException) Console.Error.WriteLine(error.Message);
                    Console.Error.WriteLine("Project setup did not start. Starting again without it.");
                    await run(["stop"]);
                    await run(["start"]);
                }
                await run(["portal"]);
            } while (projectSetupRequested);
        }
    }
}
