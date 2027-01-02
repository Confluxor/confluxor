#!/usr/bin/env python3
"""Partition registered CI selectors by verification level and platform."""
import argparse
import ast
from dataclasses import replace
import fnmatch
import importlib.util
import os
from pathlib import Path
import platform
import subprocess
import sys
import time
import json

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import v1_reference_extensions as native

INSTALLERS = "tests/independent/distribution/test_installers.py"
MAC_INSTALLER = "test_macos_packages_are_separate_and_have_architecture_and_version_metadata"
LINUX_INSTALLERS = (
    "test_build_rejects_symlink_and_wrong_platform_before_packaging",
    "test_build_rejects_missing_onboarding_before_packaging",
    "test_build_rejects_payload_changes_after_the_producer_inventory",
    "test_channel_metadata_pins_both_architectures_to_the_exact_file_digests",
    "test_windows_products_use_separate_identity_and_scope",
    "test_debian_cli_package_owns_the_launcher_and_excludes_runtime",
)


def load_reference():
    spec = importlib.util.spec_from_file_location("ci_reference_inventory", ROOT / "scripts/verify-v02.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def covers(suite, file):
    command = suite.command
    path = Path(file)
    if file in command:
        return True
    if path.parent.as_posix() in command and any(
            fnmatch.fnmatchcase(path.name, arg) for arg in command if isinstance(arg, str)):
        return True
    return (file, suite.name) in ((native.CLI_HELP, "v1-cli-help"),
                                  (native.EXPORT_TLS, "v1-cli-export-tls"))


def installer_suites(reference, original):
    # Verify that the platform split accounts for every actual fixture method.
    parsed = ast.parse((ROOT / INSTALLERS).read_text())
    methods = [node.name for node in ast.walk(parsed)
               if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)) and node.name.startswith("test_")]
    names = (*LINUX_INSTALLERS, MAC_INSTALLER)
    if len(methods) != len(names) or set(methods) != set(names):
        raise ValueError("Installer test platform coverage is incomplete")
    for group, selectors, tools in (
            ("linux", LINUX_INSTALLERS, ("dpkg-deb",)),
            ("mac", (MAC_INSTALLER,), ("pkgbuild", "productbuild", "pkgutil"))):
        yield ("offline" if group == "linux" else group), replace(original, name=original.name + "-" + group,
                             command=original.command + list(selectors),
                             tools=tools, expected_test_bodies=len(selectors))


def plan(reference):
    inventory = [*reference.reference_inventory(), *reference.retained_v07_inventory(),
                 *native.inventory(reference.Suite, reference.PYTHON)]
    if len({s.name for s in inventory}) != len(inventory):
        raise ValueError("Duplicate independent verification selector")
    flat = sorted(p.relative_to(ROOT).as_posix() for p in (ROOT / "tests/independent").glob("*/test_*.py"))
    if not flat:
        raise ValueError("Independent suite set is empty")
    private = {f"tests/independent/pilot/test_{name}_rebind.py" for name in (
        "blocked_run", "mixed_review", "resumable_run", "terminal_run",
        "uncertain_stage_run", "unresolved_run", "waiting_revision_run")}
    manual = private | {native.STOP_PATH}
    if {f for f in flat if f in native.MANUAL} != manual:
        raise ValueError("Unexpected change to manual inventory")
    selected = {}
    dispositions = {}
    for file in flat:
        if file in manual:
            dispositions[file] = ("release-manual", native.MANUAL[file])
            continue
        matches = [suite for suite in inventory if covers(suite, file)]
        if not matches:
            raise ValueError("Unregistered CI independent test: " + file)
        for suite in matches:
            if suite.withdrawal:
                raise ValueError("Unexpected withdrawal in independent CI: " + suite.name)
            if file == INSTALLERS:
                for group, split in installer_suites(reference, suite):
                    selected[split.name] = (group, split)
                dispositions[file] = ("linux/mac", "all seven installer test bodies")
                continue
            journey = suite.name.removeprefix("v08-").replace("-", "_")
            qualified = (suite.name.startswith("v08-") and journey in native.JOURNEYS
                         and journey not in {*native.NATIVE_DATABASE, native.STAGE_CONTRACT})
            if qualified:
                group = "qualified"
            elif suite.name == "v08-at09-native" or file in (native.INGRESS_WINDOW, native.OWNER_APPROVAL, native.SENDER_SETTINGS, native.SENDER_SETUP):
                group = "mac"
            elif file.startswith(("tests/independent/governance/", "governance/tests/")):
                group = "governance"
            elif suite.kind == "offline" and not suite.postgres and not reference.uses_browser(suite):
                group = "offline"
            else:
                group = "integration"
            selected[suite.name] = (group, suite)
    # Include governance's independently registered Python test(s) and both
    # portal browser checks; the old shell glob never covered these paths.
    for suite in inventory:
        if suite.name.startswith("browser-") or any(
                "governance/tests" in arg for arg in suite.command if isinstance(arg, str)):
            selected[suite.name] = ("integration" if suite.name.startswith("browser-") else "governance", suite)
    for file, disposition in dispositions.items():
        print(f"DISPOSITION {file}: {disposition[0]} - {disposition[1]}", flush=True)
    if not all(any(g == group for g, _ in selected.values()) for group in
               ("governance", "offline", "integration", "mac", "qualified")):
        raise ValueError("Missing required verification group")
    return list(selected.values())


