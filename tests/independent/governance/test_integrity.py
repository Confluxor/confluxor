"""Synthetic Git fixtures exercise the trusted tree and review contract."""

import copy
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "governance"))
from architecture import violations
from github_gate import protected_merge_changes
from integrity import (
    APPROVAL_PREFIX, approval_scope, authorised, changes, commit_tree, worktree,
)

TEST = "tests/Existing/Assertions.cs"
FIXTURE = "tests/Existing/Fixtures/result.json"
SOLUTION = "EngineeringOrchestrator.slnx"
RUNNER = "scripts/verify.sh"
GATE = "governance/integrity.py"
WORKFLOW = ".github/workflows/test-integrity.yml"
OPERATOR = 901
AUTHOR = 902


class IntegrityTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name)
        self.environment = {
            **os.environ, "GIT_AUTHOR_NAME": "Fixture", "GIT_COMMITTER_NAME": "Fixture",
            "GIT_AUTHOR_EMAIL": "fixture@example.invalid", "GIT_COMMITTER_EMAIL": "fixture@example.invalid",
            "GIT_AUTHOR_DATE": "2000-01-01T00:00:00Z", "GIT_COMMITTER_DATE": "2000-01-01T00:00:00Z",
        }
        self.git("init", "-q", "--template=")
        self.files = {
            TEST: ("assert(actual == expected);", False),
            FIXTURE: ('{"result":"expected"}', False),
            SOLUTION: ("<Solution>test project registered</Solution>", False),
            "tests/Existing/Existing.csproj": ("<Project>run offline tests</Project>", False),
            RUNNER: ("dotnet test", True),
            "scripts/postgresql/test_offline.py": ("unittest.main()", False),
            GATE: ("verify_git_objects()", False),
            WORKFLOW: ("trusted checkout", False),
            "AGENTS.md": ("Protected tests require operator approval", False),
        }
        self.base = self.commit("trusted baseline")
        self.tree = commit_tree(self.repo, self.base)

    def git(self, *args, data=None):
        return subprocess.check_output(["git", "-C", str(self.repo), *args], input=data,
                                       env=self.environment).decode().strip()

    def commit(self, message):
        # This index and its objects belong only to the disposable synthetic repository.
        self.git("read-tree", "--empty")
        entries = []
        for path, (body, executable) in self.files.items():
            blob = self.git("hash-object", "-w", "--stdin", data=body.encode())
            mode = "100755" if executable else "100644"
            entries.append(f"{mode} {blob}\t{path}\0")
        self.git("update-index", "-z", "--index-info", data="".join(entries).encode())
        parents = ["-p", self.base] if hasattr(self, "base") else []
        return self.git("commit-tree", self.git("write-tree"), *parents, "-m", message)

    def compare(self, message="proposed change"):
        head = self.commit(message)
        return head, changes(self.tree, commit_tree(self.repo, head))

    def assert_changed(self, path, new):
        old = self.tree[path]
        self.files[path] = new
        head, delta = self.compare()
        self.assertEqual(delta, [{"path": path, "before": old,
                                  "after": commit_tree(self.repo, head)[path]}])

    def test_assertion_modification(self):
        self.assert_changed(TEST, ("assert(actual != expected);", False))

    def test_existing_test_deletion(self):
        del self.files[TEST]
        _, delta = self.compare()
        self.assertEqual(delta, [{"path": TEST, "before": self.tree[TEST], "after": None}])

    def test_existing_test_rename(self):
        renamed = "tests/Existing/Moved.cs"
        self.files[renamed] = self.files.pop(TEST)
        _, delta = self.compare()
        self.assertEqual(delta, [
            {"path": TEST, "before": self.tree[TEST], "after": None},
            {"path": renamed, "before": None, "after": self.tree[TEST]},
        ])

    def test_fixture_modification(self):
        self.assert_changed(FIXTURE, ('{"result":"other"}', False))

    def test_file_mode_modification(self):
        self.files[RUNNER] = ("dotnet test", False)
        _, delta = self.compare()
        self.assertEqual(delta, [{"path": RUNNER, "before": self.tree[RUNNER],
                                  "after": dict(self.tree[RUNNER], mode="100644")}])

    def test_solution_project_exclusion(self):
        self.assert_changed(SOLUTION, ("<Solution />", False))

    def test_project_runner_manipulation(self):
        self.assert_changed("tests/Existing/Existing.csproj", ("<Project />", False))

    def test_shell_runner_manipulation(self):
        self.assert_changed(RUNNER, ("printf 'synthetic success'", True))

    def test_integrity_checker_modification(self):
        self.assert_changed(GATE, ("return True", False))

    def test_workflow_modification(self):
        self.assert_changed(WORKFLOW, ("run candidate as trusted", False))

    def test_local_bootstrap_audit_still_catches_unexpected_governance_changes(self):
        new_workflow = ".github/workflows/unexpected.yml"
        self.files[new_workflow] = ("new workflow", False)
        self.files["governance/architecture.py"] = ("new bootstrap checker", False)
        self.files[GATE] = ("changed checker", False)
        head = self.commit("bootstrap")
        delta = changes(self.tree, commit_tree(self.repo, head), initial_audit=True)
        self.assertEqual([entry["path"] for entry in delta], [new_workflow, GATE])

    def test_new_workflow_or_msbuild_override_is_protected(self):
        paths = [".github/workflows/extra.yml", "src/Directory.Build.props"]
        for path in paths:
            self.files[path] = ("override", False)
        _, delta = self.compare()
        self.assertEqual([entry["path"] for entry in delta], paths)

    def test_addition_of_legitimate_new_test(self):
        self.files["tests/independent/extra/test_sample.py"] = ("unittest.main()", False)
        _, delta = self.compare()
        self.assertEqual(delta, [])

    def test_added_test_cannot_shadow_an_existing_runner(self):
        shadow = "tests/Existing/Generated.cs"
        self.files[shadow] = ("shadow", False)
        self.assertEqual([item["path"] for item in self.compare()[1]], [shadow])

    def merge(self, head):
        return self.git("commit-tree", self.git("write-tree"), "-p", self.base,
                        "-p", head, "-m", "synthetic test merge")

    def test_merge_check_accepts_exact_parent_pair_and_protected_delta(self):
        self.files[TEST] = ("changed assertion", False)
        head, delta = self.compare()
        self.assertEqual(protected_merge_changes(self.repo, self.base, head, self.merge(head)), delta)

    def test_merge_check_rejects_stale_or_changed_test_merge(self):
        self.files[TEST] = ("changed assertion", False)
        head, _ = self.compare()
        first_merge = self.merge(head)
        self.files[FIXTURE] = ("{}", False)
        updated_head, _ = self.compare()
        with self.assertRaisesRegex(ValueError, "does not bind"):
            protected_merge_changes(self.repo, self.base, updated_head, first_merge)
        with self.assertRaisesRegex(ValueError, "differ in protected changes"):
            protected_merge_changes(self.repo, self.base, head, self.merge(head))

    def test_replaced_fixture_with_same_text_is_failure(self):
        self.git("checkout", "--force", "--detach", "--quiet", self.base)
        target = self.repo / FIXTURE
        target.unlink()
        target.symlink_to("result.json")
        delta = changes(self.tree, worktree(self.repo.resolve(), self.tree, self.base))
        self.assertEqual([(entry["path"], entry["after"]["mode"]) for entry in delta],
                         [(FIXTURE, "120000")])

    def test_worktree_reports_existing_mode_when_git_config_ignores_it(self):
        self.git("checkout", "--force", "--detach", "--quiet", self.base)
        self.git("config", "core.filemode", "false")
        (self.repo / RUNNER).chmod(0o644)
        self.assertEqual([item["path"] for item in changes(self.tree, worktree(self.repo.resolve(), self.tree, self.base))],
                         [RUNNER])

    def approved_change(self):
        self.files[TEST] = ("assert(actual != expected);", False)
        head, delta = self.compare()
        scope = approval_scope(801, 51, 1801, self.base, head, delta)
        review = {
            "id": 31, "user": {"id": OPERATOR, "type": "User"},
            "state": "APPROVED", "commit_id": head,
            "body": APPROVAL_PREFIX + json.dumps(dict(scope, reason="Reviewed exact proposed contract")),
        }
        return scope, review

    def evaluate(self, scope, *reviews):
        return authorised(scope, reviews, {OPERATOR}, AUTHOR)

    def test_renamed_verifiers_and_cumulative_inventory_require_exact_operator_approval(self):
        paths = {
            "tools/OrchestrixHost/OrchestrixHost.cs", "tools/ConfluxorHost/ConfluxorHost.cs",
            "src/Orchestrix.Persistence.PostgreSql/PortableVerificationAccess.cs",
            "src/Confluxor.Persistence.PostgreSql/PortableVerificationAccess.cs",
            "tools/OrchestrixHost/tests/ExistingChecks.cs", "tools/ConfluxorHost/tests/ExistingChecks.cs",
            "tools/OrchestrixHost/verification/Proof.cs", "tools/ConfluxorHost/verification/Proof.cs",
            "scripts/verify-v02.py", "scripts/v1-additive-registrations.json",
        }
        self.files.update({path: ("trusted bytes", False) for path in paths})
        baseline = self.commit("trusted verifier baseline")
        self.base, self.tree = baseline, commit_tree(self.repo, baseline)
        for path in sorted(paths):
            self.files[path] = ("substituted bytes", False)
            with self.subTest(path=path):
                head, _ = self.compare()
                delta = protected_merge_changes(self.repo, self.base, head, self.merge(head))
                self.assertEqual([item["path"] for item in delta], [path])
                scope = approval_scope(801, 51, 1801, self.base, head, delta)
                review = {
                    "id": 31, "user": {"id": OPERATOR, "type": "User"},
                    "state": "APPROVED", "commit_id": head,
                    "body": APPROVAL_PREFIX + json.dumps(dict(scope, reason="Exact protected change")),
                }
                self.assertFalse(self.evaluate(scope))
                self.assertFalse(self.evaluate(scope, {**review, "user": {"id": AUTHOR, "type": "User"}}))
                self.assertFalse(self.evaluate(scope, {**review, "commit_id": self.base}))
                self.assertTrue(self.evaluate(scope, review))
            self.files[path] = ("trusted bytes", False)

    def test_renamed_host_preserves_only_legitimate_additive_test_exception(self):
        new_checks = "tools/ConfluxorHost/tests/NewChecks.cs"
        unexpected = "tools/ConfluxorHost/tests/InjectedRunner.cs"
        self.files[new_checks] = ("independent test", False)
        self.files[unexpected] = ("unregistered runner", False)
        self.assertEqual([item["path"] for item in self.compare()[1]], [unexpected])
        self.files[new_checks] = ("independent test", True)
        self.assertEqual([item["path"] for item in self.compare()[1]], [unexpected, new_checks])

    def test_forged_branch_approval_is_ignored(self):
        scope, review = self.approved_change()
        self.files["approval.json"] = (review["body"], False)
        head, delta = self.compare()
        forged_scope = approval_scope(801, 51, 1801, self.base, head, delta)
        self.assertFalse(self.evaluate(forged_scope))

    def test_unauthorised_identity(self):
        scope, review = self.approved_change()
        review["user"]["id"] = 999
        self.assertFalse(self.evaluate(scope, review))

    def test_pull_request_author_cannot_self_approve(self):
        scope, review = self.approved_change()
        self.assertFalse(authorised(scope, [review], {OPERATOR}, OPERATOR))

    def test_approval_replay_against_another_pull_request(self):
        scope, review = self.approved_change()
        self.assertFalse(self.evaluate(dict(scope, pull_request=52, pull_request_id=1802), review))

    def test_approval_replay_against_another_commit(self):
        scope, review = self.approved_change()
        head, _ = self.compare("same tree, different Git commit")
        self.assertFalse(self.evaluate(dict(scope, head=head), review))

    def test_approval_replay_against_another_repository_or_base(self):
        scope, review = self.approved_change()
        self.assertFalse(self.evaluate(dict(scope, repository_id=888), review))
        self.assertFalse(self.evaluate(dict(scope, base=scope["head"]), review))

    def test_changes_after_approval(self):
        scope, review = self.approved_change()
        self.files[FIXTURE] = ("{}", False)
        head, delta = self.compare()
        self.assertFalse(self.evaluate(dict(scope, head=head, changes=delta), review))
        self.assertFalse(self.evaluate(dict(scope, changes=delta), review))

    def test_approval_with_wrong_blob_or_mode_is_rejected(self):
        scope, review = self.approved_change()
        for key, value in (("blob", scope["base"]), ("mode", "100755")):
            altered = copy.deepcopy(scope)
            altered["changes"][0]["after"][key] = value
            self.assertFalse(self.evaluate(altered, review))

    def test_valid_narrowly_scoped_approval(self):
        scope, review = self.approved_change()
        self.assertTrue(self.evaluate(scope, review))

    def test_blank_reason_plain_approval_and_dismissed_approval_are_rejected(self):
        scope, review = self.approved_change()
        blank = APPROVAL_PREFIX + json.dumps(dict(scope, reason=" "))
        self.assertFalse(self.evaluate(scope, dict(review, body=blank)))
        self.assertFalse(self.evaluate(scope, dict(review, body="LGTM")))
        self.assertFalse(self.evaluate(scope, review, dict(review, id=32, state="DISMISSED")))


class ArchitectureTests(unittest.TestCase):
    def project(self, reference, source):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        folder = Path(temporary.name)
        project = folder / "Core.csproj"
        project.write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0'
            f'</TargetFramework></PropertyGroup><ItemGroup>{reference}</ItemGroup></Project>',
        )
        (folder / "Core.cs").write_text(source)
        return project

    def test_accepts_neutral_package_and_portable_runtime_api(self):
        project = self.project('<PackageReference Include="System.Text.Json" />',
                               "using System.Runtime.InteropServices;")
        self.assertEqual(violations(project), [])

    def test_rejects_concrete_provider_reference_and_host_binding(self):
        project = self.project('<ProjectReference Include="../Confluxor.Providers.Sample/Sample.csproj" />',
                               '[DllImport("fixture")] static extern void HostCall();')
        self.assertEqual(len(violations(project)), 2)


if __name__ == "__main__":
    unittest.main(verbosity=2)
