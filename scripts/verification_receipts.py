"""Local registered native verification. The private Git directory is the verifier's trust anchor."""
from collections import Counter
from contextlib import contextmanager
from dataclasses import asdict
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time

import browser_tools
import postgres_fixture
import fixture_diagnostics

FORMAT = 1
LIFETIME = 7 * 24 * 60 * 60
EXCLUSIONS = {"strict-codex-live", "hosted-draft", "production-database", "target-platform-matrix",
              "docker-containment", "operational-benchmark"}
PERFORMANCE = {"v04-paired-runtime", "v04-1-scheduling-growth"}
NATIVE_HYBRID_SELECTOR = "integrated-work-source-hybrid-native"
HYBRID_LOCAL_FIXTURES = {"integrated-work-source-hybrid-loopback", NATIVE_HYBRID_SELECTOR,
                         "integrated-provider-runtime-withdrawal"}
# Reviewed installed-wire bridge for the reference Mac fixtures. Rotation requires a reviewed input.
REFERENCE_MAC_HYBRID_SHA256 = "f550624019ad2d75476943efc99fed547982b7c36c4ec0f05fb182109711b03e"
REFERENCE_MAC_HYBRID_REVOCATION_SHA256 = "575934422d8f4029cb8a73962ccd9ca26f14b6fbd70d2cefc7ed6444c681b128"
HYBRID_LIBRARY = "ORCHESTRIX_HYBRID_CURL_LIBRARY"
HYBRID_SHA256 = "ORCHESTRIX_HYBRID_CURL_SHA256"
CURRENT_HYBRID_LIBRARY = "CONFLUXOR_HYBRID_CURL_LIBRARY"
CURRENT_HYBRID_SHA256 = "CONFLUXOR_HYBRID_CURL_SHA256"

BENCHMARKS = {"v04-paired-runtime": ("v04/paired", 2), "v04-1-scheduling-growth": ("v041/growth", 1),
              "tests-independent-persistence-test_v05_crash_postgresql": ("v05/crash", 1),
              "v04-qualified-runtime-probe": ("v04/profile", 1),
              "v1-postgresql-scheduling-structure": ("v041/structure", 1)}
REFERENCE = re.compile(r"(?<![\w./-])(diagnostics/(?:v04/(?:paired|profile)|v041/(?:growth|structure)|v05/crash)-[A-Za-z0-9_-]+/summary\.json)(?=\s|$)")
FIXTURE = re.compile(r"Fixture diagnostics: (diagnostics/(?:[a-zA-Z0-9_-]+/){1,3}fixture-[a-zA-Z0-9_-]+)$")
POSTGRES_PREREQUISITE = re.compile(r"postgres_fixture\.\w+: PostgreSQL fixture prerequisite \[([a-z-]+)\]")
# Accept only the focused runner's bounded, canonical JSON projection.
FOCUSED_COUNT = r"(?:0|[1-9][0-9]{0,8})"
FOCUSED_RECEIPT = re.compile(
    rf'\{{"errors": (?P<errors>{FOCUSED_COUNT}), "failures": (?P<failures>{FOCUSED_COUNT}), '
    rf'"passed": (?P<passed>true|false), "selected": (?P<selected>{FOCUSED_COUNT}), '
    rf'"skipped": (?P<skipped>{FOCUSED_COUNT}), "testBodies": (?P<testBodies>{FOCUSED_COUNT}), '
    rf'"testsRun": (?P<testsRun>{FOCUSED_COUNT})\}}'
)
FOCUSED_OBSERVATION = re.compile(
    r"installed-artifact (?:worker|cli) sha256=[0-9a-f]{64}"
    r"|v08-publication ms=[0-9]{1,6} bases=[0-9]{1,4} pushes=[0-9]{1,4} drafts=[0-9]{1,4}"
    r"|v08-admission-case-passed (?:test_at04_portal_exact_intent|test_at05_github_trigger_replay|test_at07_cross_project_repository_isolation)"
    r"|v08-execution-boundary-case-passed (?:test_at08_parallel_authors_and_protected_regression|test_at10_unauthorized_effect_denials)"
    r"|v08-recovery-case-passed (?:test_at09_interruption_matrix|test_at11_restore_and_operations)"
    r"|clarification-http invariant=installed-answer expected=204 observed=[1-5][0-9]{2}"
    r"|publication-fault case=(?:claim|receipt) phase=(?:startup|awaiting-response|response-received|assertions-passed)"
    r" status=(?:none|[1-5][0-9]{2}) begins=[0-9]{1,4} binds=[0-9]{1,4} inserts=[0-9]{1,4}"
    r" commits=[0-9]{1,4} idle=[0-9]{1,4} drops=[0-9]{1,4}"
    r"|installed-seed-poll phase=(?:provider-profile|reviewed-author-feedback) poll=(?:[1-9][0-9]?|100)"
    r" status=[1-5][0-9]{2} last-state=(?:unknown|Queued|Deferred|Leased|Dispatching|ReconciliationRequired"
    r"|Completed|Cancelled|Rejected|AwaitingClarification|Failed|Interrupted)"
    r"|guardrail-native (?:phase=(?:restore|restart|journal-refusal|expiry) "
    r"(?:outcome=passed|category=invalid-state|category=persistence "
    r"sqlstate=(?:23514|42501|40001|40P01|unreported) commit=(?:uncertain|rollback))"
    r"|invariant=(?:cancel-before-transaction category=cancelled commit=not-attempted"
    r"|mandatory-journal-denied category=(?:persistence sqlstate=42501 commit=rollback"
    r"|checkout sqlstate=unreported commit=not-attempted)))"
)


