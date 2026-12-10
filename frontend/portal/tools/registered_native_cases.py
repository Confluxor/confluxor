"""Revalidate the original native runner's witnessed suites needed by the portal."""
import hashlib
import os
import platform
import runpy
import sys
import time


def registered_native_passes(root, revision, expected):
    if not expected:
        return {}
    # Import the original protected runner without invoking native_main or starting a suite.
    runner = runpy.run_path(str(root / "scripts/verify-v02.py"))
    import verification_receipts as receipts

    try:
        state = receipts.anchor(root)
        store = receipts.private_dir(state / revision, False)
        directory = receipts.private_dir(root / "diagnostics/registered" / revision, False)
    except FileNotFoundError:
        return {}

    clean = receipts.git(root, "rev-parse", "HEAD") == revision and not receipts.git(
        root, "status", "--porcelain=v1", "--untracked-files=all")
    if not clean or sys.platform != "darwin" or platform.machine() != "arm64":
        return {}
    registrations = {suite.name: suite for suite in runner["inventory"]()}
    source = runner["input_digest"]()
    host_owner = [platform.node(), root.stat().st_dev, root.stat().st_ino, os.getuid()]
    host = [sys.platform, platform.machine(), platform.release(), os.cpu_count(),
            hashlib.sha256(receipts.encoded(host_owner)).hexdigest()]
    passed = {}
    with receipts.exclusive(state):
        for name, count in expected.items():
            suite = registrations.get(name)
            if (suite is None or suite.prerequisite or not suite.postgres or type(count) is not int or count <= 0
                    or suite.expected_test_bodies != count):
                raise ValueError("Registered native suite identity or case count differs: " + name)
            record = receipts.previous(root, suite, store, directory)
            if record is None or record["status"] != "passed":
                continue
            context = record["context"]
            if context["revision"] != revision or context["source"] != source or context["host"] != host:
                continue
            if time.time() - record["started"] > receipts.LIFETIME:
                continue
            verified = receipts.evaluate_record(root, suite, record, context, runner["corroborate"], time.time())
            if verified["counts"] != {"selected": count, "testsRun": count, "testBodies": count}:
                raise ValueError("Registered native suite missed an expected test body: " + name)
            passed[name] = count
    return passed


def affected_native_passes(root, revision, expected, receipt_file, receipt_digest):
    """Corroborate exact focused stages retained in the approved Mac controller session."""
    import json
    from pathlib import Path

    if not receipt_file:
        return {}
    runner = runpy.run_path(str(root / "scripts/verify-v02.py"))
    import verification_receipts as receipts

    path = Path(receipt_file)
    parent = receipts.private_dir(path.parent, False)
    path = receipts.inside(parent, path)
    if path.name != "native-steps.json" or receipts.sha(path) != receipt_digest:
        raise ValueError("Affected native session receipt differs")
    session = json.loads(path.read_bytes())
    identity = session["identity"]
    if (identity["qualification"] != revision or identity["scope"] != "affected"
            or identity["host"] != platform.node() or identity["platform"] != platform.platform()
            or sys.platform != "darwin" or platform.machine() != "arm64"
            or receipts.git(root, "rev-parse", "HEAD") != revision
            or receipts.git(root, "status", "--porcelain=v1", "--untracked-files=all")):
        raise ValueError("Affected native session identity differs")
    stages = {row["name"]: row for row in session["steps"]}
    if len(stages) != len(session["steps"]):
        raise ValueError("Duplicate affected native stage")
    names = {"integrated-workspace-delegation-native": "workspace-delegation",
             "integrated-installed-incidents-native": "installed-operations-evaluation"}
    registration = {suite.name: suite for suite in runner["inventory"]()}
    passed = {}
    for name, count in expected.items():
        suite = registration[name]
        row = stages.get(names[name])
        if row is None or row["accepted"] is not True:
            continue
        command = row["command"]
        if (type(row["exit"]) is not int or row["exit"] != 0 or not command
                or command[1:] != suite.command[1:]
                or Path(command[0]).resolve(strict=True) != Path(suite.command[0]).resolve(strict=True)
                or type(count) is not int or suite.expected_test_bodies != count):
            raise ValueError("Affected native stage differs from its original registration")
        log = receipts.inside(parent, parent / row["log"])
        if log.parent != parent or receipts.sha(log) != row["sha256"]:
            raise ValueError("Affected native test assertions changed")
        if runner["corroborate"](suite, log.read_text()) != {"selected": count, "testsRun": count, "testBodies": count}:
            raise ValueError("Affected native stage missed an expected test body")
        passed[name] = count
    return passed
