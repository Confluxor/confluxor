"""Recover exact acknowledged attempts while preserving unrelated or uncertain receipts."""
import importlib.util
from pathlib import Path
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("launcher", ROOT / "scripts/recover-container-launcher.py")
launcher = importlib.util.module_from_spec(spec)
spec.loader.exec_module(launcher)


class LauncherReceipts(unittest.TestCase):
    def test_ambiguous_and_mismatched_receipts_remain_while_acknowledged_attempt_recovers(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            valid_id, unrelated_id = "a" * 64, "b" * 64
            containers = {valid_id: "orchestrix-check-c", unrelated_id: "unrelated"}
            calls = []
            for name, identifier in [("a", None), ("b", unrelated_id), ("c", valid_id)]:
                attempt = root / f"orchestrix-build-{name}"
                attempt.mkdir(mode=0o700)
                (attempt / "launcher.lock").touch(mode=0o600)
                if identifier:
                    (attempt / "container.id").write_text(identifier + "\n")

            def docker(command, require_success=True):
                if command[:2] == ["container", "rm"]:
                    self.assertEqual(["container", "rm", "--force", valid_id], command)
                    self.assertFalse(require_success)
                    calls.append(valid_id)
                    del containers[valid_id]
                    return ""
                self.assertEqual(["container", "ls", "--all", "--no-trunc", "--filter"], command[:5])
                identifier = command[5].removeprefix("id=")
                return f"{identifier} {containers[identifier]}\n" if identifier in containers else ""

            self.assertEqual(2, launcher.reconcile_receipts(root, docker))
            self.assertEqual(["orchestrix-build-a", "orchestrix-build-b"], sorted(path.name for path in root.iterdir()))
            self.assertEqual({unrelated_id: "unrelated"}, containers)
            self.assertEqual([valid_id], calls)
            self.assertEqual(2, launcher.reconcile_receipts(root, docker))
            self.assertEqual([valid_id], calls)
