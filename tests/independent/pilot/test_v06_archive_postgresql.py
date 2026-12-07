"""Rehearse the encrypted variant of the protected T07 database journey."""
import importlib.util
from pathlib import Path
import secrets
import tarfile
import time
import unittest


def adjacent(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


pilot = adjacent("test_t07_postgresql")
archive = adjacent("test_v06_archive")


class EncryptedPilotRecovery(pilot.PilotPostgreSqlRehearsal):
    """Reuse T07's product scenario and local cluster owner for the encrypted path."""

    log_directory = "v06/encrypted-recovery"
    extra_tools = ("git", "openssl")

    def test_restart_and_isolated_restore(self):
        cls = type(self)
        self.assertIn("PASS initial", self.phase("initial"))
        cls.stop_database()
        cls.start()
        self.assertIn("PASS resumed", self.phase("resumed"))
        cert, key = archive.key_pair(self.root / "custody")
        pin = archive.digest(cert)
        dump, assets = self.root / "source.dump", self.root / "source.tar"
        self.command("pg_dump", "--format=custom", "--file", str(dump), "--dbname", "t07_pilot_test")
        with tarfile.open(assets, "x") as tar:
            tar.add(self.artifacts, arcname="artifacts")
        hashes = {p.relative_to(self.artifacts): archive.digest(p)
                  for p in self.artifacts.rglob("*") if p.is_file()}

        backups = []
        for original in (dump, assets):
            original.chmod(0o600)
            protected = original.with_suffix(original.suffix + ".cms")
            outcome = archive.run("protect", original, protected, cert, pin)
            self.assertEqual(0, outcome.returncode, outcome.stderr)
            backups.append((protected, outcome.stdout.strip(), archive.digest(original)))
            original.unlink()

        # A separate PostgreSQL installation owns the recovery identities.
        # No cluster-level role secrets are included in a database dump.
        cls.stop_database()
        started = time.monotonic()
        original_password = cls.password
        cls.password = secrets.token_hex(32)
        cls.new_cluster("isolated")
        cls.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")
        restore = self.root / "recover"
        restore.mkdir(mode=0o700)
        recovered = []
        for protected, trusted_digest, expected_plaintext in backups:
            target = restore / protected.stem
            outcome = archive.run("recover", protected, target, key, trusted_digest)
            self.assertEqual(0, outcome.returncode, outcome.stderr)
            self.assertEqual(expected_plaintext, archive.digest(target))
            recovered.append(target)
        self.command("pg_restore", "--single-transaction", "--exit-on-error", "--dbname", "t07_pilot_test",
                     str(recovered[0]))
        with tarfile.open(recovered[1], "r") as tar:
            tar.extractall(restore, filter="data")
        cls.artifacts = restore / "artifacts"
        self.assertEqual(hashes, {p.relative_to(self.artifacts): archive.digest(p)
                                  for p in self.artifacts.rglob("*") if p.is_file()})
        for role in ("t07_pilot_runtime", "t07_pilot_migrator"):
            obsolete = {**self.env, "PGDATABASE": "t07_pilot_test", "PGUSER": role,
                        "PGHOST": "127.0.0.1", "PGPASSWORD": original_password}
            result = self.command("psql", "-Xw", "-c", "SELECT 1", env=obsolete, expected=2)
            self.assertIn("password authentication failed", result.stdout)
        self.assertIn("PASS restored", self.phase("restored"))
        self.assertEqual(self.hashes, {p: archive.digest(p) for p in self.hashes})
        print(f"Isolated cluster creation, restore and verification took {time.monotonic()-started:.3f}s")


if __name__ == "__main__":
    unittest.main(verbosity=2)
