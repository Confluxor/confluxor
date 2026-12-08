"""Project bounded observations from the exact V06 remediation workloads."""
import csv
from contextlib import contextmanager, suppress
import hashlib
import importlib
import importlib.util
import json
import os
from pathlib import Path
import re
import selectors
import signal
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = {
    "portable": ("persistence", "v06_portable_postgresql_tls", "PortableDatabaseTls", None),
    "choices": ("engineering", "v06_deployment_choices", "DeploymentChoices", None),
    "profiles": ("engineering", "test_installed_runtime", "InstalledEngineeringWorker", "test_qualified_provider_profiles"),
    "prepaid": ("engineering", "v06_prepaid_https_observer", "ProvisionedPrepaid", "ProvisionedPrepaid"),
    "joined": ("engineering", "v06_joined_pilot_restore", "JoinedPilotRecovery", None),
    "shared": ("engineering", "v06_shared_client_balances", "SharedClientBalances", None),
}
# Exact post-images from the unapplied proposals. The operator must supply
# each approved identifier explicitly when verifying a candidate containing it.
PROPOSED_FIXTURES = {
    "portable": ("tests/independent/persistence/v06_portable_postgresql_tls.py",
                 "f0db68bb6b8e32802c678d88d4920e47505aadab6108da6fc8cb6c0c774f4612"),
    "joined": ("tests/independent/engineering/v06_joined_pilot_restore.py",
               "c82a3e0826d83d0924401b99ddceb5b4e65dc1f95061b910e7f2d94e6b8d0060"),
    "shared": ("tests/independent/engineering/v06_shared_client_balances.py",
               "43a595afb2c35dd9685fb1379f21ec8ff0213ba6f422a5f2942cb7c7ee595cf0"),
}
BROWSERS = {
    "team": ("Portal", "tests/independent/clients/PortalBrowserChecks.mjs"),
    "reporting": ("Reporting", "tests/independent/reporting/clients/ReportingPortalBrowserChecks.mjs"),
}
STATES = {"Queued", "Running", "AwaitingClarification", "Deferred", "Completed", "Failed", "Interrupted", "Cancelled"}
REASONS = {"None", "PolicyDeferred", "PolicyDenied", "CapacityExhausted", "InvalidEngineeringOutput",
           "VerificationFailed", "WorkUnavailable", "DispatchUncertain", "ProviderUnavailable"}
RUN = re.compile(r"/api/v1/workspaces/[0-9a-f-]{36}/backlog/[0-9a-f-]{36}/runs/[0-9a-f-]{36}")
ANSWER = re.compile(r"/api/v1/runs/[0-9a-f-]{36}/clarification/answer")


def emit(**observation):
    print(json.dumps(observation, sort_keys=True))


def browser(kind):
    label, path = BROWSERS[kind]
    with subprocess.Popen(["node", path], cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          start_new_session=True) as child, selectors.DefaultSelector() as poll:
        poll.register(child.stdout, selectors.EVENT_READ)
        deadline = time.monotonic() + 180
        window = bytearray()
        timed_out = False
        while True:
            remaining = max(0, deadline - time.monotonic())
            if remaining == 0 or not poll.select(remaining):
                with suppress(ProcessLookupError):
                    os.killpg(child.pid, signal.SIGKILL)
                timed_out = True
                break
            block = os.read(child.stdout.fileno(), 4096)
            if not block:
                break
            window.extend(block)
            del window[:-65536]
        try:
            exit_code = child.wait(timeout=5)
        except subprocess.TimeoutExpired:
            with suppress(ProcessLookupError):
                os.killpg(child.pid, signal.SIGKILL)
            exit_code = child.wait(timeout=5)
            timed_out = True

    output = window.decode(errors="replace")
    pattern = rf"^{label} browser checks: (\d{{1,4}}) passed, (\d{{1,4}}) failed, (\d{{1,4}}) skipped\.$"
    summaries = re.findall(pattern, output, re.MULTILINE)
    if not timed_out and exit_code == 0 and len(summaries) == 1:
        passed, failed, skipped = map(int, summaries[0])
        emit(kind="browser-counts", passed=passed, failed=failed, skipped=skipped)
        return int(not passed or bool(failed or skipped))
    source_line = re.search(rf"{Path(path).name}:(\d{{1,4}}):\d{{1,4}}", output)
    if timed_out:
        category = "execution-timeout"
    elif "browserType.launch" in output:
        category = "browser-launch"
    elif "TimeoutError" in output:
        category = "browser-invariant-timeout"
    elif "AssertionError" in output:
        category = "browser-assertion"
    else:
        category = "browser-execution"
    emit(kind="browser-failure", category=category, exit=exit_code,
         line=int(source_line[1]) if source_line else None,
         observed_pass_markers=len(re.findall(r"^PASS [^\n]+$", output, re.MULTILINE)))
    return 1


