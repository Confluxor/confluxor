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
import subprocess
import tarfile
import tempfile
import xml.etree.ElementTree as etree

PORTAL = Path(__file__).resolve().parents[1]
ROOT = PORTAL.parents[1]
EVIDENCE = PORTAL / "evidence"
BASE = "dcf70bbb828b9ea9cdd0004fffb6576071ab81de"
PROFILES = ("fast", "isolated", "baseline", "cross-browser", "security", "accessibility", "visual",
            "capture-visual", "performance", "headless", "native", "full", "integrated")
MANIFEST = ROOT / "docs/frontend/v06.1/acceptance.json"
protected = ["src", "tests", "scripts", "config", "deploy", "governance", ".github", "README.md",
             "ROADMAP.md", "CHANGELOG.md", "LICENSE", "NOTICE"]
steps = {}
counts = {}
artifacts = {}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, text=True).strip()


def step(name, command, env=None, cwd=PORTAL, timeout=480):
    result = EVIDENCE / (name + ".log")
    with result.open("w") as log:
        log.write(" ".join(command) + "\n")
        log.flush()
        try:
            exit_code = subprocess.run(command, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=timeout).returncode
        except (FileNotFoundError, subprocess.TimeoutExpired) as exception:
            log.write(type(exception).__name__ + "\n")
            exit_code = 127 if isinstance(exception, FileNotFoundError) else 124
    steps[name] = {"status": "passed" if exit_code == 0 else "failed", "exit": exit_code, "log": result.name}
    print(f"{name} exit {exit_code}")
    return exit_code == 0


def blocked(name, reason):
    steps[name] = {"status": "blocked", "diagnostic": reason}
    print(f"{name} blocked. {reason}")


def artifact(name, ref):
    path = EVIDENCE / ref
    if path.is_file():
        artifacts[name] = {"file": ref, "sha256": sha256(path.read_bytes()).hexdigest()}


def blocked_cases(name, selected, reason):
    blocked(name, reason)
    counts[name] = dict(selected=selected, entered=0, passed=0, failed=0, skipped=0, blocked=selected)


def disposable_backend(lane):
    name = "baseline" if lane == "browser" else "headless"
    selected = 3 if lane == "browser" else 1
    if not all(shutil.which(program) for program in ("dotnet", "openssl", "initdb", "postgres", "pg_ctl", "psql")):
        blocked_cases(name, selected, "Missing .NET, OpenSSL or PostgreSQL 17 fixture executables.")
        return
    if git("diff", "--name-only", BASE, "HEAD", "--", *protected) or git("status", "--porcelain", "--", *protected):
        blocked_cases(name, selected, "Current protected backend tree differs from the exact baseline.")
        return
    step(name, ["python3", "-I", "-B", "tools/baseline_backend.py", lane], timeout=1800)
    output = (EVIDENCE / (name + ".log")).read_text(errors="replace")
    outcomes = Counter(re.findall(r"^test_.* \.\.\. (ok|FAIL|ERROR|skipped .*)$", output, flags=re.MULTILINE))
    skipped = sum(n for verdict, n in outcomes.items() if verdict.startswith("skipped"))
    entered = outcomes["ok"] + outcomes["FAIL"] + outcomes["ERROR"]
    counts[name] = dict(selected=selected, entered=entered, passed=outcomes["ok"], failed=entered-outcomes["ok"],
                        skipped=skipped, blocked=max(0, selected-entered-skipped))
    if entered != selected:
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
    with tempfile.TemporaryDirectory(prefix="orchestrix-v061-static-") as directory:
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
        if step("static-build", ["dotnet", "publish", "src/Orchestrix.Worker/Orchestrix.Worker.csproj", "-c", "Release",
                                 "--no-self-contained", "--disable-build-servers", "-m:1", "-o", str(worker)], cwd=target):
            step("static-proposal", ["python3", "-I", "-B", "tools/static_host_check.py",
                                     str(worker / "Orchestrix.Worker.dll"), str(PORTAL / "dist")])


def test_summary(path):
    cases = etree.parse(path).getroot().findall(".//testcase")
    result = Counter()
    for case in cases:
        if case.find("skipped") is not None:
            result["skipped"] += 1
        elif case.find("failure") is not None or case.find("error") is not None:
            result["failed"] += 1
        else:
            result["passed"] += 1
    return {"selected": len(cases), "entered": len(cases) - result["skipped"], "blocked": 0,
            **{key: result[key] for key in ("passed", "failed", "skipped")}}


