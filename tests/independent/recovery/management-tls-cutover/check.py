"""Rehearse interrupted management listener cutover using a real Worker and temporary TLS."""
import argparse
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import shutil
import signal
import socket
import ssl
import subprocess
import sys
import tempfile
import time

REPO = Path(__file__).resolve().parents[4]
RECOVERY = REPO / "deploy/recovery"
spec = importlib.util.spec_from_file_location("tls_cutover", RECOVERY / "management-tls-cutover.py")
cutover = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cutover)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def write(path, data):
    payload = (json.dumps(data, sort_keys=True) + "\n").encode()
    path.write_bytes(payload)
    return digest(payload)


def generate(root, name):
    certificate, key, leaf, leaf_key, request = (root / (name + suffix) for suffix in
                                                ("-ca.pem", "-ca.key", "-leaf.pem", "-leaf.key", ".csr"))
    extensions = root / "extensions"
    extensions.write_text("authorityKeyIdentifier=keyid,issuer\nsubjectAltName=IP:127.0.0.1\nextendedKeyUsage=serverAuth\n")
    openssl = shutil.which("openssl")
    assert openssl
    calls = [
        ["req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", certificate,
         "-days", "2", "-subj", "/CN=" + name, "-addext", "basicConstraints=critical,CA:TRUE",
         "-addext", "keyUsage=critical,keyCertSign,cRLSign", "-addext", "subjectKeyIdentifier=hash"],
        ["req", "-newkey", "rsa:2048", "-nodes", "-keyout", leaf_key, "-out", request, "-subj", "/CN=fixture"],
        ["x509", "-req", "-in", request, "-CA", certificate, "-CAkey", key, "-set_serial", "1",
         "-days", "2", "-extfile", extensions, "-out", leaf],
    ]
    for args in calls:
        subprocess.run([openssl, *args], stdin=subprocess.DEVNULL, capture_output=True, check=True, timeout=20)
    pin = digest(ssl.PEM_cert_to_DER_cert(leaf.read_text()))
    directory = root / "versions" / pin
    directory.mkdir(mode=0o700)
    leaf.rename(directory / "listener.pem")
    leaf_key.rename(directory / "listener.key")
    return pin, certificate


def available_port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


