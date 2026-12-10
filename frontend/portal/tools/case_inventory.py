"""Compare independent acceptance identities including parameterized case multiplicities."""
from collections import Counter
import re
import xml.etree.ElementTree as etree


def unit_identities(junit):
    return Counter(f"{case.attrib['classname']} :: {case.attrib['name']}"
                   for case in etree.parse(junit).getroot().iter("testcase"))


def browser_list(output):
    pattern = r"^\s*\[([^]]+)\] › ([^\n]+?):\d+:\d+ › (.+)$"
    return Counter(f"{project} :: {source} :: {case}" for project, source, case in
                   re.findall(pattern, output, re.MULTILINE))


def browser_junit(path):
    return Counter(f"{suite.attrib['hostname']} :: {case.attrib['classname']} :: {case.attrib['name']}"
                   for suite in etree.parse(path).getroot().iter("testsuite") for case in suite.findall("testcase"))


def python_passes(output):
    return Counter(re.findall(r"^(test_[A-Za-z0-9_]+) \([^)]+\) \.\.\. ok$", output, re.MULTILINE))


def require_exact(expected, actual):
    expected = Counter(expected)
    if expected != actual or not expected:
        raise ValueError(f"Acceptance case identities differ ({sum((expected-actual).values())} missing, "
                         f"{sum((actual-expected).values())} unexpected).")


def verify_capabilities(capabilities, expected):
    ids = {}
    known = {"bound", "implemented", "guidance", "api-only", "backend-blocked", "bound-unmapped", "qualification-pending"}
    for row in capabilities:
        name = row["id"]
        if row["status"] not in known:
            raise ValueError(f"Unknown capability disposition for {name}.")
        if name in ids:
            raise ValueError(f"Duplicate capability: {name}")
        ids[name] = row
        references = row.get("caseRefs", {})
        if row["status"] in {"bound", "implemented", "guidance"} and not references:
            raise ValueError(f"Implemented capability lacks case references: {name}")
        for lane, cases in references.items():
            if lane not in expected or not isinstance(cases, list) or not cases or len(cases) != len(set(cases)) or any(
                    case not in expected[lane] for case in cases):
                raise ValueError(f"Unknown or repeated case reference for {name} in {lane}.")

    parents = {}
    for name, row in ids.items():
        qualification = row.get("qualification")
        if row["status"] != "qualification-pending":
            if "qualification" in row:
                raise ValueError(f"Unexpected qualification record for {name}.")
            continue
        if not isinstance(qualification, dict) or qualification.keys() != {"children", "scope", "boundary", "missingFixtures"}:
            raise ValueError(f"Qualification parent lacks an exact record: {name}.")
        children = qualification["children"]
        missing = qualification["missingFixtures"]
        if (not isinstance(children, list) or not children or
                any(not isinstance(child, str) or child not in ids or ids[child]["status"] not in {"bound", "implemented"}
                    for child in children) or len(children) != len(set(children))):
            raise ValueError(f"Qualification parent must map to distinct implemented child operations: {name}.")
        if (not isinstance(missing, list) or
                any(not isinstance(item, str) or not item.strip() for item in missing) or
                any(not isinstance(qualification[field], str) or not qualification[field].strip()
                    for field in ("scope", "boundary"))):
            raise ValueError(f"Qualification parent must account for missing fixtures and the approved scope: {name}.")
        required = {}
        for child in children:
            for lane, references in ids[child]["caseRefs"].items():
                required.setdefault(lane, set()).update(references)
        parents[name] = (required, missing)
    return parents


def qualification_holds(parents, expected, passed):
    holds = {}
    for name, (required, missing_fixtures) in parents.items():
        unpassed = {
            lane: Counter({case: expected[lane][case] for case in references}) - passed.get(lane, Counter())
            for lane, references in required.items()
        }
        unpassed = {lane: dict(sorted(cases.items())) for lane, cases in unpassed.items() if cases}
        if unpassed or missing_fixtures:
            holds[name] = {"unpassedCases": unpassed, "missingFixtures": missing_fixtures}
    return holds
