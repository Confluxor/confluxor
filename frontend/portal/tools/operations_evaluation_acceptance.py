"""Bound the existing browser journey's synthetic operations evaluation source."""
import hashlib
import hmac
import json
import os
import secrets
import time
import uuid

OPERATIONS = ("installation.telemetry.quality.read", "installation.telemetry.drift.read")
SCOPES = " platform:telemetry:quality:read platform:telemetry:drift:read"


class OperationsEvaluation:
    def __init__(self, app, directory, deployment):
        self.app = app
        self.deployment = deployment
        self.rule = str(uuid.uuid4())
        self.arguments = (self.rule, str(uuid.uuid4()), app.task, str(int(time.time()) - 300))
        self.control_key = secrets.token_urlsafe(32)
        pin = self.produce("enroll-portal")
        app.assertRegex(pin, r"^[0-9a-f]{64}$")
        path = directory / "operations-evaluation.json"
        with path.open("xb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(json.dumps(dict(version=1, deployment=deployment, workspace=app.workspace,
                rules=[dict(rule=self.rule, version=1, policySha256=pin, drift=drift) for drift in (False, True)])).encode())
        self.settings = {"ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_FILE": str(path),
                         "ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_SHA256": hashlib.sha256(path.read_bytes()).hexdigest()}

    def produce(self, action):
        return self.app.command("dotnet", str(self.app.seed), "installation-evaluation", *self.app.seed_args,
                                action, *self.arguments, data=self.app.password + "\n").stdout.strip()

    def control(self, request):
        if request.command != "POST" or not hmac.compare_digest(request.headers.get("Authorization", ""),
                                                                 "Bearer " + self.control_key):
            return request.reply(404)
        if request.headers.get("Content-Length") != "1":
            return request.reply(400)
        action = {b"1": "evaluate", b"2": "acknowledge-reader"}.get(request.rfile.read(1))
        if action is None:
            return request.reply(400)
        self.produce(action)
        return request.reply(204)

    def browser_material(self, issuer):
        return dict(control=issuer + "/operations-evaluation-fixture", key=self.control_key,
                    ca=str(self.app.tls_cert))

    def verify_archive(self, digests):
        self.app.assertEqual(4, len(set(digests)))
        for digest in digests:
            self.app.assertRegex(digest, r"^[0-9a-f]{64}$")
            query = f"""SELECT count(DISTINCT governance->>'outcome') FROM observability.governance_archive
                WHERE governance->>'deployment'='{self.deployment}' AND governance->>'actor'='{self.app.owner}'
                  AND governance->>'recipient'='{self.app.owner}' AND governance->>'artifactDigest'='{digest}'
                  AND governance->>'outcome' IN ('4','5') AND NOT (governance ? 'workspace')"""
            for _ in range(25):
                if self.app.sql("orchestrix_test", query).stdout.strip() == "2":
                    break
                time.sleep(0.1)
            else:
                self.app.fail("Browser evaluation bytes lack durable scoped handoff evidence")