def rehearsal(root, dll, full_worker):
    count = 0
    state = root / "credential-epoch.json"
    approval = root / "approval.json"
    proof = root / "proof.json"
    plan = root / "probe-approval.json"
    state_dir = root / "worker"
    state_dir.mkdir(mode=0o700)
    versions = root / "versions"
    versions.mkdir(mode=0o700)
    port = available_port()
    prior, prior_trust = generate(root, "first-ca")
    replacement, replace_trust = generate(root, "second-ca")

    def check(label, condition):
        nonlocal count
        assert condition, label
        count += 1
        print("PASS " + label)

    def epoch(operation, generation, selected, observation=None, status=0, *, in_process=False, **listener):
        artifacts = {"management-tls": selected}
        proof_pin = None
        if observation is not None:
            receipt = {"artifact": selected, "observation": observation,
                       "checks": {"oldListenerStopped": True, "oldPeerDenied": True,
                                  "newChainHostnameAndEndpointVerified": True}}
            proof_pin = write(proof, {"version": 1, "generation": generation, "backends": {"management-tls": receipt}})
        pin = write(approval, {"version": 1, "operation": operation, "generation": generation, "artifacts": artifacts,
                               "prior": digest(state.read_bytes()) if state.exists() else None, "proof": proof_pin,
                               **listener})
        if in_process:
            return cutover.epoch.operate(argparse.Namespace(operation=operation, root=root, approval=approval,
                                                            approval_sha256=pin, proof=proof if proof_pin else None))
        args = ["--proof", proof] if proof_pin is not None else []
        result = subprocess.run([sys.executable, "-I", "-B", RECOVERY / "credential-epoch.py", operation,
                                 "--root", root, "--approval", approval, "--approval-sha256", pin, *args],
                                capture_output=True, text=True, timeout=10)
        assert result.returncode == status, (operation, result.stdout, result.stderr)

    def prepare(direction, old_trust=prior_trust, next_trust=replace_trust):
        return write(plan, {"version": 1, "operation": "management-tls-cutover", "direction": direction,
                            "epoch": digest(state.read_bytes()), "priorTrust": digest(old_trust.read_bytes()),
                            "nextTrust": digest(next_trust.read_bytes())})

    def observe(pin, status=0, old_trust=prior_trust, next_trust=replace_trust):
        result = subprocess.run([sys.executable, "-I", "-B", RECOVERY / "management-tls-cutover.py",
                                 "--root", root, "--approval", plan, "--approval-sha256", pin,
                                 "--prior-trust", old_trust, "--next-trust", next_trust],
                                capture_output=True, text=True, timeout=12)
        assert result.returncode == status, (result.stdout, result.stderr)
        if status == 0:
            return result.stdout.split()[-1]
        return None

    def worker():
        env = {key: value for key, value in os.environ.items()
               if not key.startswith(("ORCHESTRIX_", "ASPNETCORE_", "ConnectionStrings__"))}
        config = {"PORT": port, "STATE_DIR": state_dir, "CREDENTIAL_BACKEND": "environment",
                  "READ_TOKEN": "a" * 64, "SUBMIT_TOKEN": "b" * 64, "TLS_VERSIONS": versions,
                  "CREDENTIAL_EPOCH_FILE": state, "CREDENTIAL_EPOCH_SHA256": digest(state.read_bytes())}
        env.update({"ORCHESTRIX_MANAGEMENT_" + key: str(value) for key, value in config.items()})
        command = ["dotnet", dll, "manage"] if full_worker else ["dotnet", dll]
        return subprocess.Popen(command, env=env, stdin=subprocess.DEVNULL,
                                stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)

    def status(trust):
        peer = http.client.HTTPSConnection("127.0.0.1", port, timeout=0.5,
                                           context=ssl.create_default_context(cafile=trust))
        try:
            peer.request("GET", "/health/live")
            return peer.getresponse().status
        finally:
            peer.close()

    def reaches_selected_listener(trust):
        if full_worker:
            return status(trust) == 200
        with socket.create_connection(("127.0.0.1", port), timeout=0.5):
            return True

    def ready(process, trust):
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            if process.poll() is not None:
                raise AssertionError(process.stderr.read().decode())
            try:
                if reaches_selected_listener(trust):
                    return True
            except OSError:
                time.sleep(0.05)
        return False

    def rejects(trust):
        try:
            status(trust)
        except ssl.SSLCertVerificationError:
            return True
        return False

    workers = []
    try:
        configuration = {"port": port, "minimumTls": "1.2", "versions": str(versions)}
        epoch("initialize", 1, prior, "1" * 64, managementListener=configuration)
        old = worker()
        workers.append(old)
        check("old listener is bound under the production lease", ready(old, prior_trust))
        if full_worker:
            check("stock old listener rejects the replacement trust", rejects(replace_trust))
        os.kill(old.pid, signal.SIGSTOP)
        try:
            epoch("fence", 2, replacement)
            pin = prepare("activate")
            observe(pin, status=1)
            journal = root / "credential-2-management-tls-activate.json"
            check("physical listener ownership keeps the exact cutover pending",
                  json.loads(journal.read_text())["confirmed"] is False)
        finally:
            os.kill(old.pid, signal.SIGCONT)
        check("old listener drains after fence", old.wait(timeout=10) == 0)
        with socket.socket() as other:
            other.bind(("127.0.0.1", port))
            other.listen()
            observe(pin, status=1)
        check("foreign listener occupancy prevents acknowledgement", json.loads(journal.read_text())["confirmed"] is False)
        epoch("activate", 2, replacement, digest(journal.read_bytes()), status=1)
        check("coordinator refuses an unconfirmed observation even with all external checks true",
              json.loads(state.read_text())["phase"] == "fenced")

        real_write = cutover.rotation.write_json

        def interrupted(path, value):
            if path == journal and value["confirmed"]:
                raise OSError("synthetic interruption between network observation and durable acknowledgement")
            real_write(path, value)

        cutover.rotation.write_json = interrupted
        try:
            try:
                cutover.operate(root, plan, pin, prior_trust, replace_trust)
            except OSError as error:
                assert "synthetic interruption" in str(error), error
            else:
                raise AssertionError("expected a lost acknowledgement")
        finally:
            cutover.rotation.write_json = real_write
        check("unacknowledged physical probe stays pending", json.loads(journal.read_text())["confirmed"] is False)

        receipt = observe(pin)
        check("exact retry completes an actual loopback observation", receipt == digest(journal.read_bytes()))
        check("completed retry preserves the exact receipt", observe(pin) == receipt)
        epoch("activate", 2, replacement, "2" * 64, status=1)
        check("coordinator rejects a substituted observation", json.loads(state.read_text())["phase"] == "fenced")
        def lost_marker(path, value):
            if path == state and value["phase"] == "active":
                raise OSError("synthetic interruption before active marker replacement")
            real_write(path, value)

        cutover.rotation.write_json = lost_marker
        try:
            try:
                epoch("activate", 2, replacement, receipt, in_process=True)
            except OSError as error:
                assert "synthetic interruption" in str(error), error
            else:
                raise AssertionError("expected interrupted marker replacement")
        finally:
            cutover.rotation.write_json = real_write
        check("interrupted active publication retains its exact terminal checkpoint",
              (root / "credential-2-active.json").exists() and json.loads(state.read_text())["phase"] == "fenced")
        reverse_pin = prepare("rollback")
        observe(reverse_pin, status=1)
        check("rollback cannot strand a committed forward publication",
              not (root / "credential-2-management-tls-rollback.json").exists())
        epoch("activate", 2, replacement, receipt)
        new = worker()
        workers.append(new)
        check("replacement process acquires the lease after approved activation", ready(new, replace_trust))
        if full_worker:
            check("stock replacement listener rejects former trust", rejects(prior_trust))

        epoch("fence", 3, prior)
        check("replacement process is physically retired before rollback", new.wait(timeout=10) == 0)
        forward_pin = prepare("activate", replace_trust, prior_trust)
        forward_receipt = observe(forward_pin, old_trust=replace_trust, next_trust=prior_trust)
        reverse_pin = prepare("rollback", replace_trust, prior_trust)
        reverse_receipt = observe(reverse_pin, old_trust=replace_trust, next_trust=prior_trust)
        epoch("activate", 3, prior, forward_receipt, status=1)
        check("confirmed rollback permanently supersedes forward publication", json.loads(state.read_text())["phase"] == "fenced")
        epoch("rollback", 3, replacement, reverse_receipt)
        recovered = worker()
        workers.append(recovered)
        check("rollback starts a new process in a fresh epoch",
              ready(recovered, replace_trust) and json.loads(state.read_text())["generation"] == 3)
        if full_worker:
            check("stock rollback listener rejects the superseded trust", rejects(prior_trust))

        epoch("fence", 4, prior)
        assert recovered.wait(timeout=10) == 0
        mixed_trust = root / "mixed-ca.pem"
        mixed_trust.write_bytes(replace_trust.read_bytes() + prior_trust.read_bytes())
        mixed_pin = prepare("activate", replace_trust, prior_trust)
        observe(mixed_pin, status=1, old_trust=mixed_trust, next_trust=prior_trust)
        check("substituted client trust cannot complete the exact plan",
              json.loads((root / "credential-4-management-tls-activate.json").read_text())["confirmed"] is False)

        reverse_mixed_pin = prepare("rollback", replace_trust, mixed_trust)
        observe(reverse_mixed_pin, status=1, old_trust=replace_trust, next_trust=mixed_trust)
        check("rollback cannot replace the original pending trust pair",
              not (root / "credential-4-management-tls-rollback.json").exists())

        mixed_pin = prepare("activate", replace_trust, prior_trust)
        epoch("activate", 4, prior, observe(mixed_pin, old_trust=replace_trust, next_trust=prior_trust))
        epoch("fence", 5, replacement)
        overlap_pin = prepare("activate", mixed_trust, replace_trust)
        observe(overlap_pin, status=1, old_trust=mixed_trust, next_trust=replace_trust)
        check("the real TLS probe refuses a leaf still trusted by the superseded client",
              json.loads((root / "credential-5-management-tls-activate.json").read_text())["confirmed"] is False)
    finally:
        for process in workers:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=10)
            process.stderr.close()
    mode = "stock Worker HTTPS" if full_worker else "production lease with synthetic TCP listener"
    print(f"Management TLS cutover checks ({mode}): {count} passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path)
    parser.add_argument("--full-worker", action="store_true", help="exercise installed Worker PEM and HTTPS support")
    args = parser.parse_args()
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="ox-management-tls-") as directory:
        rehearsal(Path(directory).resolve(), args.dll.resolve(strict=True), args.full_worker)
