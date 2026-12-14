"""A fixture may use the physical path to its existing private scratch."""
import importlib.util
from pathlib import Path
import stat
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[3] / "scripts"
sys.path.insert(0, str(SCRIPTS))
SPEC = importlib.util.spec_from_file_location("verification_runner", SCRIPTS / "verify-v02.py")
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class HybridScratch(unittest.TestCase):
    def test_alias_resolves_to_the_same_private_directory(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            private = root / "private"
            private.mkdir(mode=0o700)
            alias = root / "alias"
            alias.symlink_to(private, target_is_directory=True)
            with patch.dict(runner.os.environ, {"TMPDIR": str(alias)}):
                result = runner.native_hybrid_scratch()
            self.assertEqual(result, {"TMPDIR": str(private)})
            self.assertEqual(alias.stat().st_ino, private.stat().st_ino)
            self.assertEqual(stat.S_IMODE(private.stat().st_mode), 0o700)
            self.assertTrue(alias.is_symlink())

    def test_invalid_path_is_unavailable(self):
        with tempfile.TemporaryDirectory() as directory:
            file = Path(directory) / "invalid"
            file.touch()
            for candidate in (file, file.with_name("absent"), Path(".")):
                with self.subTest(path=candidate.name), patch.dict(runner.os.environ, {"TMPDIR": str(candidate)}):
                    self.assertIsNone(runner.native_hybrid_scratch())


if __name__ == "__main__":
    unittest.main()
