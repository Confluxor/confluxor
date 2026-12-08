"""Exercise a private disposable launchd service without system-level registration."""
from contextlib import contextmanager
import http.client
import json
import os
from pathlib import Path
import plistlib
import re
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


def confirm_removal(domain, job, label):
    deadline = time.monotonic() + 10
    registered = 0
    try:
        while (remaining := deadline - time.monotonic()) > 0:
            result = subprocess.run(["launchctl", "print", job], capture_output=True,
                                    text=True, timeout=remaining)
            if result.returncode == 0:
                registered += 1
                time.sleep(min(0.15, max(0, deadline - time.monotonic())))
                continue
            absent = re.search(r'(?m)^Could not find service "' + re.escape(label) +
                               r'" in domain\b', result.stderr)
            remaining = deadline - time.monotonic()
            if not absent or remaining <= 0 or subprocess.run(
                    ["launchctl", "print", domain], stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL, timeout=remaining).returncode != 0 or time.monotonic() > deadline:
                raise RuntimeError("Launchd cleanup: supervisor-inspection-unavailable.")
            print(f"Launchd cleanup: removed; transitional observations={registered}.", flush=True)
            return
    except (OSError, subprocess.TimeoutExpired) as error:
        raise RuntimeError("Launchd cleanup: supervisor-inspection-unavailable.") from error
    raise RuntimeError(f"Launchd cleanup: persistent-registration; observations={registered}.")


def verify():
    if sys.platform != "darwin" or os.getuid() == 0:
        raise RuntimeError("The designated unprivileged macOS identity is required.")
    user = os.getuid()
    configured = os.environ.get("ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN", "user")
    if configured not in ("user", "gui"):
        raise RuntimeError("Use the verifier's user or GUI launchd domain.")
    session = os.environ.get("ORCHESTRIX_VERIFY_LAUNCHD_SESSION", "default")
    if session != "default" and (configured, session) != ("user", "Background"):
        raise RuntimeError("Use the default session or the explicit user-domain Background session.")
    domain = f"{configured}/{user}"
    subprocess.run(["launchctl", "print", domain], check=True, stdout=subprocess.DEVNULL)
    dotnet = Path(shutil.which("dotnet")).resolve()
    project = ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"
    subprocess.run([dotnet, "build", project, "-c", "Release", "-m:1", "--disable-build-servers"], check=True)
    worker = project.parent / "bin/Release/net10.0/Orchestrix.Worker.dll"
    with tempfile.TemporaryDirectory(prefix="ox-launchd-") as tmp:
        private = Path(tmp).resolve()
        certificate, key, grants, state = (private / name for name in ("cert.pem", "key.pem", "grants", "state"))
        state.mkdir(mode=0o700)
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:3072", "-nodes", "-days", "1",
                        "-subj", "/CN=synthetic", "-addext", "subjectAltName=IP:127.0.0.1",
                        "-out", certificate, "-keyout", key], check=True, stderr=subprocess.DEVNULL)
        key.chmod(0o600)
        context = ssl.create_default_context(cafile=str(certificate))
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]

        def request(method, path, grant=None):
            client = http.client.HTTPSConnection("127.0.0.1", port, context=context, timeout=2)
            try:
                client.request(method, path, headers={"Authorization": "Bearer " + grant} if grant else {})
                response = client.getresponse()
                return response.status, response.read(4096)
            finally:
                client.close()

        @contextmanager
        def service(admission, dispatch):
            label = "org.orchestrix.fixture." + uuid.uuid4().hex
            job = domain + "/" + label
            plan = private / (label + ".plist")
            reader, submitter = secrets.token_hex(32), secrets.token_hex(32)
            grants.write_text(reader + "\n" + submitter + "\n")
            grants.chmod(0o600)
            settings = dict(PORT=str(port), CREDENTIAL_BACKEND="stdin", KEY_PEM=str(key), CERT_PEM=str(certificate),
                            STATE_DIR=str(state), ADMISSION=admission, DISPATCH=dispatch, PUBLICATION="disabled",
                            PORTAL="disabled", POLL_MS="250")
            service_plan = dict(Label=label, ProgramArguments=[str(dotnet), str(worker), "manage"],
                EnvironmentVariables={"ORCHESTRIX_MANAGEMENT_" + key: value for key, value in settings.items()},
                RunAtLoad=True, Umask=0o077, StandardInPath=str(grants),
                StandardOutPath=str(private / "service.log"), StandardErrorPath=str(private / "service.log"))
            if session == "Background":
                service_plan["LimitLoadToSessionType"] = session
            with plan.open("xb") as output:
                plistlib.dump(service_plan, output)
            subprocess.run(["plutil", "-lint", plan], check=True, stdout=subprocess.DEVNULL)
            body_error = None
            bootstrapped = False
            try:
                subprocess.run(["launchctl", "bootstrap", domain, plan], check=True)
                bootstrapped = True
                deadline = time.monotonic() + 20
                while time.monotonic() < deadline:
                    try:
                        if request("GET", "/health/ready")[0] == 200:
                            break
                    except OSError:
                        pass
                    time.sleep(0.15)
                else:
                    raise RuntimeError("The qualified TLS readiness probe did not succeed.")
                yield job, reader, submitter
            except BaseException as error:
                body_error = error
                raise
            finally:
                try:
                    if bootstrapped or subprocess.run(
                            ["launchctl", "print", job], stdout=subprocess.DEVNULL,
                            stderr=subprocess.DEVNULL, timeout=10).returncode == 0:
                        subprocess.run(["launchctl", "bootout", job], check=True, timeout=10)
                        confirm_removal(domain, job, label)
                except (OSError, subprocess.SubprocessError, RuntimeError) as cleanup:
                    message = (str(cleanup) if str(cleanup).startswith("Launchd cleanup:")
                               else "Launchd cleanup: bootout-unconfirmed.")
                    if body_error is not None:
                        body_error.add_note(message)
                    else:
                        raise RuntimeError(message) from None

        task = "/api/v1/tasks/" + str(uuid.uuid4())
        with service("enabled", "disabled") as (job, old_reader, submitter):
            if request("PUT", task, submitter)[0] != 202:
                raise RuntimeError("The durable task was not admitted.")
            status, response = request("GET", task, old_reader)
            if status != 200 or json.loads(response)["state"] != "queued":
                raise RuntimeError("Dispatch stop did not retain the queued task.")
            subprocess.run(["launchctl", "kill", "SIGKILL", job], check=True)

        with service("disabled", "enabled") as (_, reader, submitter):
            if request("GET", task, old_reader)[0] != 401:
                raise RuntimeError("A revoked grant read the restored task.")
            if request("PUT", "/api/v1/tasks/" + str(uuid.uuid4()), submitter)[0] != 503:
                raise RuntimeError("Admission suspension did not reject new work.")
            deadline = time.monotonic() + 10
            while time.monotonic() < deadline:
                status, response = request("GET", task, reader)
                if status == 200 and json.loads(response)["state"] == "completed":
                    break
                time.sleep(0.15)
            else:
                raise RuntimeError("The admitted task was not continued after abrupt interruption.")
        if session == "Background":
            print("Launchd session: Background.")
        print("Launchd lifecycle: 1 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    os.umask(0o077)
    verify()
