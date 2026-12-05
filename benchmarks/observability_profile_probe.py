"""Measure the independently runnable four-profile TLS engineering fixture without PostgreSQL."""
import importlib.util
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
import unittest
import uuid

root = Path(__file__).resolve().parents[1]
# Validate the same scoped HTTPS transport, recipient and trust policy used by the installed benchmark.
spec = importlib.util.spec_from_file_location("bench_receiver", Path(__file__).with_name("operational_receiver.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
with tempfile.TemporaryDirectory(prefix="orchestrix-receiver-") as directory:
    temp = Path(directory)
    case = unittest.TestCase()
    case.workspace = str(uuid.uuid4())
    case.tls_cert, case.tls_key = temp / "root.pem", temp / "fixture.key"
    other = temp / "other.pem"
    for cert in (case.tls_cert, other):
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
            "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1", "-keyout",
            str(case.tls_key if cert == case.tls_cert else temp / "other.key"), "-out", str(cert)],
            check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    receiver = module.OperationalReceiver(case)
    try:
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
    finally:
        case.doCleanups()
rows = []
for mode in ("off", "on"):
    proc = subprocess.run([sys.executable, "-I", "-B", "-m", "unittest", "discover",
        "-s", "tests/independent/engineering", "-p", "test_qualified_tls.py"], cwd=root,
        env={**os.environ, "ORCHESTRIX_TEST_TELEMETRY_PROBE":mode}, capture_output=True, text=True)
    if proc.returncode:
        print(proc.stderr[-3500:], file=sys.stderr)
        raise SystemExit(proc.returncode)
    arm = [json.loads(line.removeprefix("v04-profile ")) for line in proc.stdout.splitlines()
           if line.startswith("v04-profile ")]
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
