"""Measure the independently runnable four-profile TLS engineering fixture without PostgreSQL."""
from contextlib import ExitStack
import importlib.util
import json
import math
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
import unittest
import uuid

root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(root / "scripts"))
from benchmark_progress import Progress
from fixture_diagnostics import child_failure

def profile_result(line, arm):
    result = json.loads(line.removeprefix("v04-profile "))
    metrics = {"startupCpu", "idleCpu", "idleRss", "loadCpu", "peakRss", "seconds", "storageBytes"}
    if not isinstance(result, dict) or result.keys() != metrics | {"mode", "retainedSpans"} or result["mode"] != arm:
        raise ValueError("Invalid qualified workflow profile")
    values = [result[key] for key in metrics]
    if result["retainedSpans"] is not None:
        values.append(result["retainedSpans"])
    if any(type(value) not in (int, float) or not math.isfinite(value) or value < 0 for value in values):
        raise ValueError("Invalid qualified workflow measurement")
    return result


# Validate the same scoped HTTPS transport, recipient and trust policy used by the installed benchmark.
spec = importlib.util.spec_from_file_location("bench_receiver", Path(__file__).with_name("operational_receiver.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


def check_receiver_tls():
    with tempfile.TemporaryDirectory(prefix="orchestrix-receiver-") as directory, ExitStack() as cleanup:
        temp = Path(directory)
        case = unittest.TestCase()
        case.addCleanup = cleanup.callback
        case.workspace = str(uuid.uuid4())
        case.tls_cert, case.tls_key = temp / "root.pem", temp / "fixture.key"
        other = temp / "other.pem"
        for cert in (case.tls_cert, other):
            subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1", "-keyout",
                str(case.tls_key if cert == case.tls_cert else temp / "other.key"), "-out", str(cert)],
                check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        receiver = module.OperationalReceiver(case)
        for expectation in ("reject", "deliver"):
            dest = dict(receiver.config)
            if expectation == "reject":
                dest["loopbackTrustRootPem"] = str(other)
            profile = json.loads((root/"deploy/observability/lightweight.json").read_text())
            profile.update(export=dest, sampleSeconds=1)
            file = temp / "profile.json"
            file.write_text(json.dumps(profile))
            subprocess.run(["dotnet", "run", "--project", "tests/Orchestrix.RuntimeTelemetry.Tests",
                "-p:BuildInParallel=false","--","--receiver",str(file),expectation], cwd=root, check=True,
                env={**os.environ,"ORCHESTRIX_OBSERVABILITY_EXPORT_TOKEN":receiver.key})
            if expectation == "reject":
                case.assertEqual((set(), 0, 0), receiver.current())
        case.assertEqual(({7}, 1, 1), receiver.current())
        case.assertFalse(receiver.errors)


if sys.argv[1:] == ["--functional-only"]:
    check_receiver_tls()
    print("Telemetry loopback TLS accepts the trusted peer and rejects the untrusted peer.")
    raise SystemExit(0)
if sys.argv[1:]:
    raise SystemExit("Expected --functional-only or no arguments.")

with Progress("qualified", order="off-first") as progress:
    progress.update(phase="transport")
    check_receiver_tls()

    rows = []
    for mode in ("off", "on"):
        progress.update(phase="profiles", arm=mode, completedWorkflows=0, requiredWorkflows=4)
        arm = []
        # Unbuffered child writes one validated workflow result at completion. No child
        # output reaches the progress stream. The fixture keeps its original assertions.
        with tempfile.TemporaryFile(mode="w+t") as errors:
            with subprocess.Popen([sys.executable, "-I", "-B", "-u", "-m", "unittest", "discover",
                    "-s", "tests/independent/engineering", "-p", "test_qualified_tls.py"], cwd=root,
                    env={**os.environ, "ORCHESTRIX_TEST_TELEMETRY_PROBE":mode},
                    stdout=subprocess.PIPE, stderr=errors, text=True) as proc:
                for line in proc.stdout:
                    if line.startswith("v04-profile "):
                        arm.append(profile_result(line, mode))
                        progress.completed()
                status = proc.wait()
            if status:
                errors.seek(0)
                print(json.dumps(child_failure(errors.read(1 << 20))), file=sys.stderr, flush=True)
                raise SystemExit(status)
        if len(arm) != 4 or any(row["mode"] != mode for row in arm):
            raise ValueError("Four actual synthetic provider workflows per arm are required.")
        rows.extend(arm)
receipt = {"platform":platform.platform(), "architecture":platform.machine(), "workflows":rows,
           "revision":subprocess.check_output(["git","rev-parse","HEAD"],cwd=root,text=True).strip(),
           "storage":"in-memory scheduling and process sampler, file-backed candidates",
           "scope":"Two loopback TLS dispatches per workflow, one worker, one session. PostgreSQL excluded."}
output = root / "diagnostics/v04"
output.mkdir(parents=True,exist_ok=True)
path = Path(tempfile.mkdtemp(dir=output,prefix="profile-")) / "summary.json"
path.write_text(json.dumps(receipt,indent=2)+"\n")
print(path.relative_to(root))
print("Four paired qualified workflow profiles passed.")