def qualified_parts(suite):
    # Split slow multi-class selectors without dividing any class fixture.
    # Check the full registered count before distributing the classes.
    journey = suite.name.removeprefix("v08-").replace("-", "_")
    classes, expected = native.JOURNEYS[journey]
    if len(classes) == 1:
        return [suite]
    command = suite.command
    if command[-len(classes):] != list(classes):
        raise ValueError("Unexpected qualified selector " + suite.name)
    discover = """
import json, sys, unittest
sys.path.insert(0, sys.argv[1])
module = __import__(sys.argv[2])
print(json.dumps([unittest.defaultTestLoader.loadTestsFromTestCase(
    getattr(module, cls)).countTestCases() for cls in sys.argv[3:]]))
"""
    counts = json.loads(subprocess.check_output(
        [sys.executable, "-I", "-B", "-c", discover, native.V08, "test_" + journey, *classes],
        cwd=ROOT, text=True))
    if len(counts) != len(classes) or min(counts) < 1 or sum(counts) != expected:
        raise ValueError("Qualified test count mismatch " + journey)
    return [replace(suite, command=command[:-len(classes)] + [cls], expected_test_bodies=count)
            for cls, count in zip(classes, counts)]


def integration_shard(suites, index):
    # Isolate each Docker journey on its own runner. Never drop a new suite.
    docker = [s for s in suites if "docker" in s.tools]
    ordinary = [s for s in suites if "docker" not in s.tools]
    if index < 7:
        return docker[index::7]
    runtime = "tests-independent-engineering-test_installed_runtime"
    if index == 15:
        return [s for s in ordinary if s.name == runtime]
    # Run all six clarification and inherited runtime bodies together.
    # Distribute its previous neighbours without acquiring another runner.
    slow = "tests-independent-engineering-test_v06_clarification_credit_attribution_postgresql"
    if index == 13:
        return [s for s in ordinary if s.name == slow]
    neighbours = [s for s in ordinary[6::8] if s.name not in (slow, runtime)]
    targets = (9, 11, 7, 10, 8, 12, 14)
    # Group 12 also runs T05. Share two expensive suites with the other
    # always-selected database groups so all PR scopes keep the same coverage.
    destinations = {
        "tests-independent-engineering-test_v06_approval_prerequisite_attribution_postgresql": 11,
        "tests-independent-engineering-test_v06_governance_effect_postgresql": 14,
    }
    for pos, suite in enumerate(neighbours):
        destinations.setdefault(suite.name, targets[pos % len(targets)])

    return [s for pos, s in enumerate(ordinary)
            if s.name not in (slow, runtime) and destinations.get(s.name, 7 + pos % 8) == index]


