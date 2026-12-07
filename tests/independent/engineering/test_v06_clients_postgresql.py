"""One synthetic issuer and one installed worker shared by the API, CLI and browser."""
import base64
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import unittest
import uuid

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("installed_fixture", HERE / "test_installed_runtime.py")
installed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installed)


class IntegratedClients(installed.InstalledEngineeringWorker):
    log_directory = "v06/client-postgresql"

    def test_shared_run_across_restart(self):
        self.start_worker()
        run = str(uuid.uuid4())
        root = f"/api/v1/workspaces/{self.workspace}"
        path = f"{root}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Build")[0])
        self.assertEqual(1, sum(q["run"] == run for q in self.api("GET", root + "/questions")[1]))
        self.stop()
        origin = f"https://127.0.0.1:{self.web_port}"
        issuer = installed.ISSUER
        registration = self.root / "team-registration.json"
        registration.write_text(json.dumps(dict(issuer=issuer, discovery=issuer+"discovery",
            authorizationEndpoint=issuer+"authorize", tokenEndpoint=issuer+"token", clientId="fixture-cli",
            redirectUri=origin+"/team/callback", resourceParameter="resource", resource=installed.RESOURCE,
            scope=installed.SCOPES)))
        self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_PORTAL":"team",
            "ORCHESTRIX_MANAGEMENT_TEAM_PORTAL_FILE":str(registration)})
        public = self.openssl("x509","-in",str(self.tls_cert),"-pubkey","-noout")
        der = self.openssl("pkey","-pubin","-outform","DER",data=public)
        request = dict(origin=origin, issuer=issuer, run=run, workspace=self.workspace,
            token=self.jwt("owner"), spki=base64.b64encode(hashlib.sha256(der).digest()).decode())
        result = subprocess.run(["node", str(HERE / "portal_journey.mjs")], input=json.dumps(request),
            capture_output=True, text=True, timeout=120, env=os.environ)
        self.assertEqual(0, result.returncode, "The installed browser journey failed.")
        manifest = self.api("GET",path+"/candidate/publication")[1]
        self.assertEqual(manifest["digest"],result.stdout)
        self.assertEqual(self.api("GET",path+"/candidate/review")[1],
                         self.cli("candidate","show",self.task,run))
        self.assertEqual([], [q for q in self.api("GET",root+"/questions")[1] if q["run"] == run])
        self.assertIn("terminal=1",self.state(run))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([IntegratedClients("test_shared_run_across_restart")])
