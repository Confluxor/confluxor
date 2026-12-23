"""The macOS subscription ingress accepts a connection window up to 910 s (a 900 s provider duration plus 10 s).

It compiles deploy/native/subscription-ingress.swift with the same swiftc flags as the Worker publish target and checks
only the invocation bound: no listener, keychain identity or socket is created. Accepted windows fail later, at the
identity frame, because standard input is empty.
Usage: test_connection_window.py REPOSITORY
"""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

os.umask(0o077)
repository = Path(sys.argv[1]).resolve(strict=True)
source = repository / "deploy/native/subscription-ingress.swift"
work = Path(tempfile.mkdtemp(prefix="ingress-window-")).resolve()
try:
    executable = work / "ingress"
    subprocess.run(["/usr/bin/xcrun", "swiftc", "-swift-version", "6", "-warnings-as-errors", "-target", "arm64-apple-macosx15.0",
                    "-module-cache-path", str(work / "cache"), str(source), "-o", str(executable)], check=True, timeout=600)
    pin = "A" * 64
    outcomes = {}
    for seconds in ("40", "41", "310", "910", "911", "0910", "-1"):
        result = subprocess.run([str(executable), "2000", str(work / "absent.sock"), pin, seconds], stdin=subprocess.DEVNULL,
                                capture_output=True, text=True, timeout=10)
        assert result.returncode == 1, (seconds, result.returncode)
        outcomes[seconds] = "invocation" if result.stderr.strip().endswith("at invocation.") else "accepted"
    expected = {"40": "invocation", "41": "accepted", "310": "accepted", "910": "accepted", "911": "invocation",
                "0910": "invocation", "-1": "invocation"}
    assert outcomes == expected, outcomes
    print(f"PASS: ingress connection window bound is 41..910 s; {len(outcomes)} cases")
finally:
    shutil.rmtree(work)
