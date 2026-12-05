"""Measure the independently runnable four-profile TLS engineering fixture without PostgreSQL."""
import json
import os
from pathlib import Path
import platform
import statistics
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[1]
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
