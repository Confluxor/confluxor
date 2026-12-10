"""Qualify the Dec 2026 Confluxor content update on the owner-native Mac."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess

from artifact import inspect, json_bytes, pack, require, sha

WEB = Path(__file__).resolve().parents[1]
BASE = "09073e71d6a455c3603b72ef8431cb62dd5d91af"
PRIOR_REVISION = "0626f50f6375c5b9770d6de35219cb83ca600977"
PRIOR_ARTIFACT = "ad5378110e37a06c15d65ec658c657ac0ee6ebb3128cb1f797c084a59c496a54"
PROFILE = "2026-12-confluxor-content"
CONTENT = {
    "web/public/diagrams/policy-routing.svg": "1e823900c275c1cd6ba8b4143a93aa17f43cd310",
    "web/public/diagrams/roadmap-v1.png": "e56780170e545302729fc61bd522204d183021d4",
    "web/public/diagrams/roadmap-v2.png": "a223b5109c2d786a2f04f029c12b4513c0a15b58",
    "web/public/diagrams/roadmap-v3.png": "42ad33b06c5604b990271a1db133e680be210473",
    "web/src/content/product.ts": "226507801aca70243f6da264972099fb523a5524",
    "web/src/content/routes.mjs": "ba5efa5ab437ada92db24364db88e34767cffeeb",
    "web/src/pages/features.astro": "45a132f379d61f5e5a5eb93cd01d196e333f95a6",
    "web/src/pages/roadmap.astro": "4079d0118938e6fd6e1f1719c80d697e3d37fed2",
    "web/scripts/check-output.mjs": "c4cb03ac5020410abb4c901e75a846e82b2ee46f",
    "web/scripts/focused-accessibility.mjs": "ba3b415cf564b6bb17cbe633d6cc4c521e097345",
    "web/tests/content/publication.test.mjs": "0f700403ccd9c5d3e35ac86782eb07b439d15e7b",
}
SCOPE = CONTENT.keys() | {
    ".github/workflows/website-delivery.yml", ".github/workflows/website-publish.yml",
    ".github/workflows/website-qualify.yml", "web/deployment/README.md",
    "web/deployment/focused.py", "web/deployment/maintain.py",
    "web/docs/content.md", "web/docs/dependencies.md",
}
ROUTES = ("/", "/features/", "/roadmap/")
MODES = (("desktop-light", 1440, 900, "light"), ("mobile-dark", 390, 844, "dark"))
STAGES = {
    "install": 0, "static": 0, "audit": "disposition-checked", "registry-signatures": 0, "build": 0, "output": 0,
    "private-build": 0, "publication": 7,
}
ADVISORIES = {
    "https://github.com/advisories/GHSA-4x64-245j-54h4",
    "https://github.com/advisories/GHSA-2xp8-p559-r942",
    "https://github.com/advisories/GHSA-9j36-46c5-8qff",
}
AUDIT_GRAPH = {"astro": {"svgo"}, "css-select": {"css-what"}, "svgo": {"css-select", "css-what"}}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=WEB).decode().strip()


def scope(revision):
    require(git("rev-parse", "HEAD") == revision, "Focused qualification requires the exact checkout")
    changed = set(git("diff", "--name-only", "--no-renames", BASE, revision).splitlines())
    require(CONTENT.keys() <= changed <= SCOPE, f"Focused content scope changed: {sorted(changed ^ SCOPE)}")
    for path, blob in CONTENT.items():
        require(git("rev-parse", f"{revision}:{path}") == blob, f"Focused input changed: {path}")
    require(not git("status", "--porcelain"), "Focused qualification requires a clean checkout")


def audit_findings(result, exit_code):
    require(result.get("auditReportVersion") == 2 and "error" not in result, "npm audit did not complete")
    findings = result["vulnerabilities"]
    require(exit_code == int(bool(findings)) and set(findings) <= AUDIT_GRAPH.keys() | {"css-what"},
            "Unexpected npm audit findings")
    direct = set()
    for name, finding in findings.items():
        require(finding["name"] == name and finding["severity"] == "moderate" and
                finding["isDirect"] is (name == "astro") and finding["nodes"] == [f"node_modules/{name}"],
                "Unexpected npm audit package or severity")
        if name == "css-what":
            for advisory in finding["via"]:
                require(isinstance(advisory, dict) and advisory.get("name") == advisory.get("dependency") == name
                        and advisory.get("severity") == "moderate" and advisory.get("url") in ADVISORIES,
                        "Unexpected css-what advisory")
                direct.add(advisory["url"])
            require(direct and len(direct) == len(finding["via"]), "Invalid css-what audit findings")
        else:
            via = finding["via"]
            require(via and all(isinstance(package, str) for package in via)
                    and set(via) <= (AUDIT_GRAPH[name] & findings.keys()), "Unexpected npm audit dependency path")
    totals = result["metadata"]["vulnerabilities"]
    require(totals == {"info": 0, "low": 0, "moderate": len(findings), "high": 0, "critical": 0,
                       "total": len(findings)}, "npm audit totals differ")
    return sorted(direct)


def validate_preparation(receipt, revision, tree, artifact):
    scope(revision)
    require(receipt["profile"] == PROFILE and receipt["revision"] == revision and receipt["tree"] == tree
            and receipt["artifact"] == artifact and receipt["os"] == "darwin-arm64"
            and receipt["historical"] == {"revision": PRIOR_REVISION, "artifact": PRIOR_ARTIFACT},
            "Focused acceptance receipt identity differs")
    require(receipt["stages"] == STAGES, "Focused deterministic acceptance is incomplete")
    require(receipt["advisories"] == audit_findings(receipt["audit"], receipt["audit_exit"]),
            "npm audit receipt findings differ")


def validate(receipt, revision, tree, artifact):
    validate_preparation(receipt, revision, tree, artifact)
    browser = receipt["browser"]
    require(browser["engine"] == "chromium" and re.fullmatch(r"[0-9]+(?:\.[0-9]+){3}", browser["version"]),
            "Chromium evidence is required")
    expected = [{"path": route, "mode": mode, "viewport": [width, height], "theme": theme, "violations": 0}
                for mode, width, height, theme in MODES for route in ROUTES]
    require(browser["cases"] == expected, "The six approved accessibility cases must pass")


def qualify(mode):
    import platform

    require(platform.system() == "Darwin" and platform.machine() == "arm64", "Use the native reference Mac")
    os.umask(0o077)
    revision = git("rev-parse", "HEAD")
    tree = git("rev-parse", "HEAD^{tree}")
    scope(revision)
    report = WEB / ".reports/prelaunch"
    report.mkdir(parents=True, exist_ok=True)
    receipt_path = report / "focused.json"
    receipt_path.unlink(missing_ok=True)
    preparation_path = report / "focused-preparation.json"
    envelope = report / "final-envelope"
    envelope.mkdir(exist_ok=True)
    archive_path = envelope / "site.zip"
    stages = {}
    env = {key: value for key, value in os.environ.items() if not key.startswith("ORCHESTRIX_")}

    def run(name, *args, expected=0, extra_env=None, tests=None):
        log = report / f"focused-{name}.log"
        with log.open("wb") as output:
            result = subprocess.run(args, cwd=WEB, env=env | (extra_env or {}), stdout=output,
                                    stderr=subprocess.STDOUT if name != "audit" else None)
        require(result.returncode in ({0, 1} if name == "audit" else {expected}),
                f"{name} exited {result.returncode}. See {log}")
        if tests is not None:
            counts = dict(re.findall(r"^# (tests|pass|fail|cancelled|skipped|todo) (\d+)$",
                                     log.read_text(), re.MULTILINE))
            require(counts == {"tests": str(tests), "pass": str(tests), "fail": "0", "cancelled": "0",
                               "skipped": "0", "todo": "0"}, f"{name} has incomplete test results")
        print(f"{name}: exit {result.returncode}", flush=True)
        if name in STAGES:
            stages[name] = STAGES[name]
        return log, result.returncode

    public = {"ORCHESTRIX_PUBLICATION": "public-prelaunch"}
    if mode != "browser":
        preparation_path.unlink(missing_ok=True)
        archive_path.unlink(missing_ok=True)
        run("install", "npm", "ci", "--ignore-scripts")
        run("static", "npm", "run", "static")
        log, audit_exit = run("audit", "npm", "audit", "--json", "--audit-level=low")
        audit = json.loads(log.read_bytes())
        advisories = audit_findings(audit, audit_exit)
        run("registry-signatures", "npm", "audit", "signatures", "--json")
        run("private-build", "npm", "run", "build")
        run("publication", "npm", "run", "test:publication", tests=7)
        run("build", "npm", "run", "build", extra_env=public)
        run("output", "npm", "run", "output:check", extra_env=public)
        artifact = pack(WEB / "dist", revision)
        digest = sha(artifact)
        inspect(artifact, digest, revision)
        receipt = {"profile": PROFILE, "revision": revision, "tree": tree, "artifact": digest,
                   "os": "darwin-arm64", "historical": {"revision": PRIOR_REVISION, "artifact": PRIOR_ARTIFACT},
                   "stages": stages, "audit": audit, "audit_exit": audit_exit, "advisories": advisories}
        validate_preparation(receipt, revision, tree, digest)
        archive_path.write_bytes(artifact)
        preparation_path.write_bytes(json_bytes(receipt))
        print(f"Prepared {revision} with ZIP SHA-256 {digest}")
    if mode == "prepare":
        return
    artifact = pack(WEB / "dist", revision)
    digest = sha(artifact)
    receipt = json.loads(preparation_path.read_bytes())
    validate_preparation(receipt, revision, tree, digest)
    require(artifact == archive_path.read_bytes(), "The public build differs from the prepared artifact")
    browser_path = report / "focused-browser.json"
    browser_path.unlink(missing_ok=True)
    run("accessibility", "node", "scripts/focused-accessibility.mjs", str(browser_path), extra_env=public)
    require(pack(WEB / "dist", revision) == artifact, "Built bytes changed during accessibility checks")
    receipt["browser"] = json.loads(browser_path.read_bytes())
    validate(receipt, revision, tree, digest)
    receipt_path.write_bytes(json_bytes(receipt))
    print(f"Qualified {revision} with ZIP SHA-256 {digest}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", nargs="?", default="all", choices=("all", "prepare", "browser"))
    args = parser.parse_args()
    try:
        qualify(args.mode)
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
        raise SystemExit(str(error))
