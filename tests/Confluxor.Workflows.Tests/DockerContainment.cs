using System.Collections.Immutable;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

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
        test -z "${CONFLUXOR_FIXTURE_HOST_MARKER:-}"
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
            "confluxor-fixture", 30, ["/bin/true"]);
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
        const string fixtureHome = "/Users/fixture";
        foreach (var relative in new[] { "Documents/verification", "Desktop/x/../verification", "Downloads/verification",
            "Library/Mobile Documents/verification" })
            if (!DockerBuildBackend.RequiresInteractiveFileConsent(Path.Combine(fixtureHome, relative), fixtureHome))
                throw new InvalidOperationException("Headless verification accepted an interactive file-consent path.");
        if (DockerBuildBackend.RequiresInteractiveFileConsent(fixtureHome + "/Library/Application Support/Confluxor", fixtureHome) ||
            DockerBuildBackend.RequiresInteractiveFileConsent(fixtureHome + "/Documents-backup/Confluxor", fixtureHome))
            throw new InvalidOperationException("Private profile custody was incorrectly classified as requiring interactive consent.");
        var root = Directory.CreateTempSubdirectory("orch-check-command-");
        if (OperatingSystem.IsMacOS() && root.FullName.StartsWith("/var/", StringComparison.Ordinal))
            root = new DirectoryInfo("/private" + root.FullName);
        try
        {
            var image = "fixture/image@sha256:" + new string('a', 64);
            var executable = Path.Combine(root.FullName, "synthetic-launcher");
            // The helper models the engine's create/start boundary. It has no socket access.
            await File.WriteAllTextAsync(executable, """
                #!/bin/sh
                config=$2
                shift 4
                case "$1/$2" in
                  image/inspect) echo image >> "$config/calls"; echo 0 ;;
                  info/*)
                    case "$3" in *SecurityOptions*) echo "name=rootless" ;; *) echo "fixture-engine linux" ;; esac ;;
                  container/create)
                    for argument do
                      case "$argument" in --label=org.orchestrix.build.owner=*) owner=${argument#*=org.orchestrix.build.owner=};; esac
                    done
                    nonce=${owner%%-*}
                    test -s "$config/state/orchestrix-build-$nonce/intent" || exit 98
                    mode=$(/bin/cat "$config/mode")
                    if [ "$mode" = malformed ] || [ "$mode" = absent ]; then
                      echo creating >> "$config/calls"
                      if [ "$mode" = malformed ]; then echo conflicting-container; fi
                      exec /bin/sleep 15
                    fi
                    echo "$owner" > "$config/owner"
                    echo created > "$config/phase"
                    echo create >> "$config/calls"
                    /bin/cat "$config/id" ;;
                  container/start)
                    owner=$(/bin/cat "$config/owner")
                    nonce=${owner%%-*}
                    id=$(/bin/cat "$config/id")
                    receipt="$config/state/orchestrix-build-$nonce"
                    test "$5" = "$id" && test "$(/bin/cat "$receipt/container.id")" = "$id" &&
                      test "$(/bin/cat "$receipt/start")" = "$id" || exit 98
                    if [ "$(/bin/cat "$config/mode")" = interrupt ]; then
                      echo running > "$config/phase"
                      echo running >> "$config/calls"
                      exec /bin/sleep 15
                    fi
                    /bin/cat >/dev/null
                    echo exited > "$config/phase"; echo start >> "$config/calls" ;;
                  container/inspect)
                    id=$(/bin/cat "$config/id")
                    test "$5" = "$id" || exit 98
                    printf '%s %s %s 0 false ""\n' "$id" "$(/bin/cat "$config/owner")" "$(/bin/cat "$config/phase")" ;;
                  container/ls)
                    test -f "$config/phase" || exit 0
                    owner=$(/bin/cat "$config/owner")
                    id=$(/bin/cat "$config/id")
                    case "$6" in "id=$id"|"label=org.orchestrix.build.owner=$owner"|label=org.orchestrix.build.owner) echo "$id";; esac ;;
                  container/rm)
                    id=$(/bin/cat "$config/id")
                    test "$3" = --force && test "$4" = "$id" || exit 98
                    /bin/rm "$config/phase"
                    echo "$3 $4" >> "$config/calls" ;;
                  *) exit 97 ;;
                esac
                """);
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var acknowledged = new string('a', 64);
            string Setup(string mode)
            {
                var config = Directory.CreateDirectory(Path.Combine(root.FullName, mode)).FullName;
                Directory.CreateDirectory(Path.Combine(config, "state"),
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.WriteAllText(Path.Combine(config, "mode"), mode);
                File.WriteAllText(Path.Combine(config, "id"), acknowledged + "\n");
                return config;
            }

            DockerBuildBackend Create(string config, string path) => new(executable, Path.Combine(config, "absent.sock"),
                config, image, ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("check", [path]),
                true, Path.Combine(config, "state"), "fixture-engine");
            var normal = Setup("normal");
            var trace = Path.Combine(normal, "calls");
            foreach (var path in new[] { "check", "/workspace/check", "/usr/../workspace/check", "/dev/fd/3", "/proc/self/exe" })
            {
                try { _ = Create(normal, path); throw new InvalidOperationException("An unbound check executable was accepted."); }
                catch (ArgumentException) { }
            }
            var backend = Create(normal, "/usr/bin/check");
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
                !(await File.ReadAllLinesAsync(trace)).SequenceEqual(["image", "image", "create", "start", "--force " + acknowledged]))
                throw new InvalidOperationException("The authorized synthetic check did not run exactly once.");

            foreach (var mode in new[] { "interrupt", "malformed", "absent" })
            {
                var config = Setup(mode);
                var calls = Path.Combine(config, "calls");
                using var cancel = new CancellationTokenSource();
                var pending = Create(config, "/usr/bin/check").ExecuteAsync(job, _ => Task.FromResult(true), cancel.Token);
                using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var marker = mode == "interrupt" ? "running" : "creating";
                while (!File.Exists(calls) || !(await File.ReadAllLinesAsync(calls, ready.Token)).Contains(marker))
                    await Task.Delay(20, ready.Token);
                await cancel.CancelAsync();
                var partial = await pending;
                var expected = mode == "interrupt"
                    ? new[] { "image", "create", "running", "--force " + acknowledged } : ["image", "creating"];
                if (partial.Any(check => check.Outcome == EngineeringCheckOutcome.Passed) ||
                    !(await File.ReadAllLinesAsync(calls)).SequenceEqual(expected))
                    throw new InvalidOperationException("Interrupt cleanup was not restricted to the acknowledged container.");
            }

            var recover = Path.Combine(root.FullName, "interrupt");
            var recoveryBackend = Create(recover, "/usr/bin/check");
            var recoveryTrace = Path.Combine(recover, "calls");
            File.Delete(recoveryTrace);
            var firstAttempt = job with { Run = Guid.NewGuid(), Timeout = TimeSpan.FromSeconds(2), VerificationLeaseEpoch = 1 };
            var timedOut = await recoveryBackend.ExecuteAsync(firstAttempt, _ => Task.FromResult(true), default);
            if (timedOut.Any(check => check.Outcome != EngineeringCheckOutcome.Incomplete) ||
                File.Exists(Path.Combine(recover, "phase")) ||
                (await File.ReadAllLinesAsync(recoveryTrace)).Count(line => line == "create") != 1)
                throw new InvalidOperationException("Timed-out verification did not clear its exact contained object.");
            File.WriteAllText(Path.Combine(recover, "mode"), "normal");
            if ((await recoveryBackend.ExecuteAsync(firstAttempt, _ => Task.FromResult(true), default))
                    .Any(check => check.Outcome != EngineeringCheckOutcome.Incomplete) ||
                (await File.ReadAllLinesAsync(recoveryTrace)).Count(line => line == "create") != 1)
                throw new InvalidOperationException("A lost result retried the same verification lease.");
            if ((await recoveryBackend.ExecuteAsync(firstAttempt with { VerificationLeaseEpoch = 2 }, _ => Task.FromResult(true), default))
                    is not [{ Outcome: EngineeringCheckOutcome.Passed }] || File.Exists(Path.Combine(recover, "phase")) ||
                (await File.ReadAllLinesAsync(recoveryTrace)).Count(line => line == "create") != 2)
                throw new InvalidOperationException("A newly authorized verification lease did not recover after exact cleanup.");
            Console.WriteLine("PASS contained verification timeout, exact owned cleanup, same-lease refusal and bounded successor");
        }
        finally { root.Delete(recursive: true); }
    }

    internal static async Task RunAsync(string executable, string socket, string config, string image)
    {
        Environment.SetEnvironmentVariable("CONFLUXOR_FIXTURE_HOST_MARKER", "synthetic");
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
