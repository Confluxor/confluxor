"""Check a private, operator-collected check-run receipt offline."""

import argparse
import json
import re
import sys

INTEGRITY = "Orchestrix test integrity"
ACTIONS = (
    "Orchestrix offline regression",
    "Orchestrix Core dependencies",
    "Orchestrix independent tests",
)
MAX_BYTES = 128 * 1024


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("duplicate field")
        result[key] = value
    return result


def positive_id(value):
    return type(value) is int and value > 0


def oid(value):
    return isinstance(value, str) and re.fullmatch("[0-9a-f]{40}", value) and value != "0" * 40


def validate(receipt, repository, pull_request, base, head, merge, integrity_app, actions_app):
    if (not all(map(positive_id, (repository, pull_request, integrity_app, actions_app)))
            or integrity_app == actions_app or not all(map(oid, (base, head, merge)))
            or len({base, head, merge}) != 3):
        raise ValueError("invalid trusted candidate or publisher inputs")
    if not isinstance(receipt, dict) or set(receipt) != {
        "repository", "pull_request", "base", "head", "merge", "checks"
    }:
        raise ValueError("invalid evidence envelope")
    if (not positive_id(receipt["repository"]) or not positive_id(receipt["pull_request"])
            or (receipt["repository"], receipt["pull_request"], receipt["base"],
                receipt["head"], receipt["merge"]) != (repository, pull_request, base, head, merge)):
        raise ValueError("evidence does not match the candidate")
    checks = receipt["checks"]
    required = {INTEGRITY: integrity_app, **dict.fromkeys(ACTIONS, actions_app)}
    if not isinstance(checks, list) or len(checks) != len(required):
        raise ValueError("expected exactly four required check runs")
    for check in checks:
        if not isinstance(check, dict) or set(check) != {
            "name", "app_id", "head_sha", "status", "conclusion", "external_id"
        } or not isinstance(check["name"], str):
            raise ValueError("invalid check run")
        name = check["name"]
        if not positive_id(check["app_id"]) or required.pop(name, None) != check["app_id"]:
            raise ValueError("unexpected check or publisher")
        if (check["head_sha"] != merge or check["status"] != "completed"
                or check["conclusion"] != "success"):
            raise ValueError("check is incomplete, unsuccessful or stale")
        if name == INTEGRITY and check["external_id"] != f"{repository}:{pull_request}:{base}:{head}":
            raise ValueError("integrity check scope does not match the candidate")
        if name != INTEGRITY and check["external_id"] is not None:
            raise ValueError("ordinary check contains unexpected scope data")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt")
    for name in ("repository", "pull-request", "integrity-app", "actions-app"):
        parser.add_argument("--" + name, type=int, required=True)
    for name in ("base", "head", "merge"):
        parser.add_argument("--" + name, required=True)
    args = parser.parse_args()
    try:
        with open(args.receipt, "rb") as source:
            payload = source.read(MAX_BYTES + 1)
        if len(payload) > MAX_BYTES:
            raise ValueError("receipt exceeds the input limit")
        receipt = json.loads(payload, object_pairs_hook=unique_object)
        validate(receipt, args.repository, args.pull_request, args.base, args.head,
                 args.merge, args.integrity_app, args.actions_app)
    except (OSError, ValueError, RecursionError):
        print("Release evidence rejected.", file=sys.stderr)
        return 1
    print("Receipt matches supplied candidate and publisher inputs. Operator review remains required.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
