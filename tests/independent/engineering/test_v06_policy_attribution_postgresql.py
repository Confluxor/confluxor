"""Exercise newly attributed policy decisions through the actual Worker."""
import json
import time
import unittest
import uuid

import test_installed_runtime as installed


class PolicyAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/policy-attribution"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        config = cls.root / "identity.json"
        document = json.loads(config.read_text())
        revocation = cls.root / "revoked.json"
        revocation.write_text(json.dumps(dict(Version=1, Issuers=[], Keys=[], Principals=[])))
        revocation.chmod(0o600)
        document["RevocationFile"] = str(revocation)
        document["Owner"] = dict(Principal=cls.owner, Issuer=installed.ISSUER, Client="fixture-owner",
                                 Resource="fixture-governance", AuthenticationContext="fixture-mfa", MaximumAgeSeconds=60)
        document["Issuers"][0]["Clients"].append("fixture-owner")
        config.write_text(json.dumps(document))

    def jwt(self, subject):
        if subject != "reauthenticated":
            return super().jwt(subject)
        now = int(time.time())
        payload = dict(iss=installed.ISSUER, aud="fixture-governance", sub="owner", scope="governance:exception",
                       client_id="fixture-owner", acr="fixture-mfa", auth_time=now-3, iat=now-2, exp=now+120)
        body = ".".join(installed.b64(json.dumps(p).encode()) for p in
                        ({"alg": "RS256", "typ": "at+jwt", "kid": "local"}, payload))
        return body + "." + installed.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def test_policy_attribution(self):
        self.start_worker()
        workspace = f"/api/v1/workspaces/{self.workspace}"
        run = str(uuid.uuid4())
        route = f"{workspace}/backlog/{self.task}/runs/{run}"
        self.assertEqual(404, self.api("GET", workspace + "/membership", subject="outsider")[0])
        self.assertEqual(404, self.api("POST", route + "?mode=Build", subject="outsider")[0])
        self.assertEqual(202, self.api("POST", route + "?mode=Build")[0])
        self.assertEqual(202, self.api("POST", route + "/cancel")[0])
        guardrail = "/api/v1/governance/guardrails/audit-integrity/exception"
        self.assertEqual(200, self.api("GET", guardrail, subject="reauthenticated")[0])
        self.assertEqual(422, self.api("POST", guardrail, subject="reauthenticated")[0])

        def rows(where):
            raw = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
                WHERE governance IS NOT NULL AND {where} ORDER BY sequence""").stdout
            return [json.loads(row) for row in raw.splitlines()]

        self.assertEqual([self.outsider], [r["actor"] for r in rows("kind='security-decision' AND governance->>'rule'='1'")])
        self.assertEqual([self.outsider], [r["actor"] for r in rows("governance->>'rule'='8'")])
        (admitted,) = rows(f"run_id='{run}' AND governance->>'rule'='1'")
        self.assertEqual(admitted["actor"], self.owner)
        (cancelled,) = rows(f"run_id='{run}' AND governance->>'rule'='7'")
        self.assertEqual((cancelled["actor"], cancelled["outcome"], cancelled["before"], cancelled["after"]),
                         (self.owner, 1, 8, 6))
        (control,) = rows("kind='control-profile'")
        self.assertRegex(control["policyDigest"], r"^[a-f0-9]{64}$")
        denials = rows("governance->>'rule'='9'")
        self.assertEqual([(self.owner, 2, 1, False)] * 2,
                         [(r["actor"], r["outcome"], r["warningVersion"], r["acknowledged"]) for r in denials])
        self.assertEqual(denials[0]["policyDigest"], denials[1]["policyDigest"])
        self.assertNotEqual(denials[0]["request"], denials[1]["request"])


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([PolicyAttribution("test_policy_attribution")])
