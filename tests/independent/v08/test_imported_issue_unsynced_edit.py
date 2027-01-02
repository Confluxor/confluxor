"""Refuse a draft whose issue changed on GitHub after the review, even before the next sync."""
import importlib.util
import json
from pathlib import Path
import re
import socket
import subprocess
import threading
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
_SPEC = importlib.util.spec_from_file_location("unsynced_edit_base", HERE / "test_imported_issue_isolation.py")
isolation = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(isolation)


class ImportedIssueUnsyncedEdit(isolation.ImportedIssueIsolation):
    runtime_log_directory = "v02/v08-imported-issue-unsynced-edit"
    test_second_issue_cannot_use_first_issues_changes_or_approval = None
    test_issue_edited_after_review_cannot_be_approved_or_published = None
    test_code_altered_after_review_cannot_be_approved_or_published = None

    def start_scm(self, directory, *configuration):
        self.tracker = "tracker" if "another_repository" in self._testMethodName else None
        several = isolation.several_issues

        def served(text):
            """Let a test hold the publisher's reads of the target branch, one at a time."""
            text, old = several(text), '        root = f"/repos/{NAME}"\n        with LOCK:\n'
            self.assertEqual(1, text.count(old))
            return text.replace(old, """        root = f"/repos/{NAME}"
        if token == f"Bearer {PUBLICATION_API}" and path == root + "/git/ref/heads/main":
            held, expires = ROOT / "target-read-held", time.monotonic() + 20
            if json.loads(STATE.read_text()).get("holdTargetReads") is True:
                held.touch()
            while held.exists() and time.monotonic() < expires:
                time.sleep(0.02)
        with LOCK:
""")

        def from_another_repository(text):
            """Serve the issues, and accept the link to them, under the name of a second repository."""
            text = served(text)
            for old, new in (('if token == f"Bearer {WORK_SOURCE}":\n            root = f"/repos/{NAME}"',
                              'if token == f"Bearer {WORK_SOURCE}":\n            root = "/repos/team/tracker"'),
                             ('"repository_url": f"https://api.github.com/repos/{NAME}"',
                              '"repository_url": "https://api.github.com/repos/team/tracker"'),
                             ('(?:Refs #', '(?:Refs team/tracker#')):
                self.assertEqual(1, text.count(old), old)
                text = text.replace(old, new)
            return text

        with patch.object(isolation, "several_issues", from_another_repository if self.tracker else served):
            return super().start_scm(directory, *configuration)

    def issue_row(self, name, text=None, minute=0):
        """The issue text itself names an unrelated issue. No draft may repeat that."""
        row = super().issue_row(name, text, minute)
        return row if text else row | {"body": row["body"] + " Fixes #999"}

    def reviewed(self, *names):
        """Build every named issue, and approve all but the first."""
        self.tasks = self.import_issues(*names)
        runs = {name: self.build(name, self.tasks[name]) for name in names}
        first, *others = names
        digests = {first: self.cli("candidate", "manifest", runs[first]["task"], runs[first]["run"])["digest"]}
        digests.update({name: self.draft(runs[name], "owner")["digest"] for name in others})
        self.runs = {name: (runs[name]["task"], runs[name]["run"], digests[name]) for name in names}

    def on_github(self, text=None, **fields):
        """Change every issue on the fake GitHub, without a sync."""
        self.state(issues=[self.issue_row(name, text, minute=5) | fields for name in self.names])
        for name in self.names:
            self.assertEqual(self.tasks[name]["revision"], self.task(name)["revision"], "the edit is not imported yet")

    def ask(self, name, action):
        return self.publication(*self.runs[name], action)

    def pulls(self):
        return json.loads(Path(self.peer["pulls"]).read_bytes())

    def assert_drafts_refer_to(self, *names, repository=""):
        """Each draft names the issue its own run was built from, and nothing that would close an issue."""
        expected = {self.runs[name][1]: f"Refs {repository}#{self.issue_row(name)['number']}" for name in names}
        drafts = {re.match(r"Approved draft for run ([0-9a-f-]{36})\.\n", pull["body"])[1]: pull["body"] for pull in self.pulls()}
        self.assertEqual(expected, {run: "\n".join(re.findall(r"(?im)^.*(?:#\d|\b(?:refs|close|fix|resolve)).*$", body))
                                    for run, body in drafts.items()})

    def draft_posts(self):
        return Path(self.peer["requests"]).read_text().splitlines().count(f"POST /repos/{self.peer['repository']}/pulls")

    def draft_intended(self, name):
        """Tell whether the run's draft intent, stage 3, is recorded."""
        return self.runtime.sql("orchestrix_test", "SELECT count(*) FROM orchestration.draft_publication_continuations c "
            "JOIN orchestration.draft_publication_intents i USING (digest) "
            f"WHERE c.stage=3 AND i.job_id='{self.runs[name][1]}'").stdout.strip() == "1"

    def branches(self):
        return Path(self.peer["gitWrites"]).read_text().splitlines()

    def test_unsynced_edit_cannot_be_approved_or_published(self):
        self.reviewed("A", "B")
        for change in (dict(text="Do something else instead."), dict(title="Another title"),
                       dict(state="closed"), dict(assignees=[{"id": 43}])):
            self.on_github(**change)
            # Each request is checked on its own, so a failure of the first does not hide the second.
            with self.subTest("approve", **change):
                self.assertEqual(409, self.ask("A", "approve"))
                self.assertEqual(1, self.approvals(), "an edited issue gains no approval")
            with self.subTest("publish", **change):
                self.assertEqual(409, self.ask("B", "publish"))
                self.assert_nothing_published()
        status, data, name = self.result("candidate", "publish", *self.runs["B"])
        self.assertEqual((409, "issue-changed"), (status, name))
        self.assertIn("sync it", data["message"])

    def test_new_comment_or_label_blocks_nothing_and_an_opened_draft_still_answers(self):
        # Separate from the refusals above, because the fixture lets an approved push start for 90 seconds only.
        self.reviewed("A", "B")
        # A new comment or label only moves the update time, so the reviewed work is still what was asked for.
        self.on_github(labels=[{"id": 77, "name": "discussed"}])
        self.assertEqual(202, self.ask("A", "approve"))
        self.assertEqual(200, self.ask("A", "publish"))
        status, _, name = self.result("candidate", "publish", *self.runs["B"])
        self.assertEqual((200, "ok"), (status, name))
        self.assertEqual(2, len(self.pulls()))
        self.assert_drafts_refer_to("A", "B")

        # A repeated request about an opened pull request still answers after a later edit.
        self.on_github("Do something else instead.")
        self.assertEqual(200, self.ask("B", "publish"))
        self.assertEqual(2, len(self.pulls()))

    def test_issue_from_another_repository_is_named_in_full(self):
        start, key = self.runtime.start_worker, "CONFLUXOR_MANAGEMENT_WORK_SOURCES"

        def start_worker(engineering_env):
            if key in engineering_env:
                source, = json.loads(engineering_env[key])
                engineering_env = engineering_env | {key: json.dumps([source | {"repository": self.tracker}])}
            return start(engineering_env=engineering_env)

        with patch.object(self.runtime, "start_worker", start_worker):
            self.reviewed("A")
        self.assertEqual(202, self.ask("A", "approve"))
        self.assertEqual(200, self.ask("A", "publish"))
        self.assert_drafts_refer_to("A", repository="team/tracker")

    def test_unreachable_issue_is_not_reported_as_changed_and_can_be_retried(self):
        self.reviewed("A", "B")
        self.state(shortWorkSourceResponse=True)
        with self.subTest("approve"):
            self.assertEqual(503, self.ask("A", "approve"))
            self.assertEqual(1, self.approvals())
        with self.subTest("publish"):
            status, data, name = self.result("candidate", "publish", *self.runs["B"])
            self.assertEqual((503, "issue-unavailable"), (status, name))
            self.assertIn("try again", data["message"])
            self.assert_nothing_published()
        self.state(shortWorkSourceResponse=False)
        self.assertEqual(202, self.ask("A", "approve"))
        self.assertEqual(200, self.ask("A", "publish"))
        self.assertEqual(200, self.ask("B", "publish"))

    def test_edit_after_the_branch_push_opens_no_pull_request(self):
        self.reviewed("A", "B")
        self.state(holdBranchAcknowledgement=True)
        answers = []
        request = threading.Thread(target=lambda: answers.append(self.ask("B", "publish")))
        request.start()
        try:
            self.wait(Path(self.peer["branchStored"]).exists, "the pushed branch")
            self.on_github("Do something else instead.")
        finally:
            self.state(holdBranchAcknowledgement=False)
            request.join(90)
        self.assertEqual([409], answers)
        self.assertEqual((1, []), (len(self.branches()), self.pulls()), "the branch exists, but no pull request")
        self.assertEqual(409, self.ask("B", "publish"))
        self.assertEqual([], self.pulls())

        # Once the issue again asks for the reviewed work, the same request finishes with the same branch.
        self.on_github()
        self.assertEqual(200, self.ask("B", "publish"))
        self.assertEqual((1, 1), (len(self.branches()), len(self.pulls())))
        self.assert_drafts_refer_to("B")

        # The last moment for an edit: the draft intent is recorded, and the publisher reads the target once more.
        self.assertEqual(202, self.ask("A", "approve"))
        self.state(holdTargetReads=True)
        held, answers = Path(self.peer["pulls"]).with_name("target-read-held"), []
        request = threading.Thread(target=lambda: answers.append(self.result("candidate", "publish", *self.runs["A"])))
        request.start()
        try:
            self.wait(lambda: held.exists() and (self.draft_intended("A") or held.unlink()), "the last target read", 90)
            self.assertEqual(1, self.draft_posts())
            self.on_github("Do something else instead.")
        finally:
            self.state(holdTargetReads=False)
            held.unlink(missing_ok=True)
            request.join(90)
        (status, _, name), = answers
        with self.subTest("edit after the draft intent"):
            self.assertEqual((409, "issue-changed"), (status, name))
            self.assertEqual((2, 1, 1), (len(self.branches()), len(self.pulls()), self.draft_posts()))

        # A retry only looks for a draft that may exist already, also when the issue is as it was.
        for text in ("Do something else instead.", None):
            with self.subTest("retry", text=text):
                self.on_github(text)
                self.assertEqual(503, self.ask("A", "publish"))
                self.assertEqual((2, 1, 1), (len(self.branches()), len(self.pulls()), self.draft_posts()))

    def restart_without_sources(self):
        start = subprocess.Popen

        def without_sources(command, *args, env, **options):
            return start(command, *args, env={key: value for key, value in env.items()
                         if "WORK_SOURCE" not in key and key != isolation.CREDENTIAL}, **options)

        self.runtime.stop()
        with patch.object(subprocess, "Popen", without_sources):
            self.runtime.start_worker(engineering_env=self.config)

    def test_worker_without_the_issue_source_approves_and_publishes_nothing(self):
        self.reviewed("A", "B")
        self.restart_without_sources()
        self.assertEqual(409, self.ask("A", "approve"))
        self.assertEqual(409, self.ask("B", "publish"))
        self.assertEqual(1, self.approvals())
        self.assert_nothing_published()

    def test_second_worker_does_not_let_the_first_one_skip_the_check(self):
        self.reviewed("A", "B")
        self.restart_without_sources()
        f = self.runtime
        first = f.worker, f.worker_log, f.web_port
        self.addCleanup(first[0].kill)
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", 0))
            f.web_port = probe.getsockname()[1]
        # A second Worker that does know the source enables it again in the shared database.
        state = f.root / "second-state"
        state.mkdir(mode=0o700)
        f.start_worker(engineering_env=self.config | {"CONFLUXOR_MANAGEMENT_STATE_DIR": str(state)})
        self.sync()
        f.stop()
        f.worker, f.worker_log, f.web_port = first
        self.state(issues=[self.issue_row(name, "Do something else instead.", minute=5) for name in self.names])
        with self.subTest("approve"):
            self.assertEqual(503, self.ask("A", "approve"))
            self.assertEqual(1, self.approvals())
        with self.subTest("publish"):
            status, _, name = self.result("candidate", "publish", *self.runs["B"])
            self.assertEqual((503, "issue-unavailable"), (status, name))
            self.assert_nothing_published()


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(ImportedIssueUnsyncedEdit)


if __name__ == "__main__":
    unittest.main()
