"""Independent checks of private-development scope and strict-release restoration."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'governance'))
import development
from integrity import commit_tree


class V11ReadinessTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.repo = Path(self.tmp.name).resolve()
        self.receipts = tempfile.TemporaryDirectory()
        self.addCleanup(self.receipts.cleanup)
        (self.repo / 'governance/strict-v1').mkdir(parents=True)
        subprocess.run(['git', 'init', '-q', str(self.repo)], check=True)
        self.git('config', 'user.name', 'Fixture')
        self.git('config', 'user.email', 'fixture@example.invalid')
        (self.repo / 'LICENSE').write_text('immutable licence')
        (self.repo / 'tests').mkdir()
        (self.repo / 'tests/existing.py').write_text('assert True\n')
        self.profile = json.loads(subprocess.check_output([
            'git', '-C', str(ROOT), 'show',
            '31dfb88bc06a959c421e9e114a013ea92cf0e133:governance/development-profile.json',
        ]))
        self.write_profile()
        self.git('add', '.')
        self.git('commit', '-qm', 'fixture')
        self.base = self.git('rev-parse', 'HEAD')

    def git(self, *args):
        return subprocess.check_output(['git', '-C', str(self.repo), *args], text=True).strip()

    def write_profile(self):
        (self.repo / 'governance/development-profile.json').write_text(json.dumps(self.profile))

    def prepare_readiness(self):
        strict = self.repo / 'governance/strict-v1/baseline.json'
        strict.write_text(json.dumps({'baseline': self.base, 'sha256': {
            'LICENSE': hashlib.sha256((self.repo / 'LICENSE').read_bytes()).hexdigest()}}))
        (self.repo / 'scripts').mkdir()
        (self.repo / 'scripts/verify-v02.py').write_text(
            'print("mandatory unit")\nprint("external live authorization required")\n')
        self.git('add', '.')
        self.git('commit', '-qm', 'readiness fixture')

    def test_readiness_is_inventory_only_and_cannot_grant_freeze(self):
        self.prepare_readiness()
        report = development.readiness(self.repo)
        self.assertEqual(report['candidate']['commit'], self.git('rev-parse', 'HEAD'))
        self.assertEqual(report['candidate']['tree'], self.git('rev-parse', 'HEAD^{tree}'))
        self.assertEqual(report['cumulativeInventory']['ids'], ['mandatory', 'external'])
        self.assertEqual(report['status'], 'preparation-only')
        self.assertFalse(report['freezeEligible'])
        self.assertFalse(report['releaseAuthorized'])
        self.assertEqual(report['remoteState'], 'not-inspected')
        self.assertIn('strict-profile-not-active', report['blockers'])
        self.assertEqual(self.git('status', '--porcelain'), '')

    def test_readiness_reports_strict_input_drift_and_dirty_source(self):
        self.prepare_readiness()
        (self.repo / 'LICENSE').write_text('substituted strict input')
        report = development.readiness(self.repo)
        self.assertFalse(report['clean'])
        self.assertFalse(report['strictBaseline']['files'][0]['matchesPreservedHash'])
        self.assertIn('strict-baseline-mismatch', report['blockers'])
        self.assertIn('uncommitted-source', report['blockers'])

    def test_readiness_strict_profile_still_requires_independent_gates(self):
        self.prepare_readiness()
        self.profile['profile'] = 'strict'
        self.write_profile()
        self.git('add', '.')
        self.git('commit', '-qm', 'strict fixture')
        report = development.readiness(self.repo)
        self.assertNotIn('strict-profile-not-active', report['blockers'])
        self.assertIn('strict-local-enforcement-unverified', report['blockers'])
        self.assertEqual(report['remoteEnforcement'], 'pending-v13')
        self.assertFalse(report['releaseAuthorized'])
        self.assertIn('predecessor-acceptance-unverified', report['blockers'])
        self.assertFalse(report['freezeEligible'])

    def test_readiness_rejects_missing_duplicate_or_failed_inventory(self):
        self.prepare_readiness()
        selector = self.repo / 'scripts/verify-v02.py'
        for code in ('', 'print("same unit")\nprint("same live")', 'raise SystemExit(17)'):
            selector.write_text(code)
            with self.assertRaises((ValueError, subprocess.CalledProcessError)):
                development.readiness(self.repo)

    def test_readiness_rejects_forged_or_rebound_workflow_approval(self):
        path = ROOT / 'governance/strict-v1/baseline.json'
        approved = json.loads(path.read_text())
        paths = {
            '.github/workflows/offline-regression.yml': 'approvalManifestSha256',
            'governance/integrity.py': 'approvalPatchSha256',
        }
        for name, approval in paths.items():
            self.assertEqual(development.strict_baseline_hashes(approved)[name],
                             approved['approvedReplacements'][name]['sha256'])
            for field in ('sha256', approval, 'original'):
                with self.subTest(path=name, field=field):
                    changed = json.loads(path.read_text())
                    if field == 'original':
                        changed['sha256'][name] = '1' * 64
                    else:
                        changed['approvedReplacements'][name][field] = '1' * 64
                    with self.assertRaisesRegex(ValueError, 'exact approved V11 change'):
                        development.strict_baseline_hashes(changed)

    def test_readiness_rejects_baseline_path_escape(self):
        self.prepare_readiness()
        baseline = self.repo / 'governance/strict-v1/baseline.json'
        baseline.write_text(json.dumps({'baseline': self.base, 'sha256': {'../outside': '0' * 64}}))
        with self.assertRaisesRegex(ValueError, 'baseline path'):
            development.readiness(self.repo)


if __name__ == '__main__':
    unittest.main()
