"""Native Linux user-systemd rehearsal of the installed management service."""
from contextlib import contextmanager
import http.client
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[3]


def verify():
    if sys.platform != "linux" or os.getuid() == 0:
        raise RuntimeError("requires the designated unprivileged Linux verification identity")
    dotnet = Path(shutil.which("dotnet")).resolve()
    project = ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"
    subprocess.run([dotnet, "build", project, "-m:1", "--disable-build-servers"], check=True)
    with tempfile.TemporaryDirectory(prefix="ox-supervisor-") as folder:
        root = Path(folder).resolve()
        cert, key, frames, state = (root / name for name in ("cert.pem", "key.pem", "grants", "state"))
        state.mkdir(mode=0o700)
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:3072", "-nodes", "-days", "1",
                        "-subj", "/CN=synthetic", "-addext", "subjectAltName=IP:127.0.0.1",
                        "-keyout", key, "-out", cert], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        key.chmod(0o600)
        trust = ssl.create_default_context(cafile=str(cert))
        with socket.socket() as available:
            available.bind(("127.0.0.1", 0))
            port = available.getsockname()[1]

        def request(method, path, token=None):
            client = http.client.HTTPSConnection("127.0.0.1", port, context=trust, timeout=2)
            try:
                headers = {"Authorization": "Bearer " + token} if token else {}
                client.request(method, path, headers=headers)
                result = client.getresponse()
                return result.status, result.read(4096)
            finally:
                client.close()

        @contextmanager
        def service(admission, dispatch):
            # Distinct units make ownership explicit across intentional interruptions.
            unit = "orchestrix-v06-lifecycle-" + uuid.uuid4().hex + ".service"
            public = {
                "PORT": str(port), "CREDENTIAL_BACKEND": "stdin", "KEY_PEM": str(key), "CERT_PEM": str(cert),
                "STATE_DIR": str(state), "ADMISSION": admission, "DISPATCH": dispatch,
                "PUBLICATION": "disabled", "PORTAL": "disabled", "POLL_MS": "250",
            }
            subprocess.run(["systemd-run", "--user", "--quiet", "--collect", "--unit=" + unit,
                            "--property=Type=exec", "--property=NoNewPrivileges=yes", "--property=UMask=0077",
                            "--property=StandardInput=file:" + str(frames), "--property=TimeoutStopSec=20",
                            *["--setenv=ORCHESTRIX_MANAGEMENT_" + k + "=" + v for k, v in public.items()],
                            dotnet, project.parent / "bin/Debug/net10.0/Orchestrix.Worker.dll", "manage"], check=True)
            try:
                deadline = time.monotonic() + 12
                while time.monotonic() < deadline:
                    try:
                        if request("GET", "/health/live")[0] == request("GET", "/health/ready")[0] == 200:
                            break
                    except OSError:
                        pass
                    time.sleep(0.1)
                else:
                    raise RuntimeError("TLS liveness/readiness unavailable")
                yield unit
            finally:
                # A collected failed unit can disappear before the cleanup call.
                stop = subprocess.run(["systemctl", "--user", "stop", unit], capture_output=True)
                if stop.returncode and subprocess.run(["systemctl", "--user", "is-active", "--quiet", unit]).returncode == 0:
                    raise RuntimeError("owned fixture unit still active")

        def credentials():
            reader, submitter = secrets.token_hex(32), secrets.token_hex(32)
            with open(frames, "w", opener=lambda path, flags: os.open(path, flags, 0o600)) as output:
                output.write(reader + "\n" + submitter + "\n")
            return reader, submitter

        def require(condition, label):
            if not condition:
                raise RuntimeError(label)

        read, write = credentials()
        task = "/api/v1/tasks/" + str(uuid.uuid4())
        new_task = "/api/v1/tasks/" + str(uuid.uuid4())

        def status(token):
            code, data = request("GET", task, token)
            require(code == 200, "durable task unavailable")
            return json.loads(data)["state"]

        with service("enabled", "disabled") as first:
            require(request("PUT", task, write)[0] == 202, "initial admission failed")
            time.sleep(0.65)
            require(status(read) == "queued", "dispatch stop consumed the queued item")
            subprocess.run(["systemctl", "--user", "kill", "--signal=SIGKILL", first], check=True)
        current_read, current_write = credentials()
        with service("disabled", "enabled"):
            require(request("GET", task, read)[0] == 401, "revoked service grant still reads")
            require(request("PUT", new_task, current_write)[0] == 503, "suspended admission accepted a new item")
            require(request("GET", new_task, current_read)[0] == 404, "denied admission persisted an item")
            deadline = time.monotonic() + 5
            while status(current_read) != "completed" and time.monotonic() < deadline:
                time.sleep(0.1)
            require(status(current_read) == "completed", "existing work did not drain")
        with service("enabled", "enabled"):
            require(request("PUT", task, current_write)[0] == 200, "acknowledged task failed to deduplicate after restart")
            require(status(current_read) == "completed", "deduplication reset a completed task")
        print("Systemd lifecycle: 1 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    verify()
