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
        /bin/sh -eu /workspace/network-check.sh
        """;

    private const string NetworkCheck = """
        export LC_ALL=C

        # sysfs flag values must be valid hex. Loopback must be both UP and
        # LOOPBACK; every other interface must be administratively down.
        link_ok() {
            case "$2" in 0x*) digits=${2#0x} ;; *) return 1 ;; esac
            case "$digits" in ''|*[!0123456789abcdefABCDEF]*) return 1 ;; esac
            if [ "$1" = lo ]; then
                [ "$(( $2 & 9 ))" -eq 9 ]
            else
                [ "$(( $2 & 1 ))" -eq 0 ]
            fi
        }

        # Exercise the same predicate used below. Do not enable a real
        # interface or give the workload NET_ADMIN to construct a negative case.
        link_ok lo 0x9
        link_ok synthetic0 0x80
        if link_ok synthetic0 0x81; then exit 51; fi
        if link_ok lo 0x8; then exit 52; fi
        if link_ok synthetic0 malformed; then exit 53; fi

        # Enumerate actual interfaces, not arbitrary sysfs control files.
        # Fail on unreadable input, missing loopback or duplicate interface names.
        awk -F: 'NR > 2 {
            n=$1; gsub(/[[:space:]]/, "", n);
            if (NF != 2 || n !~ /^[[:alnum:]_.-]+$/ || seen[n]++) exit 1;
            print n
        } END { if (!seen["lo"]) exit 1 }' /proc/net/dev > /workspace/interfaces
        while IFS= read -r name; do
            flags=$(cat "/sys/class/net/$name/flags")
            link_ok "$name" "$flags"
        done < /workspace/interfaces

        awk '/^CapEff:/ { n++; if ($2 !~ /^0+$/) bad=1 }
             END { exit !(n == 1 && !bad) }' /proc/self/status
        awk 'NR == 1 { header=($1=="Iface" && $2=="Destination") }
             END { exit !(NR == 1 && header) }' /proc/net/route
        awk 'NF != 10 || $10 != "lo" { bad=1 }
             END { if (bad) exit 1 }' /proc/net/ipv6_route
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
        var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
            .Add("fixture.txt", [.. "synthetic"u8])
            .Add("network-check.sh", [.. System.Text.Encoding.UTF8.GetBytes(NetworkCheck)]);
        var job = new EngineeringBuildJob(Guid.NewGuid(), "fixture-task",
            ImmutableDictionary<string, string>.Empty.Add("fixture", new string('a', 40)),
            tree, tree, ImmutableHashSet.Create(StringComparer.Ordinal, "isolation"), TimeSpan.FromSeconds(30));
        var result = await EngineeringBuild.RunAsync(backend, job, _ => Task.FromResult(true), default);
        if (result?.RequiredChecksPassed(job.Checks) != true)
            throw new InvalidOperationException("Docker containment fixture did not pass.");
    }
}
