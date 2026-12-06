"""Acceptance attacks use real child exits, assertion projections and durable local witnesses."""
from contextlib import redirect_stdout
from dataclasses import replace
import io
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
registration = runpy.run_path(str(ROOT / "scripts/verify-v02.py"))
import verification_receipts as vr

IPC = {"supported": True, "limit": 32, "allocated": 1, "free": 31}


class WitnessedSuites(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name).resolve()
        self.dir = self.root / "diagnostics/registered/revision"
        self.dir.mkdir(parents=True)
        self.store = self.root / "trusted"
        self.store.mkdir()
        self.suite = registration["Suite"]("fixture", [sys.executable, "-I", "-B", "-c", "print('PASS 3 cases')"],
                                            {"assertions": r"PASS ([1-9][0-9]*) cases"})
        self.context = {"revision": "a" * 40, "source": "source-hash", "runner": {"runner.py": "original"},
                        "toolchain": {"python": "3.12"}, "inventory": "inventory", "environment": "host-hash"}
        ipc = patch.object(vr, "ipc", return_value=IPC)
        ipc.start()
        self.addCleanup(ipc.stop)
        self.env = dict(os.environ)

    def drive(self, run, *, suites=None, context=None):
        with redirect_stdout(io.StringIO()):
            return vr.run_registered(self.root, suites or [self.suite], context or self.context, self.env, self.store,
                                     self.dir, registration["corroborate"], run)

    def test_reuse_is_exact_and_evaluator_does_not_trust_summary(self):
        executed = self.drive(True)
        self.assertTrue(executed["complete"])
        (self.dir / "evaluation.json").write_text('{"complete":false,"suites":[]}')
        with patch.object(vr, "capture", side_effect=AssertionError("unexpected second child")):
            self.assertEqual(executed, self.drive(False))
            self.assertEqual(executed, self.drive(True))
        self.assertEqual({"assertions": 3}, executed["suites"][0]["counts"])

    def test_missing_witness_or_receipt_fails_closed_despite_forged_summary(self):
        (self.dir / "evaluation.json").write_text('{"complete":true,"suites":[]}')
        with self.assertRaises(ValueError):
            self.drive(False)
        row = self.drive(True)["suites"][0]
        (self.root / row["receipt"]).unlink()
        with self.assertRaises((ValueError, OSError)):
            self.drive(False)

    def test_altered_derived_status_and_log_hash_cannot_forge_receipt(self):
        row = self.drive(True)["suites"][0]
        receipt = self.root / row["receipt"]
        log = self.root / row["log"]
        log.write_text("PASS 9 cases\n")
        with self.assertRaisesRegex(ValueError, "assertion evidence changed"):
            self.drive(False)
        document = json.loads(receipt.read_text())
        document.update(counts={"assertions": 9}, logSha256=vr.sha(log))
        receipt.write_text(json.dumps(document))
        with self.assertRaisesRegex(ValueError, "verifier witness"):
            self.drive(False)

    def test_definition_revision_runner_inventory_environment_and_dependencies(self):
        self.drive(True)
        for field, value in (("revision", "b"*40), ("source", "other"), ("runner", {"runner.py": "changed"}),
                             ("toolchain", {"python": "3.13"}), ("environment", ""), ("inventory", "different")):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "stale mandatory"):
                self.drive(False, context={**self.context, field: value})
        for suite in (replace(self.suite, summaries={"other": "PASS"}), replace(self.suite, command=["false"])):
            with self.assertRaisesRegex(ValueError, "inputs no longer match"):
                self.drive(False, suites=[suite])
        with self.assertRaisesRegex(ValueError, "mandatory suite: second"):
            self.drive(False, suites=[self.suite, replace(self.suite, name="second")])

    def test_changed_benchmark_artifact_and_fresh_attribution(self):
        self.suite.name = "v04-qualified-runtime-probe"
        prefix = "diagnostics/v04/profile-fixture/summary.json"
        file = self.root / prefix
        self.suite.command[-1] = (
            "from pathlib import Path; p=Path(" + repr(prefix) + "); p.parent.mkdir(parents=True, exist_ok=True); "
            "p.write_text('{}'); print(p); print('PASS 3 cases')"
        )
        self.assertTrue(self.drive(True)["complete"])
        file.write_text('{"passed":true}')
        with self.assertRaisesRegex(ValueError, "diagnostic evidence changed"):
            self.drive(False)
        with self.assertRaisesRegex(ValueError, "identity or cardinality"):
            vr.artifact_files(self.root, self.suite, prefix, {prefix}, self.context["revision"])

    def test_failed_benchmark_prevents_replacement_by_another_measurement(self):
        self.suite = replace(self.suite, name="v04-paired-runtime", command=["false"])
        self.assertFalse(self.drive(True)["complete"])
        self.suite = replace(self.suite, command=["true"])
        with patch.object(vr, "capture", side_effect=AssertionError("unapproved replay")):
            self.assertFalse(self.drive(True)["complete"])
            self.assertFalse(self.drive(False)["complete"])
        self.assertEqual(1, len(list(self.store.glob("*.start"))))

    def test_interrupted_suite_never_passes_and_retains_its_start(self):
        vr.atomic(self.store / "fixture.0001.start", {"started": time.time()-10, "ipcBefore": IPC})
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.drive(False)
        self.assertTrue(self.drive(True)["complete"])
        self.assertEqual(2, len(list(self.store.glob("*.start"))))
        self.assertTrue(self.drive(False)["complete"])

    def test_interrupted_suite_with_live_group_blocks_resumption(self):
        vr.atomic(self.store / "fixture.0001.start", {"started": time.time()-10, "ipcBefore": IPC})
        vr.atomic(self.store / "fixture.0001.child", {"group": os.getpgrp()})
        with self.assertRaisesRegex(ValueError, "process group remains active"):
            self.drive(True)

    def test_failed_assertion_count_and_skips_cannot_satisfy_a_suite(self):
        self.suite.command[-1] += "; print('1 skipped')"
        self.assertFalse(self.drive(True)["complete"])
        with self.assertRaisesRegex(ValueError, "failed"):
            self.drive(False)

    def test_expired_and_future_evidence_rejected(self):
        row = self.drive(True)["suites"][0]
        record = json.loads((self.root / row["receipt"]).read_text())
        for now in (record["started"]-1, record["completed"] + vr.LIFETIME + 1):
            with self.assertRaisesRegex(ValueError, "expired or future"):
                vr.evaluate_record(self.root, self.suite, record, self.context, registration["corroborate"], now)

    def test_incomplete_or_redirected_fixture_lifecycle_fails(self):
        folder = self.root / "diagnostics/t05-postgresql/fixture-private"
        folder.mkdir(parents=True)
        (folder / "summary.json").write_text(json.dumps({"source": {"revision": self.context["revision"], "uncommittedInputs": False}}))
        lifecycle = {"status": "incomplete", "database": "stopped", "directory": "removed", "ipc": "checked",
                     "allocatedBefore": 1, "allocatedAfter": 1, "workersStarted": 1, "workersStopped": 1}
        log = "Fixture diagnostics: " + str(folder.relative_to(self.root))
        suite = replace(self.suite, postgres=True)
        with self.assertRaisesRegex(ValueError, "Missing database lifecycle"):
            vr.artifact_files(self.root, suite, "", set(), self.context["revision"])
        (folder / "lifecycle.json").write_text(json.dumps(lifecycle))
        with self.assertRaisesRegex(ValueError, "lifecycle or revision"):
            vr.artifact_files(self.root, suite, log, set(), self.context["revision"])
        (folder / "lifecycle.json").write_text(json.dumps({**lifecycle, "status": "completed"}))
        self.assertEqual(2, len(vr.artifact_files(self.root, suite, log, set(), self.context["revision"])))
        with self.assertRaisesRegex(ValueError, "duplicated or reused"):
            vr.artifact_files(self.root, suite, log, {str(folder.relative_to(self.root))}, self.context["revision"])
        with self.assertRaisesRegex(ValueError, "duplicated or reused"):
            vr.artifact_files(self.root, replace(suite, name="v04-1-scheduling-growth"),
                              "diagnostics/v041/growth-test/summary.json\n" + (log + "\n") * 4, set(), self.context["revision"])
        (folder / "lifecycle.json").write_text(json.dumps({**lifecycle, "status": "completed", "workersStopped": 0}))
        with self.assertRaisesRegex(ValueError, "lifecycle or revision"):
            vr.artifact_files(self.root, suite, log, set(), self.context["revision"])
        (folder / "lifecycle.json").write_text(json.dumps({**lifecycle, "status": "completed"}))
        (folder / "indirect").symlink_to(folder / "summary.json")
        with self.assertRaisesRegex(ValueError, "redirected evidence"):
            vr.artifact_files(self.root, suite, log, set(), self.context["revision"])

    def test_confirmed_native_receipt_is_bound_to_private_witness_and_contents(self):
        folder = self.root / "diagnostics/native-candidates/gate-aaa"
        folder.mkdir(parents=True)
        receipt = folder / "summary.json"
        receipt.write_text('{"accepted":true}')
        with patch.object(vr, "anchor", return_value=self.store):
            with self.assertRaises(FileNotFoundError):
                vr.verify_native(self.root, receipt)
            vr.seal_native(self.root, receipt)
            vr.verify_native(self.root, receipt)
            receipt.write_text('{"accepted":true,"revision":"different"}')
            with self.assertRaisesRegex(ValueError, "differs"):
                vr.verify_native(self.root, receipt)


