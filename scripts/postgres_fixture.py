"""Local verification prerequisites for disposable PostgreSQL 17 clusters (Unix)."""
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile

COMMON_TOOLS = ("initdb", "postgres", "psql")
# Fixtures create one cluster at a time; leave one identifier free for the host.
MIN_FREE_IDS = 2


class PrerequisiteError(RuntimeError):
    def __init__(self, status, detail):
        self.status, self.detail = status, detail
        super().__init__(f"PostgreSQL fixture prerequisite [{status}]\n{detail}")


class UnconfirmedBootstrapStop(PrerequisiteError):
    """The bootstrap child may still be using its private data directory."""

    def __init__(self, detail):
        super().__init__("cleanup-failure", detail)


def classify(output, fallback):
    message = output.lower()
    if "shmget" in message and "no space left on device" in message:
        return "host-capacity"
    # Generic filesystem permission failures may be ordinary ownership/ACL errors.
    # Denials of these host capabilities have a distinct restricted-host disposition.
    denied = "operation not permitted" in message or "permission denied" in message
    if denied and any(term in message for term in ("shmget", "sysctl", "bind", "shared memory", "sandbox", "socket")):
        return "sandbox-restriction"
    return fallback


def checked(args, category, timeout=10):
    try:
        result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                text=True, timeout=timeout, env={**os.environ, "LC_ALL": "C"})
    except FileNotFoundError as exc:
        raise PrerequisiteError("missing-dependency", str(exc)) from exc
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise PrerequisiteError(classify(str(exc), category), str(exc)) from exc
    if result.returncode:
        raise PrerequisiteError(classify(result.stdout, category), result.stdout)
    return result.stdout


def check_tools(names):
    versions = {}
    for name in names:
        executable = shutil.which(name)
        if not executable:
            raise PrerequisiteError("missing-dependency", f"{name} is missing from PATH")
        version = checked([executable, "--version"], "missing-dependency").strip()
        if not re.search(r"\(PostgreSQL\) 17\.", version):
            raise PrerequisiteError("missing-dependency", f"PostgreSQL 17 required for {name}: {version}")
        versions[name] = version
    return versions


def ipc_snapshot():
    if sys.platform != "darwin":
        return {"supported": False}
    limit = checked(["sysctl", "-n", "kern.sysv.shmmni"], "inspection-failure")
    listing = checked(["ipcs", "-m"], "inspection-failure")
    # Some macOS ipcs errors appear after a valid header with a zero exit code.
    head, marker, rows = listing.partition("Shared Memory:")
    records = [row for row in rows.splitlines() if row.strip()]
    if (not re.fullmatch(r"[1-9]\d*", limit.strip()) or not marker or
            not re.search(r"\bID\b", head) or
            any(not re.match(r"^\s*m\s+\d+\s+", row) for row in records) or
            "ipcs:" in listing):
        detail = limit + listing
        raise PrerequisiteError(classify(detail, "inspection-failure"), detail)
    return {"supported": True, "limit": int(limit), "allocated": len(records),
            "free": int(limit) - len(records)}


def require_headroom(snapshot):
    if snapshot["supported"] and snapshot["free"] < MIN_FREE_IDS:
        raise PrerequisiteError("host-capacity", f"Darwin System V IPC {snapshot}; "
                                f"verification needs {MIN_FREE_IDS} free identifiers.")


def check_allocation(before, after):
    if before and before["supported"] and after["allocated"] > before["allocated"]:
        raise PrerequisiteError("cleanup-failure",
            f"Host IPC allocation rose from {before['allocated']} to {after['allocated']}. "
            "Ownership is unknown. Inspect host capacity before retrying.")


def fixture_env():
    return {key: value for key, value in os.environ.items()
            if not key.upper().startswith(("PG", "ORCHESTRIX_SECRET_"))}


def initialize(command, env):
    """Bound initdb and its bootstrap descendants, including interrupted initialization."""
    try:
        process = subprocess.Popen(command, env={**env, "LC_ALL": "C"}, start_new_session=True,
                                   stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                   stderr=subprocess.STDOUT, text=True)
    except OSError as exc:
        raise PrerequisiteError(classify(str(exc), "initialization-failure"), str(exc)) from exc
    try:
        output, _ = process.communicate(timeout=60)
    except BaseException as exc:
        # communicate can reap the leader before propagating KeyboardInterrupt.
        # Signal only a newly created group whose leader has not been reaped.
        def signal_owned_group(sig):
            if process.returncode is None:
                try:
                    os.killpg(process.pid, sig)
                except ProcessLookupError:
                    pass
        try:
            signal_owned_group(signal.SIGTERM)
            try:
                output, _ = process.communicate(timeout=10)
            except subprocess.TimeoutExpired:
                signal_owned_group(signal.SIGKILL)
                output, _ = process.communicate(timeout=10)
        except (OSError, subprocess.TimeoutExpired) as cleanup:
            partial = getattr(cleanup, "output", None) or getattr(exc, "output", "") or ""
            if isinstance(partial, bytes):
                partial = partial.decode(errors="replace")
            raise UnconfirmedBootstrapStop(f"Inspect owned initdb process {process.pid} and "
                f"its private data directory {command[2]}: {cleanup}\n{partial}") from cleanup
        if isinstance(exc, subprocess.TimeoutExpired):
            raise PrerequisiteError("initialization-failure", f"{exc}\n{output}") from exc
        raise
    if process.returncode:
        raise PrerequisiteError(classify(output, "initialization-failure"), output)
    return output


def run_preflight():
    receipt = {"status": "passed", "detail": "", "versions": {}, "ipc_before": None, "ipc_after": None}
    try:
        if sys.platform not in ("darwin", "linux"):
            raise PrerequisiteError("unsupported-platform", "Disposable fixture requires Unix sockets on macOS or Linux")
        receipt["versions"] = check_tools(COMMON_TOOLS)
        receipt["ipc_before"] = ipc_snapshot()
        require_headroom(receipt["ipc_before"])
        folder = Path(tempfile.mkdtemp(prefix="pg-preflight-"))
        retain = False
        try:
            receipt["detail"] = initialize([shutil.which("initdb"), "-D", str(folder / "data"),
                "-U", "fixture_admin", "--no-locale", "--encoding=UTF8", "--auth-local=trust",
                "--auth-host=scram-sha-256"], fixture_env())
        except PrerequisiteError as exc:
            retain = isinstance(exc, UnconfirmedBootstrapStop)
            receipt.update(status=exc.status, detail=exc.detail)
        finally:
            try:
                receipt["ipc_after"] = ipc_snapshot()
                check_allocation(receipt["ipc_before"], receipt["ipc_after"])
                require_headroom(receipt["ipc_after"])
            finally:
                if not retain:
                    try:
                        shutil.rmtree(folder)
                    except OSError as exc:
                        raise PrerequisiteError("cleanup-failure", f"Inspect preflight directory {folder}: {exc}") from exc
    except PrerequisiteError as exc:
        # Preserve original initdb output even if the subsequent inspection fails.
        status = exc.status if receipt["status"] == "passed" else receipt["status"]
        receipt.update(status=status, detail=(receipt["detail"] + "\n" + str(exc)).strip())
    except OSError as exc:
        status = receipt["status"] if receipt["status"] != "passed" else classify(str(exc), "initialization-failure")
        receipt.update(status=status,
                       detail=(receipt["detail"] + "\n" + str(exc)).strip())
    return receipt
