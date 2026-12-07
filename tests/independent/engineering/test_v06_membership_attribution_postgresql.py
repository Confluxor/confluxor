"""Native evidence for invitation, acceptance, role change, disablement, and stale revision."""
import json
import time
import unittest

import test_installed_runtime as installed


class MembershipAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/membership-attribution"

    def jwt(self, subject):
        if subject != "joining":
            return super().jwt(subject)
        now = int(time.time())
        payload = dict(iss=installed.ISSUER, aud=installed.RESOURCE, sub="outsider", scope="workspace:join",
                       client_id="fixture-cli", iat=now-2, exp=now+120)
        body = ".".join(installed.b64(json.dumps(p).encode()) for p in
                        ({"alg": "RS256", "typ": "at+jwt", "kid": "local"}, payload))
        return body + "." + installed.b64(self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode()))

    def test_membership_change_attribution(self):
        self.start_worker()
        root = f"/api/v1/workspaces/{self.workspace}"
        member = f"{root}/members/{self.outsider}"
        self.assertEqual(204, self.api("PUT", member + "/invitation?revision=0", subject="admin")[0])
        self.assertEqual(204, self.api("POST", root + "/invitations/accept?revision=1", subject="joining")[0])
        role = member + "/role?role=Administrator&revision="
        self.assertEqual(409, self.api("PUT", role + "1", subject="admin")[0])
        self.assertEqual(204, self.api("PUT", role + "2", subject="admin")[0])
        self.assertEqual(204, self.api("PUT", member + "/disabled?revision=3", subject="admin")[0])
        raw = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
            WHERE kind='membership' AND source_id='{self.outsider}' ORDER BY source_version""").stdout
        evidence = [json.loads(row) for row in raw.splitlines()]
        self.assertEqual([(self.admin, None, 0, None, 0), (self.outsider, 0, 1, 0, 0),
                          (self.admin, 1, 1, 0, 1), (self.admin, 1, 2, 1, 1)],
                         [(r["actor"], r["before"], r["after"], r["beforeRole"], r["afterRole"]) for r in evidence])
        denied = self.sql("orchestrix_test", f"""SELECT count(*) FROM observability.governance_archive
            WHERE governance->>'rule'='12' AND governance->>'outcome'='3' AND governance->>'actor'='{self.admin}'""").stdout.strip()
        self.assertEqual("1", denied)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([MembershipAttribution("test_membership_change_attribution")])
