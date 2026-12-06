"""Local disposable fixture receipts. Only fixed vocabulary leaves the private fixture."""
from collections import Counter
from functools import lru_cache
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


# SQLSTATE is extensible. A server can supply an arbitrary five-character value.
# Emit only codes relevant to the fixture's documented fault/authorization boundaries.
SQL_STATES = frozenset("08000 08001 08003 08006 0A000 22001 22003 22P02 23502 23503 23505 23514 25006 25P02 28000 28P01 3D000 40001 40P01 42501 42601 42703 42P01 53100 53200 53300 55006 55P03 57014 57P01 57P03".split())
B_SOURCE = "tools/OrchestrixHost/tests/MilestoneBDatabaseChecks.cs"
GROWTH_SOURCE = "benchmarks/SchedulingGrowth/Program.cs"
B_INVARIANTS = frozenset(("assertion", "rollback-accounts", "rollback-reservations",
                          "rollback-settlements", "rollback-dispatch"))
CATEGORIES = frozenset(("assertion", "postgres", "persistence", "timeout", "cancelled",
                        "invalid-state", "io", "unexpected"))
GROWTH_INVARIANTS = frozenset(("settlement count", "active holds", "settlement replay",
    "cross-workspace admission", "history cardinality", "workspace bootstrap", "terminal settlement",
    "accounted attempts", "acquisition", "dispatch", "enqueue", "active dispatch denied",
    "job checkpoint or capacity mismatch", "empty worker iteration", "fresh portable migrations"))


@lru_cache(maxsize=1)
def source_files():
    raw = subprocess.check_output(["git", "-C", str(SOURCE), "ls-tree", "-r", "--name-only", "-z", "HEAD"])
    return {os.fsdecode(name) for name in raw.split(b"\0") if name.endswith((b".py", b".cs"))}


def source_location(filename, line):
    try:
        relative = Path(filename).relative_to(SOURCE).as_posix()
    except ValueError:
        return {}
    if relative in source_files() and 0 < line <= 999999:
        return {"source": relative, "line": line}
    return {}


def safe_envelope(line):
    # Re-project even our own marker. A child may print an arbitrary lookalike.
    if len(line) > 16384 or not line.startswith("OX_DIAGNOSTIC "):
        return None
    try:
        value = json.loads(line[len("OX_DIAGNOSTIC "):])
    except (ValueError, RecursionError):
        return None
    if not isinstance(value, dict):
        return None
    category = value.get("category")
    if not isinstance(category, str) or category not in CATEGORIES | {
            "child-exit", "invalid-input", "interrupted", "fixture-prerequisite"}:
        return None
    clean = {"category": category}
    location = value.get("fixtureLocation")
    if isinstance(location, dict) and isinstance(location.get("source"), str) and type(location.get("line")) is int:
        bounded = source_location(SOURCE / location["source"], location["line"])
        if bounded:
            clean["fixtureLocation"] = bounded
    if isinstance(value.get("sqlState"), str) and value["sqlState"] in SQL_STATES:
        clean["sqlState"] = value["sqlState"]
    if isinstance(value.get("tool"), str) and value["tool"] in {"dotnet", "psql", "pg_dump", "pg_restore", "other"}:
        clean["tool"] = value["tool"]
        for key in ("expectedExit", "observedExit"):
            if type(value.get(key)) is int and -255 <= value[key] <= 255:
                clean[key] = value[key]
    events = value.get("invariants")
    if isinstance(events, list):
        projected = []
        for item in events[:64]:
            if not isinstance(item, dict):
                continue
            kind, label = item.get("category"), item.get("invariant")
            if not (isinstance(kind, str) and kind in CATEGORIES and isinstance(label, str) and label in B_INVARIANTS):
                continue
            event = {"category": kind, "invariant": label}
            if item.get("source") == B_SOURCE and type(item.get("line")) is int and 0 < item["line"] <= 999999:
                event.update(source=B_SOURCE, line=item["line"])
            if isinstance(item.get("sqlState"), str) and item["sqlState"] in SQL_STATES:
                event["sqlState"] = item["sqlState"]
            if kind == "assertion":
                event.update(expected=True, observed=False)
            projected.append(event)
        if projected:
            clean["invariants"] = projected
    return clean


