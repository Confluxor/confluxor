"""Observe an installed synthetic clarification without retaining HTTP bodies."""
import hashlib
import http.client
import json
import re
import unittest

from v06_prepaid_https_postgresql import PrepaidHttps


class ObservedPrepaid(PrepaidHttps):
    log_directory = "v06/prepaid-https-observer"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        for component, path in (("worker", cls.root / "worker/Orchestrix.Worker.dll"),
                                ("cli", cls.root / "cli/OrchestrixCli.dll")):
            with path.open("rb") as artifact:
                digest = hashlib.file_digest(artifact, "sha256").hexdigest()
            print(f"installed-artifact {component} sha256={digest}", flush=True)

    def api(self, method, path, body=None, subject="owner"):
        if method != "POST" or re.fullmatch(r"/api/v1/runs/[0-9a-f-]{36}/clarification/answer", path) is None:
            return super().api(method, path, body, subject)
        connection = http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)
        try:
            connection.request(method, path, json.dumps(body).encode(), {
                "Authorization": "Bearer " + self.jwt(subject),
                "Content-Type": "application/json",
            })
            status = connection.getresponse().status
            print(f"clarification-http invariant=installed-answer expected=204 observed={status}", flush=True)
            # The protected assertion consumes only the status for this endpoint.
            return status, None
        finally:
            connection.close()


class ProvisionedPrepaid(ObservedPrepaid):
    log_directory = "v06/prepaid-https-provisioned"

    def start_worker(self, *args, **kwargs):
        self.sql("orchestrix_test", """
            INSERT INTO accounting.capacity_accounts
              (account_id,scope,scope_id,resource_kind,currency,capacity,initial_consumed,consumed,reserved)
            SELECT gen_random_uuid(),1,'fixture-prepaid',10,NULL,1,0,0,0
            WHERE NOT EXISTS (
                SELECT FROM accounting.capacity_accounts
                WHERE scope=1 AND scope_id='fixture-prepaid' AND resource_kind=10
            )
            """)
        return super().start_worker(*args, **kwargs)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([ObservedPrepaid("test_prepaid_only"), ProvisionedPrepaid("test_prepaid_only")])
