using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Confluxor.Core.Workflows;

namespace Confluxor.Host;

// A practice run for a rehearsal profile: offline provider, no spending, a built-in sample repository.
// The portal supplies only the workspace and project identifiers; every path and command is fixed here.
internal sealed partial class MacLocalInstallation
{
    private const string PracticeImage = "debian@sha256:e67eeead736ff7bbe258ef088bff683635c561b1fcfefad0806c1df4ab49ce0e";
    private const string PracticeSource = "def in_range(value, lower, upper):\n    return lower < value < upper\n";

    private PracticeRequest? practiceRequest;
    private PracticeSetup? practiceReady;
    private string? practiceError;
    private PracticeRequest? practiceDraft;

    private sealed record PracticeSetup(string Selection, string Pin, Guid Project, Guid Policy);
    // Folder, Write and Check are absent for the built-in sample repository.
    private sealed record PracticeRequest(Guid Workspace, Guid Project, string? Folder = null, string[]? Write = null,
        string? Check = null, string? Image = null);

    private bool PracticeOffered(bool rehearsal) =>
        rehearsal && profileName is not null &&
        (!File.Exists(FilePath("engineering/selection.json")) || File.Exists(FilePath("practice-incomplete")));

    partial void AddPracticeArguments(bool rehearsal, Collection<string> arguments, ref bool answers)
    {
        if (PracticeSample(rehearsal) is { } sample)
        {
            arguments.Add("--sample");
            arguments.Add(sample);
        }
        if (LocalApplyOff(rehearsal)) arguments.Add("--no-apply");
        if (practiceError is not null)
        {
            arguments.Add("--setup-error");
            arguments.Add(practiceError);
        }
        if (practiceDraft is { } draft)
        {
            arguments.Add("--draft");
            arguments.Add(new JsonObject
            {
                ["folder"] = draft.Folder, ["write"] = new JsonArray([.. draft.Write!.Select(path => (JsonNode)path!)]),
                ["check"] = draft.Check, ["image"] = draft.Image
            }.ToJsonString());
        }
        answers = PracticeOffered(rehearsal);
        if (answers) arguments.Add("--practice");
    }

    private string? practiceRefusal;

    partial void TakePracticeAnswer(string output)
    {
        practiceRequest = ReadPracticeRequest(output);
        // The code profile is saved through the client once the service runs, so ask for it before writing anything.
        practiceRefusal = practiceRequest is not null && PracticeClient() is null
            ? "A practice run needs the Confluxor command line client. Install the confluxor-cli package, then set up the practice run again."
            : null;
    }

    // The client beside the runtime, or the one the macOS client package installs.
    private string? PracticeClient() =>
        new[] { Path.GetFullPath(Path.Combine(release, "..", "cli", "confluxor")), "/usr/local/lib/confluxor/cli/confluxor" }
            .FirstOrDefault(practiceExists);

    partial void ComposeRequestedPractice(Guid deployment, CancellationToken token, ref Task<bool>? setup)
    {
        if (practiceRequest is not { } request || !OperatingSystem.IsMacOS()) return;
        practiceRequest = null;
        setup = Compose();

        [System.Runtime.Versioning.SupportedOSPlatform("macos")]
        async Task<bool> Compose()
        {
            try
            {
                if (practiceRefusal is { } refusal) throw new LocalSetupException(refusal);
                // The window no longer holds the profile, so keep other commands out while its files are written.
                using var held = HoldInstallation();
                practiceReady = await ComposePractice(deployment, request, token);
                practiceError = null;
                practiceDraft = null;
                return false;
            }
            catch (Exception error) when (error is LocalSetupException or IOException or UnauthorizedAccessException)
            {
                // Show the reason in the window the user came from, and let them correct it.
                practiceError = error is LocalSetupException ? error.Message
                    : "Confluxor could not read your folder or write its settings. Check the folder permissions and try again.";
                practiceDraft = request.Folder is null ? null : request;
                Console.Error.WriteLine(practiceError);
                return true;
            }
        }
    }

