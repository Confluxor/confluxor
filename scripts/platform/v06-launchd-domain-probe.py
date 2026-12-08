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
    with tempfile.TemporaryDirectory(prefix="ox-launchd-domain-") as temporary:
        private = Path(temporary).resolve()
        results = [probe("gui", private), probe("user", private)]
        if results[-1]["status"] in ("bootstrap-refused", "job-not-ready"):
            results.append(probe("user", private, "Background"))
    print(json.dumps(results, sort_keys=True))
    return 0 if all(row["status"] == "passed" for row in results[:2]) else 1


if __name__ == "__main__":
    sys.exit(main())
