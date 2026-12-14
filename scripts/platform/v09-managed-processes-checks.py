#!/usr/bin/env python3
"""Run the shipped V09 shell helpers under the macOS system Bash."""
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import unittest


HELPER = Path(__file__).with_name("v09-managed-processes.sh").resolve()
PREFIX = "CONFLUXOR_MANAGEMENT_"
DRIVER = r'''
set -euo pipefail
root=$1 receipt=$1 helper=$2 phase=$3 worker_port=$4 worker=$5
worker_pid= scm_pid= container= fixture=$root dbport=51000 deployment=fixture
name=owned-fixture
fail() { printf '%s\n' "$*" >&2; exit 1; }
pin() {
    [ -f "$1" ] || return 1
    shasum -a 256 "$1" | awk '{print $1}'
}
port_pid() { (/usr/sbin/lsof -nP -t -iTCP:"$1" -sTCP:LISTEN || true) | sort -u; }
docker() {
    case "$1" in
        inspect)
            if [ "$3" = '{{.State.Status}}' ]; then printf 'running\n'
            else printf '%s\n' "$DOCKER_LABEL"; fi;;
        exec) return 71;;
        logs) printf 'Fixture log\n';;
        stop|rm)
            printf '%s\n' "$1" >> "$receipt/docker-effects"
            printf '%s\n' "$container";;
        ps) [ "$DOCKER_LABEL" = owned-fixture ];;
        *) return 22;;
    esac
}
. "$helper"
trap finish EXIT
case "$phase" in
    cleanup) container=fixture-id; exit 0;;
    backup-failure) container=fixture-id; exit 2;;
    shutdown-failure) container=fixture-id; stop_worker() { return 1; }; exit 1;;
esac
launch "$phase"
await_ready || fail 'Fixture Worker did not reach readiness.'
'''
WORKER = '''
import json, os, ssl, sys
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200 if self.path == '/health/ready' else 404)
        self.end_headers()

assert sys.argv[1:] == ['manage']
root=Path(os.environ['CONFLUXOR_MANAGEMENT_ENGINEERING_FILE']).parent
assert sys.stdin.readline() == 'auth-frame\\n'
server=HTTPServer(('127.0.0.1', int(os.environ['CONFLUXOR_MANAGEMENT_PORT'])),Handler)
context=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
context.load_cert_chain(root/'worker-tls/management.pem', root/'worker-tls/management.key')
server.socket=context.wrap_socket(server.socket,server_side=True)
(root/'environment.json').write_text(json.dumps({key:value for key,value in os.environ.items()
    if key.startswith('CONFLUXOR_MANAGEMENT_')}))
server.serve_forever()
'''


class ManagedProcessChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        version = subprocess.check_output(["/bin/bash", "--version"], text=True)
        if sys.platform != "darwin" or "version 3.2." not in version:
            raise RuntimeError("The ordinary reference Mac and system Bash 3.2 are required.")
        cls.scratch = tempfile.TemporaryDirectory(prefix="confluxor-managed-shell-", dir="/private/tmp")
        cls.addClassCleanup(cls.scratch.cleanup)
        root = Path(cls.scratch.name)
        cls.anchor, cls.key = root / "cert.pem", root / "cert.key"
        subprocess.run(["/usr/bin/openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes",
                        "-keyout", str(cls.key), "-out", str(cls.anchor), "-days", "1",
                        "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1"],
                       check=True, capture_output=True)

    def fixture(self):
        scratch = tempfile.TemporaryDirectory(dir=self.scratch.name)
        self.addCleanup(scratch.cleanup)
        root = Path(scratch.name)
        (root / "worker-tls").mkdir()
        for name in ["management-ca.pem", "management.pem"]:
            (root / "worker-tls" / name).write_bytes(self.anchor.read_bytes())
        (root / "worker-tls/management.key").write_bytes(self.key.read_bytes())
        (root / "worker.frames").write_text("auth-frame\n")
        (root / "peer").mkdir()
        (root / "peer/credential").write_text("synthetic-token")
        (root / "peer/endpoint-at03.json").write_text(json.dumps({"workSourceCredential": str(root / "peer/credential")}))
        for name in ["profiles", "work-source-fixture", "capacity", "managed-build"]:
            (root / f"{name}.json").write_text("{}\n")
        (root / "work-sources.json").write_text('{"title": "fixture with spaces"}\n')
        worker = root / "controlled-worker"
        worker.write_text(f"#!{sys.executable}\n" + WORKER)
        worker.chmod(0o700)
        return root, worker

    def driver(self, phase, root, worker, docker_label="owned-fixture"):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = listener.getsockname()[1]
        completed = subprocess.run(["/bin/bash", "-c", DRIVER, "--", str(root), str(HELPER), phase, str(port), str(worker)],
                                   env={**os.environ, "DOCKER_LABEL": docker_label}, text=True, capture_output=True, timeout=25)
        self.assertEqual(int((root / "procedure.exit").read_text()), completed.returncode)
        with socket.socket() as listener:
            listener.settimeout(1)
            self.assertNotEqual(listener.connect_ex(("127.0.0.1", port)), 0)
        return completed

    def test_old_empty_array_fails_under_nounset(self):
        result = subprocess.run(["/bin/bash", "-uc", 'items=(); printf "%s" "${items[@]}"'],
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, 127)
        self.assertIn("unbound variable", result.stderr)

    def test_baseline_starts_with_no_optional_values(self):
        root, worker = self.fixture()
        result = self.driver("baseline", root, worker)
        self.assertEqual(result.returncode, 0, result.stderr)
        env = json.loads((root / "environment.json").read_text())
        self.assertEqual(env[PREFIX + "ADMISSION"], "disabled")
        self.assertEqual(env[PREFIX + "DISPATCH"], "disabled")
        self.assertEqual(env[PREFIX + "PUBLICATION"], "disabled")
        self.assertNotIn(PREFIX + "WORK_SOURCE_TLS_BACKEND", env)

    def test_source_preserves_exact_values_and_refuses_dispatch(self):
        root, worker = self.fixture()
        result = self.driver("source", root, worker)
        self.assertEqual(result.returncode, 0, result.stderr)
        env = json.loads((root / "environment.json").read_text())
        self.assertEqual(env[PREFIX + "ADMISSION"], "enabled")
        self.assertEqual(env[PREFIX + "DISPATCH"], "disabled")
        self.assertEqual(env[PREFIX + "WORK_SOURCE_TLS_BACKEND"], "platform")
        self.assertEqual(env[PREFIX + "WORK_SOURCES"], '{"title": "fixture with spaces"}')
        self.assertNotIn(PREFIX + "COMPUTE_PROVISIONING_FILE", env)

    def test_execution_preserves_source_values_and_appends_compute(self):
        root, worker = self.fixture()
        result = self.driver("execution", root, worker)
        self.assertEqual(result.returncode, 0, result.stderr)
        env = json.loads((root / "environment.json").read_text())
        self.assertEqual(env[PREFIX + "DISPATCH"], "enabled")
        self.assertEqual(env[PREFIX + "PUBLICATION"], "disabled")
        self.assertEqual(env[PREFIX + "WORK_SOURCE_TLS_BACKEND"], "platform")
        self.assertEqual(env[PREFIX + "COMPUTE_PROVISIONING_FILE"], str(root / "capacity.json"))
        self.assertEqual(env[PREFIX + "ENGINEERING_WORKERS"], "2")

    def test_missing_pin_stops_before_start(self):
        root, worker = self.fixture()
        (root / "profiles.json").unlink()
        result = self.driver("source", root, worker)
        self.assertEqual(result.returncode, 1)
        self.assertIn("Could not pin profile policy", result.stderr)
        self.assertFalse((root / "source.pid").exists())

    def test_startup_failure_retains_worker_log_and_failure(self):
        root, worker = self.fixture()
        worker.write_text("#!/bin/bash\nprintf 'fixture startup refused\\n' >&2\nexit 73\n")
        result = self.driver("baseline", root, worker)
        self.assertEqual(result.returncode, 1)
        self.assertEqual((root / "baseline.worker.log").read_text(), "fixture startup refused\n")

    def test_cleanup_removes_exact_fixture_and_checks_absence(self):
        root, worker = self.fixture()
        result = self.driver("cleanup", root, worker)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((root / "docker-effects").read_text(), "stop\nrm\n")
        self.assertEqual((root / "container-absence.log").read_text(), "fixture-id absent\n")
        self.assertEqual((root / "db.log").read_text(), "Fixture log\n")

    def test_cleanup_refuses_container_with_another_owner_label(self):
        root, worker = self.fixture()
        result = self.driver("cleanup", root, worker, docker_label="unrelated")
        self.assertEqual(result.returncode, 1)
        self.assertFalse((root / "docker-effects").exists())


    def test_failed_backup_retains_the_exact_fixture(self):
        root, worker = self.fixture()
        result = self.driver("backup-failure", root, worker)
        self.assertEqual(result.returncode, 2)
        self.assertFalse((root / "docker-effects").exists())
        self.assertIn("because shutdown or failure backup was unconfirmed", (root / "container-retained.log").read_text())


    def test_unconfirmed_worker_shutdown_preserves_database(self):
        root, worker = self.fixture()
        result = self.driver("shutdown-failure", root, worker)
        self.assertEqual(result.returncode, 1)
        self.assertFalse((root / "docker-effects").exists())
        self.assertFalse((root / "failed-database.dump").exists())
        self.assertIn("shutdown or failure backup was unconfirmed", (root / "container-retained.log").read_text())


if __name__ == "__main__":
    unittest.main()
