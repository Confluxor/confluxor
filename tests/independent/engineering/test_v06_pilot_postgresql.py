"""Join the installed client journey to the real draft adapter and a synthetic remote."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import shlex
import unittest
import uuid

import test_v06_clients_postgresql as clients


class IntegratedPilot(clients.IntegratedClients):
    log_directory = "v06/integrated-pilot"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        cls.pilot_connection = str(uuid.uuid4())
        catalog = cls.root / "engineering.json"
        settings = json.loads(catalog.read_bytes())
        settings["connection"] = cls.pilot_connection
        catalog.write_text(json.dumps(settings))
        project = clients.HERE.parent / "pilot/SyntheticPilot/SyntheticPilot.csproj"
        cls.command("dotnet", "publish", str(project), "-c", "Release",
                    "--no-self-contained", "--disable-build-servers", "-m:1",
                    "-o", str(cls.root / "pilot"))
        cls.remote = cls.root / "synthetic-draft"
        cls.remote.mkdir(mode=0o700)
        cls.launcher = cls.root / "launch-pilot"
        arguments = [cls.tools["dotnet"], str(cls.root / "pilot/SyntheticPilot.dll"),
                     str(cls.root / "engineering.json"), str(cls.remote)]
        cls.launcher.write_text("#!/bin/sh\nexec " + shlex.join(arguments) + "\n")
        cls.launcher.chmod(0o700)

    def start_worker(self, *args, engineering_env=None, **kwargs):
        dotnet = self.tools["dotnet"]
        self.tools["dotnet"] = str(self.launcher)
        try:
            super().start_worker(*args, engineering_env={
                "CONFLUXOR_MANAGEMENT_PUBLICATION": "enabled", **(engineering_env or {})
            }, **kwargs)
        finally:
            self.tools["dotnet"] = dotnet

    def api(self, method, path, body=None, subject="owner", *, wait_for_publication=False):
        if method == "POST" and path.endswith("?mode=Build"):
            self.build = path.split("?", 1)[0]
        return super().api(method, path, body, subject, wait_for_publication=wait_for_publication)

    def test_integrated_pilot(self):
        self.start_worker()
        workspace = f"/api/v1/workspaces/{self.workspace}"
        source = f"{workspace}/work-sources/{self.pilot_connection}"
        query = "?container=team/release"
        sync = source + "/sync" + query + "&reconcile=true"
        self.assertEqual(401, self.api("POST", sync, subject="owner")[0])
        self.assertEqual((200, {"more": False, "unavailable": False}), self.api("POST", sync, subject="admin"))
        before = self.api("GET", workspace + "/backlog")[1]
        self.assertFalse(any(task["source"]["connection"] == self.pilot_connection for task in before))
        version = self.api("GET", source + query, subject="admin")[1]["version"]
        mapping = source + "/mapping" + query + f"&account=17&verifiedPrincipal={self.owner}&version={version}"
        self.assertEqual(204, self.api("PUT", mapping, subject="admin")[0])
        imported = [task for task in self.api("GET", workspace + "/backlog")[1]
                    if task["source"]["connection"] == self.pilot_connection]
        self.assertEqual(["7001"], [task["issue"]["id"] for task in imported])
        self.task = imported[0]["id"]
        self.stop()
        super().test_shared_run_across_restart()
        publication = self.build + "/candidate/publication"
        manifest = self.api("GET", publication)[1]
        digest = manifest["digest"]
        destination = publication + "/" + digest
        self.assertIn(self.api("POST", destination + "/publish", subject="outsider")[0], (401, 404, 409))
        self.assertIn(self.api("POST", publication + "/" + "A" * 64 + "/publish")[0], (404, 409, 422, 503))
        self.assertFalse((self.remote / "pull.json").exists())

        self.assertEqual(503, self.api("POST", destination + "/publish", wait_for_publication=True)[0])
        pull = self.remote / "pull.json"
        sent = json.loads(pull.read_bytes())[0]
        self.assertTrue(sent["draft"])
        self.assertEqual(manifest["manifest"]["git"]["candidateCommit"], sent["head"]["sha"])
        self.assertIn(digest, sent["body"])
        remote_digest = hashlib.sha256(pull.read_bytes()).digest()
        self.stop()

        self.start_worker()
        with ThreadPoolExecutor(max_workers=2) as pool:
            outcomes = list(pool.map(lambda _: self.api("POST", destination + "/reconcile"), range(2)))
        self.assertTrue(all(status == 200 and payload["state"] == "Published" for status, payload in outcomes))
        self.assertEqual(remote_digest, hashlib.sha256(pull.read_bytes()).digest())
        self.assertEqual(["branch.json", "pull.json"], sorted(p.name for p in self.remote.iterdir()))
        settled = self.state(self.build.rsplit("/", 1)[-1])
        self.assertIn("terminal=1", settled)
        self.assertIn("dispatches=2", settled)
        self.assertFalse(b"Synthetic GitHub issue" in (self.root / "worker.log").read_bytes())
        self.assertFalse(self.password.encode() in (self.root / "worker.log").read_bytes())


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([IntegratedPilot("test_integrated_pilot")])
