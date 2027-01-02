using Confluxor.Core.Workflows;
using Confluxor.Core;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Confluxor.Worker.Workflows;

namespace Confluxor.Host;

internal sealed partial class MacLocalInstallation
{
    private const string WorkspaceId = "30000000-0000-0000-0000-000000000002";
    private const string ProjectId = "30000000-0000-0000-0000-000000000003";

    internal static async Task<int> RunPracticeTests()
    {
        var tests = new (string Name, Func<string, Task> Run, bool Engine)[]
        {
            ("ReadsOnlyWellFormedWindowRequests", ReadsRequests, false),
            ("AcceptsOnlyCodeFilesUnderSrc", SourcePaths, false),
            ("OffersSetupOnlyToAnUnconfiguredNamedRehearsalProfile", Offered, false),
            ("RequiresCommittedFilesInAGitFolder", GitFolder, false),
            ("CapturesAPlainFolderAndProposesOneCommentLine", PlainFolder, false),
            ("RefusesUnsafeFolders", UnsafeFolders, false),
            ("RefusesAnImageNotNamedByDigest", ImageName, false),
            ("ComposesTheSampleSetup", ComposesSample, true),
            ("ComposesTheUsersFolderWithoutLocalApply", ComposesOwn, true),
            ("TellsTheWindowWhenLocalApplyIsOff", ApplyOff, true),
            ("TriesTheCheckBeforeSettingAnythingUp", FailingCheck, true),
            ("RefusesACheckTheBuildContainerWouldFail", ReadOnlyCheck, true),
            ("TriesTheCheckUnderTheBuildContainerRules", SameRulesAsBuild, false),
            ("KeepsTheUsersDockerSettingsOutOfTheTrial", NoUserDockerSettings, true),
            ("RefusesAnImageWithAVolumeBeforeTheTrial", VolumeImage, false),
            ("RunsNoFileMonitorTheFolderNames", NoFileMonitor, false),
            ("FetchesNothingForAPartialCloneFolder", NoLazyFetch, false),
            ("ReplacesAnInterruptedAttempt", Resumes, true),
            ("PreservesExistingEngineeringFiles", Preserves, true),
            ("KeepsHandMadeFilesWhenASetupFails", KeepsHandMadeFiles, false),
            ("RemovesOnlyItsOwnFilesAfterAFailedAttempt", RemovesOwnFiles, true),
            ("KeepsHandMadeFilesAfterAnInterruptedAttempt", KeepsAfterInterruption, true),
            ("RefusesAFolderItWouldWriteOver", RefusesOccupiedNames, true),
            ("UsesTheBuildSocketWhateverTheActiveContextIs", IgnoresTheActiveContext, true),
            ("FindsTheDockerCommandInTheUsersHome", DockerInHome, false),
            ("RefusesABadImageBeforeLookingForDocker", ImageBeforeDocker, false),
            ("AcceptsOnlyNamesTheWorkerCanCapture", WorkerNames, false),
            ("NamesAChosenFileItCannotCapture", UncapturableChoice, false),
            ("NeverWritesAGeneralContainmentApproval", NoGeneralApproval, true),
            ("IsApprovedByTheWorkerOnlyForIsolatedPractice", ApprovedOnlyIsolated, true),
            ("CannotMixAGeneralApprovalWithThePracticeException", NoMixedApproval, true),
            ("NeedsEveryOutwardRouteClosed", OutwardRoutes, false),
            ("LetsTheWorkerCaptureAnOrdinaryClone", OrdinaryClone, false),
            ("RefusesAChosenFileTheBuildWouldRefuse", ProtectedChoice, false),
            ("LeavesOutFilesTheBuildWouldRefuse", ProtectedNeighbours, false),
            ("RefusesCodeTooLargeForOneBuildRequest", OneRequest, false),
            ("GivesNoPracticeExceptionBesideARealProvider", NoExceptionBesideARealProvider, true),
            ("RefusesAPortalRequestWithoutTheCommandLineClient", NoClient, false),
            ("UsesTheCommandLineClientOfTheInstalledPackage", InstalledClient, false),
            ("HoldsTheProfileWhileAPracticeSetupWritesIt", HoldsWhileWriting, false),
        };
        var passed = 0;
        var blocked = 0;
        var engine = await EngineReady();
        foreach (var test in tests)
        {
            if (test.Engine && !engine)
            {
                blocked++;
                Console.WriteLine($"BLOCKED {test.Name}: needs a running Docker engine with the practice image.");
                continue;
            }
            var directory = Directory.CreateTempSubdirectory("host-tests-").FullName;
            try
            {
                await test.Run(directory);
                passed++;
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (Exception error)
            {
                Console.WriteLine($"FAIL {test.Name}: {error.Message}");
            }
            finally { Directory.Delete(directory, true); }
        }
        Console.WriteLine($"{passed}/{tests.Length} tests passed, {blocked} blocked.");
        return passed == tests.Length ? 0 : passed + blocked == tests.Length ? 77 : 1;
    }

    private static async Task<bool> EngineReady()
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await PracticeTool(PracticeDocker(home, File.Exists)!, default, "--host", "unix://" + PracticeSocket(home, File.Exists),
                "image", "inspect", "--format", "{{.Id}}", PracticeImage);
            return true;
        }
        catch (Exception) { return false; }
    }

    // The exception covers the isolated practice only, so the file itself must approve nothing.
    private static async Task NoGeneralApproval(string directory)
    {
        var installation = Installation(directory);
        await installation.ComposePractice(Guid.NewGuid(), Sample(), default);
        var verification = Read(installation, "build.json")["verification"]!;
        Check(!(bool)verification["containmentApproved"]!, "The file approves containment for any use.");
        Check((bool?)verification["offlinePracticeOnly"] == true, "The file does not say it is for practice only.");
    }

    private static async Task<BuildBackendConfiguration> PracticeVerification(string directory)
    {
        var installation = Installation(directory);
        await installation.ComposePractice(Guid.NewGuid(), Sample(), default);
        return System.Text.Json.JsonSerializer.Deserialize<BuildBackendConfiguration>(
            Read(installation, "build.json")["verification"]!.ToJsonString(), System.Text.Json.JsonSerializerOptions.Web)!;
    }

    private static bool Approved(BuildBackendConfiguration configuration, bool isolated)
    {
        var method = typeof(BuildBackendConfiguration).GetMethod("CreateBackend",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, [typeof(bool), typeof(bool)])
            ?? throw new InvalidOperationException("The Worker cannot tell an isolated practice from any other use.");
        var backend = method.Invoke(configuration, [false, isolated])!;
        return (bool)backend.GetType().GetProperty("ContainmentApproved")!.GetValue(backend)!;
    }

    // The Worker refuses a Build whose state sits under Desktop or Documents, where the suite's temporary folder may be.
    private static async Task ApprovedOnlyIsolated(string _)
    {
        var directory = Directory.CreateDirectory("/tmp/p" + Guid.NewGuid().ToString("N")[..8]).FullName;
        try { await ApprovedOnlyIsolatedIn(directory); }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task ApprovedOnlyIsolatedIn(string directory)
    {
        var practice = await PracticeVerification(directory);
        Check(Approved(practice, isolated: true), "The isolated practice was refused.");
        Check(!Approved(practice, isolated: false), "Practice settings were approved outside the isolated practice.");
        var backend = practice.CreateBackend()!;
        Check(!(bool)backend.GetType().GetProperty("ContainmentApproved")!.GetValue(backend)!,
            "Practice settings were approved by the general path.");
    }

    private static async Task NoMixedApproval(string directory)
    {
        var mixed = await PracticeVerification(directory) with { ContainmentApproved = true };
        try { mixed.CreateBackend(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("A practice file with a general approval was accepted.");
    }

    private static Task OutwardRoutes(string directory)
    {
        var method = typeof(Confluxor.Worker.Management.ManagementHost).GetMethod("IsolatedPractice",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The Worker does not check what a practice could reach.");
        bool Isolated(bool rehearsal, bool publication, bool publisher, bool remote, bool sources, bool trigger) =>
            (bool)method.Invoke(null, [rehearsal, publication, publisher, remote, sources, trigger])!;
        Check(Isolated(true, false, false, false, false, false), "A closed rehearsal is not isolated.");
        Check(!Isolated(false, false, false, false, false, false), "A normal database counts as isolated.");
        for (var open = 0; open < 5; open++)
            Check(!Isolated(true, open == 0, open == 1, open == 2, open == 3, open == 4), $"Outward route {open} counts as isolated.");
        return Task.CompletedTask;
    }

    // A clone keeps its objects in a pack, and Git writes a reverse index beside it.
    private static async Task OrdinaryClone(string _)
    {
        var directory = Directory.CreateDirectory("/private/tmp/p" + Guid.NewGuid().ToString("N")[..8]).FullName;
        try
        {
            var origin = Folder(directory, ("src/a.py", "a = 1\n"));
            await Git(origin, "init", "-q");
            await Git(origin, "add", ".");
            await Git(origin, "commit", "-qm", "base");
            var clone = Path.Combine(directory, "clone");
            await Git(origin, "clone", "-q", "--no-local", origin, clone);
            Check(Directory.EnumerateFiles(Path.Combine(clone, ".git/objects/pack"), "*.rev").Any(), "The clone has no reverse index.");

            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
            var assembly = typeof(DockerBuildBackend).Assembly;
            var capture = assembly.GetType("Confluxor.Worker.Workflows.LocalDirectorySourceCapture", true)!;
            var policy = capture.GetNestedType("Policy", hidden)!.GetConstructors()[0].Invoke(
                [1, Guid.NewGuid(), clone, new[] { "src/a.py" }, false, null, "/usr/bin/git", null]);
            var root = (IDisposable)assembly.GetType("Confluxor.Worker.Management.PosixPrivateStorage", true)!
                .GetMethod("OpenDirectory", hidden | System.Reflection.BindingFlags.Static, [typeof(string), typeof(bool), typeof(bool)])!
                .Invoke(null, [clone, false, false])!;
            using (root)
            {
                var scratch = Directory.CreateDirectory(Path.Combine(directory, "scratch")).FullName;
                Func<CancellationToken, Task<bool>> current = _ => Task.FromResult(true);
                await (Task)capture.GetMethod("CopyGitObjectsAsync", hidden | System.Reflection.BindingFlags.Static)!
                    .Invoke(null, [policy, root, scratch, current, CancellationToken.None])!;
                Check(Directory.EnumerateFiles(Path.Combine(scratch, "objects/pack"), "*.pack").Any(), "The pack was not copied.");
            }
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(directory, true);
        }
    }

    private static async Task ProtectedChoice(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"), ("src/test_app.py", "b = 1\n"), ("src/token.py", "c = 1\n"));
        var installation = Installation(directory);
        foreach (var name in new[] { "src/test_app.py", "src/token.py" })
            await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/a.py", name]), default), name);
    }

    private static async Task ProtectedNeighbours(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"), ("src/test_app.py", "b = 1\n"), ("src/token.py", "c = 1\n"));
        var read = await Installation(directory).ReadPracticeFolder(Own(folder, ["src/a.py"]), default);
        Check(read.Read is ["src/a.py"], "Setup captured a file that the Build refuses.");
    }

    // The length of the request the Worker would really build from what setup accepted.
    private static int BuildRequestBytes(string folder, string[] read, string[] write, string instruction)
    {
        var files = read.ToImmutableDictionary(path => path,
            path => (ImmutableArray<byte>)[.. File.ReadAllBytes(Path.Combine(folder, path))], StringComparer.Ordinal);
        var digest = new string('a', 64);
        var job = new EngineeringBuildJob(Guid.NewGuid(), digest, ImmutableDictionary<string, string>.Empty.Add("repository", digest),
            files, files, ImmutableHashSet.Create("your-check"), TimeSpan.FromMinutes(2));
        var policy = new GeneratedBuildPolicy(job, write.ToImmutableHashSet(StringComparer.Ordinal))
        {
            ProposalVersion = 3, VerificationPolicyDigest = digest
        };
        var source = new EngineeringSourceBaseline(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), digest, digest);
        var prompt = (string)typeof(DockerBuildBackend).Assembly.GetType("Confluxor.Worker.Workflows.StockEngineeringCatalog", true)!
            .GetMethod("BuildIntentPrompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [policy, source, instruction, null])!;
        return Encoding.UTF8.GetByteCount(prompt);
    }

    private static async Task OneRequest(string directory)
    {
        var installation = Installation(directory);
        var large = Folder(directory, ("src/a.py", "a = 1\n"), ("src/b.py", new string('a', 40_000)), ("src/c.py", new string('a', 40_000)));
        await Refused(() => installation.ReadPracticeFolder(Own(large, ["src/a.py"]), default), "too large");
        // Some characters take six bytes in the request.
        File.WriteAllText(Path.Combine(large, "src/b.py"), new string('<', 15_000));
        File.WriteAllText(Path.Combine(large, "src/c.py"), "c = 1\n");
        await Refused(() => installation.ReadPracticeFolder(Own(large, ["src/a.py"]), default), "too large");
        foreach (var size in new[] { 40_000, 56_000, 60_000, 62_000, 63_000, 64_000, 65_000 })
        {
            File.WriteAllText(Path.Combine(large, "src/b.py"), new string('a', size));
            try
            {
                var read = await installation.ReadPracticeFolder(Own(large, ["src/a.py"]), default);
                var bytes = BuildRequestBytes(large, read.Read, ["src/a.py"], read.Request);
                Check(bytes <= 65536, $"Setup accepted a folder whose Build request is {bytes} bytes.");
            }
            catch (LocalSetupException) when (size > 56_000) { }
        }
    }

    // The exception must not reach a Worker that also lists a provider outside this Mac.
    private static async Task NoExceptionBesideARealProvider(string _)
    {
        var directory = Directory.CreateDirectory("/private/tmp/p" + Guid.NewGuid().ToString("N")[..8]).FullName;
        try
        {
            var installation = Installation(directory);
            await installation.ComposePractice(Guid.NewGuid(), Sample(), default);
            Configure(installation);

            var catalog = Read(installation, "catalog.json");
            catalog["nativeRoutes"] = new JsonArray(new JsonObject
            {
                ["id"] = "cloud", ["protocol"] = "openai-responses-v1", ["model"] = "some-model", ["authentication"] = "api-key",
                ["inputBytes"] = 4096, ["outputTokens"] = 512, ["timeoutSeconds"] = 30
            });
            var text = catalog.ToJsonString();
            File.WriteAllText(installation.FilePath("engineering/catalog.json"), text);
            var build = Read(installation, "build.json");
            build["catalog"] = Sha256(text);
            File.WriteAllText(installation.FilePath("engineering/build.json"), build.ToJsonString());
            try { Configure(installation); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("A practice Build was approved beside a real provider.");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static string Sha256(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // Configures the Build exactly as the Worker does for an isolated practice.
    private static void Configure(MacLocalInstallation installation)
    {
        var path = installation.FilePath("engineering/build.json");
        var catalog = StockEngineeringCatalog.Load(installation.FilePath("engineering/catalog.json"), null!, TimeProvider.System);
        var configure = typeof(StockEngineeringCatalog).GetMethod("ConfigureLocalBuild",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        try
        {
            configure.Invoke(catalog, [path, Sha256(File.ReadAllText(path)), null, null, null, null,
                new Confluxor.Core.ProviderRegistry(), true, false, null, true]);
        }
        catch (System.Reflection.TargetInvocationException error) when (error.InnerException is { } inner)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw();
        }
    }

    private static Task DockerInHome(string directory)
    {
        var mine = Path.Combine(directory, ".docker/bin/docker");
        Check(PracticeDocker(directory, path => path == mine) == mine, "Docker Desktop's command in the home was not found.");
        Check(PracticeDocker(directory, _ => false) is null, "A command was found where none exists.");
        return Task.CompletedTask;
    }

    private static Task ImageBeforeDocker(string directory)
    {
        var installation = Installation(directory);
        installation.practiceExists = _ => false;
        return Refused(() => installation.ComposePractice(Guid.NewGuid(), Sample("debian:latest"), default), "by digest");
    }

    // Fails when the Worker changes which names it captures and setup does not follow it.
    private static Task WorkerNames(string _)
    {
        var worker = typeof(DockerBuildBackend).Assembly.GetType("Confluxor.Worker.Workflows.LocalDirectorySourceCapture", true)!
            .GetMethod("AllowedPath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach (var path in new[] { "src/a.py", "src/pkg/__init__.py", "src/_private/a.py", "src/-a.py", "src/my file.py",
            "src/dir./a.py", "src/café.py", "src/a(1).py", "src/con/a.py", "src/a-b_c.d.py", "src/" + new string('a', 120) + ".py" })
            Check(PracticeSourcePath(path) == (bool)worker.Invoke(null, [path])!, $"Setup and the Worker disagree on {path}.");
        return Task.CompletedTask;
    }

    private static async Task UncapturableChoice(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"), ("src/pkg/__init__.py", ""));
        var installation = Installation(directory);
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/pkg/__init__.py"]), default), "src/pkg/__init__.py");
        var read = await installation.ReadPracticeFolder(Own(folder, ["src/a.py"]), default);
        Check(read.Read is ["src/a.py"], "A file the Worker would refuse was captured.");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
    }

    private static async Task Refused(Func<Task> action, string expected)
    {
        try { await action(); }
        catch (LocalSetupException error)
        {
            Check(error.Message.Contains(expected, StringComparison.Ordinal), $"Unexpected reason: {error.Message}");
            return;
        }
        throw new InvalidOperationException($"Expected a refusal mentioning '{expected}'.");
    }

    private static MacLocalInstallation Installation(string directory, string? profile = "trial")
    {
        Directory.CreateDirectory(Path.Combine(directory, "install", "profile"));
        return new(Path.Combine(directory, "install"), Path.Combine(directory, "release"), profile);
    }

    private static string Folder(string directory, params (string Path, string Text)[] files)
    {
        var folder = Path.Combine(directory, "code");
        Directory.CreateDirectory(folder);
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        return folder;
    }

    private static PracticeRequest Own(string folder, string[] write, string check = "true") =>
        new(Guid.Parse(WorkspaceId), Guid.Parse(ProjectId), folder, write, check, "");

    private static async Task Git(string folder, params string[] arguments) =>
        await PracticeTool("/usr/bin/git", default, ["-C", folder, "-c", "user.name=t", "-c", "user.email=t@localhost", .. arguments]);

    private static Task ReadsRequests(string _)
    {
        var sample = ReadPracticeRequest($"practice {WorkspaceId} {ProjectId}\n");
        Check(sample is { Folder: null } && sample.Project == Guid.Parse(ProjectId), "Sample request was not read.");
        var own = new JsonObject { ["workspace"] = WorkspaceId, ["project"] = ProjectId, ["folder"] = "/code",
            ["write"] = new JsonArray("src/a.py"), ["check"] = "make test", ["image"] = "" }.ToJsonString();
        var read = ReadPracticeRequest("practice-own " + Convert.ToBase64String(Encoding.UTF8.GetBytes(own)));
        Check(read is { Folder: "/code", Check: "make test" } && read.Write is ["src/a.py"], "Own request was not read.");
        foreach (var invalid in new[] { "", "practice", $"practice {Guid.Empty} {ProjectId}", "practice x y",
            "practice-own not-base64", "practice-own " + Convert.ToBase64String("{}"u8), "practice-own " + Convert.ToBase64String("[1]"u8) })
            Check(ReadPracticeRequest(invalid) is null, $"Accepted '{invalid}'.");
        return Task.CompletedTask;
    }

    private static Task SourcePaths(string _)
    {
        foreach (var path in new[] { "src/a.py", "src/deep/er/b.tsx", "src/c.cs" })
            Check(PracticeSourcePath(path), $"Refused {path}.");
        foreach (var path in new[] { "a.py", "lib/a.py", "src/../a.py", "src//a.py", "src/.hidden.py", "src/a.txt", "src/a\\b.py",
            "src/a\n.py", "/src/a.py", "src/" + new string('a', 240) + ".py" })
            Check(!PracticeSourcePath(path), $"Accepted {path}.");
        return Task.CompletedTask;
    }

    private static Task Offered(string directory)
    {
        var installation = Installation(directory);
        Check(installation.PracticeOffered(true), "Not offered to a fresh profile.");
        Check(!installation.PracticeOffered(false), "Offered outside rehearsal.");
        Check(!Installation(directory, null).PracticeOffered(true), "Offered to the default profile.");
        Directory.CreateDirectory(installation.FilePath("engineering"));
        File.WriteAllText(installation.FilePath("engineering/selection.json"), "{}");
        Check(!installation.PracticeOffered(true), "Offered to a configured profile.");
        File.WriteAllText(installation.FilePath("practice-incomplete"), "");
        Check(installation.PracticeOffered(true), "Not offered again after an interrupted attempt.");
        return Task.CompletedTask;
    }

    private static async Task GitFolder(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        await Git(folder, "init", "-q");
        var installation = Installation(directory);
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/a.py"]), default), "committed in Git");
        await Git(folder, "add", ".");
        await Git(folder, "commit", "-qm", "base");
        var read = await installation.ReadPracticeFolder(Own(folder, ["src/a.py"]), default);
        Check(read.Git && read.Read is ["src/a.py"], "Git folder was not captured.");
    }

    private static async Task PlainFolder(string directory)
    {
        var files = Enumerable.Range(0, 40).Select(n => ($"src/f{n:00}.cs", "class A {}\n")).ToArray();
        var folder = Folder(directory, files);
        var read = await Installation(directory).ReadPracticeFolder(Own(folder, ["src/f01.cs", "src/f00.cs"]), default);
        Check(!read.Git && read.Read.Length == 2, "More than 32 files must narrow the capture to the chosen ones.");
        var operation = JsonNode.Parse(read.Request)!["operations"]!.AsArray().Single()!;
        Check((string?)operation["utf8"] == "class A {}\n\n// Confluxor practice change\n", "Unexpected proposed content.");
        Check(File.ReadAllText(Path.Combine(folder, "src/f00.cs")) == "class A {}\n", "The folder was changed.");
    }

    private static async Task UnsafeFolders(string directory)
    {
        var installation = Installation(directory);
        var folder = Folder(directory, ("src/a.py", "a = 1\n"), ("src/big.py", new string('a', 70_000)), ("src/huge.py", new string('a', 9_000)));
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/a.py"], " "), default), "check command");
        await Refused(() => installation.ReadPracticeFolder(Own(folder, []), default), "between 1 and 32");
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/missing.py"]), default), "no longer there");
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/big.py"]), default), "64 KiB");
        File.Delete(Path.Combine(folder, "src/big.py"));
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/huge.py"]), default), "6 KiB");
        File.CreateSymbolicLink(Path.Combine(folder, "src/link.py"), Path.Combine(directory, "outside.py"));
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/link.py"]), default), "no longer there");
        await Refused(() => installation.ReadPracticeFolder(Own(Path.Combine(directory, "install"), ["src/a.py"]), default), "folder again");
        File.WriteAllText(Path.Combine(folder, ".git"), "gitdir: elsewhere\n");
        await Refused(() => installation.ReadPracticeFolder(Own(folder, ["src/a.py"]), default), "worktree");
        var empty = Directory.CreateDirectory(Path.Combine(directory, "empty")).FullName;
        await Refused(() => installation.ReadPracticeFolder(Own(empty, ["src/a.py"]), default), "src folder");
    }

    private static PracticeRequest Sample(string image = "") =>
        new(Guid.Parse(WorkspaceId), Guid.Parse(ProjectId), Image: image);

    private static Task ImageName(string directory) =>
        Refused(() => Installation(directory).ComposePractice(Guid.NewGuid(), Sample("debian:latest"), default), "by digest");

    private static JsonNode Read(MacLocalInstallation installation, string name) =>
        JsonNode.Parse(File.ReadAllText(installation.FilePath("engineering/" + name)))!;

    // The composition tests need a running Docker engine with the practice image.
    private static async Task ComposesSample(string directory)
    {
        var installation = Installation(directory);
        var setup = await installation.ComposePractice(Guid.NewGuid(), Sample(), default);
        Check(File.Exists(setup.Selection), "No selection was written.");
        Check((bool)Read(installation, "selection.json")["guardedApply"]!, "The sample allows local apply.");
        Check(!File.Exists(installation.FilePath("practice-incomplete")), "The marker remained.");
        Check(installation.PracticeSample(true)!.Contains("include-lower-bound", StringComparison.Ordinal), "No sample request.");
    }

    private static async Task ComposesOwn(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        var installation = Installation(directory);
        await installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], "test -f src/a.py"), default);
        Check(!(bool)Read(installation, "selection.json")["guardedApply"]!, "Local apply must stay off for the user's folder.");
        var source = JsonNode.Parse(File.ReadAllText(Directory.GetFiles(installation.FilePath("engineering/sources")).Single()))!;
        Check((string?)source["directory"] == folder && !(bool)source["allowGuardedDelivery"]!, "Unexpected source policy.");
        Check((string?)Read(installation, "build.json")["verification"]!["checks"]!["your-check"]![3] == "test -f src/a.py", "Check not kept.");
        Check(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 1, "The folder was changed.");
    }

    private static async Task ApplyOff(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        var installation = Installation(directory);
        Check(!installation.LocalApplyOff(true), "Nothing is set up yet.");
        await installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"]), default);
        Check(installation.LocalApplyOff(true), "The window must hear that the folder is never changed.");
        var sample = Installation(Directory.CreateDirectory(Path.Combine(directory, "second")).FullName);
        await sample.ComposePractice(Guid.NewGuid(), Sample(), default);
        Check(!sample.LocalApplyOff(true), "The sample repository allows local apply.");
    }

    private static async Task FailingCheck(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        var installation = Installation(directory);
        await Refused(() => installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], "no-such-tool --test"), default),
            "The check command failed");
        await Refused(() => installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], "no-such-tool --test"), default),
            "no-such-tool");
        Check(!Directory.Exists(installation.FilePath("engineering")), "Setup files were written for a failing check.");
        Check(!Directory.Exists(installation.FilePath("practice-check")), "The trial copy remained.");
        await installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], "test -f src/a.py"), default);
        Check(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 1, "The folder was changed.");
    }

    // Docker passes the proxies of a user's config.json into every container, passwords included.
    private static async Task NoUserDockerSettings(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        var installation = Installation(directory);
        var real = Environment.GetEnvironmentVariable("HOME");
        // A socket path has a short limit, so this home sits directly under the temporary root.
        var home = Directory.CreateDirectory("/tmp/p" + Guid.NewGuid().ToString("N")[..8]).FullName;
        // Docker may be installed only under the user's home, so the command and the sockets are linked in.
        foreach (var name in new[] { ".docker/bin/docker", ".docker/run/docker.sock", ".orbstack/run/docker.sock" })
            if (File.Exists(Path.Combine(real!, name)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(home, name))!);
                File.CreateSymbolicLink(Path.Combine(home, name), Path.Combine(real!, name));
            }
        Directory.CreateDirectory(Path.Combine(home, ".docker"));
        File.WriteAllText(Path.Combine(home, ".docker/config.json"),
            """{"proxies":{"default":{"httpProxy":"http://user:not-a-real-password@proxy.invalid:3128"}}}""");
        Environment.SetEnvironmentVariable("HOME", home);
        try
        {
            await installation.ComposePractice(Guid.NewGuid(),
                Own(folder, ["src/a.py"], "test -z \"${HTTP_PROXY:-}${http_proxy:-}\""), default);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", real);
            Directory.Delete(home, true);
        }
    }

    // Every Build refuses an image that declares a volume, and writes to one escape the workspace limit.
    private static async Task VolumeImage(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        var installation = Installation(directory);
        var real = Environment.GetEnvironmentVariable("HOME");
        var home = Directory.CreateDirectory(Path.Combine(directory, "home", ".docker", "bin")).Parent!.Parent!.FullName;
        var docker = Path.Combine(home, ".docker/bin/docker");
        var calls = Path.Combine(directory, "calls");
        File.WriteAllText(docker, $"#!/bin/sh\necho \"$*\" >> '{calls}'\ncase \"$*\" in *Volumes*) echo 1 ;; *) echo ok ;; esac\n");
        File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        installation.practiceExists = path => path == docker || path == Path.Combine(home, ".docker/run/docker.sock");
        Environment.SetEnvironmentVariable("HOME", home);
        try
        {
            await Refused(() => installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"]), default), "declares a volume");
        }
        finally { Environment.SetEnvironmentVariable("HOME", real); }
        Check(!File.ReadLines(calls).Any(line => line.Contains(" run ", StringComparison.Ordinal)), "The image was still run.");
    }

    // The chosen folder has its own Git settings, which must not start a program on the Mac.
    private static async Task NoFileMonitor(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        await Git(folder, "init", "-q");
        await Git(folder, "add", ".");
        await Git(folder, "commit", "-qm", "base");
        var (program, ran) = Program(directory);
        await Git(folder, "config", "core.fsmonitor", program);
        await Installation(directory).ReadPracticeFolder(Own(folder, ["src/a.py"]), default);
        Check(!File.Exists(ran), "The folder's file monitor ran.");
    }

    // A missing object in a partial clone makes Git fetch it, through a command the folder chooses.
    private static async Task NoLazyFetch(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"), ("keep/k.txt", "k\n"));
        await Git(folder, "init", "-q");
        await Git(folder, "add", ".");
        await Git(folder, "commit", "-qm", "base");
        var tree = await PracticeTool("/usr/bin/git", default, "-C", folder, "rev-parse", "HEAD:src");
        await Git(folder, "sparse-checkout", "set", "--cone", "--sparse-index", "keep");
        var (program, ran) = Program(directory);
        foreach (var (name, value) in new[] { ("core.repositoryformatversion", "1"), ("extensions.partialclone", "origin"),
            ("remote.origin.url", folder), ("remote.origin.promisor", "true"), ("remote.origin.uploadpack", program) })
            await Git(folder, "config", name, value);
        File.Delete(Path.Combine(folder, ".git", "objects", tree[..2], tree[2..]));
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        File.WriteAllText(Path.Combine(folder, "src/a.py"), "a = 1\n");
        try { await Installation(directory).ReadPracticeFolder(Own(folder, ["src/a.py"]), default); }
        catch (LocalSetupException) { }
        Check(!File.Exists(ran), "The folder's upload command ran.");
    }

    // A harmless program that only records that it was started.
    private static (string Path, string Ran) Program(string directory)
    {
        var program = Path.Combine(directory, "program");
        var ran = Path.Combine(directory, "ran");
        File.WriteAllText(program, $"#!/bin/sh\n: > '{ran}'\nexit 1\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (program, ran);
    }

    // A Build runs read-only as an unprivileged user, so a check that needs more must be refused at setup.
    private static async Task ReadOnlyCheck(string directory)
    {
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        var installation = Installation(directory);
        foreach (var check in new[] { "echo x > /tmp/probe", "test \"$(id -u)\" = 0" })
            await Refused(() => installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], check), default),
                "The check command failed");
        await installation.ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], "test -f src/a.py && echo x > src/out"), default);
        Check(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 1, "The folder was changed.");
    }

    // Fails when the Build launcher changes a rule and the trial does not follow it.
    private static Task SameRulesAsBuild(string _)
    {
        var build = DockerBuildBackend.LaunchArguments("image", "name", 30, ["/bin/sh", "-eu", "-c", "make test"]);
        var trial = PracticeCheckArguments("image", "name", "make test");
        Check(trial.SequenceEqual(["run", "--rm", .. build.Skip(2)]), "The trial differs: " + string.Join(' ', trial));
        return Task.CompletedTask;
    }

    private static async Task Resumes(string directory)
    {
        var installation = Installation(directory);
        Directory.CreateDirectory(installation.FilePath("engineering"));
        File.WriteAllText(installation.FilePath("engineering/catalog.json"), "half written");
        File.WriteAllText(installation.FilePath("practice-incomplete"), "");
        await installation.ComposePractice(Guid.NewGuid(), Sample(), default);
        Check(Read(installation, "catalog.json")["version"] is not null, "The attempt was not replaced.");
    }

    private static async Task Preserves(string directory)
    {
        var installation = Installation(directory);
        Directory.CreateDirectory(installation.FilePath("engineering"));
        File.WriteAllText(installation.FilePath("engineering/catalog.json"), "operator file");
        await Refused(() => installation.ComposePractice(Guid.NewGuid(), Sample(), default), "already holds");
        Check(File.ReadAllText(installation.FilePath("engineering/catalog.json")) == "operator file", "A file was replaced.");
    }

    private static string Note(MacLocalInstallation installation)
    {
        var note = installation.FilePath("engineering/notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(note)!);
        File.WriteAllText(note, "mine");
        return note;
    }

    // Runs a setup the way the window asks for it, including what happens to the files when it fails.
    private static async Task<bool> Requested(MacLocalInstallation installation, PracticeRequest request)
    {
        installation.practiceRequest = request;
        Task<bool>? setup = null;
        installation.ComposeRequestedPractice(Guid.NewGuid(), default, ref setup);
        return await setup!;
    }

    private static async Task KeepsHandMadeFiles(string directory)
    {
        var installation = Installation(directory);
        var note = Note(installation);
        Check(await Requested(installation, Sample("debian:latest")), "The setup did not fail.");
        Check(File.Exists(note), "A hand-made file was deleted.");
    }

    private static async Task RemovesOwnFiles(string directory)
    {
        var installation = Installation(directory);
        var note = Note(installation);
        var engineering = installation.FilePath("engineering");
        var mode = File.GetUnixFileMode(engineering);
        File.SetUnixFileMode(engineering, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { Check(await Requested(installation, Sample()), "The setup did not fail."); }
        finally { File.SetUnixFileMode(engineering, mode); }
        Check(File.Exists(note), "A hand-made file was deleted.");
        Check(!File.Exists(installation.FilePath("practice-incomplete")), "The marker remained after a handled failure.");
    }

    private static async Task KeepsAfterInterruption(string directory)
    {
        var installation = Installation(directory);
        var note = Note(installation);
        File.WriteAllText(installation.FilePath("engineering/catalog.json"), "half written");
        File.WriteAllText(installation.FilePath("practice-incomplete"), "");
        await installation.ComposePractice(Guid.NewGuid(), Sample(), default);
        Check(File.Exists(note), "A hand-made file was deleted.");
        Check(Read(installation, "catalog.json")["version"] is not null, "The attempt was not replaced.");
    }

    private static async Task RefusesOccupiedNames(string directory)
    {
        var installation = Installation(directory);
        var mine = installation.FilePath("engineering/demo/mine.py");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "mine");
        await Refused(() => installation.ComposePractice(Guid.NewGuid(), Sample(), default), "already holds");
        Check(File.Exists(mine), "A hand-made file was deleted.");
    }

    // The code profile is saved through the client, so without one the setup would end with nothing to run.
    private static async Task NoClient(string directory)
    {
        var installation = Installation(directory);
        installation.practiceExists = _ => false;
        installation.TakePracticeAnswer($"practice {Guid.NewGuid():D} {Guid.NewGuid():D}");
        Task<bool>? setup = null;
        installation.ComposeRequestedPractice(Guid.NewGuid(), default, ref setup);
        Check(await setup!, "The window was not reopened.");
        Check(installation.practiceError?.Contains("command line client") == true, $"Unexpected reason: {installation.practiceError}");
        Check(!File.Exists(installation.FilePath("engineering/selection.json")), "Settings were written.");
    }

    // The packages install the client apart from the runtime.
    private static Task InstalledClient(string directory)
    {
        const string packaged = "/usr/local/lib/confluxor/cli/confluxor";
        var installation = Installation(directory);
        installation.practiceExists = path => path == packaged;
        Check(installation.PracticeClient() == packaged, $"Found {installation.PracticeClient() ?? "nothing"}.");
        var beside = Path.Combine(directory, "cli", "confluxor");
        installation.practiceExists = path => path == beside || path == packaged;
        Check(installation.PracticeClient() == beside, "The client beside the runtime was not preferred.");
        return Task.CompletedTask;
    }

    // The window no longer holds the profile, so the setup that follows it must.
    private static async Task HoldsWhileWriting(string directory)
    {
        var installation = Installation(directory);
        var marker = Path.Combine(directory, "install", "installation");
        bool Free()
        {
            try { using var held = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; }
            catch (IOException) { return false; }
        }
        var held = false;
        installation.practiceExists = _ => { held |= !Free(); return false; };
        await Requested(installation, Sample());
        Check(held, "The profile was not held during the setup.");
        Check(Free(), "The profile stayed held after the setup.");
    }

    // A Build uses the local socket, so the setup must not follow a Docker context that points elsewhere.
    private static async Task IgnoresTheActiveContext(string directory)
    {
        var real = Environment.GetEnvironmentVariable("HOME")!;
        var sockets = new[] { ".docker/run/docker.sock", ".orbstack/run/docker.sock" };
        // A socket path has a short limit, so this home sits directly under the temporary root.
        var home = Directory.CreateDirectory("/tmp/p" + Guid.NewGuid().ToString("N")[..8]).FullName;
        foreach (var socket in sockets.Where(name => File.Exists(Path.Combine(real, name))))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(home, socket))!);
            File.CreateSymbolicLink(Path.Combine(home, socket), Path.Combine(real, socket));
        }
        var command = Path.Combine(real, ".docker/bin/docker");
        if (File.Exists(command))
        {
            Directory.CreateDirectory(Path.Combine(home, ".docker/bin"));
            File.CreateSymbolicLink(Path.Combine(home, ".docker/bin/docker"), command);
        }
        Directory.CreateDirectory(Path.Combine(home, ".docker"));
        File.WriteAllText(Path.Combine(home, ".docker/config.json"), """{"currentContext":"elsewhere"}""");
        var folder = Folder(directory, ("src/a.py", "a = 1\n"));
        Environment.SetEnvironmentVariable("HOME", home);
        try { await Installation(directory).ComposePractice(Guid.NewGuid(), Own(folder, ["src/a.py"], "test -f src/a.py"), default); }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", real);
            Directory.Delete(home, true);
        }
    }
}
