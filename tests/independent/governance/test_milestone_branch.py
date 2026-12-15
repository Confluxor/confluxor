"""Disposable Git branch lifecycle and synthetic GitHub checks."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "governance"))
import milestone_branch as lifecycle


class BranchLifecycleTests(unittest.TestCase):
    name = "milestone/test-branch"
    ref = "refs/heads/" + name

    def setUp(self):
        root = Path(self.enter_temp()).resolve()
        self.repo, self.remote = root / "repo", root / "remote.git"
        self.repo.mkdir()
        previous = Path.cwd()
        os.chdir(self.repo)
        self.addCleanup(os.chdir, previous)
        self.enable(patch.dict(os.environ, {"GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_NOSYSTEM": "1"}))
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.email", "fixture@example.invalid")
        self.git("config", "user.name", "Fixture")
        self.git("init", "--bare", "-q", str(self.remote))
        self.git("remote", "add", "origin", str(self.remote))
        (self.repo / "governance").mkdir()
        # Exercise private lifecycle authority in the disposable fixture even when the caller is strict.
        policy = subprocess.check_output([
            "git", "-C", str(ROOT), "show",
            "31dfb88bc06a959c421e9e114a013ea92cf0e133:governance/development-profile.json",
        ])
        self.assertEqual("75dc492fbd6bd9ebd00bf1c7c0ac70591568b1269ff17e1cbd065b5c56bba791",
                         hashlib.sha256(policy).hexdigest())
        (self.repo / "governance/development-profile.json").write_bytes(policy)
        self.git("add", ".")
        self.git("commit", "-qm", "Baseline")
        self.git("push", "-q", "origin", "main")
        self.base = self.git("rev-parse", "HEAD")
        # Substitute only the external repository identity/query transport.
        # Git push, leases, hooks, worktrees, refs and pruning all run for real.
        self.enable(patch.object(lifecycle, "origin", return_value=[str(self.remote)] * 2))
        self.open_filter, self.protected, self.visibility = None, False, "private"
        self.forks = 0
        self.enable(patch.object(lifecycle, "api", side_effect=self.github))

    def enter_temp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        return temporary.name

    def enable(self, patcher):
        patcher.start()
        self.addCleanup(patcher.stop)

    def github(self, path):
        if path == "":
            return {"full_name": lifecycle.REPOSITORY, "visibility": self.visibility, "fork": False,
                    "network_count": self.forks, "default_branch": "main"}
        if path.startswith("actions/"):
            return {"total_count": 3, "workflows": [{"name": name, "state": "disabled_manually"}
                    for name in lifecycle.VERIFY_WORKFLOWS]}
        if path.startswith("pulls?"):
            return [{"number": 2}] if self.open_filter and self.open_filter in path else []
        if path.startswith("branches/"):
            return {"name": self.name, "protected": self.protected}
        self.fail(path)

    @staticmethod
    def git(*args):
        return subprocess.check_output(["git", *args], text=True, stderr=subprocess.PIPE).strip()

    def start(self):
        lifecycle.run("begin", self.name, self.base)
        self.git("commit", "--allow-empty", "-qm", "Milestone change")
        self.tip = self.git("rev-parse", "HEAD")
        lifecycle.run("publish", self.name, self.base)
        self.git("switch", "-q", "main")

    def integrate(self):
        self.start()
        self.git("merge", "--ff-only", self.name)
        self.git("push", "-q", "origin", "main")

    def finish(self):
        return lifecycle.run("finish", self.name, self.base, self.tip)

    def assert_preserved(self):
        self.assertEqual(self.git("rev-parse", self.ref), self.tip)
        self.assertEqual(self.git("--git-dir", str(self.remote), "rev-parse", self.ref), self.tip)

    def test_integrated_branch_deleted_and_inventory_pruned(self):
        self.integrate()
        self.git("branch", "other-user")
        report = self.finish()
        self.assertEqual(report["local"], ["refs/heads/main", "refs/heads/other-user"])
        self.assertEqual(report["remote"], ["refs/heads/main"])
        self.assertEqual(len(report["worktrees"]), 1)
        self.assertEqual(report["remote_main"], self.tip)
        self.assertEqual(self.git("for-each-ref", "--format=%(refname)", "refs/remotes/origin"), "refs/remotes/origin/main")

    def test_unmerged_and_unsynchronized_main_rejected(self):
        self.start()
        with self.assertRaises(subprocess.CalledProcessError):
            self.finish()
        self.git("merge", "--ff-only", self.name)
        with self.assertRaisesRegex(ValueError, "synchronized"):
            self.finish()
        self.assert_preserved()

    def test_existing_branch_cannot_be_adopted(self):
        self.git("branch", self.name)
        with self.assertRaisesRegex(ValueError, "already exists"):
            lifecycle.run("begin", self.name, self.base)
        self.git("push", "origin", self.name)
        self.git("branch", "-d", self.name)
        with self.assertRaisesRegex(ValueError, "already exists"):
            lifecycle.run("begin", self.name, self.base)
        with self.assertRaises(OSError):
            lifecycle.run("finish", self.name, self.base, self.base)

    def test_open_pr_both_directions_and_protection_rejected(self):
        self.integrate()
        for query in ("&head=", "&base="):
            self.open_filter = query
            with self.assertRaisesRegex(ValueError, "open PR"):
                self.finish()
            self.assert_preserved()
        self.open_filter = None
        self.protected = True
        with self.assertRaisesRegex(ValueError, "protected"):
            self.finish()
        self.assert_preserved()

    def test_active_dirty_locked_and_detached_worktree_rejected(self):
        self.integrate()
        secondary = self.repo.parent / "secondary"
        self.git("worktree", "add", str(secondary), self.name)
        for action in ("clean", "ignored", "dirty", "locked", "detached"):
            if action == "ignored":
                (secondary / "build.log").write_text("ignored evidence")
                (self.repo / ".git/info/exclude").write_text("build.log\n")
            if action == "dirty":
                (secondary / "untracked").write_text("owned by tester")
            if action == "locked":
                self.git("worktree", "lock", str(secondary))
            if action == "detached":
                self.git("-C", str(secondary), "switch", "--detach")
            with self.assertRaisesRegex(ValueError, "worktree"):
                self.finish()
            self.assert_preserved()
        self.assertEqual((secondary / "build.log").read_text(), "ignored evidence")

    def test_worktree_on_dependent_tracking_and_bisect_branches_rejected(self):
        self.integrate()
        secondary = self.repo.parent / "secondary"
        self.git("worktree", "add", "-b", "dependent", str(secondary), self.name)
        self.git("-C", str(secondary), "branch", "--set-upstream-to", self.name)
        with self.assertRaisesRegex(ValueError, "tracks"):
            self.finish()
        self.git("-C", str(secondary), "switch", self.name)
        self.git("-C", str(secondary), "bisect", "start")
        self.git("-C", str(secondary), "switch", "--detach", self.base)
        with self.assertRaisesRegex(ValueError, "operation"):
            self.finish()
        self.assert_preserved()

    def test_remote_advance_after_inspection_rejected_by_server_lease(self):
        self.integrate()
        def race(branch, deleting):
            self.git("--git-dir", str(self.remote), "update-ref", self.ref, self.base, self.tip)
        with patch.object(lifecycle, "check_host", side_effect=race):
            with self.assertRaises(subprocess.CalledProcessError):
                self.finish()
        self.assertEqual(self.git("--git-dir", str(self.remote), "rev-parse", self.ref), self.base)
        self.assertEqual(self.git("rev-parse", self.ref), self.tip)

    def test_local_tip_race_refused_while_locked(self):
        self.integrate()
        original_git = lifecycle.git
        def race(*args):
            if "branch" in args and "-d" in args:
                self.git("update-ref", self.ref, self.base, self.tip)
            return original_git(*args)
        with patch.object(lifecycle, "git", side_effect=race):
            with self.assertRaises(subprocess.CalledProcessError):
                self.finish()
        self.assertEqual(self.git("rev-parse", self.ref), self.base)
        self.assertNotIn(self.ref, lifecycle.remote_heads())
        with self.assertRaisesRegex(ValueError, "inspected tip"):
            self.finish()
        self.git("update-ref", self.ref, self.tip, self.base)
        self.assertEqual(self.finish()["retired"], self.name)

    def test_same_tip_racing_create_is_never_owned(self):
        lifecycle.run("begin", self.name, self.base)
        def create_elsewhere(*args):
            self.git("push", "-q", "origin", self.name)
        with patch.object(lifecycle, "check_host", side_effect=create_elsewhere):
            with self.assertRaisesRegex(ValueError, "acknowledged as new"):
                lifecycle.run("publish", self.name, self.base)
        self.git("switch", "main")
        with self.assertRaisesRegex(ValueError, "remote branch creation"):
            lifecycle.run("finish", self.name, self.base, self.base)
        self.assertEqual(self.git("--git-dir", str(self.remote), "rev-parse", self.ref), self.base)

    def test_changed_visibility_and_unavailable_host_stop_cleanup(self):
        self.integrate()
        self.visibility = "public"
        with self.assertRaisesRegex(ValueError, "visibility"):
            self.finish()
        self.visibility, self.forks = "private", 1
        with self.assertRaisesRegex(ValueError, "cross-repository PR"):
            self.finish()
        with patch.object(lifecycle, "api", side_effect=OSError("unavailable")):
            with self.assertRaises(OSError):
                self.finish()
        self.assert_preserved()


if __name__ == "__main__":
    unittest.main()
