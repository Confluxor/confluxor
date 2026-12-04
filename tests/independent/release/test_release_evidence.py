"""Synthetic tests for the offline release-evidence guard."""

import copy
from pathlib import Path
import json
import runpy
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[3] / "scripts" / "check-release-evidence.py"
guard = runpy.run_path(str(SCRIPT))
base, head, merge = ("a" * 40, "b" * 40, "c" * 40)
inputs = (10, 11, base, head, merge, 12, 13)


def receipt():
    names = (guard["INTEGRITY"], *guard["ACTIONS"])
    return {
        "repository": 10, "pull_request": 11, "base": base, "head": head, "merge": merge,
        "checks": [
            {"name": name, "app_id": 12 if index == 0 else 13, "head_sha": merge,
             "status": "completed", "conclusion": "success",
             "external_id": f"10:11:{base}:{head}" if index == 0 else None}
            for index, name in enumerate(names)
        ],
    }


class ReleaseEvidenceTests(unittest.TestCase):
    def test_accepts_exact_tuple_in_any_check_order(self):
        evidence = receipt()
        evidence["checks"].reverse()
        guard["validate"](evidence, *inputs)

    def test_rejects_replayed_scope_and_untrusted_runs(self):
        for key, value in (
            ("app_id", 13), ("app_id", 12.0), ("head_sha", head),
            ("external_id", f"10:99:{base}:{head}"), ("conclusion", "neutral"),
            ("status", "in_progress"), ("name", []),
        ):
            with self.subTest(key=key, value=value):
                evidence = receipt()
                evidence["checks"][0][key] = value
                with self.assertRaises(ValueError):
                    guard["validate"](evidence, *inputs)

    def test_rejects_duplicate_missing_and_cross_candidate_evidence(self):
        for mutation in (
            lambda r: r["checks"].__setitem__(1, copy.deepcopy(r["checks"][0])),
            lambda r: r["checks"].pop(),
            lambda r: r.update(head=merge),
        ):
            evidence = receipt()
            mutation(evidence)
            with self.assertRaises(ValueError):
                guard["validate"](evidence, *inputs)
        with self.assertRaises(ValueError):
            guard["validate"](receipt(), *inputs[:-1], inputs[-2])

    def test_cli_rejects_duplicate_fields_and_oversize(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "receipt.json"
            command = [sys.executable, "-I", "-B", str(SCRIPT), str(path), "--repository", "10",
                       "--pull-request", "11", "--base", base, "--head", head, "--merge", merge,
                       "--integrity-app", "12", "--actions-app", "13"]
            valid = json.dumps(receipt()).encode()
            for data, expected in (
                (valid, 0), (b'{"repository": 10,' + valid[1:], 1),
                (b" " * guard["MAX_BYTES"] + valid, 1),
            ):
                path.write_bytes(data)
                result = subprocess.run(command, capture_output=True, timeout=10)
                self.assertEqual(expected, result.returncode, result.stderr)


if __name__ == "__main__":
    unittest.main()
