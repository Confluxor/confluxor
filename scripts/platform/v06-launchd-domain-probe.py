"""Classify native launchd supervision independently of Worker, TLS or credentials."""
import json
import os
from pathlib import Path
import plistlib
import re
import subprocess
import sys
import tempfile
import time
import uuid


def ctl(*arguments):
    return subprocess.run(["/bin/launchctl", *arguments], capture_output=True, text=True, timeout=15)


def probe(domain, private, session_type=None):
    result = {"domain": domain, "sessionType": session_type or "default"}
    target = f"{domain}/{os.getuid()}"
    scope = ctl("print", target)
    result["domainExit"] = scope.returncode
    if scope.returncode:
        return {**result, "status": "unavailable-domain"}
    label = "org.orchestrix.domain-probe." + uuid.uuid4().hex
    job = f"{target}/{label}"
    path, marker = (private / (label + suffix) for suffix in (".plist", ".ready"))
    settings = {
        "Label": label,
        "ProgramArguments": ["/usr/bin/touch", str(marker)],
        "RunAtLoad": True,
        "Umask": 0o077,
    }
    if session_type:
        settings["LimitLoadToSessionType"] = session_type
    path.write_bytes(plistlib.dumps(settings))
    result["status"] = "bootstrap-interrupted"
    try:
        boot = ctl("bootstrap", target, str(path))
        result["bootstrapExit"] = boot.returncode
        if boot.returncode:
            match = re.search(r"Bootstrap failed: (\d{1,5}):", boot.stderr)
            result["launchdError"] = int(match[1]) if match else None
            result["status"] = "bootstrap-refused"
        else:
            deadline = time.monotonic() + 5
            while not marker.exists() and time.monotonic() < deadline:
                time.sleep(0.1)
            reported = ctl("print", job)
            result["jobPrintExit"] = reported.returncode
            result["marker"] = marker.is_file()
            field = re.search(r"(?m)^\s*last exit code = (-?\d{1,5})\s*$", reported.stdout)
            result["lastExit"] = int(field[1]) if field else None
            result["status"] = "passed" if result["marker"] and not reported.returncode else "job-not-ready"
    finally:
        if ctl("print", job).returncode == 0:
            result["bootoutExit"] = ctl("bootout", job).returncode
            if result["bootoutExit"] or ctl("print", job).returncode == 0:
                result["status"] = "cleanup-failed"
    return result


def main():
    if sys.platform != "darwin" or os.getuid() == 0:
        return 2
    os.umask(0o077)
    if sys.argv[1:] in (["--lifecycle", "gui"], ["--lifecycle", "user"],
                        ["--lifecycle", "user", "Background"]):
        return lifecycle(sys.argv[2], sys.argv[3] if len(sys.argv) == 4 else "default")
    if len(sys.argv) != 1:
        return 2
    with tempfile.TemporaryDirectory(prefix="ox-launchd-domain-") as temporary:
        private = Path(temporary).resolve()
        results = [probe("gui", private), probe("user", private), probe("user", private, "Background")]
    print(json.dumps(results, sort_keys=True))
    return 0 if all(results[index]["status"] == "passed" for index in (0, 2)) else 1


def lifecycle(domain, session):
    fixture = Path(__file__).resolve().parents[2] / "tests/independent/deployment/launchd-lifecycle.py"
    result = subprocess.run([sys.executable, "-I", "-B", str(fixture)],
                            env={**os.environ, "ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN": domain,
                                 "ORCHESTRIX_VERIFY_LAUNCHD_SESSION": session},
                            capture_output=True, text=True)
    lines = result.stdout.splitlines()
    correct_session = session == "default" or "Launchd session: Background." in lines
    if result.returncode == 0 and correct_session and "Launchd lifecycle: 1 passed, 0 failed, 0 skipped." in lines:
        print(json.dumps({"domain": domain, "sessionType": session, "exit": 0, "outcome": "passed", "bodiesPassed": 1}))
        return 0
    categories = (
        ("domain", "'launchctl', 'print'"),
        ("build", "'build',"),
        ("credential-fixture", "'req', '-x509'"),
        ("plist", "'plutil', '-lint'"),
        ("bootstrap", "'launchctl', 'bootstrap'"),
        ("tls-readiness", "qualified TLS readiness probe did not succeed"),
        ("admission", "durable task was not admitted"),
        ("dispatch-fence", "Dispatch stop did not retain"),
        ("interrupt", "'launchctl', 'kill'"),
        ("grant-rotation", "revoked grant read"),
        ("admission-fence", "Admission suspension did not reject"),
        ("restart-continuation", "not continued after abrupt interruption"),
        ("cleanup", "'launchctl', 'bootout'"),
    )
    phase = next((key for key, marker in categories if marker in result.stderr), "unclassified-failure")
    if result.returncode == 0 and not correct_session:
        phase = "unconfirmed-session"
    code = result.returncode or 1
    print(json.dumps({"domain": domain, "sessionType": session, "exit": code, "outcome": phase, "bodiesPassed": 0}))
    return code


if __name__ == "__main__":
    sys.exit(main())