    partial void TakePracticeRestart(ref string[]? start, ref Func<CancellationToken, Task>? afterStart)
    {
        if (practiceReady is not { } practice) return;
        practiceReady = null;
        start = ["start", "--engineering-profile", practice.Selection, "--sha256", practice.Pin];
        afterStart = token => SavePracticeProfile(practice, token);
    }

    // The offline provider answers only this directive, so the window sends it whatever the user writes.
    private string? PracticeSample(bool rehearsal) =>
        rehearsal && profileName is not null && File.Exists(FilePath("engineering/practice-request.json"))
            ? File.ReadAllText(FilePath("engineering/practice-request.json"))
            : null;

    // A practice run on the user's folder never writes into it, so the window asks for no apply approval.
    private bool LocalApplyOff(bool rehearsal) =>
        PracticeSample(rehearsal) is not null && File.Exists(FilePath("engineering/selection.json")) &&
        JsonNode.Parse(File.ReadAllText(FilePath("engineering/selection.json")))?["guardedApply"] is JsonValue apply &&
        !apply.GetValue<bool>();

    private static PracticeRequest? ReadPracticeRequest(string output)
    {
        var parts = output.Trim().Split(' ');
        if (parts is ["practice", var workspace, var project])
            return Guid.TryParseExact(workspace, "D", out var w) && Guid.TryParseExact(project, "D", out var p) &&
                w != Guid.Empty && p != Guid.Empty ? new(w, p) : null;
        if (parts is not ["practice-own", var encoded]) return null;
        try
        {
            var value = JsonNode.Parse(Convert.FromBase64String(encoded))!.AsObject();
            if (!Guid.TryParse((string?)value["workspace"], out var w) || !Guid.TryParse((string?)value["project"], out var p) ||
                (string?)value["folder"] is not { Length: > 1 } folder || (string?)value["check"] is not { } check ||
                value["write"] is not JsonArray write) return null;
            return new(w, p, folder, [.. write.Select(item => (string)item!)], check, (string?)value["image"]);
        }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // Replaced by checks that need a Mac without Docker.
    private Func<string, bool> practiceExists = File.Exists;

    private static string? PracticeDocker(string home, Func<string, bool> exists) =>
        new[] { "/usr/local/bin/docker", "/opt/homebrew/bin/docker", Path.Combine(home, ".docker/bin/docker") }.FirstOrDefault(exists);

    private static string? PracticeSocket(string home, Func<string, bool> exists) =>
        new[] { Path.Combine(home, ".docker/run/docker.sock"), Path.Combine(home, ".orbstack/run/docker.sock"), "/var/run/docker.sock" }
            .FirstOrDefault(exists);

    private static bool PracticeSourcePath(string path) =>
        path.Length <= 240 && path.StartsWith("src/", StringComparison.Ordinal) &&
        path.Split('/').All(CapturableName) &&
        Path.GetExtension(path) is ".py" or ".cs" or ".go" or ".rs" or ".java" or ".js" or ".ts" or ".tsx" or ".jsx" or
            ".cpp" or ".c" or ".h" or ".hpp";

    // The Worker captures only these names, so setup must not accept others: the setup cannot be edited afterwards.
    private static bool CapturableName(string part) =>
        part is { Length: > 0 and <= 100 } && char.IsAsciiLetterOrDigit(part[0]) && part[^1] != '.' &&
        part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') &&
        part.ToLowerInvariant() is var name && name is not ("secrets.json" or "credentials.json" or "id_ed25519" or "id_rsa"
            or "con" or "prn" or "nul" or "aux") && Path.GetExtension(name) is not (".pem" or ".key" or ".pfx" or ".p12");

    // The user's own folder: which files are captured, how, and the sample change the offline provider will propose.
    private async Task<(string[] Read, bool Git, string Request)> ReadPracticeFolder(PracticeRequest request, CancellationToken token)
    {
        var folder = request.Folder!;
        if (!Directory.Exists(folder) || (folder + "/").StartsWith(root + "/", StringComparison.Ordinal))
            throw new LocalSetupException("Choose your project folder again.");
        var write = request.Write!;
        if (write.FirstOrDefault(path => path.StartsWith("src/", StringComparison.Ordinal) && !path.Split('/').All(CapturableName)) is { } name)
            throw new LocalSetupException($"Confluxor cannot capture {name}. Every part of a name must start with a letter or digit " +
                "and use only letters, digits, dots, dashes and underscores.");
        if (write.Length is 0 or > 32 || !write.All(PracticeSourcePath) || write.Distinct(StringComparer.OrdinalIgnoreCase).Count() != write.Length)
            throw new LocalSetupException("Choose between 1 and 32 code files under src.");
        if (write.FirstOrDefault(path => !GeneratedBuildPolicy.IsSourcePath(path)) is { } refused)
            throw new LocalSetupException($"A Build never changes {refused}: names that look like tests, checks, secrets or " +
                "build tooling are protected. Choose other files.");
        if (string.IsNullOrWhiteSpace(request.Check) || request.Check.Length > 1000 || request.Check.Contains('\0'))
            throw new LocalSetupException("Enter a check command of up to 1000 characters.");
        if (!Directory.Exists(Path.Combine(folder, "src")))
            throw new LocalSetupException("The folder needs its code under a src folder.");
        if (File.Exists(Path.Combine(folder, ".git")))
            throw new LocalSetupException("Choose the main checkout of your repository, not a Git worktree.");
        var git = Directory.Exists(Path.Combine(folder, ".git"));
        // The folder's own Git settings must not start a program here, so its file monitor is off.
        var listed = git
            ? (await PracticeTool("/usr/bin/git", token, "-C", folder, "-c", "core.quotePath=false", "-c", "core.fsmonitor=false",
                "ls-files", "--", "src"))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : Directory.EnumerateFiles(Path.Combine(folder, "src"), "*", new EnumerationOptions { RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden })
                .Select(path => Path.GetRelativePath(folder, path)).ToArray();
        // The Build refuses a snapshot that holds a protected name, so such files are left out.
        var eligible = listed.Where(path => PracticeSourcePath(path) && GeneratedBuildPolicy.IsSourcePath(path))
            .Order(StringComparer.Ordinal).ToArray();
        if (write.Except(eligible, StringComparer.Ordinal).Any())
            throw new LocalSetupException(git ? "Every chosen file must be committed in Git." : "A chosen file is no longer there.");
        var read = eligible.Length <= 32 ? eligible : write;
        if (read.Any(path => new FileInfo(Path.Combine(folder, path)) is not { Exists: true, LinkTarget: null } file || file.Length > 65536))
            throw new LocalSetupException("Each file must be an ordinary file of at most 64 KiB.");
        foreach (var path in write.OrderBy(path => new FileInfo(Path.Combine(folder, path)).Length))
        {
            var text = File.ReadAllText(Path.Combine(folder, path));
            if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) continue;
            var comment = Path.GetExtension(path) == ".py" ? "#" : "//";
            var directive = new JsonObject
            {
                ["operations"] = new JsonArray(new JsonObject { ["path"] = path, ["utf8"] = $"{text}\n{comment} Confluxor practice change\n" })
            }.ToJsonString();
            if (Encoding.UTF8.GetByteCount(directive) > 8192) continue;
            RequireOneBuildRequest(folder, read, write, directive);
            return (read, git, directive);
        }
        throw new LocalSetupException("A practice run needs one editable text file smaller than about 6 KiB.");
    }

