"""Reconcile the committed inventory, pre-run discovery and per-case release receipts."""
import argparse
import ast
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from integrity import commit_tree, git, unique_fields

PRIVATE = {f"private/{name}": f"tests/independent/pilot/test_{name}_rebind.py" for name in (
    "blocked_run", "mixed_review", "resumable_run", "terminal_run", "uncertain_stage_run",
    "unresolved_run", "waiting_revision_run")}
SCRIPT = re.compile(r"(?:^|[./_-])(?:tests?|specs?|__tests__|checks)(?:[./_-]|$)|(?:Tests?|Checks?)\.")
JS = re.compile(r"""(?m)^\s*(?:it|test)(?:\.(?:only|skip|todo|concurrent))?\s*\(\s*['"`]([^'"\n`]+)['"`]""")
CS = re.compile(r"\[(?:Fact|Theory|Test|TestMethod|TestCase)(?:\([^\]]*\))?\]\s*"
                r"(?:\[[^\]]+\]\s*)*(?:[\w.<>]+\s+)+(\w+)\s*\(")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def fingerprint(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":"),
                                     allow_nan=False).encode()).hexdigest()


def is_test_path(path):
    return not path.startswith(".github/workflows/") and (
        SCRIPT.search(path) or "/verification/" in path.lower())


def source_inventory(repo, revision):
    """Read blobs without importing candidate tests, following links or trusting the checkout."""
    tree = commit_tree(repo, revision)
    found = set()
    paths = []
    for path, entry in tree.items():
        suffix = Path(path).suffix.lower()
        named = is_test_path(path)
        if named:
            require(entry["mode"] in {"100644", "100755"}, f"indirect test source: {path}")
        if suffix in (".py", ".cs", ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx"):
            if entry["mode"] in {"100644", "100755"}:
                paths.append(path)
        elif named and suffix not in (".md", ".txt", ".png", ".pdf"):
            found.add(path)
    for offset in range(0, len(paths), 32):
        batch = paths[offset:offset+32]
        data = io.BytesIO(subprocess.check_output(
            ["git", "--no-replace-objects", "-C", str(repo), "cat-file", "--batch"],
            input="".join(tree[path]["blob"] + "\n" for path in batch).encode()))
        for path in batch:
            oid, kind, size = data.readline().split()
            require(oid.decode() == tree[path]["blob"] and kind == b"blob", "unexpected Git object")
            source = data.read(int(size)).decode("utf-8-sig")
            require(data.read(1) == b"\n", "incomplete Git object")
            cases = []
            if path.endswith(".py") and re.search(r"def\s+test", source):
                try:
                    nodes = ast.parse(source, filename=path).body
                except SyntaxError as error:
                    raise ValueError(f"cannot inventory {path}") from error
                for parent in [None, *(n for n in nodes if isinstance(n, ast.ClassDef))]:
                    for node in (parent.body if parent else nodes):
                        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)) and node.name.startswith("test"):
                            cases.append((parent.name + "." if parent else "") + node.name)
                require(len(cases) == len(set(cases)), f"shadowed test declaration in {path}")
            elif path.endswith(".cs"):
                cases = [f"{m[1]}@{m.start()}" for m in CS.finditer(source)]
                if named:
                    cases += [f"{m[1]}@{m.start()}" for m in re.finditer(
                        r"\(\s*nameof\(([\w.]+)\)\s*,", source)]
            elif not path.endswith(".py"):
                cases = [f"{m[1]}@{m.start()}" for m in JS.finditer(source)]
            if cases:
                found.update(path + "::" + case for case in cases)
            elif is_test_path(path):
                found.add(path)
    require(found, "empty test source inventory")
    return sorted(found)


def inventory(repo, revision, registration, counts):
    names = [row.split()[0] for row in registration.decode().splitlines() if row.strip()]
    require(names and len(set(names)) == len(names), "invalid release registration")
    require(isinstance(counts, dict) and set(counts) == set(names) and
            all(n is None or (type(n) is int and n > 0) for n in counts.values()),
            "registered case counts do not match suite inventory")
    # The canonical registry enforces V1_WITHDRAWALS. Retain dispositions in
    # the signed plan without pretending that retired placeholders executed.
    withdrawn = {row.split()[0]: row.split(" withdrawn: ", 1)[1]
                 for row in registration.decode().splitlines() if " withdrawn: " in row}
    require(all(reason.strip() for reason in withdrawn.values()), "missing withdrawal reason")
    suites = {name: count for name, count in counts.items() if name not in withdrawn}
    require(suites, "no active registered suites")
    for name in (*PRIVATE, "package/install-upgrade"):
        require(name not in suites, "reserved suite identity")
        suites[name] = None
    sources = source_inventory(repo, revision)
    require(set(PRIVATE.values()) <= {s.split("::")[0] for s in sources}, "missing private pilot sources")
    return {"commit": revision, "tree": git(repo, "rev-parse", revision + "^{tree}").decode().strip(),
            "registrationSha256": hashlib.sha256(registration).hexdigest(),
            "sources": sources, "suites": suites, "withdrawn": withdrawn}