def child_failure(output):
    """Project recognized fixture diagnostics without retaining raw SQL, parameters or messages."""
    evidence = {"category": "child-exit"}
    assertions = []
    failures = []
    for line in output.splitlines():
        if line.startswith("OX_DIAGNOSTIC ") and len(failures) < 64:
            detail = safe_envelope(line)
            if detail:
                failures.append(detail)
            continue
        match = re.fullmatch(r"BDB DIAG ([a-z-]+) ([0-9]{1,6}) ([a-z-]+) (-|[A-Z0-9]{5})", line)
        if match and match[1] in CATEGORIES and match[3] in B_INVARIANTS:
            event = {"category": match[1], "invariant": match[3]}
            if int(match[2]) > 0:
                event.update(source=B_SOURCE, line=int(match[2]))
            if match[4] in SQL_STATES:
                event["sqlState"] = match[4]
            if match[1] == "assertion":
                event.update(expected=True, observed=False)
            if len(assertions) < 64:
                assertions.append(event)
            continue
        # psql VERBOSITY=verbose and Npgsql structured exception headers.
        code = re.match(r"^(?:ERROR: +|FATAL: +|(?:.*?---> |Unhandled exception\. )?Npgsql\.PostgresException(?: \(0x[0-9a-fA-F]+\))?: )([A-Z0-9]{5}):", line)
        if code and code[1] in SQL_STATES:
            evidence.update(category="postgres", sqlState=code[1])
        label = re.fullmatch(r"(?:Unhandled exception\. | ---> )System\.InvalidOperationException: ([a-z -]+)", line)
        if label and label[1] in GROWTH_INVARIANTS:
            evidence.update(category="assertion", invariant=label[1], expected=True, observed=False)
        if line.lstrip().startswith("at ") and "source" not in evidence:
            frame = re.search(r" in ([^\r\n]+):line (\d{1,6})$", line)
            if frame:
                # The probe source is copied unchanged to the reference build directory.
                if frame[1].endswith("/" + GROWTH_SOURCE) and int(frame[2]) > 0:
                    evidence.update(source=GROWTH_SOURCE, line=int(frame[2]))
                else:
                    evidence.update(source_location(frame[1], int(frame[2])))
    if failures:
        evidence["failures"] = failures
    if assertions:
        evidence["invariants"] = assertions
    return evidence


class FixtureCommandFailure(AssertionError):
    def __init__(self, tool, expected, observed, output):
        self.evidence = child_failure(output)
        self.evidence.update(tool=tool if tool in {"dotnet", "psql", "pg_dump", "pg_restore"} else "other",
                             expectedExit=expected, observedExit=observed)
        super().__init__(json.dumps(self.evidence, sort_keys=True))


def exception_failure(error):
    if isinstance(error, FixtureCommandFailure):
        evidence = dict(error.evidence)
    else:
        category = next((label for kind, label in (
            (AssertionError, "assertion"), (subprocess.TimeoutExpired, "timeout"),
            (TimeoutError, "timeout"), (OSError, "io"), (ValueError, "invalid-input"),
            (KeyboardInterrupt, "interrupted"), (RuntimeError, "invalid-state"))
            if isinstance(error, kind)), "unexpected")
        evidence = {"category": category}
        status = getattr(error, "status", None)
        if isinstance(status, str) and status in HOST_CATEGORIES:
            evidence.update(category="fixture-prerequisite", prerequisite=status)
    trace = error.__traceback__
    while trace:
        location = source_location(trace.tb_frame.f_code.co_filename, trace.tb_lineno)
        if location:
            evidence["fixtureLocation"] = location
        trace = trace.tb_next
    return evidence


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


def archive(root, receipt, source, postgres_version, failures, workers, failures_detail=()):
    logs = {name: project_log(root / name, receipt / name) for name in STREAMS}
    summary = {"formatVersion": 2, "source": source, "platform": sys.platform,
               "postgresMajorMinor": postgres_version, "transport": "private socket and loopback SCRAM",
               "failures": failures_detail, "startupFailures": failures, "workerLaunches": workers, "logs": logs}
    with (receipt / "summary.json").open("x", encoding="utf-8") as dest:
        json.dump(summary, dest, indent=2)
        dest.write("\n")
