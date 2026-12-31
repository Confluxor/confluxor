"""Independent frontend profile runner. All evidence stays under the portal evidence directory."""
import argparse
from collections import Counter
from hashlib import sha256
from html import escape
import json
import os
from pathlib import Path
import platform
import re
import shutil
import signal
import socket
import subprocess
import sys
import tarfile
import tempfile
import time
import xml.etree.ElementTree as etree

PORTAL = Path(__file__).resolve().parents[1]
ROOT = PORTAL.parents[1]
EVIDENCE = PORTAL / "evidence"
sys.path.insert(0, str(PORTAL / "tools"))
from candidate_identity import matches_integration
from registered_native_cases import affected_native_passes, registered_native_passes
from case_inventory import (browser_junit, browser_list, python_passes, qualification_holds, require_exact,
                            unit_identities, verify_capabilities)

BASE = "dcf70bbb828b9ea9cdd0004fffb6576071ab81de"
PRODUCT_CHECKPOINT = "2e747525b7b4f45e4e1a2d73ad8a4699477485c3"
PRODUCT_PATHS = [
    "frontend/portal/src", "frontend/portal/index.html", "frontend/portal/package.json",
    "frontend/portal/package-lock.json", "frontend/portal/tsconfig.json", "frontend/portal/vite.config.ts",
]
PROFILES = ("fast", "isolated", "baseline", "cross-browser", "security", "accessibility", "visual",
            "capture-visual", "headless", "native", "full", "integrated")
OWNER_NATIVE = "CONFLUXOR_V061_OWNER_NATIVE"
NATIVE_ONLY = "Browser execution is environmentally blocked in this sandbox. Run verify-owner-native.sh from a normal native terminal."
NATIVE_BROWSER_ENGINES = ("chromium", "webkit")
MANDATORY_BROWSER_PROJECTS = (*NATIVE_BROWSER_ENGINES, "mobile")
MANDATORY_BROWSER_ARGS = tuple("--project=" + name for name in MANDATORY_BROWSER_PROJECTS)
NATIVE_BROWSER_LANES = (
    ("cross-browser", "browser"), ("security", "security"), ("accessibility", "accessibility"),
    ("capture-visual", "visual-candidates"), ("visual", "visual"),
)
BROWSER_STARTUP_ERROR = re.compile(
    r"browserType\.launch(?:PersistentContext)?:|Failed to launch the browser process|"
    r"Mach port rendezvous|bootstrap_check_in|Segmentation fault|Browser prerequisite cleanup failed", re.IGNORECASE
)
CRITICAL_MODULES = {
    "src/pages/installation-grants.ts": "installation grant identifiers used for scoped UI operations",
    "src/pages/engineering-routing.tsx": "exact consent for routing and execution changes",
    "src/pages/provider-registration.tsx": "enrolled provider lifecycle and consent",
    "src/pages/provider-sign-in.tsx": "owner sign-in, renewal, cancel and sign-out through the credential guard",
    "src/pages/installation-purpose-observations.tsx": "installation delivery and exception disclosure",
    "src/pages/telemetry-profiles.tsx": "installation telemetry selection and activation",
    "src/pages/workspace-delegated-policies.tsx": "delegated workspace policy and disclosure",
    "src/pages/funding-allocations.tsx": "installation funding allocation and reversal",
    "src/pages/personal-incidents.tsx": "current recipient and incident attribution",
    "src/pages/recovery-receipt.tsx": "exact historical settlement disclosure",
    "src/api.ts": "response and request boundary",
    "src/auth.ts": "issuer, PKCE and canonical identity",
    "src/app.tsx": "sign-in, workspace and mode authority",
    "src/routes.ts": "route and workspace selection",
    "src/session.tsx": "cancellation, polling and current authority",
    "src/pages/platform.tsx": "reference installation operations",
    "src/pages/data.tsx": "scoped data pagination and versioned source mutations",
    "src/page-boundary.tsx": "authority changes during navigation",
    "src/pages/engineering-generations.tsx": "approved provider, routing and execution profiles",
    "src/pages/configuration-lifecycle.tsx": "managed startup versioning, activation and rollback",
    "src/pages/configuration-plan.tsx": "versioned deployment configuration previews",
    "src/pages/personal-setup.tsx": "separately authenticated personal workspace setup",
    "src/pages/provider-models.tsx": "explicit metadata discovery authority",
    "src/pages/provider-model-qualification.tsx": "current model qualification",
    "src/pages/installation-evaluation.tsx": "purpose-bound installation quality and drift",
    "src/pages/workspace-provider-delegations.tsx": "recipient and grant bound authority and ambiguous operation recovery",
    "src/pages/team-workspace-creation.tsx": "installation grant and exact team creation replay",
    "src/pages/provider-configuration.tsx": "enrolled provider and model lifecycle with exact plan and confirmation",
    "src/pages/credential-references.tsx": "scoped public credential selection and validation",
    "src/pages/billing-reconciliation.ts": "dual-authority terminal receipt reconciliation",
    "src/pages/installation-infrastructure.tsx": "scope-bound public execution and observed host facts",
    "src/pages/installation-queue.tsx": "purpose-scoped diagnostic queue observation",
    "src/pages/installation-incidents.tsx": "aggregate incident source, freshness and suppression",
    "src/pages/installation-trust.tsx": "purpose-scoped trust policy and observed denials",
    "src/pages/run-history.tsx": "current run authorization and bounded checkpoint cursors",
    "src/pages/runtime-history.tsx": "explicit host measurement and runtime history scope",
    "src/pages/workspace-providers.tsx": "delegated provider restrictions and exact workspace policy",
    "src/pages/workspace-name.tsx": "managed workspace naming authority",
    "src/pages/personal-provider-evidence.tsx": "personal dispatch, qualified model and provider outcome disclosure",
    "src/pages/personal-cases.tsx": "exact attributed unresolved run dispatches",
    "src/pages/personal-governance.tsx": "exact principal and run personal decision evidence",
    "src/pages/installation-governance.tsx": "scope-bound retained installation decisions",
    "src/pages/funding-ceiling.tsx": "exact USD ceilings with current installation authority",
    "src/pages/installation-finance.tsx": "exact global resource amounts",
    "src/pages/installation-access.ts": "installation capability and session authority",
    "src/pages/installation.tsx": "installation-level authority and projections",
    "src/main.tsx": "portal bootstrap",
    "src/pages/engineer.tsx": "personal engineering workflows",
    "src/pages/workspace-directory.tsx": "principal-scoped directory and tenant selection",
    "src/pages/settings.tsx": "privileged configuration presentation",
    "src/pages/engineering-review.tsx": "exact approval, publication and recovery",
    "src/pages/execution.tsx": "scoped execution and chart evidence",
    "src/pages/financial.tsx": "scoped financial presentation",
    "src/pages/membership-admin.tsx": "membership and versioned credit",
    "src/pages/workspace-operations.tsx": "incident and receipt operations",
    "src/pages/workspace.tsx": "assignment, funding and Admin views",
    "src/pages/reports.tsx": "outcome and suppression",
}
MANIFEST = ROOT / "docs/frontend/v06.1/acceptance.json"
protected = ["src", "tests", "scripts", "config", "deploy", "governance", ".github", "README.md",
             "ROADMAP.md", "CHANGELOG.md", "LICENSE", "NOTICE"]
