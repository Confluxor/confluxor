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
        var entrypoint = arguments.IndexOf("--entrypoint=/usr/bin/timeout");
        return entrypoint >= 0 && arguments.Skip(entrypoint + 2).Take(4).SequenceEqual(
            ["--signal=KILL", "30s", "/bin/sh", "-ec"]) &&
            arguments[entrypoint + 6].StartsWith("umask 077", StringComparison.Ordinal) &&
            required.All(argument => arguments.Contains(argument)) &&
            arguments.Count(argument => argument.StartsWith("--tmpfs=", StringComparison.Ordinal)) == 1 &&
            arguments.Any(argument => argument.StartsWith("--tmpfs=/workspace:", StringComparison.Ordinal)) &&
            !arguments.Any(argument => argument is "--privileged" or "-v" ||
                argument.StartsWith("--volume", StringComparison.Ordinal) ||
                argument.StartsWith("--mount", StringComparison.Ordinal) ||
                argument.Contains("docker.sock", StringComparison.Ordinal) ||
                argument.Contains("AWS_", StringComparison.Ordinal));
    }

    internal static async Task SyntheticLauncherAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var root = Directory.CreateTempSubdirectory("orch-check-command-");
        try
        {
            var image = "fixture/image@sha256:" + new string('a', 64);
            var trace = Path.Combine(root.FullName, "calls");
            var executable = Path.Combine(root.FullName, "synthetic-launcher");
            // This local test program records the operation only. It has no container client or socket.
            await File.WriteAllTextAsync(executable, "#!/bin/sh\nconfig=$2\ncase \"$5\" in\n" +
                "image) echo image >> \"$config/calls\"; echo 0;;\n" +
                "run) echo run >> \"$config/calls\"; /bin/cat >/dev/null;;\n" +
                "*) exit 97;;\nesac\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            DockerBuildBackend Create(string path, string? launcher = null) => new(launcher ?? executable, Path.Combine(root.FullName, "absent.sock"),
                root.FullName, image, ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("check", [path]), true);
            foreach (var path in new[] { "check", "/workspace/check", "/usr/../workspace/check", "/dev/fd/3", "/proc/self/exe" })
            {
                try { _ = Create(path); throw new InvalidOperationException("An unbound check executable was accepted."); }
                catch (ArgumentException) { }
            }
            var backend = Create("/usr/bin/check");
            var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("fixture.txt", [1]);
            var job = new EngineeringBuildJob(Guid.NewGuid(), "fixture",
                ImmutableDictionary<string, string>.Empty.Add("fixture", new string('b', 40)),
                tree, tree, ["check"], TimeSpan.FromSeconds(5));
            if (!(await backend.ExecuteAsync(job, _ => Task.FromResult(false), default)).IsEmpty || File.Exists(trace))
                throw new InvalidOperationException("Withdrawn authority reached the launcher.");
            var reads = 0;
            if (!(await backend.ExecuteAsync(job, _ => Task.FromResult(++reads == 1), default)).IsEmpty ||
                !(await File.ReadAllLinesAsync(trace)).SequenceEqual(["image"]))
                throw new InvalidOperationException("Post-inspection authority loss ran a check.");
            var result = await backend.ExecuteAsync(job, _ => Task.FromResult(true), default);
            if (result is not [{ Outcome: EngineeringCheckOutcome.Passed }] ||
                !(await File.ReadAllLinesAsync(trace)).SequenceEqual(["image", "image", "run"]))
                throw new InvalidOperationException("The authorized synthetic check did not run exactly once.");

            var acknowledged = new string('a', 64);
            var interruptedLauncher = Path.Combine(root.FullName, "interrupted-launcher");
            // Block in the fixture until host cancellation. Only the first arm returns a full ID.
            await File.WriteAllTextAsync(interruptedLauncher, """
                #!/bin/sh
                config=$2
                case "$5" in
                  image) echo 0 ;;
                  run)
                    for arg in "$@"; do
                      case "$arg" in --cidfile=*) cidfile=${arg#--cidfile=};; esac
                    done
                    if test -s "$config/id"; then /bin/cat "$config/id" > "$cidfile"; fi
                    echo running > "$config/calls"
                    exec /bin/sleep 15 ;;
                  rm) echo "$6 $7" >> "$config/calls" ;;
                  *) exit 97 ;;
                esac
                """);
            File.SetUnixFileMode(interruptedLauncher, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var interrupted = Create("/usr/bin/check", interruptedLauncher);
            foreach (var id in new[] { acknowledged, "conflicting-container", "" })
            {
                File.Delete(trace);
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "id"), id);
                using var cancel = new CancellationTokenSource();
                var pending = interrupted.ExecuteAsync(job, _ => Task.FromResult(true), cancel.Token);
                using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                while (!File.Exists(trace)) await Task.Delay(20, ready.Token);
                await cancel.CancelAsync();
                var partial = await pending;
                var expected = id == acknowledged ? new[] { "running", "--force " + id } : ["running"];
                if (partial.Any(check => check.Outcome == EngineeringCheckOutcome.Passed) ||
                    !(await File.ReadAllLinesAsync(trace)).SequenceEqual(expected))
                    throw new InvalidOperationException("Interrupt cleanup was not restricted to the acknowledged container.");
            }
        }
        finally { root.Delete(recursive: true); }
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
