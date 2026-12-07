"""Real Npgsql TLS, endpoint authentication and rotation against one disposable SCRAM cluster."""
import os
import secrets
import sys
import tempfile
import unittest
from pathlib import Path

from test_t05_postgresql import DisposablePostgreSqlFixture


class PostgreSqlTransport(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/postgresql-transport"
    extra_tools = ("openssl",)

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        for name in ("root", "unrelated"):
            cls.command("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2",
                        "-subj", "/CN=" + name, "-addext", "basicConstraints=critical,CA:TRUE",
                        "-keyout", str(cls.root / (name + ".key")), "-out", str(cls.root / (name + ".pem")))
        cls.command("openssl", "req", "-new", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=fixture",
                    "-keyout", str(cls.data / "server.key"), "-out", str(cls.root / "leaf.csr"))
        (cls.data / "server.key").chmod(0o600)
        (cls.root / "extensions").write_text("basicConstraints=CA:FALSE\nextendedKeyUsage=serverAuth\n"
                                             "subjectAltName=IP:127.0.0.1\n")
        # Use the portable openssl ca date flags for a genuinely expired, correctly signed leaf.
        (cls.root / "index").touch()
        (cls.root / "serial").write_text("01\n")
        (cls.root / "ca.conf").write_text(
            f"[ca]\ndefault_ca=fixture\n[fixture]\ndatabase={cls.root}/index\nserial={cls.root}/serial\n"
            f"new_certs_dir={cls.root}\ncertificate={cls.root}/root.pem\nprivate_key={cls.root}/root.key\n"
            "default_md=sha256\npolicy=fixture_policy\n[fixture_policy]\ncommonName=supplied\n")
        cls.command("openssl", "ca", "-batch", "-config", str(cls.root / "ca.conf"), "-notext",
                    "-startdate", "20000101000000Z", "-enddate", "20000102000000Z",
                    "-extfile", str(cls.root / "extensions"), "-in", str(cls.root / "leaf.csr"),
                    "-out", str(cls.root / "expired.pem"))
        cls.command("openssl", "x509", "-req", "-in", str(cls.root / "leaf.csr"), "-CA", str(cls.root / "root.pem"),
                    "-CAkey", str(cls.root / "root.key"), "-set_serial", "2", "-days", "1",
                    "-extfile", str(cls.root / "extensions"), "-out", str(cls.root / "server.pem"))
        with (cls.data / "postgresql.conf").open("a") as conf:
            conf.write("\nssl=on\nssl_min_protocol_version='TLSv1.2'\n")
        project = Path(__file__).with_name("V06Transport") / "V06Transport.csproj"
        artifacts = cls.root / "artifacts"
        cls.command("dotnet", "build", str(project), "--artifacts-path", str(artifacts), "--disable-build-servers", "-m:1")
        cls.dll = artifacts / "bin/V06Transport/debug/V06Transport.dll"

    def serve(self, certificate):
        self.stop_database()
        (self.data / "server.crt").write_bytes((self.root / certificate).read_bytes())
        self.start()

    def connect(self, expected, *, host="127.0.0.1", trust="root.pem", mode="compatible", password=None):
        return self.command("dotnet", str(self.dll), str(self.port), host, str(self.root / trust), mode,
                            expected=expected, data=(password or self.password) + "\n")

    def test_authenticated_peer_and_revocation(self):
        self.serve("server.pem")
        self.assertIn("TLSv1.3", self.connect(0, mode="tls13").stdout)
        self.connect(5, trust="unrelated.pem")
        self.connect(5, host="localhost")
        self.connect(3, mode="hybrid-required")
        rotated = secrets.token_hex(32)
        self.sql("postgres", f"ALTER ROLE orchestrator_test PASSWORD '{rotated}'")
        self.connect(4)
        self.connect(0, password=rotated)
        self.serve("expired.pem")
        self.connect(5, password=rotated)
        self.serve("server.pem")
        self.connect(4)
        self.connect(0, password=rotated)

    def test_private_runtime_mount_reopens_rotated_file_and_denies_invalid_links(self):
        # The Unix adapter verifies every ancestor. Standard shared Linux /tmp is intentionally unsuitable.
        parent = Path(tempfile.gettempdir()).resolve()
        if sys.platform == "linux" and parent == Path("/tmp"):
            parent = Path.home()
        with tempfile.TemporaryDirectory(dir=parent) as directory:
            mount = Path(directory).resolve()
            leaf = mount / "test-runtime"
            credential = secrets.token_hex(32)
            def replace(value):
                staged = mount / "next"
                staged.write_text(value + "\n")
                staged.chmod(0o600)
                staged.replace(leaf)
            def check(exit_code):
                self.command("dotnet", str(self.dll), str(self.port), "127.0.0.1", str(self.root / "root.pem"),
                             "mounted", str(mount), expected=exit_code)
            self.serve("server.pem")
            self.sql("postgres", f"ALTER ROLE orchestrator_test PASSWORD '{credential}'")
            replace(credential)
            check(0)
            replacement = secrets.token_hex(32)
            self.sql("postgres", f"ALTER ROLE orchestrator_test PASSWORD '{replacement}'")
            check(4)
            replace(replacement)
            check(0)
            unrelated = mount / "production-runtime"
            leaf.rename(unrelated)
            check(6)
            leaf.symlink_to(unrelated)
            check(6)
            leaf.unlink()
            os.link(unrelated, leaf)
            check(6)
            unrelated.unlink()
            leaf.chmod(0o644)
            check(6)
            replace("x" * 4097)
            check(6)
