#!/usr/bin/env python3
"""Join the canonical requirement matrix to exact local verification registrations."""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import re
import runpy
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
MATRIX = ROOT / "docs/audit/v1-requirements-matrix.csv"
REGISTRY = ROOT / "scripts/verify-v02.py"
EVIDENCE_SUFFIXES = ("evidence", "result", "outcome", "revision")
ONLY = re.compile(r"--only[ =]+[\"']?([a-zA-Z0-9_.-]+)")


def command(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def registrations():
    runner = runpy.run_path(str(REGISTRY))
    suites = {}
    retained = list(runner["retained_v07_inventory"]())
    retained_names = {suite.name for suite in retained}
    for suite in [*runner["reference_inventory"](), *retained]:
        if suite.name in suites:
            raise ValueError(f"duplicate regression registration: {suite.name}")
        if suite.withdrawal:
            selection = "withdrawn"
        elif suite.name in retained_names:
            selection = "explicit-retained-v07"
        elif suite.prerequisite:
            selection = "unavailable-on-current-platform"
        else:
            selection = "cumulative-local"
        suites[suite.name] = {
            "selection": selection,
            "command": [sys.executable, "-I", "-B", REGISTRY.relative_to(ROOT).as_posix(), "--only", suite.name],
            "registeredCommand": ["python3" if index == 0 and part == sys.executable else str(part)
                                  for index, part in enumerate(suite.command)],
            "kind": suite.kind,
            "tools": list(suite.tools),
            "platformPrerequisite": suite.prerequisite,
            "postgres": suite.postgres,
            "expectedTestBodies": suite.expected_test_bodies,
            "expectedSummaries": dict(suite.summaries),
            "withdrawal": suite.withdrawal,
        }
    for name, expected, platform in runner["v09_installed_inventory"]():
        if name in suites:
            raise ValueError(f"duplicate regression registration: {name}")
        suites[name] = {
            "selection": "explicit-v09-native",
            "command": [sys.executable, "-I", "-B", REGISTRY.relative_to(ROOT).as_posix(),
                        "--v09-required", "--only", name],
            "platformPrerequisite": platform,
            "expected": expected,
        }
    import v1_additive

    for name, definition in v1_additive.registry().items():
        if name in suites:
            raise ValueError(f"duplicate regression registration: {name}")
        registered = ["python3", "-I", "-B", "scripts/v1_additive.py", name]
        suites[name] = {
            "selection": "cumulative-local",
            "command": [sys.executable, "-I", "-B", REGISTRY.relative_to(ROOT).as_posix(),
                        "--cumulative", "--only", name],
            "registeredCommand": registered,
            "kind": "mandatory additive",
            "tools": list(v1_additive.tools_for(definition)),
            "platformPrerequisite": definition.get("platform", ""),
            "postgres": definition["mode"] == "postgres",
            "expectedTestBodies": definition["count"],
            "approvedDefinition": definition,
        }
    return suites


def read_requirements(suites):
    seen = set()
    with MATRIX.open(newline="") as source:
        for row in csv.DictReader(source):
            requirement = row["id"]
            if not requirement or requirement in seen or None in row:
                raise ValueError(f"invalid or duplicate matrix requirement: {requirement}")
            seen.add(requirement)
            commands = {key: val for key, val in row.items() if key.endswith("_command") and val}
            if ONLY.search(row.get("tests", "")):
                commands["tests"] = row["tests"]
            references = {suite for val in commands.values() for suite in ONLY.findall(val)}
            known = sorted(references & suites.keys())
            missing = sorted(references - suites.keys())
            provenance = {key: val for key, val in row.items()
                          if val and any(key.endswith(suffix) for suffix in EVIDENCE_SUFFIXES)}
            if known and not missing:
                state = "exact-registration-link-needs-semantic-review"
            elif known:
                state = "partial-registration-link-needs-review"
            elif commands or row["tests"]:
                state = "historical-test-reference-needs-reconciliation"
            else:
                state = "no-automated-reference-in-matrix"
            yield {
                "id": requirement,
                "historicalAllocation": row["disposition"],
                "state": state,
                "registered": known,
                "unresolvedRegistrationReferences": missing,
                "historicalTestPaths": row["tests"],
                "historicalCommands": commands,
                "historicalEvidence": provenance,
                "candidateGate": row["candidate_open_gate"],
                "currentExecution": "not-run-by-this-audit",
            }


def compare_baseline(previous, summary, suites, requirements):
    known_requirements = {item["id"]: item for item in requirements}
    for item in previous["requirements"]:
        current = known_requirements.get(item["id"])
        if current is None or not set(item["registered"]) <= set(current["registered"]):
            raise ValueError(f"baseline requirement or exact registration link removed: {item['id']}")
    for name, prior in previous["suites"].items():
        candidate = suites.get(name)
        if candidate is None:
            raise ValueError(f"baseline registration missing: {name}")
        if any(prior.get(field) != candidate.get(field) for field in
               ("registeredCommand", "expectedTestBodies", "expected", "withdrawal",
                "platformPrerequisite", "tools", "postgres", "kind")):
            raise ValueError(f"baseline registration definition changed: {name}")
        for field in ("expectedSummaries", "approvedDefinition"):
            if field in prior and prior[field] != candidate.get(field):
                raise ValueError(f"baseline registration definition changed: {name}")
    missing_summary_bindings = sorted(name for name, prior in previous["suites"].items()
                                      if "registeredCommand" in prior and "expectedSummaries" not in prior)
    return dict(summary, baselineComparison="preserved", baseline=previous["summary"]["commit"],
                baselineUnpinnedSummaryCount=len(missing_summary_bindings))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--summary", action="store_true")
    parser.add_argument("--compare-baseline", type=Path,
                        help="report removed or changed registrations against an independently approved full audit")
    args = parser.parse_args()
    suites = registrations()
    requirements = list(read_requirements(suites))
    summary = dict(
        commit=command("git", "rev-parse", "HEAD"),
        tree=command("git", "rev-parse", "HEAD^{tree}"),
        workingTreeModified=bool(command("git", "status", "--porcelain")),
        requirementCount=len(requirements),
        matrixLinks=Counter(item["state"] for item in requirements),
        registrations=Counter(item["selection"] for item in suites.values()),
        historicalAllocations=Counter(item["historicalAllocation"] for item in requirements),
    )
    if args.compare_baseline:
        previous = json.loads(args.compare_baseline.read_text())
        try:
            summary = compare_baseline(previous, summary, suites, requirements)
        except (KeyError, TypeError, ValueError) as failure:
            parser.exit(1, f"V1 regression inventory comparison failed: {failure}\n")
    report = summary if args.summary else dict(summary=summary, requirements=requirements, suites=suites)
    print(json.dumps(report, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