def valid_id(value):
    return isinstance(value, str) and 0 < len(value) <= 2048 and value.strip() == value and value.isprintable()


def reconcile(plan, catalog, reports, run, attempt):
    """Never derive expected identities from pass output. No skip or retry substitutions."""
    expected = set(plan["suites"])
    require(isinstance(catalog, dict) and isinstance(reports, dict)
            and set(catalog) == set(reports) == expected, "missing or unexpected release suites")
    covered = set()
    required = set(plan["sources"])
    private_paths = {path: key for key, path in PRIVATE.items()}
    total = 0
    for name in sorted(expected):
        discovered = catalog[name]
        report = reports[name]
        require(isinstance(discovered, dict) and discovered and all(map(valid_id, discovered)),
                f"invalid or empty case discovery: {name}")
        count = plan["suites"][name]
        require(count is None or len(discovered) == count, f"case count differs: {name}")
        require(isinstance(report, dict) and set(report) == {
            "suite", "commit", "tree", "runId", "attempt", "discoverySha256", "evidenceSha256", "status", "exitCode", "results"
        } and report["suite"] == name and report["commit"] == plan["commit"] and report["tree"] == plan["tree"]
            and type(report["runId"]) is int and report["runId"] == run
            and type(report["attempt"]) is int and report["attempt"] == attempt
            and report["discoverySha256"] == fingerprint(discovered)
            and isinstance(report["evidenceSha256"], str)
            and re.fullmatch("[0-9a-f]{64}", report["evidenceSha256"])
            and report["status"] == "completed" and type(report["exitCode"]) is int and report["exitCode"] == 0,
            f"stale, incomplete or failed execution: {name}")
        results = report["results"]
        require(isinstance(results, dict) and set(results) == set(discovered)
                and all(result == "passed" for result in results.values()),
                f"missing, unexpected or unsuccessful case: {name}")
        for case, sources in discovered.items():
            require(isinstance(sources, list) and sources and all(isinstance(s, str) for s in sources)
                    and len(set(sources)) == len(sources) and set(sources) <= required,
                    f"unknown or missing source: {name}/{case}")
            primary = sources[0]
            if "::" in primary:
                require(case == primary or (case.startswith(primary + "[") and case.endswith("]") and len(case) > len(primary) + 2), f"incorrect case identity: {case}")
            for source in sources:
                require(source == primary or ("::" not in source and not Path(source).name.lower().startswith("test_")), f"case hidden as helper: {source}")
                path = source.split("::")[0]
                require(private_paths.get(path, name) == name and (name not in PRIVATE or path == PRIVATE[name]),
                        "private case must have its own pilot report")
                covered.add(source)
        total += len(results)
    missing = required - covered
    require(not missing, f"{len(missing)} unaccounted test sources, first entries {sorted(missing)[:5]}")
    return total


def read(path):
    require(not path.is_symlink() and path.is_file(), "missing regular test evidence")
    with path.open("rb") as stream:
        data = stream.read(64 * 1024 * 1024 + 1)
    require(len(data) <= 64 * 1024 * 1024, "test evidence too large")
    return data


def parse_events(data):
    """Read the runner stream in order. Never collapse retries into a final pass."""
    events = [json.loads(line, object_pairs_hook=unique_fields) for line in data.splitlines()]
    require(len(events) >= 3 and all(isinstance(e, dict) for e in events),
            "missing discovery, test or completion event")
    header, *cases, finish = events
    require(set(header) == {"suite", "commit", "tree", "runId", "attempt", "discoverySha256"}
            and valid_id(header["suite"]) and set(finish) == {"status", "exitCode"},
            "invalid execution boundaries")
    results = {}
    for case in cases:
        require(set(case) == {"case", "status"} and valid_id(case["case"])
                and case["case"] not in results, "duplicate or invalid test event")
        results[case["case"]] = case["status"]
    return dict(header, **finish, results=results, evidenceSha256=hashlib.sha256(data).hexdigest())


