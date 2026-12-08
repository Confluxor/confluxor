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
import xml.etree.ElementTree as etree

PORTAL = Path(__file__).resolve().parents[1]
ROOT = PORTAL.parents[1]
EVIDENCE = PORTAL / "evidence"
BASE = "dcf70bbb828b9ea9cdd0004fffb6576071ab81de"
PROFILES = ("fast", "isolated", "baseline", "cross-browser", "security", "accessibility", "visual",
            "capture-visual", "performance", "full", "integrated")
MANIFEST = ROOT / "docs/frontend/v06.1/acceptance.json"
protected = ["src", "tests", "scripts", "config", "deploy", "governance", ".github", "README.md",
             "ROADMAP.md", "CHANGELOG.md", "LICENSE", "NOTICE"]
steps = {}
counts = {}
artifacts = {}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, text=True).strip()


def step(name, command, env=None):
    result = EVIDENCE / (name + ".log")
    with result.open("w") as log:
        log.write(" ".join(command) + "\n")
        log.flush()
        try:
            exit_code = subprocess.run(command, cwd=PORTAL, env=env, stdout=log, stderr=subprocess.STDOUT,
                                       timeout=1800 if name == "browser" else 480).returncode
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


def disposable_backend():
    if not all(shutil.which(program) for program in ("dotnet", "openssl", "initdb", "postgres", "pg_ctl", "psql")):
        blocked("baseline", "Missing .NET, OpenSSL or PostgreSQL 17 fixture executables.")
        return
    if git("diff", "--name-only", BASE, "HEAD", "--", *protected) or git("status", "--porcelain", "--", *protected):
        blocked("baseline", "Current protected backend tree differs from the exact baseline.")
        return
    if not step("baseline", ["python3", "-I", "-B", "tools/baseline_backend.py"]):
        output = (EVIDENCE / "baseline.log").read_text(errors="replace")
        match = re.search(r"PostgreSQL fixture prerequisite \[([^]]+)\]", output)
        if match and "Ran 0 tests" in output:
            steps["baseline"].update(status="blocked", diagnostic="PostgreSQL prerequisite " + match[1])
            counts["baseline"] = {"selected": 1, "entered": 0, "passed": 0, "failed": 0, "skipped": 0, "blocked": 1}
            return
    counts["baseline"] = {"selected": 1, "entered": 1, "passed": int(steps["baseline"]["status"] == "passed"),
                          "failed": int(steps["baseline"]["status"] == "failed"), "skipped": 0, "blocked": 0}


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


