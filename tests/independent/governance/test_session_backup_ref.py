"""Keep the backup namespace and Git ref syntax enforced at session entry."""

from pathlib import Path
import runpy
import unittest
from unittest.mock import patch

CHECKOUT = Path(__file__).resolve().parents[3]
SESSION = runpy.run_path(str(CHECKOUT / "scripts/initialize-session.py"))


class SessionBackupRef(unittest.TestCase):
    def test_existing_private_milestone_refs_are_accepted(self):
        for name in ("v09-governance-preview", "v09.1-governance-preview"):
            with self.subTest(name=name):
                SESSION["verify_private_ref"](CHECKOUT, f"refs/heads/backup/candidates/{name}")

    def test_invalid_and_forbidden_refs_are_rejected(self):
        for ref in (
            "refs/heads/main",
            "refs/tags/backup",
            "refs/heads/backup/.hidden",
            "refs/heads/backup/v09..1",
            "refs/heads/backup/../v09",
            "refs/heads/backup/v09.1.lock",
            "refs/heads/backup/alternate//branch",
            "refs/heads/backup/unsafe@{ref}",
            "refs/heads/backup/branch%2fchild",
        ):
            with self.subTest(ref=ref), self.assertRaisesRegex(
                SESSION["CustodyError"], "The private backup ref is"
            ):
                SESSION["verify_private_ref"](CHECKOUT, ref)


    def test_only_a_retired_exact_ref_contained_in_main_is_accepted(self):
        commit, head = "a" * 40, "b" * 40
        retired = f"refs/heads/codex/backup-v1-{commit[:12]}"
        check = SESSION["verify_remote_custody"]
        contained = f'{{"status":"ahead","base":"{commit}","merge_base":"{commit}"}}'

        def custody(ref, heads, comparison=contained):
            with patch.dict(check.__globals__, {
                "read_private_head": lambda repo, name: heads.get(name), "command": lambda *args: comparison,
            }):
                check(CHECKOUT, ref, commit)

        custody("refs/heads/backup/x", {"refs/heads/backup/x": commit})
        custody(retired, {"refs/heads/main": head})
        for ref, heads, comparison in (
            ("refs/heads/backup/x", {"refs/heads/backup/x": head, "refs/heads/main": head}, contained),
            ("refs/heads/backup/x", {"refs/heads/main": head}, contained),
            ("refs/heads/codex/backup-v1-" + "c" * 12, {"refs/heads/main": head}, contained),
            (retired, {retired: head, "refs/heads/main": head}, contained),
            (retired, {}, contained),
            (retired, {"refs/heads/main": head}, contained.replace("ahead", "diverged")),
            (retired, {"refs/heads/main": head}, contained.replace(f'"merge_base":"{commit}"', f'"merge_base":"{head}"')),
        ):
            with self.subTest(ref=ref, heads=heads), self.assertRaises(SESSION["CustodyError"]):
                custody(ref, heads, comparison)


if __name__ == "__main__":
    unittest.main()
