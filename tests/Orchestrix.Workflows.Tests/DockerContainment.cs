using System.Collections.Immutable;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class DockerContainment
{
    private const string CheckScript = """
        test "$(id -u)" = 65532
        test "$(cat fixture.txt)" = synthetic
        touch inside
        test ! -w /
        test ! -w /tmp
        test ! -w /dev/shm
        if touch /outside-t04-fixture >/dev/null 2>&1; then exit 43; fi
        if touch /tmp/outside-t04-fixture >/dev/null 2>&1; then exit 44; fi
        test ! -S /var/run/docker.sock
        test ! -e /root/.aws
        test ! -e /workspace/.aws
        test -z "${AWS_ACCESS_KEY_ID:-}${AWS_SECRET_ACCESS_KEY:-}${AWS_SESSION_TOKEN:-}"
        test -z "${AWS_CONTAINER_CREDENTIALS_RELATIVE_URI:-}${AWS_CONTAINER_CREDENTIALS_FULL_URI:-}"
        test -z "${ORCHESTRIX_FIXTURE_HOST_MARKER:-}"
        test "$(ls -1 /sys/class/net)" = lo
        if awk 'NR > 1 { found = 1 } END { exit !found }' /proc/net/route; then exit 42; fi
        """;

    internal static bool UsesIsolatedLaunchSpec()
    {
        var arguments = DockerBuildBackend.LaunchArguments("fixture/image@sha256:" + new string('a', 64),
            "orchestrix-fixture", 30, ["/bin/true"]);
        string[] required = ["--pull=never", "--network=none", "--read-only", "--ipc=none",
            "--log-driver=none", "--cap-drop=ALL", "--security-opt=no-new-privileges",
            "--user=65532:65532", "--memory=512m", "--pids-limit=64"];
        return required.All(argument => arguments.Contains(argument)) &&
            arguments.Count(argument => argument.StartsWith("--tmpfs=", StringComparison.Ordinal)) == 1 &&
            arguments.Any(argument => argument.StartsWith("--tmpfs=/workspace:", StringComparison.Ordinal)) &&
            !arguments.Any(argument => argument is "--privileged" or "-v" ||
                argument.StartsWith("--volume", StringComparison.Ordinal) ||
                argument.StartsWith("--mount", StringComparison.Ordinal) ||
                argument.Contains("docker.sock", StringComparison.Ordinal) ||
                argument.Contains("AWS_", StringComparison.Ordinal));
    }

    internal static async Task RunAsync(string executable, string socket, string config, string image)
    {
        Environment.SetEnvironmentVariable("ORCHESTRIX_FIXTURE_HOST_MARKER", "synthetic");
        var checks = ImmutableDictionary<string, ImmutableArray<string>>.Empty
            .Add("isolation", ["/bin/sh", "-ec", CheckScript]);
        var backend = new DockerBuildBackend(executable, socket, config, image, checks, containmentApproved: true);
        var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("fixture.txt", [.. "synthetic"u8]);
        var job = new EngineeringBuildJob(Guid.NewGuid(), "fixture-task",
            ImmutableDictionary<string, string>.Empty.Add("fixture", new string('a', 40)),
            tree, tree, ImmutableHashSet.Create(StringComparer.Ordinal, "isolation"), TimeSpan.FromSeconds(30));
        var result = await EngineeringBuild.RunAsync(backend, job, _ => Task.FromResult(true), default);
        if (result?.RequiredChecksPassed(job.Checks) != true)
            throw new InvalidOperationException("Docker containment fixture did not pass.");
    }
}