class CandidateInputProtection(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name).resolve()
        self.git("init", "-q")
        (self.root / ".gitignore").write_text("bin/\nobj/\ndiagnostics/\n")
        (self.root / "Test.csproj").write_text("<Project/>")
        self.git("add", ".")
        self.git("-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid",
                 "-c", "commit.gpgsign=false", "commit", "-qm", "fixture")

    def git(self, *args):
        subprocess.run(["git", *args], check=True, cwd=self.root, stdout=subprocess.DEVNULL)

    def test_hidden_worktree_or_staged_edits_do_not_match_revision(self):
        vr.check_index(self.root)
        for flag in ("assume-unchanged", "skip-worktree"):
            self.git("update-index", "--" + flag, "Test.csproj")
            with self.assertRaisesRegex(ValueError, "masked"):
                vr.check_index(self.root)
            self.git("update-index", "--no-" + flag, "Test.csproj")
        (self.root / "Test.csproj").write_text("<Project>SOMETHING ELSE</Project>")
        self.git("add", "Test.csproj")
        with self.assertRaisesRegex(ValueError, "differs"):
            vr.check_index(self.root)

    def test_quarantine_preserves_old_builds_and_refuses_a_redirect(self):
        out = self.root / "diagnostics"
        out.mkdir()
        folder = self.root / "bin"
        folder.mkdir()
        (folder / "app.dll").write_bytes(b"old")
        vr.quarantine_build_outputs(self.root, out)
        self.assertFalse(folder.exists())
        saved, = out.glob("prior-build-*/bin/app.dll")
        self.assertEqual(b"old", saved.read_bytes())
        folder.symlink_to(out)
        with self.assertRaisesRegex(ValueError, "redirected"):
            vr.quarantine_build_outputs(self.root, out)

    def test_unwitnessed_failing_order_cannot_be_hidden_by_a_sibling_success(self):
        for i, passed in enumerate((False, True)):
            folder = self.root / f"diagnostics/v04/paired-{i}"
            folder.mkdir(parents=True)
            (folder / "summary.json").write_text(json.dumps({"revision": "a"*40, "targets": {str(n): passed for n in range(8)}}))
        with self.assertRaisesRegex(ValueError, "Unresolved ordered performance"):
            vr.outstanding_budget_failure(self.root, "a"*40)
        vr.outstanding_budget_failure(self.root, "b"*40)