def browsers(profile, prerequisite=None, *, label='browser', env=None, probe=True):
    firefox_webkit = profile in ("cross-browser", "full", "isolated")
    visual = profile == "visual"
    capture = profile == "capture-visual"
    project = [] if firefox_webkit else ["--project=chromium"]
    tags = {"security": "scope|untrusted|revocation|expired|stale|OAuth|negative|role|suppressed|default|authority|credential",
            "accessibility": "@accessibility", "visual": "@visual", "capture-visual": "@visual",
            "performance": "@performance"}
    grep = ["--grep", tags[profile]] if profile in tags else []
    if profile in ("accessibility", "cross-browser"):
        grep += ["--grep-invert", "@visual"]
    env = dict(os.environ if env is None else env)
    env["FRONTEND_BROWSER_LABEL"] = label
    env["FRONTEND_VISUAL_CANDIDATES"] = "1" if capture else "0"
    list_args = ["npm", "run", "browser", "--", "--list", *project, *grep]
    if not step(label + "-inventory", list_args, env):
        blocked(label, "Playwright test discovery failed.")
        return
    log = (EVIDENCE / (label + "-inventory.log")).read_text()
    entries = re.search(r"Total: (\d+) tests?", log)
    selected = int(entries[1]) if entries else 0
    if not selected:
        blocked(label, "No Playwright tests selected.")
        return
    if prerequisite:
        recorded = EVIDENCE / "browser-prerequisites.json"
        if prerequisite.resolve() != recorded.resolve():
            shutil.copyfile(prerequisite, recorded)
        results = json.loads(recorded.read_text())
        required = {"chromium", "firefox", "webkit"} if firefox_webkit else {"chromium"}
        available = {item["browser"] for item in results if item["status"] == "available"}
        # A previously recorded refusal can defer a lane. Launch is always verified afresh before qualification.
        ready = required <= available and (not probe or step("browser-prerequisites", ["node", "tools/probe-browsers.mjs", *sorted(required)], env))
    else:
        ready = step("browser-prerequisites", ["node", "tools/probe-browsers.mjs", *([] if firefox_webkit else ["chromium"])], env)
    if not ready:
        blocked_cases(label, selected, "One or more required browsers could not start. See browser-prerequisites.json.")
        artifact("browserPrerequisites", "browser-prerequisites.json")
        return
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
    step(label, ["npm", "run", "browser", "--", *project, *grep,
                "--update-snapshots" if capture else "--update-snapshots=none"], env, timeout=1800)
    if junit.is_file():
        counts[label] = test_summary(junit)
        counts[label]["blocked"] = max(0, selected - counts[label]["selected"])
        counts[label]["selected"] = selected
        artifact(label + "JUnit", junit.name)


def native(env, install_browsers):
    browser_env = dict(env)
    browser_env.setdefault("PLAYWRIGHT_BROWSERS_PATH", str(ROOT / "diagnostics/browser-tools/browsers"))
    browser_env["PLAYWRIGHT_MODULE"] = str(PORTAL / "node_modules/playwright")
    if install_browsers:
        step("browser-install", ["npm", "exec", "--offline", "--", "playwright", "install", "chromium", "firefox", "webkit"],
             browser_env, timeout=1200)
    pinned = step("browser-pins", ["python3", "-I", "-B", str(ROOT / "scripts/browser_tools.py")], browser_env)
    receipt = EVIDENCE / "browser-prerequisites.json"
    receipt.unlink(missing_ok=True)
    if pinned:
        step("browser-prerequisites", ["node", "tools/probe-browsers.mjs"], browser_env)
    if receipt.is_file() and pinned:
        for profile, label in [("cross-browser","browser"), ("security","security"), ("accessibility","accessibility"),
                               ("performance","performance"), ("capture-visual","visual-candidates"), ("visual","visual")]:
            browsers(profile, receipt, label=label, env=browser_env, probe=False)
    else:
        blocked("browser", "Pinned browser prerequisites are unavailable.")
    postgres_code = (
        "import json, pathlib, sys; sys.path.insert(0, str(pathlib.Path(sys.argv[1]).resolve())); "
        "import postgres_fixture; receipt = postgres_fixture.run_preflight(); "
        "print(json.dumps(receipt)); raise SystemExit(receipt['status'] != 'passed')"
    )
    postgres = step("postgres-prerequisites", ["python3", "-I", "-B", "-c", postgres_code, str(ROOT / "scripts")], browser_env)
    if postgres:
        if pinned and receipt.is_file() and any(item["browser"] == "chromium" and item["status"] == "available"
                                               for item in json.loads(receipt.read_text())):
            os.environ["PLAYWRIGHT_BROWSERS_PATH"] = browser_env["PLAYWRIGHT_BROWSERS_PATH"]
            disposable_backend("browser")
        else:
            blocked_cases("baseline", 3, "Pinned Chromium is unavailable.")
        disposable_backend("headless")
    else:
        blocked_cases("baseline", 3, "PostgreSQL prerequisite unavailable.")
        blocked_cases("headless", 1, "PostgreSQL prerequisite unavailable.")
    static_proposal()
    blocked("integrated", "Final accepted V06 and an independently reviewed exact integration tree are pending.")