class ReceiptError(ValueError):
    """A public message composed by the verifier from registered identifiers."""


def require(condition, reason):
    if not condition:
        raise ReceiptError(reason)


def encoded(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def sha(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def git(root, *command):
    return subprocess.check_output(["git", "--no-replace-objects", *command], cwd=root, text=True).strip()


def inside(root, path):
    require(path == path.resolve(strict=True) and path.is_relative_to(root) and path.is_file(),
            "Missing or redirected evidence")
    return path


def private_dir(path, create):
    require(path.resolve() == path, "Redirected verifier directory")
    if create:
        path.mkdir(mode=0o700, parents=True, exist_ok=True)
    info = path.lstat()
    require(stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o077
            and path.resolve() == path, "Verifier state requires an owner-only local directory")
    return path


def anchor(root, create=False):
    return private_dir(Path(git(root, "rev-parse", "--absolute-git-dir")).resolve() / "orchestrix-verifier-v1", create)


def atomic(path, value, *, replace=False):
    data = json.dumps(value, indent=2, allow_nan=False).encode() + b"\n"
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as output:
        tmp = Path(output.name)
        try:
            output.write(data)
            output.flush()
            os.fsync(output.fileno())
            if replace:
                os.replace(tmp, path)
            else:
                os.link(tmp, path)
            directory = os.open(path.parent, os.O_RDONLY)
            try:
                os.fsync(directory)
            finally:
                os.close(directory)
        finally:
            tmp.unlink(missing_ok=True)


def native_binding(root, path):
    path = inside(root / "diagnostics/native-candidates", path)
    require(re.fullmatch(r"gate-[\w-]+/summary\.json", path.relative_to(root / "diagnostics/native-candidates").as_posix()),
            "Unexpected outer receipt location")
    return {"path": str(path.relative_to(root)), "sha256": sha(path)}


def seal_native(root, path):
    binding = native_binding(root, path)
    witness = private_dir(anchor(root, True) / "outer", True) / path.parent.name
    atomic(witness, binding)


def verify_native(root, path):
    binding = native_binding(root, path)
    outer = private_dir(anchor(root) / "outer", False)
    witness = inside(outer, outer / path.parent.name)
    require(json.loads(witness.read_text()) == binding, "Outer native receipt differs from verifier witness")


@contextmanager
def exclusive(state):
    import fcntl
    with (state / "runner.lock").open("a+b") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            raise ReceiptError("Another native verifier is using this checkout") from exc
        yield


def native_environment(root):
    # Explicit child environment keeps ephemeral terminal state, access tokens and
    # unrelated provider overrides out of both process inputs and durable receipts.
    allowed = {"HOME", "PATH", "USER", "LOGNAME", "TMPDIR", "SHELL", "LANG", "LC_ALL", "TZ", "DEVELOPER_DIR",
               "DOTNET_ROOT", "NUGET_PACKAGES", "PLAYWRIGHT_MODULE", "PLAYWRIGHT_BROWSERS_PATH",
               "CONFLUXOR_ENGINEERING_CUSTODY"}
    env = {k: v for k, v in os.environ.items() if k in allowed}
    env.update(DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_USE_POLLING_FILE_WATCHER="1", MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false",
               DOTNET_CLI_USE_MSBUILD_SERVER="0", PYTHONUNBUFFERED="1", NUGET_HTTP_CACHE_PATH=str(root / "diagnostics/nuget-http"))
    return browser_tools.environment(root, env)


def approved_hybrid_environment(environment):
    library = environment.get(CURRENT_HYBRID_LIBRARY) or environment.get(HYBRID_LIBRARY, "")
    digest = environment.get(CURRENT_HYBRID_SHA256) or environment.get(HYBRID_SHA256, "")
    require(all(environment.get(name, library) == library for name in (HYBRID_LIBRARY, CURRENT_HYBRID_LIBRARY))
            and all(environment.get(name, digest) == digest for name in (HYBRID_SHA256, CURRENT_HYBRID_SHA256)),
            "Conflicting reference hybrid fixture inputs")
    path = Path(library)
    require(digest in (REFERENCE_MAC_HYBRID_SHA256, REFERENCE_MAC_HYBRID_REVOCATION_SHA256) and path.is_absolute()
            and path.resolve(strict=True) == path, "Reference hybrid fixture requires the reviewed bridge")
    info = path.lstat()
    require(stat.S_ISREG(info.st_mode) and not info.st_mode & 0o022 and sha(path) == digest,
            "Reference hybrid fixture bridge differs")
    return {HYBRID_LIBRARY: str(path), CURRENT_HYBRID_LIBRARY: str(path),
            HYBRID_SHA256: digest, CURRENT_HYBRID_SHA256: digest}


def physical_hybrid_scratch(environment):
    # Darwin exports /var/folders, while the driver walks the physical path with O_NOFOLLOW.
    directory = Path(environment.get("TMPDIR") or tempfile.gettempdir())
    require(directory.is_absolute(), "Native hybrid scratch path is not absolute")
    physical = directory.resolve(strict=True)
    require(physical.is_dir(), "Native hybrid scratch is not a directory")
    return {"TMPDIR": str(physical)}


def tree_hash(path):
    require(path.is_dir(), "Dependency installation unavailable")
    digest = hashlib.sha256()
    for p in sorted(path.rglob("*")):
        if p.is_file():
            digest.update(encoded([str(p.relative_to(path)), sha(p)]))
    return digest.hexdigest()


def check_index(root):
    paths = subprocess.check_output(["git", "ls-files", "-v", "-z"], cwd=root).split(b"\0")
    require(all(not row or row.startswith(b"H ") for row in paths),
            "Git index contains masked or nonstandard verification inputs")
    result = subprocess.run(["git", "--no-replace-objects", "diff-index", "--cached", "--quiet", "HEAD", "--"], cwd=root)
    require(result.returncode == 0, "Git index differs from candidate commit")


def quarantine_build_outputs(root, directory):
    # Fresh CLI verification builds at normal project paths. Old ignored binaries can
    # otherwise satisfy MSBuild's timestamp checks. Preserve them by private atomic rename.
    projects = subprocess.check_output(["git", "ls-files", "-z", "--", "*.csproj"], cwd=root).split(b"\0")
    outputs = sorted({root / Path(os.fsdecode(p)).parent / folder for p in projects if p for folder in ("bin", "obj")})
    existing = []
    for path in outputs:
        if not path.exists() and not path.is_symlink():
            continue
        require(path.resolve() == path and path.is_dir() and path.stat().st_dev == directory.stat().st_dev,
                "Project build output is redirected or on a different filesystem")
        relative = str(path.relative_to(root))
        require(not git(root, "ls-files", "--", relative) and
                subprocess.run(["git", "check-ignore", "-q", "--", relative + "/"], cwd=root).returncode == 0,
                "Project output contains tracked or nonignored input")
        existing.append(path)
    if existing:
        parent = Path(tempfile.mkdtemp(dir=directory, prefix="prior-build-"))
        atomic(parent / "paths.json", [str(path.relative_to(root)) for path in existing])
        for path in existing:
            target = parent / path.relative_to(root)
            target.parent.mkdir(parents=True, exist_ok=True)
            path.rename(target)


def fingerprint(root, suites, input_digest, environment, hybrid_environment=None):
    revision = git(root, "rev-parse", "HEAD")
    check_index(root)
    require(re.fullmatch("[0-9a-f]{40}", revision) and not git(root, "status", "--porcelain=v1", "--untracked-files=all"),
            "Native verification requires a clean exact candidate")
    names = [s.name for s in suites]
    require(len(names) == len(set(names)) and all(re.fullmatch(r"[a-zA-Z0-9_.-]+", name) for name in names),
            "Duplicate or invalid suite identifier")
    require({s.name for s in suites if s.prerequisite and not s.withdrawal}
            == EXCLUSIONS - {s.name for s in suites if s.withdrawal}, "Reference native prerequisites or exclusions differ")
    def command_hash(command):
        value = subprocess.check_output(command, cwd=root, env=environment, stderr=subprocess.DEVNULL, timeout=45)
        return hashlib.sha256(value).hexdigest()
    executables = {t for s in suites if not s.withdrawal for t in s.tools} | {"python3", "postgres", "initdb", "pg_ctl", "psql", "ipcs", "sysctl"}
    binaries = {}
    for name in sorted(executables):
        location = shutil.which(name, path=environment["PATH"])
        require(location, "Missing registered tool: " + name)
        binaries[name] = sha(Path(location).resolve())
    packages = Path(environment.get("NUGET_PACKAGES", Path(environment["HOME"]) / ".nuget/packages"))
    toolchain = {"executables": binaries, "python": sys.version, "interpreter": sha(Path(sys.executable).resolve()),
                 "dotnet": command_hash(["dotnet", "--info"]), "swift": command_hash(["xcrun", "swiftc", "--version"]),
                 "sdk": command_hash(["xcrun", "--show-sdk-version"]), "osBuild": command_hash(["sw_vers", "-buildVersion"]),
                 "postgres": postgres_fixture.check_tools(("initdb", "postgres", "pg_ctl", "psql", "pg_dump", "pg_restore")),
                 "browser": browser_tools.inspect(environment, root), "nugetPackageTree": tree_hash(packages)}
    if hybrid_environment:
        toolchain["hybridLocalFixtures"] = hashlib.sha256(encoded(approved_hybrid_environment(hybrid_environment))).hexdigest()
    return {"format": FORMAT, "revision": revision, "source": input_digest(),
            "runner": {p: sha(root / "scripts" / p) for p in ("verify-v02.py", "verification_receipts.py")},
            "inventory": hashlib.sha256(encoded([asdict(s) for s in suites])).hexdigest(),
            "migrationTree": git(root, "rev-parse", revision + ":src/Orchestrix.Persistence.PostgreSql/Migrations/Sql"),
            "toolchain": toolchain, "host": [sys.platform, platform.machine(), platform.release(), os.cpu_count(),
            hashlib.sha256(encoded([platform.node(), root.stat().st_dev, root.stat().st_ino, os.getuid()])).hexdigest()],
            "environment": hashlib.sha256(encoded(environment)).hexdigest()}


def ipc():
    snapshot = postgres_fixture.ipc_snapshot()
    require(snapshot.get("supported") is True, "Native IPC inspection required")
    postgres_fixture.require_headroom(snapshot)
    return snapshot


def lifecycle(before, after):
    require(before.get("supported") is True and after.get("supported") is True
            and before["allocated"] == after["allocated"] and before["limit"] == after["limit"], "IPC allocation changed")


def progress(state, counts, started, activity, **fields):
    now = time.time()
    print(json.dumps({"verification": state, **counts, **fields, "elapsedSeconds": round(time.monotonic() - started, 1),
                      "latestActivityUtc": datetime.fromtimestamp(activity, timezone.utc).isoformat(),
                      "reportedUtc": datetime.fromtimestamp(now, timezone.utc).isoformat()}), flush=True)


def group_gone(group):
    try:
        os.killpg(group, 0)
    except ProcessLookupError:
        return True
    return False


def require_group_exit(group):
    deadline = time.monotonic() + 3
    while not group_gone(group):
        require(time.monotonic() < deadline, "Suite process group remains active")
        time.sleep(0.1)


ADDITIVE_PREREQUISITE = re.compile(
    r"unavailable-fixture=(?:requires-darwin-arm64|requires-posix64|homebrew-openssl|"
    r"postgresql-image-(?:pin|unavailable)|postgresql-sandbox-restriction|locked-portal-dependencies|"
    r"pglite-assets|child-prerequisite-unreported|missing-tools:[a-z0-9_-]+(?:,[a-z0-9_-]+)*|"
    r"missing-inputs:[A-Z][A-Z0-9_]*(?:,[A-Z][A-Z0-9_]*)*)"
)


def safe_lines(suite, patterns, line):
    if suite.kind == "mandatory additive" and ADDITIVE_PREREQUISITE.fullmatch(line):
        yield line
    elif any(p.fullmatch(line) for p in patterns):
        yield line
    elif suite.expected_test_bodies is not None and (
            FOCUSED_RECEIPT.fullmatch(line) or FOCUSED_OBSERVATION.fullmatch(line)):
        yield line
    elif re.search(r"^(?:[\w-]+ )?SKIP\b|\b[1-9][0-9]* skipped\b", line):
        yield "SKIP"
    fixture = FIXTURE.search(line)
    if suite.postgres and fixture:
        yield "Fixture diagnostics: " + fixture[1]
    yield from REFERENCE.findall(line)
    detail = fixture_diagnostics.child_failure(line)
    if detail != {"category": "child-exit"}:
        yield "DIAGNOSTIC " + json.dumps(detail, sort_keys=True)
    marker = POSTGRES_PREREQUISITE.match(line)
    if marker and marker[1] in fixture_diagnostics.HOST_CATEGORIES:
        yield "prerequisite=" + marker[1]


# The launcher waits for durable registration of its private process group. If the
# parent dies before opening the gate, EOF prevents any workload from starting.
LAUNCHER = """import os, sys
fd = int(sys.argv[1])
go = os.read(fd, 1)
os.close(fd)
if go == b'G':
    os.execvpe(sys.argv[2], sys.argv[2:], os.environ)
sys.exit(2)
"""


def capture(root, suite, log, env, tick, child_witness):
    from benchmark_progress import parse_progress
    patterns = [re.compile(r"^[ \t]*(?:" + p + r")[ \t]*$") for p in suite.summaries.values()]
    failures = []
    read_fd, write_fd = os.pipe()
    try:
        proc = subprocess.Popen([sys.executable, "-I", "-B", "-c", LAUNCHER, str(read_fd), *suite.command],
                                cwd=root, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                start_new_session=True, pass_fds=(read_fd,), env=env)
    finally:
        os.close(read_fd)
    try:
        atomic(child_witness, {"group": proc.pid})
        os.write(write_fd, b"G")
    finally:
        os.close(write_fd)
    with proc, log.open("x") as output:
        def read():
            try:
                for raw in proc.stdout:
                    line = raw.decode(errors="replace").rstrip("\r\n")
                    tick(parse_progress(line))
                    for safe in safe_lines(suite, patterns, line):
                        output.write(safe + "\n")
            except Exception as exc:
                failures.append(type(exc).__name__)
            finally:
                proc.stdout.close()
        reader = threading.Thread(target=read, daemon=True)
        reader.start()
        try:
            while reader.is_alive():
                reader.join(10)
                if reader.is_alive():
                    tick(None, heartbeat=True)
                    require(proc.poll() is None, "Suite exited with an open child output pipe")
            code = proc.wait()
        except BaseException:
            if proc.poll() is None:
                # Give fixture finally/atexit handlers first opportunity to stop their servers.
                proc.send_signal(signal.SIGINT)
                try:
                    proc.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    os.killpg(proc.pid, signal.SIGTERM)
                    try:
                        proc.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        os.killpg(proc.pid, signal.SIGKILL)
                        proc.wait(timeout=5)
            raise
        require(not failures, "Suite output observer failed")
        require_group_exit(proc.pid)
        return code


def artifact_files(root, suite, output, prior, revision):
    references = REFERENCE.findall(output)
    files = set(references)
    if suite.name in BENCHMARKS:
        prefix, count = BENCHMARKS[suite.name]
        require(len(references) == len(files) == count and all(p.startswith("diagnostics/" + prefix + "-") for p in files)
                and not (files & prior), "Suite artifact identity or cardinality differs")
    else:
        require(not references, "Unexpected benchmark artifact registration")
    fixtures = [match[1] for line in output.splitlines() if (match := FIXTURE.fullmatch(line))]
    if suite.postgres:
        if suite.name == "tests-independent-persistence-test_v05_crash_postgresql":
            parents = {Path(fixture).parent.as_posix() for fixture in fixtures}
            require(parents == {"diagnostics/v05/runtime-checkouts", "diagnostics/v05/crash-database"},
                    "V05 requires separate pooled checkout and crash recovery fixtures")
            expected = 2
        else:
            expected = 4 if suite.name in PERFORMANCE else suite.postgres_fixture_count
        require(len(fixtures) == len(set(fixtures)) == expected and not (prior & set(fixtures)),
                "Missing database lifecycle evidence or duplicated or reused fixture")
    for fixture in fixtures:
        folder = root / fixture
        require(folder.resolve(strict=True) == folder, "Redirected fixture artifact")
        archived = json.loads(inside(folder, folder / "summary.json").read_text())
        clean = json.loads(inside(folder, folder / "lifecycle.json").read_text())
        require(archived["source"] == {"revision": revision, "uncommittedInputs": False}
                and (clean["status"], clean["database"], clean["directory"], clean["ipc"]) ==
                ("completed", "stopped", "removed", "checked") and clean["allocatedBefore"] == clean["allocatedAfter"]
                and type(clean["workersStarted"]) is int and clean["workersStarted"] >= 0
                and type(clean["workersStopped"]) is int and clean["workersStarted"] == clean["workersStopped"],
                "Fixture lifecycle or revision differs")
        files.update(str(p.relative_to(root)) for p in folder.iterdir() if p.is_file())
    return {p: sha(inside(root / "diagnostics", root / p)) for p in sorted(files)}


def suite_config(suite):
    return json.loads(encoded(asdict(suite)))


def evaluate_record(root, suite, record, context, corroborate, now):
    require(record["context"] == context and record["definition"] == suite_config(suite), "Suite inputs no longer match")
    require(record["status"] == "passed" and type(record["exit"]) is int and record["exit"] == 0, "Suite did not pass")
    require(0 < record["started"] <= record["completed"] <= now and now - record["started"] <= LIFETIME, "Suite evidence expired or future dated")
    lifecycle(record["ipcBefore"], record["ipcAfter"])
    if suite.postgres:
        preflight = record["preflight"]
        require(preflight["status"] == "passed" and preflight["versions"] == {k: context["toolchain"]["postgres"][k] for k in postgres_fixture.COMMON_TOOLS},
                "Suite database prerequisite differs")
        lifecycle(preflight["ipc_before"], preflight["ipc_after"])
    log = inside(root / "diagnostics", root / record["log"])
    require(sha(log) == record["logSha256"], "Suite assertion evidence changed")
    output = log.read_text()
    require(record["counts"] == corroborate(suite, output), "Suite assertions differ")
    require(record["hashes"] == artifact_files(root, suite, output, set(), context["revision"]), "Suite diagnostic evidence changed")
    return {"id": suite.name, "status": "passed", "exit": 0, "counts": record["counts"], "log": record["log"],
            "receipt": record["receipt"]}


def previous(root, suite, store, directory):
    # Each private start is durable before child launch. A missing finish can never attest success.
    issued = sorted(store.glob(suite.name + ".*.start"))
    if not issued:
        require(not any(directory.glob(suite.name + ".*")), "Unwitnessed suite attempt exists")
        return None
    for index, start in enumerate(issued, 1):
        require(start.name == f"{suite.name}.{index:04d}.start", "Verifier journal sequence gap")
        started = json.loads(inside(store, start).read_text())
        finish = start.with_suffix(".finish")
        path = directory / (start.stem + ".json")
        if not finish.exists():
            require(not path.exists() or not path.is_symlink(), "Redirected incomplete receipt")
            child = start.with_suffix(".child")
            if child.exists():
                group = json.loads(inside(store, child).read_text())["group"]
                require(type(group) is int and group > 1 and group_gone(group), "Prior suite process group remains active")
            record = {"status": "interrupted", "ipcBefore": started["ipcBefore"]}
        else:
            binding = json.loads(inside(store, finish).read_text())
            require(sha(inside(directory, path)) == binding["sha256"], "Suite receipt differs from verifier witness")
            record = json.loads(path.read_text())
            require(record["started"] == started["started"] and record["receipt"] == str(path.relative_to(root)),
                    "Suite start and finish differ")
            if start.with_suffix(".child").exists() and record["status"] != "passed":
                group = json.loads(inside(store, start.with_suffix(".child")).read_text())["group"]
                require(group_gone(group), "Prior failed suite process group remains active")
        if suite.name in PERFORMANCE and record["status"] != "passed":
            require(index == len(issued), "A later performance attempt cannot supersede a failed or interrupted attempt")
    return record


def execute(root, suite, store, directory, context, env, preflight, corroborate, tick, check_inputs):
    index = len(list(store.glob(suite.name + ".*.start"))) + 1
    stem = f"{suite.name}.{index:04d}"
    path = directory / (stem + ".json")
    log = directory / (stem + ".log")
    check_inputs()
    before = ipc()
    started = time.time()
    prefix = BENCHMARKS.get(suite.name, ("", 0))[0]
    prior = {str(p.relative_to(root)) for p in (root / "diagnostics").glob(prefix + "-*/summary.json")} if prefix else set()
    if suite.postgres:
        for pattern in ("*/fixture-*", "*/*/fixture-*", "*/*/*/fixture-*"):
            prior.update(str(p.relative_to(root)) for p in (root / "diagnostics").glob(pattern))
    atomic(store / (stem + ".start"), {"started": started, "ipcBefore": before})
    record = {"started": started, "ipcBefore": before, "preflight": preflight if suite.postgres else None,
              "context": context, "definition": suite_config(suite), "receipt": str(path.relative_to(root)),
              "log": str(log.relative_to(root)), "status": "failed", "exit": None}
    try:
        record["exit"] = capture(root, suite, log, env, tick, store / (stem + ".child"))
        record["logSha256"] = sha(log)
        output = log.read_text()
        record["ipcAfter"] = ipc()
        lifecycle(before, record["ipcAfter"])
        check_inputs()
        # Even a failed budget has historical numbers. Preserve its exact reference and hash.
        record["referencedArtifacts"] = {p: sha(inside(root / "diagnostics", root / p)) for p in REFERENCE.findall(output)}
        require(record["exit"] == 0, "Suite process failed")
        record["counts"] = corroborate(suite, output)
        record["hashes"] = artifact_files(root, suite, output, prior, context["revision"])
        record["status"] = "passed"
    except (ValueError, OSError, postgres_fixture.PrerequisiteError) as exc:
        record["failureClass"] = type(exc).__name__
        if type(exc) is ReceiptError:
            record["invariant"] = str(exc)
    finally:
        record["completed"] = time.time()
        atomic(path, record)
        atomic(store / (stem + ".finish"), {"sha256": sha(path)})
    return record


def run_registered(root, suites, context, env, store, directory, corroborate, execute_missing,
                   check_inputs=lambda: None, prepare_builds=lambda: None, hybrid_environment=None):
    counts = {"passed": 0, "failed": 0, "reused": 0, "total": sum(not s.prerequisite and not s.withdrawal for s in suites)}
    received = []
    evidence = []
    started = time.monotonic()
    activity = time.time()
    preflight = None
    database_blocked = False
    prepared = False
    for suite in suites:
        if suite.withdrawal:
            received.append({"id": suite.name, "status": "withdrawn", "reason": suite.withdrawal})
            continue
        if suite.prerequisite:
            received.append({"id": suite.name, "status": "excluded", "reason": suite.prerequisite})
            continue
        index = counts["passed"] + counts["failed"] + counts["reused"] + 1
        def notify(state, **fields):
            outstanding = counts["total"] - counts["passed"] - counts["reused"] - counts["failed"]
            progress(state, counts, started, activity, index=index, suite=suite.name, outstanding=outstanding, **fields)
        def tick(event, heartbeat=False):
            nonlocal activity
            if not heartbeat:
                activity = time.time()
            if event:
                notify("executing", benchmark=event)
            elif heartbeat:
                quiet = time.time() - activity
                state = "stalled" if quiet >= 300 else ("waiting" if quiet >= 10 else "executing")
                notify(state, heartbeat=True, quietSeconds=round(quiet, 1), hostLoad1m=round(os.getloadavg()[0], 2))
        old = previous(root, suite, store, directory)
        if old and old["status"] == "passed":
            if old["context"] == context and time.time() - old["started"] <= LIFETIME:
                row = evaluate_record(root, suite, old, context, corroborate, time.time())
                received.append(row)
                evidence.extend(REFERENCE.findall((root / row["log"]).read_text()))
                counts["reused"] += 1
                notify("reused")
                continue
            # Validate the old run against its recorded context before deciding that it is stale.
            # A modified log or invalid receipt must remain a hard failure on every path.
            evaluate_record(root, suite, old, old["context"], corroborate, old["completed"])
        if old and old["status"] != "passed" and suite.name in PERFORMANCE:
            received.append({"id": suite.name, "status": "failed", "reason": "performance-retest-requires-remediation"})
            counts["failed"] += 1
            notify("failed", phase="retest-blocked")
            continue
        if not execute_missing:
            raise ReceiptError("Missing, incomplete, failed or stale mandatory suite: " + suite.name)
        if old and old["status"] != "passed":
            lifecycle(old["ipcBefore"], ipc())
        activity = time.time()
        if suite.postgres and preflight is None:
            notify("waiting", phase="postgresql-preflight")
            result = postgres_fixture.run_preflight()
            preflight = {k: result[k] for k in ("status", "versions", "ipc_before", "ipc_after")}
            database_blocked = preflight["status"] != "passed"
        if suite.postgres and database_blocked:
            received.append({"id": suite.name, "status": "unavailable", "reason": "database-prerequisite"})
            counts["failed"] += 1
            notify("failed", phase="postgresql-preflight")
            continue
        if suite.name in PERFORMANCE:
            try:
                outstanding_budget_failure(root, context["revision"], suite.name)
            except ReceiptError:
                received.append({"id": suite.name, "status": "failed", "reason": "historical-budget-failure"})
                counts["failed"] += 1
                notify("failed", phase="retest-blocked")
                continue
        if not prepared:
            prepare_builds()
            prepared = True
        notify("executing")
        child_env = env
        if hybrid_environment and suite.name in HYBRID_LOCAL_FIXTURES:
            child_env = env | approved_hybrid_environment(hybrid_environment)
            if suite.name == NATIVE_HYBRID_SELECTOR:
                child_env |= physical_hybrid_scratch(env)
        record = execute(root, suite, store, directory, context, child_env, preflight, corroborate, tick, check_inputs)
        if record["status"] != "passed":
            received.append({"id": suite.name, "status": record["status"], "exit": record["exit"],
                             "receipt": record["receipt"], "log": record["log"]})
            counts["failed"] += 1
            notify("failed")
            log = root / record["log"]
            if suite.postgres and log.is_file() and "prerequisite=" in log.read_text():
                database_blocked = True
            if not record.get("ipcAfter") or record["ipcAfter"]["allocated"] != record["ipcBefore"]["allocated"]:
                raise ReceiptError("Cleanup or IPC evidence unavailable or inconsistent")
            continue
        row = evaluate_record(root, suite, record, context, corroborate, time.time())
        received.append(row)
        evidence.extend(REFERENCE.findall((root / row["log"]).read_text()))
        counts["passed"] += 1
        notify("completed")
    return {"format": FORMAT, "revision": context["revision"], "input_sha256": context["source"], "stable_inputs": True,
            "uncommitted_inputs": False, "complete": counts["failed"] == 0, "suites": received,
            "registrationSha256": context["inventory"], "runnerSha256": context["runner"],
            "contextSha256": hashlib.sha256(encoded(context)).hexdigest(),
            "artifacts": [p for p in evidence if not p.startswith("diagnostics/v04/profile-")]}


def dependency_metadata(root, env, suites, hybrid_environment=None):
    # ctime, size and inode detect replacement between complete cryptographic probes.
    # Versions, executable bytes, installed packages and pinned browser trees are checked
    # cryptographically at both batch boundaries. No probes run inside a measured arm.
    digest = hashlib.sha256()
    entries = [Path(shutil.which(tool, path=env["PATH"])).resolve() for tool in sorted(
        {t for suite in suites if not suite.withdrawal for t in suite.tools} | {"psql", "postgres", "initdb", "pg_ctl", "sysctl", "ipcs"})]
    entries += [Path(sys.executable).resolve()]
    if hybrid_environment:
        entries.append(Path(hybrid_environment[HYBRID_LIBRARY]))
    installations = [Path(env.get("NUGET_PACKAGES", Path(env["HOME"]) / ".nuget/packages")),
                     Path(env["PLAYWRIGHT_MODULE"]).parent, Path(env["PLAYWRIGHT_BROWSERS_PATH"])]
    for installation in installations:
        entries.extend(sorted(installation.rglob("*")))
    for path in entries:
        info = path.lstat()
        digest.update(encoded([str(path), info.st_mode, info.st_dev, info.st_ino, info.st_ctime_ns, info.st_size]))
    return digest.digest()


def outstanding_budget_failure(root, revision, suite=None):
    # Legacy/standalone measurements on this exact revision remain material evidence.
    # A failed invocation outside the witnessed runner cannot be bypassed by starting it.
    for path in ((root / "diagnostics/v04").glob("paired-*/summary.json") if suite != "v04-1-scheduling-growth" else ()):
        report = json.loads(inside(root / "diagnostics/v04", path).read_text())
        if report.get("revision") == revision:
            targets = report.get("targets", {})
            require(len(targets) == 8 and all(v is True for v in targets.values()),
                    "Unresolved ordered performance failure at this exact revision")
    for path in ((root / "diagnostics/v041").glob("growth-*/summary.json") if suite != "v04-paired-runtime" else ()):
        report = json.loads(inside(root / "diagnostics/v041", path).read_text())
        if report.get("source", {}).get("revision") == revision:
            require(report.get("passed") is True, "Unresolved growth failure at this exact revision")


def native_main(root, suites, input_digest, corroborate, execute_missing):
    root = root.resolve()
    os.umask(0o077)
    env = native_environment(root)
    try:
        hybrid_environment = None
        if any(s.name in HYBRID_LOCAL_FIXTURES and not s.prerequisite and not s.withdrawal for s in suites):
            hybrid_environment = approved_hybrid_environment(os.environ)
        os.environ.clear()
        os.environ.update(env)
        context = fingerprint(root, suites, input_digest, env, hybrid_environment)
        state = anchor(root, execute_missing)
        directory = private_dir(root / "diagnostics/registered" / context["revision"], execute_missing)
        store = private_dir(state / context["revision"], execute_missing)
        with exclusive(state):
            metadata = dependency_metadata(root, env, suites, hybrid_environment)
            def check_inputs():
                nonlocal metadata
                check_index(root)
                require(git(root, "rev-parse", "HEAD") == context["revision"] and
                        not git(root, "status", "--porcelain=v1", "--untracked-files=all")
                        and input_digest() == context["source"], "Source or test inputs changed")
                refreshed = dependency_metadata(root, env, suites, hybrid_environment)
                if refreshed != metadata:
                    require(fingerprint(root, suites, input_digest, env, hybrid_environment) == context, "Installed dependencies changed during suite")
                    metadata = refreshed
            report = run_registered(root, suites, context, env, store, directory, corroborate, execute_missing, check_inputs,
                                    lambda: quarantine_build_outputs(root, directory), hybrid_environment)
            if report["complete"]:
                for suite in suites:
                    if suite.name in PERFORMANCE and not suite.withdrawal:
                        outstanding_budget_failure(root, context["revision"], suite.name)
            # Re-probe actual host dependencies at the end, outside every timed arm.
            require(fingerprint(root, suites, input_digest, env, hybrid_environment) == context, "Candidate or verification dependencies changed during run")
            atomic(directory / "evaluation.json", report, replace=True)
            print(json.dumps({"verification": "completed" if report["complete"] else "failed",
                              "evaluation": str((directory / "evaluation.json").relative_to(root)),
                              "counts": dict(Counter(row["status"] for row in report["suites"]))}), flush=True)
            return int(not report["complete"])
    except (ValueError, KeyError, OSError, subprocess.SubprocessError, postgres_fixture.PrerequisiteError) as exc:
        # Subprocess/provider exception payloads can contain machine-specific or private inputs.
        print(json.dumps({"verification": "failed", "error": type(exc).__name__,
                          "invariant": str(exc) if type(exc) is ReceiptError else "verification prerequisite or evidence unavailable"}),
              flush=True)
        return 1
