"""Local disposable fixture receipts. Only fixed vocabulary leaves the private fixture."""
from collections import Counter
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

SOURCE = Path(__file__).resolve().parents[1]
WINDOW = 64 * 1024
STREAMS = ("verification.log", "worker.log", "postgres.log")
HOST_CATEGORIES = frozenset(("missing-dependency", "unsupported-platform", "host-capacity",
    "sandbox-restriction", "inspection-failure", "initialization-failure", "cleanup-failure"))
WORKER_CATEGORIES = ("persistence", "authorization", "tls", "configuration", "io", "timeout",
                     "cancelled", "invalid-state", "unexpected")
VERIFICATION_STAGES = frozenset(("IPC before fixture", "IPC before initdb", "IPC after initdb",
    "IPC after fixture", "initdb failure", "initdb", "PostgreSQL startup failure"))
POSTGRES_SIGNALS = ("database system is ready to accept connections", "database system is shut down",
    "received fast shutdown request", "received immediate shutdown request",
    "permission denied", "operation not permitted", "no space left on device", "shmget",
    "address already in use", "authentication failed", "could not bind", "could not access file",
    "could not open", "invalid value for parameter", "unrecognized configuration parameter",
    "could not create shared memory segment", "could not create semaphores", "invalid locale")
COMMAND_EXIT = re.compile(r"(dotnet|psql|pg_dump|pg_restore): exit (-?[0-9]{1,3})")


def source_state():
    def git(*args):
        return subprocess.check_output(["git", "-C", str(SOURCE), *args], text=True,
                                       stderr=subprocess.DEVNULL, timeout=10).strip()
    revision = git("rev-parse", "--verify", "HEAD")
    if not re.fullmatch(r"[0-9a-f]{40}", revision):
        raise ValueError("Cannot identify the tested fixture revision")
    return {"revision": revision, "uncommittedInputs": bool(git("status", "--porcelain"))}


def safe_events(line, name):
    # No exception messages, SQL statements, arbitrary class names, environment
    # variables or connection strings are copied, even if they contain no known secret.
    if name == "worker.log":
        for category in WORKER_CATEGORIES:
            if line == f"Management service startup or shutdown failed [{category}].":
                return [f"Management failure: {category}"]
        if line == "Management service startup or shutdown failed.":
            return ["Management failure: unspecified"]
        return []
    if name == "verification.log":
        if line in VERIFICATION_STAGES:
            return [line]
        command = COMMAND_EXIT.fullmatch(line)
        if command:
            return [f"{command[1]}: exit {int(command[2])}"]
    lower = line.lower()
    return [signal for signal in POSTGRES_SIGNALS if signal in lower]


def project_log(path, output):
    # No links, pipes or devices. A fixed head/tail window bounds both processing
    # and retained bytes even if a failing process floods a log without newlines.
    try:
        initial = path.lstat()
        if not stat.S_ISREG(initial.st_mode) or initial.st_nlink != 1:
            raise OSError("Diagnostic input is not an owned regular log")
        fd = os.open(path, os.O_RDONLY | getattr(os, "O_NONBLOCK", 0) | getattr(os, "O_NOFOLLOW", 0))
    except FileNotFoundError:
        return {"present": False}
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if not os.path.samestat(info, initial) or info.st_nlink != 1:
            raise OSError("Diagnostic input is not an owned regular log")
        first = stream.read(2 * WINDOW if info.st_size <= 2 * WINDOW else WINDOW)
        clipped = info.st_size > 2 * WINDOW
        blocks = [first]
        if clipped:
            stream.seek(-WINDOW, os.SEEK_END)
            blocks = [first.rpartition(b'\n')[0], stream.read(WINDOW).partition(b'\n')[2]]
    events = Counter()
    for block in blocks:
        for line in block.decode(errors="replace").splitlines():
            events.update(safe_events(line, path.name))
    with output.open("x", encoding="utf-8") as dest:
        for label, count in events.items():
            dest.write(f"{label}\t{count}\n")
        if not events:
            dest.write("No recognized diagnostic events.\n")
    return {"present": True, "sizeBytes": info.st_size, "windowTruncated": clipped}


def archive(root, receipt, source, postgres_version, failures, workers):
    logs = {name: project_log(root / name, receipt / name) for name in STREAMS}
    summary = {"formatVersion": 1, "source": source, "platform": sys.platform,
               "postgresMajorMinor": postgres_version, "transport": "private socket and loopback SCRAM",
               "startupFailures": failures, "workerLaunches": workers, "logs": logs}
    with (receipt / "summary.json").open("x", encoding="utf-8") as dest:
        json.dump(summary, dest, indent=2)
        dest.write("\n")
