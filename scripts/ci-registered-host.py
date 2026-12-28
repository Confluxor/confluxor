#!/usr/bin/env python3
"""Run the existing portable and native host inventory on hosted CI runners.

The CI matrix must cover every registered host suite. Platform-specific fixtures
are routed only to compatible matrix jobs; a missing fixture on an applicable
runner is a failure, not a passing skip.
"""
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
import importlib.util
import os
import platform
from pathlib import Path
import subprocess
import time
import shutil
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import v1_reference_extensions as native


def load_inventory():
    spec = importlib.util.spec_from_file_location("ci_reference_inventory", ROOT / "scripts/verify-v02.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def applicable(name, platform):
    # The reference runner explicitly requires macOS for HOST_MAC. Its
    # PostgreSQL fixture requires Unix sockets and Docker requires a Linux
    # engine (rootless on Linux), not a Windows container engine.
    if name in native.HOST_MAC:
        return platform == "darwin"
    if name in native.HOST_POSTGRES or name in native.HOST_DOCKER:
        return platform in ("darwin", "linux")
    return True


def main():
    reference = load_inventory()
    reference.check_registration(
        "tools/ConfluxorHost/tests/*Checks.cs",
        [f"tools/ConfluxorHost/tests/{name}Checks.cs" for name in (*reference.PORTABLE, *native.HOST)])
    if set(reference.PORTABLE) & native.HOST.keys():
        raise ValueError("Duplicate conventional/native host suite registration")
    if sys.platform not in ("linux", "darwin", "win32"):
        raise ValueError("Unsupported CI platform")

    # Consume the same authored commands and success receipts as the local
    # verification inventory, rather than compiling native file apps as
    # PortableEntryPoint projects (which loses their #:project directives).
    portable_names = {"portable-" + name for name in reference.PORTABLE}
    portable = [suite for suite in reference.inventory() if suite.name in portable_names]
    host = {suite.name.removeprefix("native-host-"): suite
            for suite in native.inventory(reference.Suite, reference.PYTHON)
            if suite.name.startswith("native-host-")}
    if {suite.name for suite in portable} != portable_names or set(host) != set(native.HOST):
        raise ValueError("Incomplete CI host inventory")
    if len(portable) != len(portable_names):
        raise ValueError("Duplicate CI portable suite")

    # Check that the supported matrix still covers all cases.
    if any(not any(applicable(name, target) for target in ("darwin", "linux", "win32"))
           for name in host):
        raise ValueError("Native host suite is not covered by the CI matrix")
    # T05ExactApproval is a native Git/private Unix file-store fixture.
    # Windows returns before executing its test body; both Unix jobs must run it.
    suites = []
    for suite in portable:
        if suite.name == "portable-T05ExactApproval" and sys.platform == "win32":
            print(f"ROUTED {suite.name}: executed by compatible matrix jobs", flush=True)
        else:
            suites.append(suite)
    for name, suite in host.items():
        if applicable(name, sys.platform):
            suites.append(suite)
        else:
            print(f"ROUTED {suite.name}: executed by compatible matrix jobs", flush=True)

    scope = os.environ.get("CONFLUXOR_HOST_SCOPE", "full")
    if scope == "smoke":
        required = {"portable-CoreApiIdentity", "portable-T05DraftPublisher",
                    "native-host-GitHubReconcileContinuation", "native-host-GeneratedStageModelEvidence"}
        if sys.platform == "darwin":
            required.add("native-host-ManagementLoopbackHost")
            if platform.machine() == "x86_64" and os.environ.get("GITHUB_EVENT_NAME") == "pull_request":
                # Intel PR run 52196171463 exceeded the file-app deadline.
                # Keep this check on the five other hosts and in full qualification.
                required.remove("native-host-GitHubReconcileContinuation")
                print("RELEASE ONLY on Intel Mac: native-host-GitHubReconcileContinuation", flush=True)
        suites = [suite for suite in suites if suite.name in required]
        if {suite.name for suite in suites} != required:
            raise ValueError("Incomplete host smoke inventory")
    elif scope != "full":
        raise ValueError("Unknown host verification scope")

    with tempfile.TemporaryDirectory(prefix="confluxor-ci-build-") as directory:
        # Separate artifact trees prevent simultaneous writes to project outputs.
        # Keep database, Docker and OS-specific fixtures serial in the native lane.
        root = Path(directory).resolve()
        groups = [[s for s in suites if s.name.startswith(prefix)]
                  for prefix in ("portable-", "native-host-")]
        if not all(groups) or sum(map(len, groups)) != len(suites):
            raise ValueError("Unexpected host suite partition")
        with ThreadPoolExecutor(max_workers=2) as pool:
            futures = [pool.submit(run_suites, reference, group, root) for group in groups]
            results = [future.result() for future in futures]
        return max(results)


def run_suites(reference, suites, artifacts):
    timings = []
    failures = []
    for suite in suites:
        started = time.monotonic()
        print(f"RUN {suite.name}", flush=True)
        try:
            if suite.prerequisite or suite.withdrawal:
                raise ValueError("Selected CI suite has an unexpected disposition")
            if missing := reference.missing_prerequisites(suite):
                raise ValueError(missing)
            with ExitStack() as stack:
                env = dict(os.environ)
                if suite.name.startswith("native-host-"):
                    # Distinct file apps share only this job's incremental build tree.
                    env["CONFLUXOR_CI_NATIVE_ARTIFACTS"] = str(artifacts / "native")
                if suite.name.startswith("portable-"):
                    # Only reference projects are incremental. The entry project
                    # changes source, assembly name and references on every call.
                    for subtree in ("obj", "bin"):
                        entry = artifacts / subtree / "PortableEntryPoint"
                        if entry.exists():
                            shutil.rmtree(entry)
                    env["CONFLUXOR_CI_P2_ARTIFACTS"] = str(artifacts)
                if sys.platform == "darwin" and suite.name in reference.MACOS_PRIVATE_GIT_SCRATCH:
                    env["TMPDIR"] = stack.enter_context(tempfile.TemporaryDirectory(
                        prefix="confluxor-ci-", dir="/private/tmp"))
                result = subprocess.run(suite.command, cwd=ROOT, env=env, text=True,
                                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            print(result.stdout, end="", flush=True)
            if result.returncode:
                raise ValueError(f"exit {result.returncode}")
            reference.corroborate(suite, result.stdout)
            print(f"PASS {suite.name}", flush=True)
        except (OSError, ValueError, subprocess.SubprocessError) as error:
            failures.append(suite.name)
            print(f"FAIL {suite.name}: {error}", flush=True)
        finally:
            timings.append((time.monotonic() - started, suite.name))
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as report:
            print("### Host suite durations", file=report)
            for elapsed, name in sorted(timings, reverse=True):
                print(f"- {elapsed:.1f}s {name}", file=report)
    print(f"CI registered host suites: {len(suites)-len(failures)} passed, "
          f"{len(failures)} failed or unavailable; {len(suites)} applicable", flush=True)
    if failures:
        print("Failures: " + ", ".join(failures), flush=True)
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