def browsers(profile, prerequisite=None):
    firefox_webkit = profile in ("cross-browser", "full", "isolated")
    visual = profile == "visual"
    capture = profile == "capture-visual"
    project = [] if firefox_webkit else ["--project=chromium"]
    tags = {"security": "scope|untrusted|revocation|expired|stale|OAuth|negative|role|suppressed|default",
            "accessibility": "@accessibility", "visual": "@visual", "capture-visual": "@visual",
            "performance": "@performance"}
    grep = ["--grep", tags[profile]] if profile in tags else []
    if profile == "accessibility":
        grep += ["--grep-invert", "@visual"]
    env = dict(os.environ)
    env["FRONTEND_VISUAL_CANDIDATES"] = "1" if capture else "0"
    list_args = ["npm", "run", "browser", "--", "--list", *project, *grep]
    if not step("browser-inventory", list_args, env):
        blocked("browser", "Playwright test discovery failed.")
        return
    log = (EVIDENCE / "browser-inventory.log").read_text()
    entries = re.search(r"Total: (\d+) tests?", log)
    selected = int(entries[1]) if entries else 0
    if not selected:
        blocked("browser", "No Playwright tests selected.")
        return
    if prerequisite:
        shutil.copyfile(prerequisite, EVIDENCE / "browser-prerequisites.json")
        probe = json.loads((EVIDENCE / "browser-prerequisites.json").read_text())
        required = {"chromium", "firefox", "webkit"} if firefox_webkit else {"chromium"}
        available = {item["browser"] for item in probe if item["status"] == "available"}
        # A previously recorded refusal can defer a lane. Launch is always verified afresh before qualification.
        ready = required <= available and step("browser-prerequisites", ["node", "tools/probe-browsers.mjs", *sorted(required)])
    else:
        ready = step("browser-prerequisites", ["node", "tools/probe-browsers.mjs", *([] if firefox_webkit else ["chromium"])])
    if not ready:
        blocked("browser", "One or more required browsers could not start. See browser-prerequisites.json.")
        counts["browser"] = {"selected": selected, "entered": 0, "passed": 0, "failed": 0, "skipped": 0, "blocked": selected}
        artifact("browserPrerequisites", "browser-prerequisites.json")
        return
    if visual or profile in ("isolated", "full"):
        snapshots = list((PORTAL / "tests/visual-baselines").rglob("*.png"))
        if len(snapshots) < 20:
            blocked("visual", "One or more reviewed initial interface snapshots are missing. Capture candidate images separately.")
            if visual:
                counts["browser"] = {"selected": selected, "entered": 0, "passed": 0, "failed": 0, "skipped": 0, "blocked": selected}
                return
            grep += ["--grep-invert", "@visual"]
    (EVIDENCE / "browser.xml").unlink(missing_ok=True)
    step("browser", ["npm", "run", "browser", "--", *project, *grep,
                     "--update-snapshots" if capture else "--update-snapshots=none"], env)
    if (EVIDENCE / "browser.xml").is_file():
        counts["browser"] = test_summary(EVIDENCE / "browser.xml")
        counts["browser"]["blocked"] = max(0, selected - counts["browser"]["selected"])
        counts["browser"]["selected"] = selected
        artifact("browserJUnit", "browser.xml")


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
        results["sourceCoverage"] = json.loads((PORTAL / "coverage/coverage-summary.json").read_text())["total"]
    (EVIDENCE / "acceptance.json").write_text(json.dumps(results, indent=2) + "\n")
    lines = ["<!doctype html><html lang='en'><meta charset='utf-8'><title>Orchestrix frontend acceptance</title>",
             "<h1>Orchestrix frontend acceptance</h1>", f"<p>{escape(profile)} · {escape(revision)}</p>",
             f"<p>Backend {escape(backend)} · Working tree {'changed' if results['workingTreeDirty'] else 'clean'}</p>",
             "<h2>Checks</h2><ul>"]
    for key, value in steps.items():
        link = f" · <a href='{escape(value['log'])}'>Diagnostic log</a>" if "log" in value else ""
        lines.append(f"<li>{escape(key)} · {escape(value['status'])}{link} {escape(value.get('diagnostic',''))}</li>")
    lines += ["</ul><h2>Test evidence</h2><p><a href='acceptance.json'>Machine-readable results and artifact identities</a></p>",
              "<p><a href='../playwright-report/index.html'>Playwright details, when generated</a></p>",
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
    args = parser.parse_args()
    profile = args.profile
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
    if built and profile not in ("fast", "baseline", "integrated"):
        browsers(profile, args.browser_prerequisite_receipt)
    if built and profile in ("full", "baseline"):
        if profile == "full" and steps.get("browser", {}).get("status") == "blocked":
            blocked("baseline", "Browser prerequisite unavailable; baseline fixture would require the same Chromium.")
            counts["baseline"] = {"selected": 1, "entered": 0, "passed": 0, "failed": 0, "skipped": 0, "blocked": 1}
        else:
            disposable_backend()
    if profile in ("full", "integrated"):
        blocked("integrated", "Environment C requires the final accepted V06 revision, reviewed integration and the complete functional suite.")
    return report(profile, revision, args.backend_revision)


if __name__ == "__main__":
    raise SystemExit(main())