steps = {}
counts = {}
artifacts = {}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, text=True).strip()


def matches_product_checkpoint(revision):
    proof = subprocess.run(["git", "merge-base", "--is-ancestor", PRODUCT_CHECKPOINT, revision], cwd=ROOT,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return proof.returncode == 0 and not git("diff", "--name-only", PRODUCT_CHECKPOINT, revision, "--", *PRODUCT_PATHS)


def stop_group(process, grace=45):
    """Reap this step's process group, including children of npm and Playwright."""
    try:
        os.killpg(process.pid, signal.SIGTERM)
    except ProcessLookupError:
        return True
    deadline = time.monotonic() + grace
    while time.monotonic() < deadline:
        process.poll()
        try:
            os.killpg(process.pid, 0)
        except ProcessLookupError:
            return True
        time.sleep(0.1)
    try:
        os.killpg(process.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    process.wait(timeout=5)
    return False


def step(name, command, env=None, cwd=PORTAL, timeout=480):
    result = EVIDENCE / (name + ".log")
    graceful = True
    with result.open("w") as log:
        log.write(" ".join(command) + "\n")
        log.flush()
        try:
            process = subprocess.Popen(command, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT,
                                       start_new_session=True)
        except FileNotFoundError:
            log.write("FileNotFoundError\n")
            exit_code = 127
        else:
            try:
                exit_code = process.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                log.write("Step deadline expired. Stopping owned processes.\n")
                exit_code = 124
            finally:
                graceful = stop_group(process)
                if not graceful:
                    log.write("Owned process group required forced shutdown. Inspect teardown evidence.\n")
                    steps[name] = {"status": "failed", "exit": 125, "diagnostic": "Forced process shutdown", "log": result.name}
    if not graceful:
        print(f"{name} exit 125")
        return False
    steps[name] = {"status": "passed" if exit_code == 0 else "failed", "exit": exit_code, "log": result.name}
    print(f"{name} exit {exit_code}")
    return exit_code == 0


def blocked(name, reason):
    steps[name] = {**steps.get(name, {}), "status": "blocked", "diagnostic": reason}
    print(f"{name} blocked. {reason}")


def artifact(name, ref):
    path = EVIDENCE / ref
    if path.is_file():
        artifacts[name] = {"file": ref, "sha256": sha256(path.read_bytes()).hexdigest()}


def blocked_cases(name, selected, reason):
    blocked(name, reason)
    counts[name] = dict(selected=selected, entered=0, passed=0, failed=0, skipped=0, blocked=selected)


def backend_case_count(lane, integrated_revision):
    if integrated_revision:
        required = json.loads((MANIFEST.parent / "mandatory-cases.json").read_text())
        return sum(required[lane].values())
    return 4 if lane == "baseline" else 1


def disposable_backend(lane, env=None, *, integrated_revision=None):
    name = "baseline" if lane == "browser" else "headless"
    selected = backend_case_count(name, integrated_revision)
    if not all(shutil.which(program) for program in ("dotnet", "openssl", "initdb", "postgres", "pg_ctl", "psql")):
        blocked_cases(name, selected, "Missing .NET, OpenSSL or PostgreSQL 17 fixture executables.")
        return
    if integrated_revision is not None:
        if not matches_integration(ROOT, integrated_revision):
            blocked_cases(name, selected, "The integrated Worker source changed before the journey.")
            return
        env = dict(os.environ if env is None else env, CONFLUXOR_V061_INTEGRATION_REVISION=integrated_revision)
    elif git("diff", "--name-only", BASE, "HEAD", "--", *protected) or git("status", "--porcelain", "--", *protected):
        blocked_cases(name, selected, "Current protected backend tree differs from the exact baseline.")
        return
    step(name, ["python3", "-I", "-B", "tools/baseline_backend.py", lane], env, timeout=1800)
    output = (EVIDENCE / (name + ".log")).read_text(errors="replace")
    outcomes = Counter(re.findall(r"^test_.* \.\.\. (ok|FAIL|ERROR|skipped .*)$", output, flags=re.MULTILINE))
    skipped = sum(n for verdict, n in outcomes.items() if verdict.startswith("skipped"))
    entered = outcomes["ok"] + outcomes["FAIL"] + outcomes["ERROR"]
    counts[name] = dict(selected=selected, entered=entered, passed=outcomes["ok"], failed=entered-outcomes["ok"],
                        skipped=skipped, blocked=max(0, selected-entered-skipped))
    if "V061_BROWSER_STARTUP_BLOCKED" in output:
        counts[name]["entered"] = max(0, entered - 1)
        counts[name]["failed"] = max(0, counts[name]["failed"] - 1)
        counts[name]["blocked"] = selected - counts[name]["entered"] - skipped
        blocked(name, "Chromium failed to start in the Worker journey. Later browser cases were stopped.")
    elif entered != selected:
        match = re.search(r"PostgreSQL fixture prerequisite \[([^]]+)\]", output)
        diagnostic = "PostgreSQL prerequisite " + match[1] if match else "One or more exact cases did not execute."
        steps[name].update(status="blocked" if match else "failed", diagnostic=diagnostic)


def static_proposal():
    proposal_dir = ROOT / "docs/frontend/v06.1/proposals"
    metadata = json.loads((proposal_dir / "patch-identities.json").read_text())
    entry = next(proposal for proposal in metadata["proposals"] if proposal["file"] == "worker-static-assets.patch")
    patch = proposal_dir / entry["file"]
    if sha256(patch.read_bytes()).hexdigest() != entry["sha256"]:
        blocked("static-proposal", "Worker proposal digest differs from the reviewed input.")
        return
    with tempfile.TemporaryDirectory(prefix="confluxor-v061-static-") as directory:
        target = Path(directory).resolve()
        with tempfile.TemporaryFile() as archive:
            subprocess.run(["git", "archive", BASE], cwd=ROOT, stdout=archive, check=True)
            archive.seek(0)
            with tarfile.open(fileobj=archive) as extracted:
                extracted.extractall(target, filter="data")
        # Apply the checked proposal to an isolated baseline, without touching the accepted backend checkout.
        if not step("static-patch", ["git", "apply", "--no-index", str(patch)], cwd=target):
            return
        if any(sha256((target / post["path"]).read_bytes()).hexdigest() != post["sha256"] for post in entry["posts"]):
            blocked("static-proposal", "Worker proposal post-image digest differs.")
            return
        worker = target / "published"
        if step("static-build", ["dotnet", "publish", "src/Confluxor.Worker/Confluxor.Worker.csproj", "-c", "Release",
                                 "--no-self-contained", "--disable-build-servers", "-m:1", "-o", str(worker)], cwd=target):
            step("static-proposal", ["python3", "-I", "-B", "tools/static_host_check.py",
                                     str(worker / "Confluxor.Worker.dll"), str(PORTAL / "dist")])


def test_summary(path, *, startup_blocked=False):
    cases = etree.parse(path).getroot().findall(".//testcase")
    result = Counter()
    for case in cases:
        failure = case.find("failure")
        if failure is None:
            failure = case.find("error")
        if case.find("skipped") is not None:
            result["blocked" if startup_blocked else "skipped"] += 1
        elif failure is not None:
            details = failure.get("message", "") + "\n" + (failure.text or "")
            result["blocked" if startup_blocked and BROWSER_STARTUP_ERROR.search(details) else "failed"] += 1
        else:
            result["passed"] += 1
    return {
        "selected": len(cases), "entered": result["passed"] + result["failed"],
        **{key: result[key] for key in ("passed", "failed", "skipped", "blocked")},
    }


def browsers(profile, unavailable, *, label='browser', env=None):
    cross_browser = profile in ("cross-browser", "full", "isolated")
    visual = profile == "visual"
    capture = profile == "capture-visual"
    project = MANDATORY_BROWSER_ARGS if cross_browser else ("--project=chromium",)
    tags = {"security": "scope|untrusted|revocation|expired|stale|OAuth|negative|role|suppressed|default|authority|credential",
            "accessibility": "@accessibility", "visual": "@visual", "capture-visual": "@visual"}
    grep = ["--grep", tags[profile]] if profile in tags else []
    if profile in ("accessibility", "cross-browser"):
        grep += ["--grep-invert", "@visual"]
    env = dict(os.environ if env is None else env)
    env["FRONTEND_BROWSER_LABEL"] = label
    env["FRONTEND_VISUAL_CANDIDATES"] = "1" if capture else "0"
    list_args = ["npm", "run", "browser", "--", "--list", "--reporter=list", *project, *grep]
    if not step(label + "-inventory", list_args, env):
        blocked(label, "Playwright test discovery failed.")
        return
    log = (EVIDENCE / (label + "-inventory.log")).read_text()
    entries = re.search(r"Total: (\d+) tests?", log)
    selected = int(entries[1]) if entries else 0
    if not selected:
        blocked(label, "No Playwright tests selected.")
        return
    if unavailable:
        blocked_cases(label, selected, unavailable)
        return unavailable
    if visual or profile in ("isolated", "full"):
        snapshots = list((PORTAL / "tests/visual-baselines").rglob("*.png"))
        if len(snapshots) < 20:
            blocked(label if visual else "visual", "One or more reviewed initial mode snapshots are missing. Capture candidate images separately.")
            if visual:
                counts[label] = {"selected": selected, "entered": 0, "passed": 0, "failed": 0, "skipped": 0, "blocked": selected}
                return
            grep += ["--grep-invert", "@visual"]
    junit = EVIDENCE / (label + ".xml")
    junit.unlink(missing_ok=True)
    # A startup failure must stop the current lane before Playwright can replace its worker.
    passed = step(label, ["npm", "run", "browser", "--", "--max-failures=1", *project, *grep,
                          "--update-snapshots" if capture else "--update-snapshots=none"], env, timeout=1800)
    startup_blocked = not passed and BROWSER_STARTUP_ERROR.search((EVIDENCE / (label + ".log")).read_text(errors="replace"))
    if junit.is_file():
        counts[label] = test_summary(junit, startup_blocked=bool(startup_blocked))
        counts[label]["blocked"] += max(0, selected - counts[label]["selected"])
        counts[label]["selected"] = selected
        artifact(label + "JUnit", junit.name)
    if passed and env.get("CONFLUXOR_V061_INTEGRATION_REVISION"):
        try:
            require_exact(browser_list(log), browser_junit(junit))
        except (OSError, ValueError, KeyError, etree.ParseError) as error:
            steps[label].update(status="failed", diagnostic=str(error))
    if startup_blocked:
        reason = "A browser startup failure stopped this and all later browser lanes."
        if not junit.is_file():
            blocked_cases(label, selected, reason)
        else:
            blocked(label, reason)
        return reason
    return None


def probe_ready(receipt):
    if not receipt.is_file():
        return False
    try:
        results = json.loads(receipt.read_text())
    except (OSError, ValueError):
        return False
    if not isinstance(results, list) or len(results) != len(NATIVE_BROWSER_ENGINES):
        return False
    engines = set(NATIVE_BROWSER_ENGINES)
    for item in results:
        if not isinstance(item, dict) or item.get("status") != "available":
            return False
        name = item.get("browser")
        if not isinstance(name, str) or name not in engines:
            return False
        engines.remove(name)
    return not engines


def native(env, install_browsers, integrated_revision=None):
    if sys.platform != "darwin":
        return run_native(env, install_browsers, integrated_revision)
    # Firefox on macOS needs a canonical profile path and isolated application data.
    # The same private paths must reach discovery, engine probes and functional tests.
    with tempfile.TemporaryDirectory(prefix="confluxor-portal-browsers-") as directory:
        root = Path(directory).resolve(strict=True)
        for name in ("app", "cache"):
            (root / name).mkdir(mode=0o700)
        return run_native(dict(env, TMPDIR=str(root), MOZ_APP_DATA=str(root / "app"),
                               MOZ_LOCAL_APP_DATA=str(root / "cache")), install_browsers, integrated_revision)


def run_native(env, install_browsers, integrated_revision=None):
    browser_env = dict(env)
    browser_env.setdefault("PLAYWRIGHT_BROWSERS_PATH", str(ROOT / "diagnostics/browser-tools/browsers"))
    browser_env["PLAYWRIGHT_MODULE"] = str(PORTAL / "node_modules/playwright")
    if install_browsers:
        step("browser-install", ["npm", "exec", "--offline", "--", "playwright", "install", *NATIVE_BROWSER_ENGINES],
             browser_env, timeout=1200)
    pinned = step("browser-pins", ["python3", "-I", "-B", str(ROOT / "scripts/browser_tools.py")], browser_env)
    receipt = EVIDENCE / "browser-prerequisites.json"
    receipt.unlink(missing_ok=True)
    probed = pinned and step("browser-prerequisites", ["node", "tools/probe-browsers.mjs"], browser_env)
    ready = probed and probe_ready(receipt)
    unavailable = None if ready else "Pinned browser prerequisites did not pass. No browser workload was started."
    if ready and "FRONTEND_FIXTURE_PORT" not in browser_env:
        try:
            with socket.socket() as listener:
                listener.bind(("127.0.0.1", 0))
                browser_env["FRONTEND_FIXTURE_PORT"] = str(listener.getsockname()[1])
        except OSError:
            unavailable = "A private loopback port for the browser fixture is unavailable."
    artifact("browserPrerequisites", receipt.name)
    for profile, label in NATIVE_BROWSER_LANES:
        reason = browsers(profile, unavailable, label=label, env=browser_env)
        if reason:
            unavailable = reason
    postgres_code = (
        "import json, pathlib, signal, sys; sys.path.insert(0, str(pathlib.Path(sys.argv[1]).resolve())); "
        "signal.signal(signal.SIGTERM, signal.default_int_handler); "
        "import postgres_fixture; receipt = postgres_fixture.run_preflight(); "
        "print(json.dumps(receipt)); raise SystemExit(receipt['status'] != 'passed')"
    )
    postgres = step("postgres-prerequisites", ["python3", "-I", "-B", "-c", postgres_code, str(ROOT / "scripts")], browser_env)
    if postgres:
        if unavailable:
            blocked_cases("baseline", backend_case_count("baseline", integrated_revision), unavailable)
        else:
            if integrated_revision:
                disposable_backend("browser", browser_env, integrated_revision=integrated_revision)
            else:
                disposable_backend("browser", browser_env)
        if integrated_revision:
            disposable_backend("headless", env, integrated_revision=integrated_revision)
        else:
            disposable_backend("headless")
    else:
        blocked_cases("baseline", backend_case_count("baseline", integrated_revision), "PostgreSQL prerequisite unavailable.")
        blocked_cases("headless", backend_case_count("headless", integrated_revision), "PostgreSQL prerequisite unavailable.")
    if integrated_revision:
        with tempfile.TemporaryDirectory(prefix="confluxor-integrated-worker-") as directory:
            if matches_integration(ROOT, integrated_revision) and step("integrated-worker-build",
                    ["dotnet", "publish", "src/Confluxor.Worker/Confluxor.Worker.csproj", "-c", "Release",
                     "--no-self-contained", "--disable-build-servers", "-m:1", "-o", directory], env, cwd=ROOT):
                step("integrated-static-host", ["python3", "-I", "-B", "tools/static_host_check.py",
                     str(Path(directory) / "Confluxor.Worker.dll"), str(PORTAL / "dist")], env)
            elif "integrated-worker-build" not in steps:
                blocked("integrated-worker-build", "Source identity changed.")
    else:
        static_proposal()
        blocked("integrated", "Historical frontend qualification uses the delivered baseline.")


def coverage_meets(metrics):
    return metrics["lines"]["pct"] >= 90 and metrics["branches"]["pct"] >= 85


def report(profile, revision, backend):
    inventory = json.loads(MANIFEST.read_text())
    results = {"schemaVersion": 1, "profile": profile, "frontendRevision": revision,
               "frontendTree": git("rev-parse", "HEAD^{tree}"), "workingTreeDirty": bool(git("status", "--porcelain")),
               "productCheckpoint": PRODUCT_CHECKPOINT, "productCheckpointMatches": matches_product_checkpoint(revision),
               "backendRevision": backend, "environment": {"os": platform.system(), "release": platform.release(),
                "architecture": platform.machine(), "node": subprocess.getoutput("node --version")},
               "steps": steps, "tests": counts, "artifacts": artifacts,
               "capabilityDispositions": dict(Counter(row["status"] for row in inventory["capabilities"])),
               "absorbsFutureBackendAcceptance": False}
    if (PORTAL / "coverage/coverage-summary.json").is_file() and steps.get("unit", {}).get("status") == "passed":
        coverage = json.loads((PORTAL / "coverage/coverage-summary.json").read_text())
        results["sourceCoverage"] = coverage.pop("total")
        results["coverageTarget"] = {"lines": 90, "branches": 85, "met":
                                     coverage_meets(results["sourceCoverage"])}
        results["moduleCoverage"] = {Path(name).relative_to(PORTAL).as_posix(): metrics for name, metrics in coverage.items()}
        results["criticalCoverage"] = {}
        for name, boundary in CRITICAL_MODULES.items():
            metrics = results["moduleCoverage"].get(name)
            results["criticalCoverage"][name] = {
                "boundary": boundary, "targetMet": bool(metrics and coverage_meets(metrics)),
                "lines": metrics["lines"]["pct"] if metrics else None,
                "branches": metrics["branches"]["pct"] if metrics else None,
            }
    if profile == "integrated":
        try:
            expected = json.loads((MANIFEST.parent / "mandatory-cases.json").read_text())
            parents = verify_capabilities(inventory["capabilities"], expected)
            passed = {}

            def check_cases(lane, identities, step_name=None, count_lanes=None):
                require_exact(expected[lane], identities)
                receipts = [counts.get(name, {}) for name in (count_lanes or (lane,))]
                if (steps.get(step_name or lane, {}).get("status") == "passed" and
                        all(item.get("selected", 0) > 0 and item["selected"] == item.get("entered") == item.get("passed")
                            for item in receipts)):
                    passed[lane] = identities

            check_cases("unit", unit_identities(EVIDENCE / "unit.xml"))
            check_cases("verificationRunner", python_passes((EVIDENCE / "verification-runner.log").read_text()), "verification-runner")
            require_exact(expected["browser"], browser_list((EVIDENCE / "all-browser-cases.log").read_text()))
            if all(steps.get(lane, {}).get("status") == "passed" for lane in ("browser", "visual")):
                check_cases("browser", browser_junit(EVIDENCE / "browser.xml") + browser_junit(EVIDENCE / "visual.xml"),
                            count_lanes=("browser", "visual"))
            for lane in ("baseline", "headless"):
                if steps.get(lane, {}).get("status") == "passed":
                    check_cases(lane, python_passes((EVIDENCE / (lane + ".log")).read_text()))
            native_expected = expected.get("registeredNative", {})
            registered = registered_native_passes(ROOT, revision, native_expected)
            affected = affected_native_passes(ROOT, revision, native_expected,
                os.environ.get("CONFLUXOR_V061_AFFECTED_EVIDENCE"),
                os.environ.get("CONFLUXOR_V061_AFFECTED_EVIDENCE_SHA256"))
            passed["registeredNative"] = Counter(registered) | Counter(affected)
            results["registeredNativeCases"] = dict(registered)
            results["affectedNativeCases"] = dict(affected)
            holds = qualification_holds(parents, expected, passed)
            results["qualificationHolds"] = holds
            if holds:
                blocked("capability-qualification", "Required cases not yet verified: " + ", ".join(holds))
        except (OSError, ValueError, KeyError, etree.ParseError) as error:
            steps["case-identities"] = {"status": "failed", "diagnostic": str(error)}
        missing = [entry["id"] for entry in inventory["capabilities"]
                   if entry["status"] in {"backend-blocked", "bound-unmapped"}]
        if missing:
            blocked("capability-coverage", "Missing integration acceptance: " + ", ".join(missing))
        if any(not results.get("criticalCoverage", {}).get(name, {}).get("targetMet") for name in CRITICAL_MODULES):
            blocked("critical-coverage", "Every critical module requires at least 90% lines and 85% branches.")
        if not counts.get("verificationRunner", {}).get("passed") or not counts.get("unit", {}).get("passed"):
            blocked("test-evidence", "Missing deterministic test counts.")
        for name, result in counts.items():
            if result["passed"] != result["selected"] or result["entered"] != result["selected"]:
                if steps.get(name, {}).get("status") != "failed":
                    blocked(name, "One or more required cases lack a passing result.")
    (EVIDENCE / "acceptance.json").write_text(json.dumps(results, indent=2) + "\n")
    lines = ["<!doctype html><html lang='en'><meta charset='utf-8'><title>Confluxor frontend acceptance</title>",
             "<h1>Confluxor frontend acceptance</h1>", f"<p>{escape(profile)} · {escape(revision)}</p>",
             f"<p>Backend {escape(backend)} · Working tree {'changed' if results['workingTreeDirty'] else 'clean'}</p>",
             "<h2>Checks</h2><ul>"]
    for key, value in steps.items():
        link = f" · <a href='{escape(value['log'])}'>Diagnostic log</a>" if "log" in value else ""
        lines.append(f"<li>{escape(key)} · {escape(value['status'])}{link} {escape(value.get('diagnostic',''))}</li>")
    lines += ["</ul><h2>Test evidence</h2><p><a href='acceptance.json'>Machine-readable results and artifact identities</a></p>",
              "<p>Browser reports, when generated, are under playwright-report. Screenshots, traces and videos are under test-results.</p>",
              "<pre>" + escape(json.dumps(counts, indent=2)) + "</pre>",
              "<h2>Critical coverage</h2><table><thead><tr><th>Module</th><th>Boundary</th><th>Lines</th><th>Branches</th><th>Target</th></tr></thead><tbody>"]
    for name, metrics in results.get("criticalCoverage", {}).items():
        lines.append("<tr>" + "".join(f"<td>{escape(str(value))}</td>" for value in (
            name, metrics["boundary"], metrics["lines"], metrics["branches"], "Met" if metrics["targetMet"] else "Open")) + "</tr>")
    lines += ["</tbody></table>", "<h2>Capability disposition</h2><table><thead><tr><th>Capability</th><th>Interface</th><th>Status</th><th>Authored test</th></tr></thead><tbody>"]
    for entry in inventory["capabilities"]:
        lines.append("<tr>" + "".join(f"<td>{escape(str(entry[key] or 'Unassigned'))}</td>"
                                      for key in ("id", "interface", "status", "automatedTest")) + "</tr>")
    lines.append("</tbody></table></html>")
    (EVIDENCE / "index.html").write_text("\n".join(lines) + "\n")
    return int(any(result["status"] != "passed" for result in steps.values()))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--profile", default="fast", choices=PROFILES)
    parser.add_argument("--frontend-revision")
    parser.add_argument("--backend-revision", default=BASE)
    parser.add_argument("--browser-prerequisite-receipt", type=Path, help="attach an existing prerequisite receipt without running a probe")
    parser.add_argument("--install-browsers", action="store_true", help="install pinned project-local browsers for the native profile")
    args = parser.parse_args()
    profile = args.profile
    if profile in ("native", "integrated") and os.environ.get(OWNER_NATIVE) != "1":
        parser.error("use verify-owner-native.sh from a normal native terminal")
    if args.install_browsers and profile not in ("native", "integrated"):
        parser.error("--install-browsers requires the native profile")
    EVIDENCE.mkdir(exist_ok=True)
    revision = git("rev-parse", "HEAD")
    if args.frontend_revision and (revision != args.frontend_revision or git("status", "--porcelain")):
        blocked("revision", "Expected an exact clean frontend revision.")
        return report(profile, revision, args.backend_revision)
    if profile == "integrated" and (args.backend_revision != revision or
                                    not matches_integration(ROOT, args.frontend_revision or "")):
        blocked("revision", "Both exact revision arguments must match the clean, integrated checkout.")
        return report(profile, revision, args.backend_revision)
    if profile == "native" and (not args.frontend_revision or not matches_product_checkpoint(revision)):
        blocked("revision", "The owner-native run requires the accepted product checkpoint and an exact clean verification revision.")
        return report(profile, revision, args.backend_revision)
    if profile != "integrated" and args.backend_revision != BASE:
        blocked("revision", "Only the baseline Worker is authorized in these profiles.")
        return report(profile, revision, args.backend_revision)
    if args.browser_prerequisite_receipt:
        recorded = EVIDENCE / "browser-prerequisites-recorded.json"
        if args.browser_prerequisite_receipt.resolve() != recorded.resolve():
            shutil.copyfile(args.browser_prerequisite_receipt, recorded)
        artifact("recordedBrowserPrerequisites", recorded.name)
    for target in ("unit.xml", "browser.xml", "assets.json"):
        (EVIDENCE / target).unlink(missing_ok=True)
    env = dict(os.environ)
    env.pop("CONFLUXOR_V061_INTEGRATION_REVISION", None)
    env.setdefault("npm_config_cache", str(PORTAL / "evidence/npm-cache"))
    if not step("dependency-restore", ["npm", "ci", "--ignore-scripts", "--no-audit"], env):
        return report(profile, revision, args.backend_revision)
    step("lint", ["npm", "run", "lint"], env)
    step("control-inventory", ["node", "tools/control-inventory.mjs", "--check"], env)
    built = step("production-build", ["npm", "run", "build"], env)
    step("unit", ["npm", "run", "coverage"], env)
    step("verification-runner", ["python3", "-I", "-B", "tests/test_verify_runner.py"], env)
    summary = next((line.removeprefix("V061_RUNNER_CASES ") for line in
                    (EVIDENCE / "verification-runner.log").read_text().splitlines()
                    if line.startswith("V061_RUNNER_CASES ")), None)
    if summary:
        cases = json.loads(summary)
        counts["verificationRunner"] = dict(cases, entered=cases["selected"] - cases["skipped"], blocked=0)
    if (EVIDENCE / "unit.xml").is_file():
        counts["unit"] = test_summary(EVIDENCE / "unit.xml")
        artifact("unitJUnit", "unit.xml")
        result = counts["unit"]
        print(f"Frontend acceptance deterministic cases: {result['passed']} passed, {result['failed']} failed, {result['skipped']} skipped.")
    if built:
        step("asset-manifest", ["python3", "-I", "-B", "tools/build-manifest.py", "--check-budget"])
        artifact("productionAssets", "assets.json")
    if profile != "fast":
        step("dependency-audit", ["npm", "audit", "--json"], env)
        step("registry-signatures", ["npm", "audit", "signatures", "--json"], env)
    if built and profile not in ("fast", "baseline", "headless", "integrated", "native"):
        browsers(profile, NATIVE_ONLY, env=env)
    if profile in ("full", "baseline"):
        blocked_cases("baseline", 4, NATIVE_ONLY)
    if built and profile == "headless":
        disposable_backend("headless")
    if built and profile == "native":
        native(env, args.install_browsers)
    if built and profile == "integrated":
        env["CONFLUXOR_V061_INTEGRATION_REVISION"] = revision
        step("all-browser-cases", ["npm", "run", "browser", "--", "--list", "--reporter=list",
                                   *MANDATORY_BROWSER_ARGS], env)
        native(env, args.install_browsers, revision)
        if not matches_integration(ROOT, revision):
            blocked("revision-end", "Candidate identity changed during the integrated run.")
    if profile == "full":
        blocked("integrated", "Environment C requires the final accepted V06 revision, reviewed integration and the complete functional suite.")
    return report(profile, revision, args.backend_revision)


def interrupt(_signum, _frame):
    raise KeyboardInterrupt


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, interrupt)
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        signal.signal(signal.SIGTERM, signal.SIG_IGN)
        blocked("interrupted", "Verification was interrupted. Check teardown and completed lane logs.")
        report("interrupted", git("rev-parse", "HEAD"), BASE)
        raise SystemExit(130) from None
