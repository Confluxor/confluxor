using System.Collections.ObjectModel;
using Confluxor.Host;

return await MacLocalInstallation.RunProjectSetupTests();

namespace Confluxor.Host
{
    internal sealed class LocalSetupException(string message) : Exception(message);

    // Mirrors the members of the real installation class that turning on project setup uses.
    internal sealed partial class MacLocalInstallation(string? profileName)
    {
        private const string Offer = "--project-setup";
        private readonly HashSet<string> settings = [];

        partial void AddProjectSetupArguments(bool rehearsal, Collection<string> arguments, ref bool answers);
        partial void TakeProjectSetupAnswer(string output);
        partial void RestartForProjectSetup(Func<string[], Task> run, ref Task? restart);

        private bool ProfileSetting(string key, string expected) => settings.Contains(key + "=" + expected);

        private (Collection<string> Arguments, bool Answers) Open(bool rehearsal = false, bool answers = false)
        {
            var arguments = new Collection<string>();
            AddProjectSetupArguments(rehearsal, arguments, ref answers);
            return (arguments, answers);
        }

        private async Task<List<string>> Restart(string? failing = null)
        {
            var ran = new List<string>();
            Task? restart = null;
            RestartForProjectSetup(arguments =>
            {
                var command = string.Join(' ', arguments);
                ran.Add(command);
                return command == failing ? Task.FromException(new LocalSetupException("fixture")) : Task.CompletedTask;
            }, ref restart);
            if (restart is not null) await restart;
            return ran;
        }

        private static void Expect(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException(what);
        }

        private static Task OfferedAfterANormalStart()
        {
            foreach (var name in new[] { null, "demo" })
            {
                var (arguments, answers) = new MacLocalInstallation(name).Open();
                Expect(arguments.SequenceEqual([Offer]) && answers, "a normal start offers project setup");
            }
            return Task.CompletedTask;
        }

        private static Task NotOfferedWhereItDoesNotApply()
        {
            foreach (var setting in new[] { "ENGINEERING_PROJECTS=personal-and-shared", "LOCAL_DIAGNOSTICS=enabled" })
            {
                var installation = new MacLocalInstallation(null);
                installation.settings.Add(setting);
                var (arguments, answers) = installation.Open();
                Expect(arguments.Count == 0 && !answers, setting);
            }
            Expect(new MacLocalInstallation("practice").Open(rehearsal: true).Arguments.Count == 0, "a rehearsal profile");
            Expect(new MacLocalInstallation("practice").Open(rehearsal: true, answers: true).Answers, "keeps the answers already asked for");
            return Task.CompletedTask;
        }

        private static async Task RestartsWithProjectSetupOnlyWhenAsked()
        {
            var installation = new MacLocalInstallation(null);
            installation.Open();
            installation.TakeProjectSetupAnswer("");
            Expect((await installation.Restart()).Count == 0, "a window closed without asking");
            installation.TakeProjectSetupAnswer("project-setup\n");
            Expect((await installation.Restart()).SequenceEqual(["stop", "start --engineering-setup", "portal"]), "restart");
            Expect((await installation.Restart()).Count == 0, "one request restarts once");
        }

        private static async Task IgnoresAnAnswerItDidNotOffer()
        {
            var installation = new MacLocalInstallation(null);
            installation.settings.Add("ENGINEERING_PROJECTS=personal-and-shared");
            installation.Open();
            installation.TakeProjectSetupAnswer("project-setup\n");
            Expect((await installation.Restart()).Count == 0, "not offered");
        }

        private static async Task GoesBackToANormalStartWhenProjectSetupDoesNotStart()
        {
            var installation = new MacLocalInstallation(null);
            installation.Open();
            installation.TakeProjectSetupAnswer("project-setup\n");
            var ran = await installation.Restart(failing: "start --engineering-setup");
            Expect(ran.SequenceEqual(["stop", "start --engineering-setup", "stop", "start", "portal"]), string.Join(", ", ran));
        }

        private static async Task AsksAgainFromTheReopenedWindow()
        {
            var installation = new MacLocalInstallation(null);
            installation.Open();
            installation.TakeProjectSetupAnswer("project-setup\n");
            var ran = new List<string>();
            var starts = 0;
            var windows = 0;
            Task? restart = null;
            installation.RestartForProjectSetup(arguments =>
            {
                var command = string.Join(' ', arguments);
                ran.Add(command);
                if (command == "start --engineering-setup" && ++starts == 1) throw new LocalSetupException("fixture");
                // The reopened window offers project setup again, and the user confirms it.
                if (command == "portal" && ++windows == 1)
                {
                    installation.Open();
                    installation.TakeProjectSetupAnswer("project-setup\n");
                }
                return Task.CompletedTask;
            }, ref restart);
            await restart!;
            Expect(starts == 2 && windows == 2 && ran[^2] == "start --engineering-setup", string.Join(", ", ran));
        }

        private static async Task GoesBackToANormalStartOnAnyStartFailure()
        {
            foreach (var failure in new Exception[] { new IOException(), new InvalidOperationException(),
                         new UnauthorizedAccessException(), new System.ComponentModel.Win32Exception() })
            {
                var installation = new MacLocalInstallation(null);
                installation.Open();
                installation.TakeProjectSetupAnswer("project-setup\n");
                var ran = new List<string>();
                Task? restart = null;
                installation.RestartForProjectSetup(arguments =>
                {
                    var command = string.Join(' ', arguments);
                    ran.Add(command);
                    return command == "start --engineering-setup" ? Task.FromException(failure) : Task.CompletedTask;
                }, ref restart);
                await restart!;
                Expect(ran.SequenceEqual(["stop", "start --engineering-setup", "stop", "start", "portal"]), failure.GetType().Name);
            }
        }

        internal static async Task<int> RunProjectSetupTests()
        {
            var tests = new (string Name, Func<Task> Run)[]
            {
                (nameof(OfferedAfterANormalStart), OfferedAfterANormalStart),
                (nameof(NotOfferedWhereItDoesNotApply), NotOfferedWhereItDoesNotApply),
                (nameof(RestartsWithProjectSetupOnlyWhenAsked), RestartsWithProjectSetupOnlyWhenAsked),
                (nameof(IgnoresAnAnswerItDidNotOffer), IgnoresAnAnswerItDidNotOffer),
                (nameof(GoesBackToANormalStartWhenProjectSetupDoesNotStart), GoesBackToANormalStartWhenProjectSetupDoesNotStart),
                (nameof(AsksAgainFromTheReopenedWindow), AsksAgainFromTheReopenedWindow),
                (nameof(GoesBackToANormalStartOnAnyStartFailure), GoesBackToANormalStartOnAnyStartFailure),
            };
            var failed = 0;
            foreach (var (name, run) in tests)
            {
                try { await run(); Console.WriteLine("PASS " + name); }
                catch (Exception error) { failed++; Console.WriteLine($"FAIL {name}: {error.Message}"); }
            }
            Console.WriteLine($"Project setup: {tests.Length - failed} passed, {failed} failed, 0 skipped.");
            return failed == 0 ? 0 : 1;
        }
    }
}
