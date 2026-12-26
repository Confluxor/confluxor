"""Refuse a Build of an imported issue whose text is over the instruction limit, before a run exists."""
import importlib.util
import json
from pathlib import Path
import unittest
import uuid

_SPEC = importlib.util.spec_from_file_location("issue_text_limit_base",
                                               Path(__file__).resolve().with_name("test_qualified_imported_runtime.py"))
qualified = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(qualified)
journey = qualified.journey

LIMIT = 8192
CREDENTIAL = "CONFLUXOR_WORK_SOURCE_TOKEN_TEXT_LIMIT"
TOO_LONG = "issue-text-too-long"
MESSAGE = ("This issue's text is over the 8,192-byte build limit. Shorten or split the issue, sync it, "
           "then request the build again.")


def text(size, filler="a"):
    """Return text of exactly `size` UTF-8 bytes, using `filler` for as much of it as fits."""
    unit = len(filler.encode())
    value = filler * (size // unit) + "a" * (size % unit)
    assert len(value.encode()) == size
    return value


class ImportedIssueTextLimit(qualified.QualifiedImportedRuntime):
    # Reuse only the disposable database, Worker, CLI and issue source of the qualified fixture.
    test_import_revise_review_verify_and_export = None
    runtime_log_directory = "v02/v08-imported-issue-text-limit"

    def import_issue(self, project, body):
        """Import the issue through a newly enrolled source, since its fixture update time never changes."""
        f, peer, prefix = self.runtime, self.peer, "CONFLUXOR_MANAGEMENT_"
        f.stop()
        connection, container = str(uuid.uuid4()), str(peer["repositoryId"])
        rows = json.loads((self.local / "profiles.json").read_bytes())
        policy, = rows["policies"]
        policy.update(id=str(uuid.uuid4()), workSourceConnection=connection, workSourceContainer=container)
        policies = self.local / f"profiles-{connection}.json"
        policies_pin = journey._local_policy(policies, rows)
        fixture = self.local / f"source-{connection}.json"
        fixture_pin = journey._local_policy(fixture, {"version": 1, "origin": peer["uri"],
            "certificatePath": peer["cert"], "certificateSha256": peer["pin"]})
        owner, repository = peer["repository"].split("/")
        source = {"workspace": f.workspace, "connectionId": connection, "container": container, "kind": "github",
                  "owner": owner, "repository": repository, "readers": [f.owner], "freshnessMinutes": 60,
                  "credential": CREDENTIAL}
        f.start_worker(engineering_env=self.config | {
            prefix + "PROFILE_POLICY_FILE": str(policies), prefix + "PROFILE_POLICY_SHA256": policies_pin,
            prefix + "WORK_SOURCE_FIXTURE_FILE": str(fixture), prefix + "WORK_SOURCE_FIXTURE_SHA256": fixture_pin,
            prefix + "WORK_SOURCES": json.dumps([source]),
            CREDENTIAL: Path(peer["workSourceCredential"]).read_text().strip()})
        checkpoint = self.cli("source", "status", connection, container, subject="admin")
        status, _ = f.api("PUT", f"/api/v1/workspaces/{f.workspace}/work-sources/{connection}/mapping"
            f"?container={container}&account=42&verifiedPrincipal={f.owner}&version={checkpoint['version']}",
            subject="admin")
        self.assertIn(status, (200, 201, 204))
        profile = self.cli("project", "save-profile", project, "new", "0", "Imported issue " + connection[:8],
                           policy["id"], str(uuid.uuid4()), expected=201)["id"]
        self.state(issueBody=body)
        self.assertEqual({"more": False, "unavailable": False},
                         self.cli("source", "sync", connection, container, subject="admin"))
        task, = [item for item in self.cli("task", "list")
                 if (item.get("source") or {}).get("connection") == connection]
        return profile, task

    def saved(self):
        return json.loads(self.runtime.sql("orchestrix_test", """
            SELECT json_build_array(
                (SELECT count(*) FROM orchestration.engineering_run_intents),
                (SELECT count(*) FROM orchestration.engineering_source_baselines),
                (SELECT count(*) FROM orchestration.scheduled_jobs j
                 JOIN orchestration.engineering_run_intents i ON j.job_id=i.run_id))
        """).stdout)

    def test_long_issue_is_refused_before_a_run_exists(self):
        accents = text(LIMIT + 1, "\u00e9")
        emoji = text(LIMIT + 1, "\U0001f600")
        self.assertLess(max(len(accents), len(emoji)), LIMIT, "only the byte count is over the limit")
        _, project = self.select()

        def request(case, mode="Build", operation=None):
            profile, task = case
            return self.result("run", "intent", project, profile, "1", mode, operation or str(uuid.uuid4()),
                               "task", task["id"], task["revision"])

        for body in (text(LIMIT + 1), accents, emoji):
            long_issue = self.import_issue(project, body)
            self.assertEqual((409, {"message": MESSAGE}, TOO_LONG), request(long_issue))
            self.assertEqual([0, 0, 0], self.saved())

        # People who cannot build this issue learn nothing about its text.
        profile, task = long_issue
        body = {"operation": str(uuid.uuid4()), "project": project, "profile": profile, "profileRevision": 1,
                "mode": "Build", "importedTask": task["id"], "expectedTaskRevision": task["revision"]}
        for subject in ("admin", "outsider"):
            status, data = self.runtime.api("POST",
                f"/api/v1/workspaces/{self.runtime.workspace}/engineering/intents", body=body, subject=subject)
            self.assertIn(status, (401, 403, 404), subject)
            self.assertIsNone(data, subject)
        self.assertEqual([0, 0, 0], self.saved())

        # Only a Build uses the text as its instruction, so other modes keep accepting the issue.
        self.assertEqual(201, request(long_issue, mode="Analyze")[0])
        self.assertEqual([1, 0, 0], self.saved())

        # Text of exactly the limit is accepted, and its source is captured.
        allowed = self.import_issue(project, text(LIMIT, "\U0001f600"))
        operation = str(uuid.uuid4())
        status, intent, _ = request(allowed, operation=operation)
        self.assertEqual(201, status)
        self.assertEqual((200, intent), request(allowed, operation=operation)[:2])
        self.assertEqual(200, self.result("run", "capture-source", operation, intent["run"])[0])
        self.assertEqual([2, 1, 0], self.saved())


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(ImportedIssueTextLimit)


if __name__ == "__main__":
    unittest.main()
