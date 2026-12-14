"""Exercise integration recovery with real local Git refs and the lifecycle fixture's synthetic host."""
import os
from pathlib import Path
import runpy
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
MODULE = runpy.run_path(str(ROOT / "scripts/close-native-milestones.py"))
BRANCH_TEST = runpy.run_path(str(Path(__file__).with_name("test_milestone_branch.py")))


class NativeClosure(unittest.TestCase):
    def setUp(self):
        fixture = BRANCH_TEST["BranchLifecycleTests"]("runTest")
        self.addCleanup(fixture.doCleanups)
        fixture.setUp()
        self.f = fixture
        lifecycle = BRANCH_TEST["lifecycle"]

        def helper(root):
            os.chdir(root)
            return vars(lifecycle)

        def action(root, operation, branch, base, *args):
            os.chdir(root)
            lifecycle.run(operation, branch, base, *args)

        self.operation = action
        self.namespace = MODULE["integrate"].__globals__
        self.enterContext(patch.dict(self.namespace, helper=helper, lifecycle=action))
        fixture.start()
        fixture.git("switch", "-q", fixture.name)
        self.old = fixture.tip
        fixture.git("commit", "--allow-empty", "-qm", "Verified remediation")
        self.tip = fixture.git("rev-parse", "HEAD")

    def integrate(self, expected=None):
        f = self.f
        MODULE["integrate"](f.repo, f.repo, f.name, f.base, self.tip, expected or self.old, [f.repo])

    def test_requires_exact_remote_predecessor(self):
        with self.assertRaisesRegex(ValueError, "Unexpected remote candidate"):
            self.integrate(self.f.base)
        self.assertEqual(self.f.base, self.f.git("--git-dir", str(self.f.remote), "rev-parse", "main"))

    def test_recover_after_main_push_then_repeat_completed_phase(self):
        def interrupted(root, operation, branch, base, *args):
            self.assertEqual("finish", operation)
            raise InterruptedError("before retirement")
        with patch.dict(self.namespace, lifecycle=interrupted), self.assertRaises(InterruptedError):
            self.integrate()
        self.assertEqual(self.tip, self.f.git("--git-dir", str(self.f.remote), "rev-parse", "main"))
        self.integrate()
        self.integrate()
        self.assertNotIn(self.f.ref, self.f.git("for-each-ref", "--format=%(refname)").splitlines())

    def test_concurrent_remote_deletion_cannot_recreate_candidate(self):
        f = self.f
        real = self.namespace["push_exact"]
        def concurrent_delete(root, ref, before, tip):
            f.git("--git-dir", str(f.remote), "update-ref", "-d", ref, before)
            real(root, ref, before, tip)
        import subprocess
        with patch.dict(self.namespace, push_exact=concurrent_delete), self.assertRaises(subprocess.CalledProcessError):
            self.integrate()
        self.assertEqual(f.base, f.git("--git-dir", str(f.remote), "rev-parse", "main"))
        self.assertNotIn(f.ref, f.git("--git-dir", str(f.remote), "for-each-ref", "--format=%(refname)").splitlines())

    def test_missing_original_ownership_blocks_publication(self):
        marker = self.f.repo / ".git/orchestrix-task-test-branch.json"
        self.assertTrue(marker.is_file())
        marker.unlink()
        with self.assertRaisesRegex(ValueError, "ownership receipt missing"):
            self.integrate()

    def test_v05_transfer_from_exact_stacked_branch(self):
        f = self.f
        self.integrate()
        stack = f.repo.parent / "stack"
        f.git("clone", "-q", str(f.repo), str(stack))
        f.git("-C", str(stack), "switch", "-qc", "candidate/v05")
        f.git("-C", str(stack), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
              "commit", "--allow-empty", "-qm", "V05 candidate")
        tip = f.git("-C", str(stack), "rev-parse", "HEAD")
        f.name = "milestone/v05"
        MODULE["integrate"](f.repo, stack, f.name, self.tip, tip, None, [f.repo, stack])
        self.assertEqual(tip, f.git("rev-parse", "main"))
        self.assertEqual("candidate/v05", f.git("-C", str(stack), "branch", "--show-current"))
        self.assertEqual(tip, f.git("--git-dir", str(f.remote), "rev-parse", "main"))


if __name__ == "__main__":
    unittest.main()
