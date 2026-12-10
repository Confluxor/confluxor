"""Exercise the real launch adapter against a file-backed synthetic Docker CLI."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
ENGINE = "fixture-engine"
IDENTITY = "a" * 64

DRIVER = """
using System.Collections.Immutable;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

var (root, mode, run) = (args[0], args[1], Guid.Parse(args[2]));
var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("fixture.txt", [1]);
var request = new EngineeringBuildJob(run, "fixture",
    ImmutableDictionary<string,string>.Empty.Add("source", new string('b', 40)),
    tree, tree, ["fixture"], TimeSpan.FromSeconds(10));
var backend = new DockerBuildBackend(Path.Combine(root, "docker"), Path.Combine(root, "unused.sock"),
    root, "fixture/image@sha256:" + new string('b', 64),
    ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("fixture", ["/bin/true"]),
    true, Path.Combine(root, "owner"), "fixture-engine");
if (mode == "reconcile")
{
    Console.WriteLine(await backend.ReconcileExecutionAsync(default) ? "ready" : "blocked");
    return;
}
var checkpoints = 0;
var evidence = await backend.ExecuteAsync(request, _ => Task.FromResult(++checkpoints < 4 || mode != "withdraw"), default);
Console.WriteLine(evidence is [{ Outcome: EngineeringCheckOutcome.Passed }] ? "passed" : "unresolved");
"""

FAKE = r"""
import io
import json
from pathlib import Path
import sys
import tarfile

root = Path(sys.argv[2])
args = sys.argv[5:]
mode = (root / "mode").read_text()
state_path = root / "engine.json"
state = json.loads(state_path.read_text()) if state_path.exists() else {}
identity = "a" * 64
label_prefix = "--label=org.orchestrix.build.owner="

def save(event):
    state_path.write_text(json.dumps(state))
    with (root / "calls").open("a") as output:
        print(event, file=output)

if args[0] == "info":
    if "SecurityOptions" in args[-1]:
        print("name=rootless")
    else:
        print(("swapped-engine" if mode == "engine-changed" else "fixture-engine") + " linux")
elif args[:2] == ["image", "inspect"]:
    print("0")
elif args[:2] == ["container", "create"]:
    owner = next(arg.removeprefix(label_prefix) for arg in args if arg.startswith(label_prefix))
    nonce, run, operation = owner.split("-")
    attempt = root / "owner" / ("orchestrix-build-" + nonce)
    assert (attempt / "intent").read_text() == "\n".join(("fixture-engine", run, operation))
    assert args[2:4] == ["--name", "orchestrix-check-" + nonce]
    assert "--network=none" in args and "--read-only" in args and "--restart=no" in args
    assert identity not in state
    if mode != "create-absent":
        state[identity] = [owner, "created"]
    save("create")
    if mode in ("lost-create", "create-absent"):
        sys.exit(1)
    print(identity)
elif args[:2] == ["container", "inspect"]:
    selector = args[-1]
    label, phase = state[selector]
    print(selector, label, phase, 0, "false", '""')
elif args[:2] == ["container", "start"]:
    selector = args[-1]
    owner, phase = state[selector]
    nonce = owner.split("-")[0]
    attempt = root / "owner" / ("orchestrix-build-" + nonce)
    assert selector == identity and phase == "created"
    assert (attempt / "container.id").read_text() == (attempt / "start").read_text() == identity
    with tarfile.open(fileobj=io.BytesIO(sys.stdin.buffer.read())) as tar:
        assert tar.getnames() == ["fixture.txt"] and tar.extractfile("fixture.txt").read() == b"\x01"
    state[identity][1] = "running" if mode == "unknown" else "exited"
    save("start")
    if mode == "excess-output":
        sys.stdout.buffer.write(b"x" * (1024 * 1024 + 8192))
    if mode in ("lost-start-response", "unknown"):
        sys.exit(1)
