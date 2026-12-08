"""Exercise the published portable administration path against an authenticated TLS 1.3 database."""
import json
from pathlib import Path
import secrets
import unittest

from test_v06_transport_postgresql import PostgreSqlTransport

ROOT = Path(__file__).resolve().parents[3]
OVERRIDE = "DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK"


class PortableDatabaseTls(PostgreSqlTransport):
    log_directory = "v06/portable-product-postgresql-tls"

    def test_purpose_bound_tls13(self):
        self.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        migrator = secrets.token_hex(32)
        self.sql("postgres", f"ALTER ROLE orchestrix_test_migrator PASSWORD '{migrator}'")
        with (self.data / "postgresql.conf").open("a") as config:
            config.write("\nssl_min_protocol_version='TLSv1.3'\n")
        self.serve("server.pem")
        env = {k: v for k, v in self.env.items() if k != OVERRIDE}
        install = self.root / "portable-database"
        self.command("dotnet", "publish", str(ROOT / "tools/OrchestrixHost/DatabaseOperations.cs"),
                     "-c", "Release", "--no-self-contained", "--disable-build-servers", "-m:1",
                     "-o", str(install), env=env)
        worker = install / "DatabaseOperations.dll"
        settings = json.loads((ROOT / "docs/deployment/examples/portable-postgresql-test.json").read_text())
        migration, runtime = settings["database"]["connections"]
        for entry in (migration, runtime):
            entry.update(port=self.port, tlsMode="verifyFull", transportPolicy="tls13",
                         rootCertificateFile=str(self.root / "root.pem"))
        file = self.root / "transport-profile.json"

        def invoke(*args, expected=0):
            file.write_text(json.dumps(settings))
            return self.command("dotnet", str(worker), args[0], str(file), *args[1:], expected=expected,
                                env={**env, "ORCHESTRIX_SECRET_TEST_MIGRATION": migrator,
                                     "ORCHESTRIX_SECRET_TEST_RUNTIME": self.password})

        applied = invoke("migrate", "apply", "--environment", "test", "--allow-migration")
        self.assertEqual(list(range(1001, 1019)), [row["Id"] for row in json.loads(applied.stdout)["committed"]])
        invoke("check-test-runtime")
        runtime["rootCertificateFile"] = str(self.root / "unrelated.pem")
        invoke("check-test-runtime", expected=1)
        runtime["rootCertificateFile"] = str(self.root / "root.pem")
        runtime["host"] = "localhost"
        invoke("check-test-runtime", expected=1)
        runtime.update(host="127.0.0.1", transportPolicy="hybridRequired")
        invoke("check-test-runtime", expected=2)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([PortableDatabaseTls("test_purpose_bound_tls13")])
