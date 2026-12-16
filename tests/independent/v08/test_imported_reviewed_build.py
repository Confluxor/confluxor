"""Drive a disposable GitHub issue through serial author, reviewer and export."""
import base64
import hashlib
import importlib.util
import json
from pathlib import Path
import unittest
import uuid


spec = importlib.util.spec_from_file_location(
    "imported_reviewed_build_fixture", Path(__file__).with_name("test_execution_journeys.py"))
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)


class ImportedReviewedBuild(fixture._StockRemoteJourney, unittest.TestCase):
    runtime_log_directory = "v02/v08-imported-reviewed-build"

    def test_import_and_distinct_settled_review_before_export(self):
        _, project = self.select()
        worker = self.runtime
        worker.stop()
        peer = self.peer
        prefix = "CONFLUXOR_MANAGEMENT_"
        connection = str(uuid.uuid4())
        container = str(peer["repositoryId"])
        prior = json.loads((self.local / "build.json").read_bytes())
        prior.pop("writablePath")
        prior.update(version=2, reviewImportedBuild=True, writablePaths=["src/range.py"])
        build = self.local / "reviewed-build.json"
        build_pin = fixture._local_policy(build, prior)
        profiles = json.loads((self.local / "profiles.json").read_bytes())
        policy = profiles["policies"][0]
        policy.update(id=str(uuid.uuid4()), executionPolicy=build_pin, workSourceConnection=connection,
                      workSourceContainer=container)
        profile_selection = self.local / "reviewed-profiles.json"
        profile_pin = fixture._local_policy(profile_selection, profiles)
        source_fixture = self.local / "reviewed-issue-fixture.json"
        source_pin = fixture._local_policy(source_fixture, {
            "version": 1, "origin": peer["uri"], "certificatePath": peer["cert"], "certificateSha256": peer["pin"]})
        git_owner, git_repo = peer["repository"].split("/")
        source = {"workspace": worker.workspace, "connectionId": connection, "container": container,
                  "kind": "github", "owner": git_owner, "repository": git_repo, "readers": [worker.owner],
                  "freshnessMinutes": 60, "credential": "CONFLUXOR_WORK_SOURCE_TOKEN_REVIEWED_BUILD"}
        env = {k: v for k, v in self.config.items() if not k.startswith(prefix + "GITHUB_PUBLICATION_")}
        env.update({prefix + k: v for k, v in {
            "PUBLICATION": "disabled", "LOCAL_BUILD_FILE": str(build), "LOCAL_BUILD_SHA256": build_pin,
            "PROFILE_POLICY_FILE": str(profile_selection), "PROFILE_POLICY_SHA256": profile_pin,
            "WORK_SOURCE_FIXTURE_FILE": str(source_fixture), "WORK_SOURCE_FIXTURE_SHA256": source_pin,
            "WORK_SOURCES": json.dumps([source])}.items()})
        env[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()
        worker.start_worker(engineering_env=env)
        checkpoint = self.cli("source", "status", connection, container, subject="admin")
        mapping = f"/api/v1/workspaces/{worker.workspace}/work-sources/{connection}"
        status, _ = worker.api("PUT", f"{mapping}/mapping?container={container}&account=42"
                               f"&verifiedPrincipal={worker.owner}&version={checkpoint['version']}", subject="admin")
        self.assertIn(status, (200, 201, 204))
        imported = self.cli("source", "sync", connection, container, subject="admin")
        self.assertEqual({"more": False, "unavailable": False}, imported)
        task, = [item for item in self.cli("task", "list") if (item.get("source") or {}).get("connection") == connection]
        profile = self.cli("project", "save-profile", project, "new", "0", "Review imported source",
                           policy["id"], str(uuid.uuid4()), expected=201)["id"]
        operation = str(uuid.uuid4())
        intent = self.cli("run", "intent", project, profile, "1", "Build", operation, "task",
                          task["id"], task["revision"], expected=201)
        sealed = self.begin(operation, intent, "owner")
        self.sealed_source(sealed)
        self.cli("run", "export-intent", operation, expected=404)
        self.start(operation, "owner")

        def accepted():
            status, export, _ = self.result("run", "export-intent", operation)
            self.assertIn(status, (200, 404))
            return export

        export = self.wait(accepted, "serial imported review and verification")
        evidence = export["evidence"]
        self.assertEqual(peer["commit"], export["baseCommit"])
        self.assertEqual({"python-boundaries"}, {c["name"] for c in evidence["checks"] if c["exitCode"] == 0})
        self.assertEqual(evidence["diffDigest"], hashlib.sha256(base64.b64decode(export["diff"])).hexdigest().upper())
        graph = self.cli("run", "graph", task["id"], intent["run"])
        by_role = {stage["role"]: stage for stage in graph["stages"]}
        author, review = by_role["author"], by_role["review"]
        self.assertEqual(["author"], review["prerequisites"])
        self.assertEqual([author["dispatch"], review["dispatch"]],
                         [evidence["authorDispatch"], evidence["reviewDispatch"]])
        self.assertNotEqual(author["dispatch"], review["dispatch"])
        self.assertTrue(all(stage["settlement"] and stage["terminalConfirmed"] and stage["maximumUsd"] == 0
                            for stage in (author, review)))
        self.assertNotIn("coauthor", by_role)