def coverage_meets(metrics):
    return metrics["lines"]["pct"] >= 90 and metrics["branches"]["pct"] >= 85


def report(profile, revision, backend):
    inventory = json.loads(MANIFEST.read_text())
    results = {"schemaVersion": 1, "profile": profile, "frontendRevision": revision,
               "frontendTree": git("rev-parse", "HEAD^{tree}"), "workingTreeDirty": bool(git("status", "--porcelain")),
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
    (EVIDENCE / "acceptance.json").write_text(json.dumps(results, indent=2) + "\n")
    lines = ["<!doctype html><html lang='en'><meta charset='utf-8'><title>Orchestrix frontend acceptance</title>",
             "<h1>Orchestrix frontend acceptance</h1>", f"<p>{escape(profile)} · {escape(revision)}</p>",
             f"<p>Backend {escape(backend)} · Working tree {'changed' if results['workingTreeDirty'] else 'clean'}</p>",
             "<h2>Checks</h2><ul>"]
    for key, value in steps.items():
        link = f" · <a href='{escape(value['log'])}'>Diagnostic log</a>" if "log" in value else ""
        lines.append(f"<li>{escape(key)} · {escape(value['status'])}{link} {escape(value.get('diagnostic',''))}</li>")
    lines += ["</ul><h2>Test evidence</h2><p><a href='acceptance.json'>Machine-readable results and artifact identities</a></p>",
              "<p><a href='../playwright-report/browser/index.html'>Playwright details, when generated</a></p>",
              "<pre>" + escape(json.dumps(counts, indent=2)) + "</pre>",
              "<h2>Capability disposition</h2><table><thead><tr><th>Capability</th><th>Interface</th><th>Status</th><th>Authored test</th></tr></thead><tbody>"]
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
    parser.add_argument("--browser-prerequisite-receipt", type=Path)
    parser.add_argument("--install-browsers", action="store_true", help="install pinned project-local browsers for the native profile")
    args = parser.parse_args()
    profile = args.profile
    if args.install_browsers and profile != "native":
        parser.error("--install-browsers requires the native profile")
    EVIDENCE.mkdir(exist_ok=True)
    revision = git("rev-parse", "HEAD")
    if args.frontend_revision and (revision != args.frontend_revision or git("status", "--porcelain")):
        blocked("revision", "Expected an exact clean frontend revision.")
        return report(profile, revision, args.backend_revision)
    if profile != "integrated" and args.backend_revision != BASE:
        blocked("revision", "Only the baseline Worker is authorized in these profiles.")
        return report(profile, revision, args.backend_revision)
    for target in ("unit.xml", "browser.xml", "assets.json"):
        (EVIDENCE / target).unlink(missing_ok=True)
    env = dict(os.environ)
    env.setdefault("npm_config_cache", str(PORTAL / "evidence/npm-cache"))
    if not step("dependency-restore", ["npm", "ci", "--ignore-scripts", "--no-audit"], env):
        return report(profile, revision, args.backend_revision)
    step("lint", ["npm", "run", "lint"], env)
    step("control-inventory", ["node", "tools/control-inventory.mjs", "--check"], env)
    built = step("production-build", ["npm", "run", "build"], env)
    step("unit", ["npm", "run", "coverage"], env)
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
        browsers(profile, args.browser_prerequisite_receipt)
    if built and profile in ("full", "baseline"):
        if profile == "full" and steps.get("browser", {}).get("status") == "blocked":
            blocked_cases("baseline", 3, "Browser prerequisite unavailable; baseline fixture would require the same Chromium.")
        else:
            disposable_backend("browser")
    if built and profile == "headless":
        disposable_backend("headless")
    if built and profile == "native":
        native(env, args.install_browsers)
    if profile in ("full", "integrated"):
        blocked("integrated", "Environment C requires the final accepted V06 revision, reviewed integration and the complete functional suite.")
    return report(profile, revision, args.backend_revision)


if __name__ == "__main__":
    raise SystemExit(main())
