"""Use the Linux archive format and the same release selector with a fake stopped-unit observation."""
from datetime import datetime, timedelta, timezone
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import uuid

ROOT = Path(__file__).resolve().parents[3]
SPEC = importlib.util.spec_from_file_location("runtime_install", ROOT / "deploy/pilot/install-staged-runtime.py")
INSTALL = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(INSTALL)


def sha(data):
    return hashlib.sha256(data).hexdigest()


class StagedRuntimeInstall(unittest.TestCase):
    def setUp(self):
        custody = Path(os.environ["CONFLUXOR_ENGINEERING_CUSTODY"]).resolve(strict=True)
        self.temp = tempfile.TemporaryDirectory(prefix="v092-staged-runtime-test-", dir=custody)
        self.addCleanup(self.temp.cleanup)
        self.directory = Path(self.temp.name)
        self.root = self.directory / "releases"
        self.root.mkdir(mode=0o755)
        self.root.chmod(0o755)
        self.unit = self.directory / "confluxor.service"
        self.unit.write_text(f"[Service]\nWorkingDirectory={self.root}/current\nExecStart={self.root}/current/Confluxor.Worker manage\n")
        self.plan = self.directory / "authorization.json"
        self.drain = self.directory / "drain-readback.json"
        self.host = "b" * 64
        self.first = self.archive("0.9.1", b"previous runtime")
        self.second = self.archive("0.9.2", b"next runtime")

    def archive(self, version, artifact, *, unsafe=None):
        source = sha(artifact)[:40]
        manifest = json.dumps({"schemaVersion": 1, "product": "runtime", "rid": "linux-arm64",
                               "sourceRevision": source, "version": version,
                               "files": [{"path": "Confluxor.Worker", "mode": "0755",
                                          "size": len(artifact), "sha256": sha(artifact)}]}).encode()
        archive = self.directory / f"runtime-{version}.tar.gz"
        prefix = f"confluxor-runtime-{version}-linux-arm64"
        with tarfile.open(archive, "w:gz") as package:
            for name, content, mode in (("Confluxor.Worker", artifact, 0o755),
                                        ("distribution.json", manifest, 0o644)):
                member = tarfile.TarInfo(f"{prefix}/{name}")
                member.size = len(content)
                member.mode = mode
                package.addfile(member, io.BytesIO(content))
            if unsafe:
                member = tarfile.TarInfo(f"{prefix}/{unsafe}")
                member.mode = 0o644
                package.addfile(member, io.BytesIO())
        return archive, {"sha256": sha(archive.read_bytes()), "manifestSha256": sha(manifest),
                         "sourceRevision": source, "version": version}

    def operation(self, previous, selected, *, action="activate", edit=None, edit_drain=None):
        operation = str(uuid.uuid4())
        observed = {"operation": operation, "target": self.host, "unit": "confluxor.service",
                    "currentReleaseSha256": previous["sha256"] if previous else None,
                    "observedUtc": datetime.now(timezone.utc).isoformat(),
                    "controls": {"activeLeases": 0, "uncertainEffects": 0, "schemaCompatible": True,
                                 "admissionDisabled": True, "dispatchDisabled": True, "publicationDisabled": True}}
        if edit_drain:
            edit_drain(observed)
        raw_drain = json.dumps(observed).encode()
        self.drain.write_bytes(raw_drain)
        approval = {"operation": operation, "target": self.host, "unit": "confluxor.service",
                    "unitSha256": sha(self.unit.read_bytes()), "action": action,
                    "expiresUtc": (datetime.now(timezone.utc) + timedelta(minutes=2)).isoformat(),
                    "fromRelease": previous, "toRelease": selected, "drainEvidenceSha256": sha(raw_drain)}
        if edit:
            edit(approval)
        raw = json.dumps(approval).encode()
        self.plan.write_bytes(raw)
        return sha(raw)

    def select(self, previous, package, *, action="activate", edit=None, edit_drain=None, fence=lambda unit: True):
        path, release = package
        approval = self.operation(previous, release, action=action, edit=edit, edit_drain=edit_drain)
        return INSTALL.select_release(self.root, path, self.plan, approval, self.unit, self.drain,
                                      target=self.host, is_fenced=fence)

    def test_selects_and_rolls_back_without_removing_either_version(self):
        self.select(None, self.first)
        self.select(self.first[1], self.second)
        receipt = self.select(self.second[1], self.first, action="rollback")
        self.assertEqual(receipt["status"], "SELECTED_SERVICE_REMAINS_FENCED")
        self.assertEqual(os.readlink(self.root / "current"), self.first[1]["sha256"])
        self.assertTrue((self.root / self.second[1]["sha256"] / "Confluxor.Worker").is_file())

    def test_consumed_activation_cannot_replay_after_rollback(self):
        self.select(None, self.first)
        digest = self.operation(self.first[1], self.second[1])
        approval, drain = self.plan.read_bytes(), self.drain.read_bytes()

        def activate():
            return INSTALL.select_release(self.root, self.second[0], self.plan, digest, self.unit, self.drain,
                                          target=self.host, is_fenced=lambda unit: True)

        activate()
        self.select(self.second[1], self.first, action="rollback")
        self.plan.write_bytes(approval)
        self.drain.write_bytes(drain)
        with self.assertRaisesRegex(ValueError, "already claimed"):
            activate()
        self.assertEqual(os.readlink(self.root / "current"), self.first[1]["sha256"])

    def test_invalid_or_undrained_evidence_changes_no_selection(self):
        for field in ("activeLeases", "uncertainEffects", "schemaCompatible"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                self.select(None, self.first, edit_drain=lambda p: p["controls"].update({field: 1}))
        with self.assertRaises(ValueError):
            self.select(None, self.first, edit=lambda p: p.update(target="c" * 64))
        self.assertFalse((self.root / "current").is_symlink())

    def test_envelope_date_and_exact_sha_are_required(self):
        with self.assertRaises(ValueError):
            self.select(None, self.first, edit=lambda p: p.update(expiresUtc="2000-01-01T00:00:00+00:00"))
        self.operation(None, self.first[1])
        with self.assertRaises(ValueError):
            INSTALL.select_release(self.root, self.first[0], self.plan, "a" * 64, self.unit, self.drain,
                                   target=self.host, is_fenced=lambda unit: True)
        self.assertFalse((self.root / "current").is_symlink())

    def test_drain_must_be_fresh_and_bound_to_same_operation(self):
        with self.assertRaises(ValueError):
            self.select(None, self.first, edit_drain=lambda e: e.update(operation=str(uuid.uuid4())))
        with self.assertRaises(ValueError):
            self.select(None, self.first, edit_drain=lambda e: e.update(observedUtc="2000-01-01T00:00:00+00:00"))

    def test_service_reactivated_before_switch_leaves_previous_selected(self):
        self.select(None, self.first)
        observations = iter((True, False))
        with self.assertRaises(ValueError):
            self.select(self.first[1], self.second, fence=lambda unit: next(observations))
        self.assertEqual(os.readlink(self.root / "current"), self.first[1]["sha256"])

    def test_wrong_current_or_corrupt_predecessor_denies_activation(self):
        self.select(None, self.first)
        with self.assertRaises(ValueError):
            self.select(None, self.second)
        (self.root / self.first[1]["sha256"] / "Confluxor.Worker").write_bytes(b"tampered")
        with self.assertRaises(ValueError):
            self.select(self.first[1], self.second)
        self.assertEqual(os.readlink(self.root / "current"), self.first[1]["sha256"])

    def test_archive_traversal_and_content_pin_are_denied(self):
        unsafe = self.archive("0.9.3", b"unsafe", unsafe="../outside")
        with self.assertRaises(ValueError):
            self.select(None, unsafe)
        self.assertFalse((self.directory / "outside").exists())
        self.first[0].write_bytes(b"not the approved release")
        with self.assertRaises(ValueError):
            self.select(None, self.first)

    def test_native_systemd_probe_requires_exact_mask_idle_and_unit(self):
        fields = ("Id=confluxor.service\nLoadState=masked\nActiveState=inactive\n"
                  "SubState=dead\nMainPID=0\nControlPID=0\nJob=0\n")
        with patch.object(INSTALL.subprocess, "run") as run:
            run.return_value.stdout = fields
            self.assertTrue(INSTALL.stopped_and_masked("confluxor.service"))
            self.assertEqual(run.call_args.args[0][1], "show")
            for before, after in (("LoadState=masked", "LoadState=loaded"), ("MainPID=0", "MainPID=23"),
                                  ("Job=0", "Job=5"), ("Id=confluxor.service", "Id=other.service")):
                run.return_value.stdout = fields.replace(before, after)
                self.assertFalse(INSTALL.stopped_and_masked("confluxor.service"))

    def test_wrong_reviewed_service_cannot_be_selected(self):
        self.unit.write_text("[Service]\nExecStart=/bin/false\n")
        with self.assertRaises(ValueError):
            self.select(None, self.first)
        self.assertFalse((self.root / "current").is_symlink())


if __name__ == "__main__":
    unittest.main()