def observe_api(target, add):
    original_api = target.api
    original_cli = target.cli
    last_state = None
    run_index = 0
    runs = {}

    def state(result):
        status, data = result
        if not isinstance(data, dict):
            return status, "unreported", "unreported"
        job = data.get("state")
        reason = data.get("reason")
        return status, job if isinstance(job, str) and job in STATES else "other", (
            reason if isinstance(reason, str) and reason in REASONS else "other")

    def api(case, method, path, body=None, subject="owner"):
        nonlocal last_state, run_index
        result = original_api(case, method, path, body, subject)
        route = path.split("?", 1)[0]
        if method == "POST" and RUN.fullmatch(route) and "?mode=" in path:
            run_index += 1
            runs[route.rsplit("/", 1)[-1]] = (run_index, route)
        if method == "POST" and ANSWER.fullmatch(route):
            run_id = route.split("/")[4]
            ordinal, run_path = runs.get(run_id, (0, None))
            add(kind="clarification", run=ordinal, observed=result[0])
            if result[0] == 202 and run_path is not None:
                # Read the rejected admission checkpoint without repeating the mutation.
                try:
                    status, job, reason = state(original_api(case, "GET", run_path, None, subject))
                    add(kind="clarification-checkpoint", run=ordinal, observed=status, state=job, reason=reason)
                except (OSError, ValueError):
                    add(kind="clarification-checkpoint", run=ordinal, state="unavailable")
        if method == "GET" and RUN.fullmatch(route):
            ordinal, _ = runs.get(route.rsplit("/", 1)[-1], (0, None))
            current = (ordinal, *state(result))
            if current != last_state:
                last_state = current
                ordinal, status, job, reason = current
                add(kind="run-state", run=ordinal, observed=status, state=job, reason=reason)
        if method == "GET" and route.endswith("/activity/self") and isinstance(result[1], dict):
            case._remediation_activity = result[1]
        return result

    def cli(case, *args, **kwargs):
        result = original_cli(case, *args, **kwargs)
        previous = getattr(case, "_remediation_activity", None)
        if args and args[0] == "usage" and isinstance(previous, dict) and isinstance(result, dict):
            def stable(value):
                return {key: field for key, field in value.items() if key != "balanceAsOfUtc"}
            add(kind="client-usage-parity", stable_fields_equal=stable(previous) == stable(result),
                freshness_equal=previous.get("balanceAsOfUtc") == result.get("balanceAsOfUtc"))
        return result

    target.api = api
    target.cli = cli


def observe_profile_peers(target, add):
    wire = importlib.import_module("qualified_runtime")
    original_peer = wire.start_recipient
    original_subtest = target.subTest
    profiles = {"local", "metered", "subscription"}
    seen, errors, ordinal = (), (), 0

    def start_recipient(case, kind, revision, dispatches, failures):
        nonlocal seen, errors
        seen, errors = dispatches, failures
        return original_peer(case, kind, revision, dispatches, failures)

    @contextmanager
    def subtest(case, *args, **params):
        nonlocal ordinal
        author, reviewer = params.get("author"), params.get("reviewer")
        with original_subtest(case, *args, **params):
            try:
                yield
            finally:
                if author in profiles and reviewer in profiles:
                    ordinal += 1
                    add(kind="profile-peer", profile=ordinal, author=author, reviewer=reviewer,
                        dispatches_observed=len(seen), peer_errors=len(errors))

    wire.start_recipient = start_recipient
    target.subTest = subtest


