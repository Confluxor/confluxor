from pathlib import Path
from hashlib import sha256
import json
import os
import subprocess
import sys
import tempfile
import unittest

CHECKOUT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(CHECKOUT / "scripts"))
from engineering_custody import CustodyError, _volatile_mount, verify
from verification_receipts import atomic, native_environment


class EngineeringCustody(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory(dir=CHECKOUT)
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)

    def test_accepts_private_durable_paths(self):
        self.assertEqual(verify(self.root, [self.root / "evidence" / "new.json"]),
                         [self.root / "evidence" / "new.json"])

    def test_rejects_physical_temporary_or_cache_destination(self):
        link = self.root / "alias"
        link.symlink_to(Path(tempfile.gettempdir()).resolve(), target_is_directory=True)
        for path in (Path("/tmp"), link / "receipt", self.root / ".cache" / "ledger"):
            with self.subTest(path=path), self.assertRaises(CustodyError):
                verify(self.root, [path])

    def test_rejects_shared_root_and_path_outside_owner_root(self):
        with self.assertRaises(CustodyError):
            verify(self.root, [CHECKOUT])
        self.root.chmod(0o755)
        with self.assertRaises(CustodyError):
            verify(self.root, [self.root / "receipt"])

    def test_container_layer_and_tmpfs_cannot_hold_evidence(self):
        mounts = "1 0 0:1 / / rw - overlay overlay rw\n2 1 1:1 / /durable rw - ext4 disk rw\n3 2 0:2 / /durable/scratch rw - tmpfs tmpfs rw"
        self.assertTrue(_volatile_mount(Path("/code"), mounts))
        self.assertFalse(_volatile_mount(Path("/durable/receipts/a"), mounts))
        self.assertTrue(_volatile_mount(Path("/durable/scratch/receipt"), mounts))

    def test_missing_checkpoint_blocks_session_before_work(self):
        custody = os.environ["CONFLUXOR_ENGINEERING_CUSTODY"]
        result = subprocess.run([sys.executable, "-I", "-B", str(CHECKOUT / "scripts/initialize-session.py"),
                                 "--checkout", str(CHECKOUT), "--checkpoint", str(self.root / "absent.json")],
                                capture_output=True, text=True, env={**os.environ, "CONFLUXOR_ENGINEERING_CUSTODY": custody})
        self.assertEqual(result.returncode, 1)
        self.assertIn("durable milestone checkpoint is absent", result.stderr)

    def test_bundle_is_restored_into_an_independent_object_store(self):
        import runpy

        module = runpy.run_path(str(CHECKOUT / "scripts/initialize-session.py"))
        repo = self.root / "repository"
        repo.mkdir()
        git = module["command"]
        git(repo, "git", "init", "--quiet")
        (repo / "fixture").write_text("source bytes")
        git(repo, "git", "add", "fixture")
        git(repo, "git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
            "commit", "--quiet", "-m", "Fixture")
        commit, tree = git(repo, "git", "rev-parse", "HEAD", "HEAD^{tree}").splitlines()
        bundle = self.root / "backup.bundle"
        git(repo, "git", "bundle", "create", str(bundle), "--all")
        module["verify_bundle_restore"](repo, bundle, {"commit": commit, "tree": tree})
        with self.assertRaisesRegex(CustodyError, "Restored bundle tree"):
            module["verify_bundle_restore"](repo, bundle, {"commit": commit, "tree": "0" * 40})

    def test_ready_checkpoint_cannot_hide_interrupted_operations(self):
        import runpy

        module = runpy.run_path(str(CHECKOUT / "scripts/initialize-session.py"))
        checkpoint = {key: None for key in module["REQUIRED"]}
        checkpoint.update(schema=1, state="ready", interruptedOperations=["settlement not reconciled"])
        path = self.root / "checkpoint.json"
        path.write_text(json.dumps(checkpoint))
        with self.assertRaisesRegex(CustodyError, "Reconcile interrupted operations"):
            module["read_checkpoint"](path, self.root)

    def test_offline_engineering_retains_exact_interruption_and_evidence(self):
        import runpy

        module = runpy.run_path(str(CHECKOUT / "scripts/initialize-session.py"))
        evidence = self.root / "review.json"
        evidence.write_text('{"terminalConfirmed": false, "held": 45056}')
        checkpoint = {key: None for key in module["REQUIRED"]}
        checkpoint.update(schema=1, state="ready", milestone="Build", approvedScope="offline",
                          nextActions=["verify"], interruptedOperations=[{"evidence": str(evidence)}])
        path = self.root / "checkpoint.json"
        path.write_text(json.dumps(checkpoint))
        original = path.read_bytes()
        scope = self.root / "scope.json"
        record = {"schema": 1, "scope": "repository-engineering-only",
                  "checkpointSha256": sha256(original).hexdigest(),
                  "interruptedEvidence": {str(evidence): sha256(evidence.read_bytes()).hexdigest()}}
        scope.write_text(json.dumps(record))

        self.assertEqual(module["read_checkpoint"](path, self.root, scope), checkpoint)
        self.assertEqual(path.read_bytes(), original)
        with self.assertRaisesRegex(CustodyError, "Reconcile interrupted operations"):
            module["read_checkpoint"](path, self.root)
        scope.write_text(json.dumps({**record, "checkpointSha256": "0" * 64}))
        with self.assertRaisesRegex(CustodyError, "checkpoint binding differs"):
            module["read_checkpoint"](path, self.root, scope)
        scope.write_text(json.dumps({**record, "interruptedEvidence": {}}))
        with self.assertRaisesRegex(CustodyError, "evidence does not match"):
            module["read_checkpoint"](path, self.root, scope)
        scope.write_text(json.dumps(record))
        evidence.write_text('{"terminalConfirmed": true, "held": 0}')
        with self.assertRaisesRegex(CustodyError, "evidence digest differs"):
            module["read_checkpoint"](path, self.root, scope)

    def test_native_child_preserves_custody_and_filters_unrelated_secrets(self):
        from unittest.mock import patch

        with patch.dict(os.environ, {"CONFLUXOR_ENGINEERING_CUSTODY": str(self.root),
                                     "CUSTODY_TEST_SECRET": "fixture-only"}):
            env = native_environment(CHECKOUT)
        self.assertEqual(env["CONFLUXOR_ENGINEERING_CUSTODY"], str(self.root))
        self.assertNotIn("CUSTODY_TEST_SECRET", env)

    def test_kill_during_receipt_publication_preserves_previous_result(self):
        receipt = self.root / "summary.json"
        atomic(receipt, {"completed": ["first"]})
        command = """import pathlib,sys,time
sys.path.insert(0, sys.argv[1])
import verification_receipts as receipts
def interrupted(source, dest):
    print("before replace", flush=True)
    time.sleep(60)
receipts.os.replace = interrupted
receipts.atomic(pathlib.Path(sys.argv[2]), {"completed": ["first", "second"]}, replace=True)
"""
        with subprocess.Popen([sys.executable, "-I", "-B", "-c", command, str(CHECKOUT / "scripts"), str(receipt)],
                              stdout=subprocess.PIPE, text=True) as child:
            try:
                self.assertEqual(child.stdout.readline().strip(), "before replace")
            finally:
                child.kill()
                child.wait(timeout=5)
        self.assertEqual(json.loads(receipt.read_text()), {"completed": ["first"]})
        atomic(receipt, {"completed": ["first", "second"]}, replace=True)
        self.assertEqual(json.loads(receipt.read_text()), {"completed": ["first", "second"]})


if __name__ == "__main__":
    unittest.main()