def collect(directory, output):
    require(directory.is_dir() and not directory.is_symlink(), "missing runner output")
    reports = {}
    output.mkdir(mode=0o700)
    for source in sorted(directory.iterdir()):
        data = read(source)
        report = parse_events(data)
        name = report["suite"]
        require(name not in reports, f"duplicate runner stream: {name}")
        reports[name] = report
        with (output / report["evidenceSha256"]).open("xb") as stream:
            stream.write(data)
    return reports


def verify_artifacts(directory, reports):
    """Replay every original runner stream and compare it with the signed case record."""
    require(not directory.is_symlink() and directory.is_dir(), "missing private evidence directory")
    for name, report in reports.items():
        expected = report["evidenceSha256"]
        data = read(directory / expected)
        require(hashlib.sha256(data).hexdigest() == expected, f"altered execution artifact: {name}")
        require(fingerprint(parse_events(data)) == fingerprint(report),
                f"runner record differs from report: {name}")


def verify(repo, packet, receipt):
    plan = candidate_plan(repo, receipt["commit"])
    require(plan["tree"] == receipt["tree"] and
            plan["registrationSha256"] == receipt["inputs"]["registrationSha256"],
            "release inventory changed")
    data = read(packet.with_name(packet.name + ".tests.json"))
    require(hashlib.sha256(data).hexdigest() == receipt.get("testCompletenessSha256"),
            "test evidence differs from independently signed digest")
    bundle = json.loads(data, object_pairs_hook=unique_fields)
    require(isinstance(bundle, dict) and set(bundle) == {"inventorySha256", "catalog", "reports"}
            and bundle["inventorySha256"] == fingerprint(plan), "test inventory differs from candidate")
    qualification = receipt["qualification"]
    total = reconcile(plan, bundle["catalog"], bundle["reports"],
                      qualification["runId"], qualification["attempt"])
    verify_artifacts(packet.with_name(packet.name + ".evidence"), bundle["reports"])
    bindings = dict(receipt["retainedSuites"])
    for key in ("hosted-draft", "production-database", "strict-codex-live"):
        bindings[key] = receipt["transferred"][key]
    bindings.update({"private/" + key: value for key, value in qualification["privateRebinds"].items()})
    bindings["package/install-upgrade"] = qualification["packageInstallUpgrade"]
    for name, result in bindings.items():
        require(result["receiptSha256"] == bundle["reports"][name]["evidenceSha256"],
                f"execution receipt mismatch for {name}")
    return total


def candidate_plan(repo, revision):
    require(git(repo, "rev-parse", "HEAD").decode().strip() == revision, "release checkout moved")
    registration = subprocess.check_output(
        [sys.executable, "-I", "-B", str(repo / "scripts/verify-v02.py"), "--cumulative", "--list"],
        cwd=repo)
    counts = json.loads(subprocess.check_output(
        [sys.executable, "-I", "-B", str(repo / "scripts/verify-v02.py"), "--cumulative", "--list",
         "--release-counts"], cwd=repo), object_pairs_hook=unique_fields)
    return inventory(repo, revision, registration, counts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["inventory", "assemble"])
    parser.add_argument("--catalog", type=Path)
    parser.add_argument("--events", type=Path)
    parser.add_argument("--run", type=int)
    parser.add_argument("--attempt", type=int)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    repo = Path(__file__).resolve().parents[1]
    require(not git(repo, "status", "--porcelain", "--untracked-files=all"), "clean checkout required")
    plan = candidate_plan(repo, git(repo, "rev-parse", "HEAD").decode().strip())
    require(not args.output.resolve().is_relative_to(repo), "use private storage outside the checkout")
    os.umask(0o077)
    payload = plan
    if args.action == "assemble":
        if not (args.catalog and args.events and (args.run or 0) > 0 and (args.attempt or 0) > 0):
            parser.error("assemble requires catalog, events, run and attempt")
        require(args.output.name.endswith(".tests.json"), "use PACKET.tests.json for the bundle")
        catalog = json.loads(read(args.catalog), object_pairs_hook=unique_fields)
        directory = args.output.with_name(args.output.name.removesuffix(".tests.json") + ".evidence")
        reports = collect(args.events, directory)
        total = reconcile(plan, catalog, reports, args.run, args.attempt)
        verify_artifacts(directory, reports)
        payload = {"inventorySha256": fingerprint(plan), "catalog": catalog, "reports": reports}
        print(json.dumps({"passed": total, "receipts": {k: v["evidenceSha256"] for k, v in reports.items()}}))
    data = json.dumps(payload, sort_keys=True, indent=2, allow_nan=False).encode() + b"\n"
    require(len(data) <= 64 * 1024 * 1024, "test evidence too large")
    with args.output.open("xb") as output:
        output.write(data)
    print(hashlib.sha256(data).hexdigest())


if __name__ == "__main__":
    main()
