"""Keep the backup namespace and Git ref syntax enforced at session entry."""

from pathlib import Path
import runpy
import unittest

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


if __name__ == "__main__":
    unittest.main()