def observe_portable(target, add):
    original = target.command.__func__

    def command(cls, tool, *args, **kwargs):
        if tool != "dotnet":
            return original(cls, tool, *args, **kwargs)
        stage = {("publish",): "file-based-sdk-publish",
                 ("build",): "direct-adapter-build",
                 ("migrate",): "portable-migration",
                 ("check-test-runtime",): "portable-runtime-check"}
        label = stage.get(args[:1], stage.get(args[1:2], "other-dotnet"))
        expected = kwargs.get("expected", 0)
        try:
            result = original(cls, tool, *args, **kwargs)
        except Exception as error:
            evidence = getattr(error, "evidence", {})
            observed = evidence.get("observedExit")
            add(kind=label, expected=expected, observed=observed if type(observed) is int else None)
            raise
        add(kind=label, expected=expected, observed=result.returncode)
        return result

    target.command = classmethod(command)


def fixture(kind):
    directory, module, classname, selection = FIXTURES[kind]
    relative = "tests/independent/" + directory
    sys.path.insert(0, str(ROOT / "scripts"))
    sys.path.insert(0, str(ROOT / relative))
    target = getattr(importlib.import_module(module), classname)
    rows = []

    def add(**observation):
        if len(rows) < 64:
            rows.append(observation)

    if kind == "portable":
        observe_portable(target, add)
    else:
        observe_api(target, add)
        if kind in {"choices", "profiles"}:
            observe_profile_peers(target, add)
    spec = importlib.util.spec_from_file_location("focused", Path(__file__).with_name("v06-focused-suite.py"))
    runner = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(runner)
    sys.argv[1:] = [relative, module + ".py"] + ([selection] if selection else [])
    try:
        return runner.main()
    finally:
        for row in rows:
            emit(**row)


def protected(base, revision, selected):
    keys = selected.split(",") if selected else []
    if len(keys) != len(set(keys)) or any(key not in PROPOSED_FIXTURES for key in keys):
        return 2
    expected = dict(PROPOSED_FIXTURES[key] for key in keys)
    actual = subprocess.check_output(
        ["git", "diff", "--no-renames", "--name-only", "-z", "--diff-filter=DMTUXB",
         base, revision, "--", "tests"], cwd=ROOT,
    )
    modified = {name.decode() for name in actual.split(b"\0") if name}
    if modified != expected.keys():
        emit(kind="protected-fixtures", expected=len(expected), observed=len(modified), matches=False)
        return 1
    for path, digest in expected.items():
        blob = subprocess.check_output(["git", "show", f"{revision}:{path}"], cwd=ROOT)
        if hashlib.sha256(blob).hexdigest() != digest:
            emit(kind="protected-fixtures", expected=len(expected), observed=len(modified), matches=False)
            return 1
    emit(kind="protected-fixtures", expected=len(expected), observed=len(modified), matches=True)
    return 0


def consolidate(directory):
    folder = Path(directory)
    executions = []
    focused_keys = {"selected", "testsRun", "testBodies", "failures", "errors", "skipped", "passed"}
    browser_keys = {"kind", "passed", "failed", "skipped"}
    with (folder / "results.tsv").open() as steps:
        for step in csv.DictReader(steps, delimiter="\t"):
            receipt = folder / (step["step"] + ".receipt")
            if receipt.exists():
                for line in receipt.read_text().splitlines():
                    if not line.startswith("{"):
                        continue
                    row = json.loads(line)
                    if row.keys() == focused_keys or (
                        row.keys() == browser_keys and row["kind"] == "browser-counts"
                    ):
                        step["execution"] = row
            executions.append(step)
    print(json.dumps(executions, indent=2))
    return 0


if __name__ == "__main__":
    args = sys.argv[1:]
    if len(args) == 4 and args[0] == "protected":
        sys.exit(protected(*args[1:]))
    if len(args) == 2 and args[0] == "consolidate":
        sys.exit(consolidate(args[1]))
    if len(args) == 2 and args[0] == "browser" and args[1] in BROWSERS:
        sys.exit(browser(args[1]))
    if len(args) == 2 and args[0] == "fixture" and args[1] in FIXTURES:
        sys.exit(fixture(args[1]))
    sys.exit(2)
