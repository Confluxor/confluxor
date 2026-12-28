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


class DevelopmentProfileTests(unittest.TestCase):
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

    def check(self):
        return subprocess.run([sys.executable, '-I', '-B', str(ROOT / 'governance/development.py'),
            'check', '--repo', str(self.repo), '--base', self.base, '--worktree'], capture_output=True, text=True)

    def test_private_edits_are_visible_and_permitted(self):
        (self.repo / 'tests/existing.py').write_text('assert 1 == 1\n')
        result = self.check()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(result.stdout)['protected_changes'][0]['path'], 'tests/existing.py')

    def test_strict_restores_individual_review_gate(self):
        self.profile['profile'] = 'strict'
        self.write_profile()
        self.assertEqual(self.check().returncode, 1)

    def test_private_profile_cannot_release_even_with_receipt(self):
        receipt = Path(self.receipts.name) / 'receipt.json'
        receipt.write_text('{"result":"verified"}')
        with self.assertRaisesRegex(ValueError, 'restore strict'):
            development.release_check(self.repo, receipt)

    def test_immutable_license_remains_protected(self):
        (self.repo / 'LICENSE').write_text('changed')
        result = self.check()
        self.assertEqual(result.returncode, 1)
        self.assertEqual(json.loads(result.stdout)['immutable_violations'], ['LICENSE'])

    def test_unknown_or_weakened_profile_fails_closed(self):
        for field, value in [('profile', 'anything'), ('remote_verification', 'enabled')]:
            original = self.profile[field]
            self.profile[field] = value
            self.write_profile()
            self.assertEqual(self.check().returncode, 2)
            self.profile[field] = original

    def test_strict_implementation_is_preserved(self):
        manifest = json.loads((ROOT / 'governance/strict-v1/baseline.json').read_text())
        for path, expected in manifest['sha256'].items():
            historical = subprocess.check_output(
                ['git', '-C', str(ROOT), 'show', f"{manifest['baseline']}:{path}"])
            self.assertEqual(hashlib.sha256(historical).hexdigest(), expected, path)
        for path, expected in development.strict_baseline_hashes(manifest).items():
            self.assertEqual(hashlib.sha256((ROOT / path).read_bytes()).hexdigest(), expected, path)

    def test_owner_approved_replacements_fail_closed_on_any_alteration(self):
        manifest = json.loads((ROOT / 'governance/strict-v1/baseline.json').read_text())
        approved = manifest['ownerApprovedReplacements']
        effective = development.strict_baseline_hashes(manifest)
        self.assertEqual(set(approved), {
            'governance/integrity.py', 'governance/github_gate.py',
            '.github/workflows/test-integrity.yml', '.github/workflows/offline-regression.yml',
        })
        for path, entry in approved.items():
            self.assertEqual(effective[path], entry['sha256'])
            for key in ('sha256', 'predecessorSha256'):
                changed = json.loads(json.dumps(manifest))
                changed['ownerApprovedReplacements'][path][key] = '0' * 64
                with self.assertRaises(ValueError):
                    development.strict_baseline_hashes(changed)
        changed = json.loads(json.dumps(manifest))
        changed['ownerApprovedReplacements'].pop('governance/integrity.py')
        with self.assertRaises(ValueError):
            development.strict_baseline_hashes(changed)

    def test_strict_requires_independent_exact_candidate_receipt(self):
        self.profile['profile'] = 'strict'
        self.write_profile()
        (self.repo / 'governance/strict-v1/baseline.json').write_text('{"sha256":{}}')
        self.git("add", ".")
        self.git("commit", "-qm", "restore strict fixture")
        candidate = self.git("rev-parse", "HEAD")
        with self.assertRaises(ValueError):
            development.release_check(self.repo, None)
        receipt = Path(self.receipts.name) / 'receipt.json'
        evidence = dict(candidate=candidate, profile='strict', result='verified', reviewer='reviewer',
                        implementer='author', evidence_reference='private-review', remote_enforcement_verified=True)
        receipt.write_text(json.dumps(evidence))
        self.assertEqual(development.release_check(self.repo, receipt)['status'], 'ready-for-operator-release-review')
        for key, value in [('candidate', '0' * 40), ('reviewer', 'author'), ('remote_enforcement_verified', False), ('implementer', ''), ('implementer', None)]:
            invalid = {**evidence, key: value}
            receipt.write_text(json.dumps(invalid))
            with self.assertRaises(ValueError):
                development.release_check(self.repo, receipt)

    def test_uncommitted_strict_switch_is_not_release_evidence(self):
        self.profile['profile'] = 'strict'
        self.write_profile()
        (self.repo / 'governance/strict-v1/baseline.json').write_text('{"sha256":{}}')
        with self.assertRaisesRegex(ValueError, 'clean committed'):
            development.release_check(self.repo, None)


if __name__ == '__main__':
    unittest.main()
