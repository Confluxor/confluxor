using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS() || args is not [var root] ||
    !Path.IsPathFullyQualified(root) || !root.StartsWith("/private/tmp/confluxor-installed-executor-", StringComparison.Ordinal))
    return 2;

using var configuration = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "probe.json")),
    new() { AllowDuplicateProperties = false });
string Field(string key) => configuration.RootElement.GetProperty(key).GetString()!;
const string installed = "/Applications/Confluxor";
RequireInstalled(typeof(DockerBuildBackend).Assembly.Location, "Confluxor.Worker.dll", Field("workerSha256"));
RequireInstalled(typeof(EngineeringBuildJob).Assembly.Location, "Confluxor.Core.dll", Field("coreSha256"));

var owner = Directory.CreateDirectory(Path.Combine(root, "ownership"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var hostCanary = Path.Combine(root, "host-only-canary.txt");
await File.WriteAllTextAsync(hostCanary, "synthetic isolated host canary");
const string name = "cannot-elevate";
const string check = """
import errno, os, pathlib, sys
assert os.geteuid() == os.getuid() == 65532
fields = dict(line.rstrip().split(':', 1) for line in pathlib.Path('/proc/self/status').read_text().splitlines() if ':' in line)
assert int(fields['NoNewPrivs']) == 1
assert all(int(fields[key], 16) == 0 for key in ('CapEff', 'CapPrm', 'CapAmb'))
try:
    os.seteuid(0)
except PermissionError as error:
    assert error.errno == errno.EPERM and os.geteuid() == 65532
else:
    raise AssertionError('Unexpected UID change')
assert pathlib.Path('src/sample.txt').read_bytes() == b'A'
assert not pathlib.Path('/var/run/docker.sock').exists()
assert not pathlib.Path(sys.argv[1]).exists()
assert not ({'AWS_ACCESS_KEY_ID','GITHUB_TOKEN','CONFLUXOR_WORK_SOURCE_TOKEN_V09'} & os.environ.keys())
""";
foreach (var key in new[] { "AWS_ACCESS_KEY_ID", "GITHUB_TOKEN", "CONFLUXOR_WORK_SOURCE_TOKEN_V09" })
    if (Environment.GetEnvironmentVariable(key) != "disposable-canary")
        throw new InvalidOperationException("The host credential canary was not armed.");

var backend = new DockerBuildBackend(Field("dockerExecutable"), Field("dockerSocket"), Path.Combine(root, "docker-config"),
    Field("image"), ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add(name,
        ["/usr/bin/python3", "-I", "-B", "-c", check, hostCanary]), true, owner.FullName, Field("engineId"));
var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("src/sample.txt", [65]);
var work = new EngineeringBuildJob(Guid.NewGuid(), "disposable-privilege-witness",
    ImmutableDictionary<string, string>.Empty.Add("fixture", new string('1', 40)),
    tree, tree, [name], TimeSpan.FromSeconds(15))
{
    Workspace = Guid.NewGuid(),
    VerificationPolicyDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(check))),
};
using var executionDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var result = await backend.ExecuteAsync(work, _ => Task.FromResult(true), executionDeadline.Token);

using var recoveryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
if (!await backend.ReconcileExecutionAsync(recoveryDeadline.Token))
    throw new InvalidOperationException("The new isolated executor ownership could not be reconciled.");
var entries = Directory.GetFileSystemEntries(owner.FullName);
var outcomes = entries.Where(path => Regex.IsMatch(Path.GetFileName(path), "^docker-result-[0-9a-f]{64}$")).ToArray();
if (entries.Length != 2 || outcomes.Length != 1 || !File.Exists(Path.Combine(owner.FullName, ".orchestrix-docker.lock")) ||
    await File.ReadAllTextAsync(outcomes[0]) != "0")
    throw new InvalidOperationException("The isolated executor did not retain exactly one successful result and no live ownership.");
if (result is not [{ Name: name, ExitCode: 0, Outcome: EngineeringCheckOutcome.Passed }])
    throw new InvalidOperationException("The installed executor did not verify constrained UID refusal and isolation.");
if (await File.ReadAllTextAsync(hostCanary) != "synthetic isolated host canary")
    throw new InvalidOperationException("The synthetic host canary changed.");

Console.WriteLine("PASS installed executor refuses UID elevation, strips capabilities and credentials, and exposes no host mount or engine socket");
return 0;

static void RequireInstalled(string loaded, string name, string expected)
{
    static string Digest(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    if (Digest(loaded) != expected || Digest(Path.Combine(installed, name)) != expected)
        throw new InvalidOperationException("The loaded executor or contract assembly differs from its installed manifest.");
}