    // A Build sends every captured file in one request of at most 64 KiB, so a larger folder is refused before anything is saved.
    private static void RequireOneBuildRequest(string folder, string[] read, string[] write, string directive)
    {
        var request = new JsonObject
        {
            ["writable"] = new JsonArray([.. write.Select(path => (JsonNode)new JsonObject
                { ["path"] = path, ["beforeSha256"] = new string('0', 64) })]),
            ["task"] = new JsonObject
            {
                ["description"] = directive,
                ["files"] = new JsonArray([.. read.Select(path => (JsonNode)new JsonObject
                    { ["path"] = path, ["text"] = File.ReadAllText(Path.Combine(folder, path)) })])
            }
        }.ToJsonString();
        // The rest of the request is a few hundred bytes of identifiers.
        if (Encoding.UTF8.GetByteCount(request) > 65536 - 1024)
            throw new LocalSetupException("The code under src is too large for one practice Build, which takes about 60 KiB " +
                "altogether. Choose a smaller project folder.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private async Task<PracticeSetup> ComposePractice(Guid installation, PracticeRequest request, CancellationToken token)
    {
        var (workspace, project) = (request.Workspace, request.Project);
        var image = string.IsNullOrWhiteSpace(request.Image) ? PracticeImage : request.Image.Trim();
        if (image.Split("@sha256:") is not [{ Length: > 0 }, { Length: 64 }] || image.StartsWith('-') || image.Any(char.IsWhiteSpace))
            throw new LocalSetupException("Name the container image by digest: name@sha256:...");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var docker = PracticeDocker(home, practiceExists)
            ?? throw new LocalSetupException("A practice run needs Docker. Install and start it, then try again.");
        var socket = PracticeSocket(home, practiceExists)
            ?? throw new LocalSetupException("Docker is not running. Start it, then try again.");
        // The Build uses this socket, so the setup asks the same engine whatever Docker context is active.
        var daemon = "unix://" + socket;
        string engine;
        try { engine = await PracticeTool(docker, token, "--host", daemon, "info", "--format", "{{.ID}}"); }
        catch (LocalSetupException) { throw new LocalSetupException("Docker is not running. Start it, then try again."); }
        try { await PracticeTool(docker, token, "--host", daemon, "image", "inspect", "--format", "{{.Id}}", image); }
        catch (LocalSetupException)
        {
            throw new LocalSetupException($"The container image is not on this Mac. Run: docker pull {image}");
        }
        // A Build refuses such an image, and a volume is writable space outside the workspace limit.
        if (await PracticeTool(docker, token, "--host", daemon, "image", "inspect", "--format",
                "{{if .Config}}{{with index .Config \"Volumes\"}}{{len .}}{{else}}0{{end}}{{end}}", image) != "0")
            throw new LocalSetupException("The container image declares a volume, which a Build refuses. Choose another image.");
        var own = request.Folder is null ? default((string[] Read, bool Git, string Request)?) : await ReadPracticeFolder(request, token);

        if (own is { } chosen) await TryPracticeCheck(docker, daemon, image, request.Folder!, chosen.Read, request.Check!, token);

        var engineering = FilePath("engineering");
        // An attempt that was interrupted leaves this marker; only then are its half-written files replaced.
        var incomplete = FilePath("practice-incomplete");
        if (File.Exists(incomplete)) RemovePracticeAttempt();
        if (PracticeEntries.Any(name => Path.Exists(Path.Combine(engineering, name))))
            throw new LocalSetupException("This profile already holds engineering files. Use a new profile for a practice run.");
        WritePrivate(incomplete, "");
        try
        {
            return await WritePracticeFiles(installation, request, own, docker, socket, image, engine, token);
        }
        catch
        {
            RemovePracticeAttempt();
            throw;
        }
    }

    // Everything a practice setup writes into the engineering folder. Nothing else there is ever removed.
    private static readonly string[] PracticeEntries =
    [
        "sources", "artifacts", "docker-config", "docker-owner", "outcomes", "demo", "demo-git", "repo.git", "catalog.json",
        "build.json", "profiles.json", "provisioning.json", "selection.json", "practice-request.json"
    ];

    // Only called while the marker says these entries belong to a practice setup.
    private void RemovePracticeAttempt()
    {
        var engineering = FilePath("engineering");
        foreach (var path in PracticeEntries.Select(name => Path.Combine(engineering, name)))
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        if (Directory.Exists(engineering) && !Directory.EnumerateFileSystemEntries(engineering).Any()) Directory.Delete(engineering);
        File.Delete(FilePath("practice-incomplete"));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private async Task<PracticeSetup> WritePracticeFiles(Guid installation, PracticeRequest request,
        (string[] Read, bool Git, string Request)? own, string docker, string socket, string image, string engine,
        CancellationToken token)
    {
        var (workspace, project) = (request.Workspace, request.Project);
        var engineering = FilePath("engineering");
        foreach (var directory in new[] { "", "sources", "artifacts", "docker-config", "docker-owner", "outcomes", "demo", "demo/src", "demo-git", "demo-git/src" })
            Directory.CreateDirectory(Path.Combine(engineering, directory), PrivateDirectory);
        string At(string name) => Path.Combine(engineering, name);
        WritePrivate(At("demo/src/range.py"), PracticeSource);
        WritePrivate(At("demo-git/src/range.py"), PracticeSource);
        var work = At("demo-git");
        await PracticeTool("/usr/bin/git", token, "init", "-q", work);
        await PracticeTool("/usr/bin/git", token, "-C", work, "add", "src/range.py");
        await PracticeTool("/usr/bin/git", token, "-C", work, "-c", "user.name=Practice", "-c", "user.email=practice@localhost",
            "commit", "-q", "-m", "base");
        var baseRevision = await PracticeTool("/usr/bin/git", token, "-C", work, "rev-parse", "HEAD");
        await PracticeTool("/usr/bin/git", token, "clone", "-q", "--bare", work, At("repo.git"));

        string Write(string name, JsonObject value)
        {
            var text = value.ToJsonString();
            WritePrivate(At(name), text);
            return Sha(text);
        }
        static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        static JsonArray Strings(params string[] values) => new([.. values.Select(value => (JsonNode)JsonValue.Create(value))]);
        static JsonObject Case(int value, bool expected) => new() { ["value"] = value, ["lower"] = 1, ["upper"] = 3, ["expected"] = expected };

        var repository = Guid.NewGuid();
        var policy = Guid.NewGuid();
        var catalog = Write("catalog.json", new()
        {
            ["version"] = 2, ["profile"] = "offline-rehearsal", ["workspace"] = workspace.ToString("D"),
            ["connection"] = Guid.NewGuid().ToString("D"), ["container"] = "practice/sample", ["repository"] = "sample",
            ["bareRepository"] = At("repo.git"), ["gitExecutable"] = "/usr/bin/git", ["baseRevision"] = baseRevision,
            ["readPaths"] = Strings("src/range.py"), ["writablePaths"] = Strings("src/range.py"),
            ["checks"] = Strings("python-range-cases"),
            ["pythonRangeCheck"] = new JsonObject
            {
                ["path"] = "src/range.py", ["function"] = "in_range",
                ["cases"] = new JsonArray(Case(1, true), Case(2, true), Case(4, false))
            },
            ["outputDirectory"] = At("outcomes")
        });
        var policySource = new JsonObject
        {
            ["version"] = 1, ["repository"] = repository.ToString("D"), ["directory"] = request.Folder ?? At("demo"),
            ["files"] = Strings(own?.Read ?? ["src/range.py"]),
            // A practice change is never written into the user's own folder.
            ["allowGuardedDelivery"] = own is null
        };
        if (own is { Git: true }) policySource["gitExecutable"] = "/usr/bin/git";
        var source = policySource.ToJsonString();
        var sourcePin = Sha(source);
        WritePrivate(At($"sources/{sourcePin}.json"), source);
        var build = Write("build.json", new()
        {
            ["version"] = 2, ["catalog"] = catalog, ["recipient"] = "offline-rehearsal",
            ["model"] = "deterministic-rehearsal-v1", ["funding"] = "local", ["maximumUsd"] = 0,
            ["writablePaths"] = Strings(request.Write ?? ["src/range.py"]),
            ["verification"] = new JsonObject
            {
                ["backend"] = "docker", ["dockerExecutable"] = docker, ["dockerSocket"] = socket,
                ["dockerConfigDirectory"] = At("docker-config"), ["image"] = image,
                ["checks"] = own is null
                    ? new JsonObject { ["settings-present"] = Strings("/bin/sh", "-eu", "-c", "grep -q \"lower <= value\" src/range.py") }
                    : new JsonObject { ["your-check"] = Strings("/bin/sh", "-eu", "-c", request.Check!) },
                ["containmentApproved"] = false, ["offlinePracticeOnly"] = true, ["ownershipDirectory"] = At("docker-owner"),
                ["engineId"] = engine
            }
        });
        var profiles = Write("profiles.json", new()
        {
            ["version"] = 1,
            ["policies"] = new JsonArray(new JsonObject
            {
                ["id"] = policy.ToString("D"), ["workspace"] = workspace.ToString("D"), ["project"] = project.ToString("D"),
                ["repository"] = repository.ToString("D"), ["sourceKind"] = own is { Git: true } ? "local-git" : "local-directory",
                ["sourcePolicy"] = sourcePin,
                ["executionPolicy"] = build, ["principals"] = Strings(installation.ToString("D"))
            })
        });
        var capacity = new JsonArray();
        foreach (var (scope, scopeId) in new (string, string?)[] { ("Global", null), ("Provider", "offline-rehearsal") })
            foreach (var (kind, limit) in new[] { ("ConcurrentExecutions", 1), ("OutputTokens", 40960) })
                capacity.Add((JsonNode)new JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString("D"), ["scope"] = scope, ["scopeId"] = scopeId,
                    ["resource"] = new JsonObject { ["kind"] = kind }, ["limit"] = limit
                });
        var provisioning = Write("provisioning.json", new()
        {
            ["version"] = 1, ["installation"] = installation.ToString("D"), ["workspace"] = workspace.ToString("D"),
            ["operation"] = Guid.NewGuid().ToString("D"), ["memberUsd"] = 0,
            ["providers"] = new JsonArray(new JsonObject { ["id"] = "offline-rehearsal", ["funding"] = "Local" }),
            ["capacity"] = capacity
        });
        var selection = Write("selection.json", new()
        {
            ["version"] = 1, ["installation"] = installation.ToString("D"), ["admission"] = true, ["dispatch"] = true,
            ["guardedApply"] = own is null, ["catalogSha256"] = catalog, ["profilePolicySha256"] = profiles,
            ["localBuildSha256"] = build, ["provisioningSha256"] = provisioning
        });
        WritePrivate(At("practice-request.json"),
            own?.Request ?? """{"operation":"include-lower-bound","path":"src/range.py","function":"in_range"}""");
        File.Delete(FilePath("practice-incomplete"));
        return new(At("selection.json"), selection, project, policy);
    }

    // The code profile is a project record, so it is saved through the local client once the service runs.
    private async Task SavePracticeProfile(PracticeSetup practice, CancellationToken token)
    {
        var saved = PracticeClient() is { } client && (await Process(client,
            ["local", .. profileName is null ? Array.Empty<string>() : ["--profile", profileName],
                "project", "save-profile", practice.Project.ToString("D"), "new", "0", "practice",
                practice.Policy.ToString("D"), Guid.NewGuid().ToString("D")],
            token, environment: new() { ["DOTNET_ROOT"] = Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "" })).Item1 == 0;
        Console.WriteLine(saved ? "The practice code profile is ready."
            : $"Create a code profile in project settings with the policy identifier {practice.Policy:D}.");
    }

    // The Build launcher's limits. The host does not reference the Worker, so a host test keeps the two identical.
    private const int PracticeCheckSeconds = 30;
    private const string PracticeBootstrap = """
        umask 077
        /bin/tar -xf - --no-same-owner --no-same-permissions || exit 125
        exec "$@"
        """;

    private static string[] PracticeCheckArguments(string image, string name, string check) =>
        ["run", "--rm", "--name", name, "--interactive", "--pull=never", "--network=none", "--read-only",
         "--cap-drop=ALL", "--security-opt=no-new-privileges", "--user=65532:65532", "--pids-limit=64",
         "--memory=512m", "--memory-swap=512m", "--cpus=1", "--no-healthcheck", "--log-driver=none", "--restart=no",
         "--ipc=none", "--ulimit=core=0", "--env=HOME=/workspace", "--env=TMPDIR=/workspace",
         "--tmpfs=/workspace:rw,nosuid,nodev,size=64m,mode=0700,uid=65532,gid=65532", "--workdir=/workspace",
         "--entrypoint=/usr/bin/timeout", image, "--signal=KILL", $"{PracticeCheckSeconds}s", "/bin/sh", "-ec",
         PracticeBootstrap, "confluxor-check", "/bin/sh", "-eu", "-c", check];

    // A check that already fails would refuse every Build, and it cannot be changed after setup, so it is tried first.
    // As in a Build, the container gets a copy of the files on its input and no folder of this Mac.
    private static async Task TryPracticeCheck(string docker, string daemon, string image, string folder, string[] files, string check,
        CancellationToken token)
    {
        var name = "confluxor-practice-check-" + Guid.NewGuid().ToString("N");
        // As in a Build, Docker reads an empty private configuration: a user's own one can pass secrets into the container.
        var configuration = Directory.CreateTempSubdirectory("confluxor-practice-docker-").FullName;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(PracticeCheckSeconds + 30));
        var start = new System.Diagnostics.ProcessStartInfo(docker)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        string[] connection = ["--config", configuration, "--host", daemon];
        string[] arguments = [.. connection, .. PracticeCheckArguments(image, name, check)];
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new LocalSetupException("Docker is not running. Start it, then try again.");
        try
        {
            var output = PracticeOutput(process.StandardOutput, deadline.Token);
            var errors = PracticeOutput(process.StandardError, deadline.Token);
            try
            {
                await using var input = process.StandardInput.BaseStream;
                await using var archive = new System.Formats.Tar.TarWriter(input, System.Formats.Tar.TarEntryFormat.Pax, leaveOpen: true);
                foreach (var file in files.Order(StringComparer.Ordinal))
                {
                    using var content = new MemoryStream(await File.ReadAllBytesAsync(Path.Combine(folder, file), deadline.Token));
                    await archive.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, file)
                    {
                        DataStream = content
                    }, deadline.Token);
                }
            }
            // The container may end before reading everything; its exit code says why.
            catch (IOException) { }
            await process.WaitForExitAsync(deadline.Token);
            var said = string.Join(' ', (await output + " " + await errors).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (process.ExitCode == 0) return;
            throw new LocalSetupException("The check command failed: " +
                (said.Length > 0 ? said[Math.Max(0, said.Length - 300)..]
                    : process.ExitCode == 137 ? $"it did not finish within {PracticeCheckSeconds} seconds."
                    : $"it ended with exit code {process.ExitCode} and printed nothing."));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new LocalSetupException($"The check command failed: it did not finish within {PracticeCheckSeconds} seconds.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            // Only needed after a timeout; a finished container has already removed itself.
            await Process(docker, [.. connection, "rm", "--force", name], CancellationToken.None, environment: []);
            Directory.Delete(configuration, true);
        }
    }

    // Only the end of the output is kept, however much the check prints.
    private static async Task<string> PracticeOutput(StreamReader reader, CancellationToken token)
    {
        var tail = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > 8192) tail.Remove(0, tail.Length - 4096);
        }
        return tail.ToString();
    }

    private static async Task<string> PracticeTool(string executable, CancellationToken token, params string[] arguments)
    {
        var (code, output) = await Process(executable, arguments, token, environment: new()
        {
            ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1",
            // A partial clone would otherwise fetch a missing object through a command its own settings name.
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["HOME"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        });
        return code == 0 ? output.Trim() : throw new LocalSetupException("A practice setup tool failed. Nothing was enabled.");
    }
}