def pr_selector(suite):
    # Select the two PR cases in the mixed V08 admission suite. Full registration
    # and the original body counts apply unchanged on schedule and dispatch.
    choices = {
        "v08-admission": ("Admission", 3, ["test_at05_github_trigger_replay",
                                         "test_at07_cross_project_repository_isolation"]),
    }
    if suite.name not in choices:
        return suite
    cls, count, methods = choices[suite.name]
    if suite.command[-1] != cls or suite.expected_test_bodies != count:
        raise ValueError("Review focused test selection for " + suite.name)
    return replace(suite, command=suite.command[:-1] + [cls + "." + method for method in methods],
                   expected_test_bodies=len(methods))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("group", choices=("governance", "offline", "integration", "mac", "qualified"))
    parser.add_argument("--shard-index", type=int, default=0)
    parser.add_argument("--shard-count", type=int, default=1)
    args = parser.parse_args()
    count = {"governance": 1, "offline": 4, "integration": 16, "mac": 1, "qualified": 8}[args.group]
    if args.shard_count != count or not 0 <= args.shard_index < count:
        raise ValueError("Invalid CI shard parameters")
    if args.group in ("mac", "qualified"):
        if (sys.platform, platform.machine()) != ("darwin", "arm64"):
            raise ValueError("Native group requires macOS ARM64")
    elif sys.platform != "linux":
        raise ValueError("Linux group requires Linux")
    reference = load_reference()
    from engineering_custody import verification_checkout
    verification_checkout(ROOT)
    applicable = sorted((suite for group, suite in plan(reference) if group == args.group), key=lambda s: s.name)
    if args.group == "governance":
        # Exercise the signed release boundary with disposable evidence, never pilot data.
        cumulative = reference.cumulative_inventory()
        guard, = (s for s in cumulative if s.name == "v11-authenticated-acceptance-guard")
        applicable.append(guard)
        # Lightweight pull request regressions for the local ChatGPT sign-out and
        # the portal sign-in's connection to the credential guard.
        for name in ("v1-45-provider-logout", "v1-45-personal-sign-in-guard"):
            check, = (s for s in cumulative if s.name == name)
            applicable.append(check)
    if args.group == "offline":
        # Keep the four slowest fixtures on different runners. All remaining
        # selectors retain deterministic round-robin coverage.
        heavy = ("tests-independent-identity-test_issuer_lifecycle", "v1-cli-help",
                 "tests-independent-crypto-test_gateway_transport",
                 "tests-independent-pilot-test_operational_controls")
        applicable.sort(key=lambda s: heavy.index(s.name) if s.name in heavy else len(heavy))
    if args.group == "qualified":
        applicable = [part for original in applicable for part in qualified_parts(original)]
    if args.group == "integration":
        suites = integration_shard(applicable, args.shard_index)
    else:
        suites = applicable[args.shard_index::args.shard_count]
    if args.group == "integration":
        level = os.environ.get("CONFLUXOR_CI_LEVEL", "full")
        if level not in ("dev", "portal", "main", "full"):
            raise ValueError("Unknown integration scope")
        # Fail closed on inventory movement. A new selector must never displace
        # a mandatory smoke journey into an extended-only group.
        pinned = {0: "v08-admission", 1: "v08-execution-boundary", 4: "v08-recovery",
                  6: "v08-remote-source-delivery", 9: "integrated-global-funding-ceilings-native",
                  11: "tests-independent-persistence-test_b_postgresql",
                  12: "tests-independent-persistence-test_t05_postgresql",
                  14: "tests-independent-engineering-test_v06_membership_attribution_postgresql",
                  15: "tests-independent-engineering-test_installed_runtime"}
        for index, name in pinned.items():
            if name not in {s.name for s in integration_shard(applicable, index)}:
                raise ValueError("Review integration coverage for " + name)
        if os.environ.get("GITHUB_EVENT_NAME") == "pull_request":
            # No other suite may silently fall out of the PR matrix.
            for index in (1, 4, 6, 15):
                if [s.name for s in integration_shard(applicable, index)] != [pinned[index]]:
                    raise ValueError("Unexpected release-only group membership")
            suites = [pr_selector(s) for s in suites]
    # Filter after partitioning to avoid moving unrelated PR checks between runners.
    if os.environ.get("GITHUB_EVENT_NAME") == "pull_request" and args.group in ("offline", "integration"):
        extended = {
            "offline": {"tests-independent-pilot-test_staged_runtime_install",
                        "tests-independent-distribution-test_installers-linux"},
            "integration": {"tests-independent-persistence-test_v07_guardrail_history_postgresql"},
        }[args.group]
        if not extended <= {s.name for s in applicable}:
            raise ValueError("Review extended qualification inventory")
        for suite in suites:
            if suite.name in extended:
                print("NIGHTLY AND RELEASE", suite.name, flush=True)
        suites = [s for s in suites if s.name not in extended]
    if not suites:
        raise ValueError("No independent test bodies selected for " + args.group)
    failures = []
    for suite in suites:
        started = time.monotonic()
        label = suite.name if args.group != "qualified" else suite.name + "/" + suite.command[-1]
        print(f"RUN {label}", flush=True)
        try:
            if suite.prerequisite or suite.withdrawal:
                raise ValueError("Selected required fixture has an unexpected disposition")
            if missing := reference.missing_prerequisites(suite):
                raise ValueError(missing)
            result = subprocess.run(suite.command, cwd=ROOT, env=reference.browser_tools.environment()
                                    if reference.uses_browser(suite) else os.environ.copy(),
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
            print(result.stdout, end="", flush=True)
            if result.returncode:
                raise ValueError(f"exit {result.returncode}")
            reference.corroborate(suite, result.stdout)
            print(f"PASS {suite.name}", flush=True)
        except (OSError, ValueError, subprocess.SubprocessError) as error:
            failures.append(suite.name)
            print(f"FAIL {suite.name}: {error}", flush=True)
        finally:
            elapsed = time.monotonic() - started
            print(f"TIME {label} {elapsed:.1f}s", flush=True)
            if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
                with open(summary, "a", encoding="utf-8") as report:
                    print(f"- {elapsed:.1f}s {label}", file=report)
    print(f"CI independent {args.group}: {len(suites)-len(failures)} passed; "
          f"{len(failures)} failed or unavailable; {len(suites)} applicable", flush=True)
    if failures:
        print("Failures: " + ", ".join(failures), flush=True)
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