elif args[:2] == ["container", "ls"]:
    selector = args[5]
    for container, (label, phase) in state.items():
        if selector in ["id=" + container, "label=org.orchestrix.build.owner=" + label] or (
                selector == "label=org.orchestrix.build.owner" and label != "unrelated-operation"):
            print(container)
elif args[:3] == ["container", "rm", "--force"]:
    assert args[3] == identity
    if mode == "cleanup-unconfirmed":
        sys.exit(1)
    del state[identity]
    save("remove")
else:
    raise AssertionError("Unexpected synthetic Docker operation")
"""


class Ownership(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        dotnet = shutil.which("dotnet")
        if not dotnet:
            raise RuntimeError(".NET 10 is required")
        cls.dotnet = dotnet
        build = tempfile.TemporaryDirectory()
        cls.addClassCleanup(build.cleanup)
        project = Path(build.name).resolve()
        reference = ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"
        (project / "Check.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
            f'</PropertyGroup><ItemGroup><ProjectReference Include="{reference}" /></ItemGroup></Project>')
        (project / "Program.cs").write_text(DRIVER)
        result = subprocess.run([dotnet, "build", str(project / "Check.csproj"), "-m:1",
                                 "--disable-build-servers"], cwd=ROOT, capture_output=True, text=True, timeout=120)
        if result.returncode != 0:
            raise RuntimeError("Synthetic ownership driver failed to build")
        cls.driver = project / "bin/Debug/net10.0/Check.dll"

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.owner = self.root / "owner"
        self.owner.mkdir(mode=0o700)
        fake = self.root / "docker"
        fake.write_text("#!" + sys.executable + "\n" + FAKE)
        fake.chmod(0o700)
        self.run_id = "b" * 32
        self.select("normal")

    def select(self, mode):
        (self.root / "mode").write_text(mode)

    def execute(self, mode="check"):
        result = subprocess.run([self.dotnet, self.driver, self.root, mode, self.run_id],
                                capture_output=True, text=True, timeout=25)
        self.assertEqual(0, result.returncode, "Ownership driver exited unexpectedly")
        return result.stdout.strip()

    def calls(self):
        trace = self.root / "calls"
        return trace.read_text().splitlines() if trace.exists() else []

    def stage(self, state, same_owner=True, started=False, pending_id=False):
        nonce, operation = "c" * 32, "d" * 64
        attempt = self.owner / ("orchestrix-build-" + nonce)
        attempt.mkdir(mode=0o700)
        (attempt / "launcher.lock").touch(mode=0o600)
        (attempt / "intent").write_text("\n".join((ENGINE, self.run_id, operation)))
        (attempt / "intent").chmod(0o600)
        if started or pending_id:
            receipt = attempt / ("container.id.pending" if pending_id else "container.id")
            receipt.write_text(IDENTITY)
            receipt.chmod(0o600)
        if started:
            (attempt / "start").write_text(IDENTITY)
            (attempt / "start").chmod(0o600)
        label = "-".join((nonce if same_owner else "e" * 32, self.run_id, operation))
        (self.root / "engine.json").write_text(json.dumps({
            IDENTITY: [label, state], "f" * 64: ["unrelated-operation", "running"],
        }))
        return attempt, self.owner / ("docker-result-" + operation)

    def test_known_result_replays_after_restart(self):
        self.select("normal")
        self.assertEqual("passed", self.execute())
        self.assertEqual("ready", self.execute("reconcile"))
        self.assertEqual("passed", self.execute())
        self.assertEqual(["create", "start", "remove"], self.calls())

    def test_authority_withdrawn_after_create(self):
        self.assertEqual("unresolved", self.execute("withdraw"))
        self.assertEqual(["create", "remove"], self.calls())
        self.assertEqual("ready", self.execute("reconcile"))

    def test_lost_create_acknowledgement_cleans_stopped_container(self):
        self.select("lost-create")
        self.assertEqual("unresolved", self.execute())
        self.assertEqual(["create", "remove"], self.calls())
        self.assertEqual("ready", self.execute("reconcile"))

    def test_unacknowledged_absence_blocks_replacement(self):
        self.select("create-absent")
        self.assertEqual("unresolved", self.execute())
        self.assertEqual("blocked", self.execute("reconcile"))
        self.assertEqual("unresolved", self.execute())
        self.assertEqual(["create"], self.calls())
        self.assertEqual(1, len(list(self.owner.glob("orchestrix-build-*/intent"))))

    def test_interrupted_ownership_persistence_recovers_exact_id(self):
        attempt, _ = self.stage("created", pending_id=True)
        self.assertEqual("ready", self.execute("reconcile"))
        self.assertFalse(attempt.exists())
        self.assertEqual(["remove"], self.calls())
        self.assertEqual({"f" * 64}, set(json.loads((self.root / "engine.json").read_text())))
        self.assertEqual("ready", self.execute("reconcile"))

    def test_unrelated_label_and_wrong_daemon_stop_recovery(self):
        attempt, _ = self.stage("created", same_owner=False)
        self.assertEqual("blocked", self.execute("reconcile"))
        self.select("engine-changed")
        self.assertEqual("blocked", self.execute("reconcile"))
        self.assertEqual([], self.calls())
        self.assertTrue(attempt.exists())

    def test_owner_namespace_with_missing_receipt_is_fenced(self):
        attempt, _ = self.stage("created")
        shutil.rmtree(attempt)
        self.assertEqual("blocked", self.execute("reconcile"))
        self.assertEqual([], self.calls())

    def test_interrupted_start_recovers_authoritative_completion(self):
        attempt, outcome = self.stage("exited", started=True)
        self.assertEqual("ready", self.execute("reconcile"))
        self.assertFalse(attempt.exists())
        self.assertEqual("unknown", outcome.read_text())
        self.assertEqual(["remove"], self.calls())

    def test_interrupted_after_complete_attachment_recovers_exact_exit(self):
        attempt, outcome = self.stage("exited", started=True)
        attachment = attempt / "attachment"
        attachment.write_text(IDENTITY + "\n0")
        attachment.chmod(0o600)
        self.assertEqual("ready", self.execute("reconcile"))
        self.assertFalse(attempt.exists())
        self.assertEqual("0", outcome.read_text())
        self.assertEqual(["remove"], self.calls())

    def test_lost_attachment_response_cannot_inherit_zero_engine_exit(self):
        self.select("lost-start-response")
        self.assertEqual("unresolved", self.execute())
        self.assertEqual("ready", self.execute("reconcile"))
        self.assertEqual("unresolved", self.execute())
        self.assertEqual(["create", "start", "remove"], self.calls())

    def test_confirmed_result_waits_for_reconciled_ownership(self):
        self.select("cleanup-unconfirmed")
        self.assertEqual("unresolved", self.execute())
        receipt, = self.owner.glob("docker-result-*")
        self.assertEqual("0", receipt.read_text())
        self.assertEqual("blocked", self.execute("reconcile"))
        self.select("normal")
        self.assertEqual("passed", self.execute())
        self.assertEqual(["create", "start", "remove"], self.calls())

    def test_excess_output_refuses_a_zero_engine_exit(self):
        self.select("excess-output")
        self.assertEqual("unresolved", self.execute())
        self.assertEqual("unresolved", self.execute())
        self.assertEqual(["create", "start", "remove"], self.calls())

    def test_unknown_start_retains_unknown_result_and_refuses_replay(self):
        self.select("unknown")
        self.assertEqual("unresolved", self.execute())
        self.assertEqual("ready", self.execute("reconcile"))
        self.assertEqual("unresolved", self.execute())
        self.assertEqual(["create", "start", "remove"], self.calls())
        receipt, = self.owner.glob("docker-result-*")
        self.assertEqual("unknown", receipt.read_text())


if __name__ == "__main__":
    unittest.main()
