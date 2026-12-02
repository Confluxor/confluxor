#!/usr/bin/env python3
"""Report fixed verification evidence from local console logs."""
import argparse
from pathlib import Path
import re
import sys


def one(pattern, log):
    rows = re.findall(pattern, log, re.MULTILINE)
    return rows[0] if len(rows) == 1 else None


def dotnet_summary(log):
    build = one(r"^Build exit status: ([0-9]+)$", log)
    verify = one(r"^Offline test command exit status: ([0-9]+)$", log)
    warnings = one(r"^\s*([0-9]+) Warning\(s\)$", log)
    errors = one(r"^\s*([0-9]+) Error\(s\)$", log)
    projects = len(set(re.findall(r"^\s*([\w.]+) -> [^\r\n]+\.dll$", log, re.MULTILINE)))
    application = one(r"^[ \t]*([0-9]+)/([0-9]+) tests passed\.$", log)
    persistence = one(r"^[ \t]*([0-9]+)/([0-9]+) persistence tests passed\.$", log)
    print(f".NET build exit {build or 'unavailable'}, {projects} projects reported, "
          f"{warnings or 'unknown'} warnings, {errors or 'unknown'} errors.")
    print(f".NET test command exit {verify or 'unavailable'}.")
    for name, counts in (("Application", application), ("Persistence", persistence)):
        if counts:
            passed, total = map(int, counts)
            print(f"{name} offline tests: {passed} passed, {total - passed} failed, 0 skipped.")
        else:
            print(f"{name} offline test counts unavailable.")
    return (build == verify == "0" and projects > 0 and warnings is not None and errors == "0" and
            application is not None and application[0] == application[1] and
            persistence is not None and persistence[0] == persistence[1] and
            "Offline test execution confirmed." in log)


def script_summary(log):
    total = one(r"^Ran ([0-9]+) tests? in [0-9.]+s$", log)
    ok = one(r"^(OK)(?: \(([^)]+)\))?$", log)
    failed = one(r"^(FAILED) \(([^)]+)\)$", log)
    if total is None or bool(ok) == bool(failed):
        print("PostgreSQL script test counts unavailable.")
        return False
    counts = dict(re.findall(r"([a-z]+(?: [a-z]+)*)=([0-9]+)", (ok or failed)[1]))
    skipped = int(counts.get("skipped", 0))
    unexpected = sum(int(counts.get(key, 0)) for key in ("failures", "errors", "unexpected successes"))
    print(f"PostgreSQL script tests: {int(total) - skipped - unexpected} passed, {unexpected} failed, {skipped} skipped.")
    return bool(ok) and skipped == 0 and int(total) > 0


def live_summary(log):
    outcome = one(r"^Milestone A live acceptance: (PASS|FAIL)\.$", log)
    production = one(r"^(PASS|FAIL) Production catalog and migration metadata comparison\.$", log)
    cleanup = one(r"^LIVE (PASS|FAIL|SKIP) fixture_cleanup$", log)
    complete = True
    for label, prefix, expected in (("Operational security", "Security verification", "48"),
                                    ("Live persistence", "LIVE persistence", "11")):
        counts = one(rf"^{prefix}: ([0-9]+) passed, ([0-9]+) failed, ([0-9]+) skipped\.$", log)
        print(f"{label}: " + (f"{counts[0]} passed, {counts[1]} failed, {counts[2]} skipped." if counts else "counts unavailable."))
        complete = complete and counts == (expected, "0", "0")
    print(f"Test fixture cleanup: {cleanup or 'unavailable'}.")
    print(f"Production metadata comparison: {production or 'unavailable'}.")
    print(f"Milestone A live acceptance: {outcome or 'unavailable'}.")
    return complete and outcome == production == cleanup == "PASS"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet-log", type=Path, required=True)
    parser.add_argument("--scripts-log", type=Path, required=True)
    parser.add_argument("--live-log", type=Path)
    args = parser.parse_args()

    try:
        dotnet_ok = dotnet_summary(args.dotnet_log.read_text(errors="replace"))
        scripts_ok = script_summary(args.scripts_log.read_text(errors="replace"))
        live_ok = True
        if args.live_log is None:
            print("Live verification: no evidence supplied.")
        else:
            live_ok = live_summary(args.live_log.read_text(errors="replace"))
    except OSError:
        print("A verification log could not be read.", file=sys.stderr)
        return 2
    return int(not (dotnet_ok and scripts_ok and live_ok))


if __name__ == "__main__":
    sys.exit(main())
