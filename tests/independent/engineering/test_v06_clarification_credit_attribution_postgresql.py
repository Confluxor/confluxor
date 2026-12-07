"""Verify committed clarification changes and scoped financial refusal attribution."""
import json
import time
import unittest
import uuid

import test_installed_runtime as installed


class ClarificationCreditAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/clarification-credit-attribution"

    def jwt(self, subject):
        now = int(time.time())
        scopes = installed.SCOPES + " question:assign question:supersede"
        if subject == "admin":
            scopes += " workspace:admin"
        payload = {"iss": installed.ISSUER, "aud": installed.RESOURCE, "sub": subject, "scope": scopes,
                   "client_id": "fixture-cli", "iat": now - 2, "exp": now + 240}
        header = {"alg": "RS256", "typ": "at+jwt", "kid": "local"}
        body = ".".join(installed.b64(json.dumps(part).encode()) for part in (header, payload))
        return body + "." + installed.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer),
                                                        data=body.encode()))

    def test_clarification_attribution(self):
        self.start_worker()
        ws = f"/api/v1/workspaces/{self.workspace}"
        run = str(uuid.uuid4())
        path = f"{ws}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
        question = next(q for q in self.api("GET", ws + "/questions")[1] if q["run"] == run)
        clarification = f"/api/v1/runs/{run}/clarification"
        command = {"version": question["version"], "scope": question["scope"]}
        answer = {**command, "values": {"acceptance": "regression"}}
        self.assertEqual(404, self.api("POST", clarification + "/answer", answer, "outsider")[0])
        self.assertEqual(204, self.api("POST", clarification + "/assignment",
                                     {**command, "owner": self.owner, "delegates": []})[0])
        self.assertEqual(204, self.api("POST", clarification + "/supersede",
                                     {**command, "version": question["version"] + 1,
                                      "replacementRevision": "synthetic-revision"})[0])
        self.assertEqual(409, self.api("POST", clarification + "/supersede",
                                     {**command, "version": question["version"] + 1,
                                      "replacementRevision": "synthetic-revision"})[0])
        rows = self.sql("orchestrix_test", """SELECT jsonb_build_object('governance',governance,
            'workspace',workspace_id,'run',run_id)::text FROM observability.governance_archive
            WHERE governance->>'rule' = '15'""").stdout
        events = [(row["workspace"], row["run"], row["governance"]) for row in map(json.loads, rows.splitlines())]
        self.assertTrue({2, 6}.issubset({g["after"] for ws_id, run_id, g in events if
                                        ws_id == self.workspace and run_id == run and g["actor"] == self.owner}))
        self.assertTrue({(2, self.outsider), (3, self.owner)}.issubset({
            (g["outcome"], g["actor"]) for _, _, g in events}))

    def test_exact_credit_refusals(self):
        self.start_worker()
        ws = f"/api/v1/workspaces/{self.workspace}"
        refused = f"""SELECT governance::text FROM observability.governance_archive
            WHERE kind='security-decision' AND governance->>'rule'='13'
              AND governance->>'actor'='{self.admin}' AND governance->>'outcome' IN ('2','3')"""
        existing = set(self.sql("orchestrix_test", refused).stdout.splitlines())
        balance = f"{ws}/members/{self.owner}/balance"
        version = self.api("GET", balance, subject="admin")[1]["version"]
        stale = {"version": version + 1, "operation": str(uuid.uuid4()), "change": 1,
                 "usd": 1, "reason": "synthetic version conflict"}
        self.assertEqual(409, self.api("POST", f"{ws}/members/{self.owner}/credit-adjustments", stale, "admin")[0])
        denied = {**stale, "operation": str(uuid.uuid4())}
        self.assertEqual(404, self.api("POST", f"{ws}/members/{self.outsider}/credit-adjustments", denied, "admin")[0])
        self.assertEqual(version, self.api("GET", balance, subject="admin")[1]["version"])
        new_events = set(self.sql("orchestrix_test", refused).stdout.splitlines()) - existing
        self.assertEqual({(stale["operation"], 3), (denied["operation"], 2)},
                         {(g["request"], g["outcome"]) for g in map(json.loads, new_events)})


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(ClarificationCreditAttribution)
