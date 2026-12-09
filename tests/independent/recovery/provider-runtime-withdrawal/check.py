"""Exercise the stock gateway and credential coordinator against a disposable HTTPS issuer."""
import contextlib
from concurrent.futures import ThreadPoolExecutor
import hashlib
import http.client
import http.server
import importlib.util
import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading
from types import SimpleNamespace
from unittest.mock import patch
import uuid

REPO = Path(__file__).resolve().parents[4]
COORDINATOR = REPO / "deploy/recovery/credential-epoch.py"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encoded(value):
    return (json.dumps(value, sort_keys=True, separators=(",", ":")) + "\n").encode()


class SyntheticIssuer(http.server.ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, root, old, replacement):
        super().__init__(("127.0.0.1", 0), Request)
        self._secret = old
        self.replacement = replacement
        self.send_count = 0
        self.sync = threading.Lock()
        self.hold_dispatch = False
        self.dispatch_entered = threading.Event()
        self.release_dispatch = threading.Event()
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.minimum_version = ssl.TLSVersion.TLSv1_3
        tls.set_alpn_protocols(["http/1.1"])
        tls.load_cert_chain(root / "leaf.pem", root / "leaf.key")
        self.socket = tls.wrap_socket(self.socket, server_side=True)

    def authenticate(self, value):
        with self.sync:
            self.send_count += 1
            return value == "Bearer " + self._secret

    def withdraw_old(self):
        with self.sync:
            self._secret = self.replacement


class Request(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, _format, *_args):
        pass

    def respond(self, status, payload=b""):
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)

    def do_GET(self):
        if self.path != "/observe":
            return self.respond(404)
        return self.respond(204 if self.server.authenticate(self.headers.get("Authorization")) else 401)

    def do_POST(self):
        if self.path != "/v1/dispatch":
            return self.respond(404)
        length = int(self.headers.get("Content-Length", "0"))
        if not 0 < length < 8192:
            return self.respond(400)
        body = self.rfile.read(length)
        if not self.server.authenticate(self.headers.get("Authorization")):
            return self.respond(401)
        if self.server.hold_dispatch:
            self.server.dispatch_entered.set()
            if not self.server.release_dispatch.wait(timeout=5):
                return self.respond(503)
        request = json.loads(body)
        assert request["funding"] == "local" and request["maximumUsd"] == 0
        self.respond(200, encoded({
            "version": request["version"], "dispatch": request["scope"]["dispatch"],
            "requestSha256": digest(body).upper(), "model": request["model"], "funding": "local",
            "priceVersion": request["priceVersion"], "currency": "USD", "actualUsd": 0,
            "text": "synthetic response", "inputTokens": 1, "cachedInputTokens": 0,
            "outputTokens": 1, "cacheWriteInputTokens": None, "reasoningOutputTokens": None,
        }))


def create_certificates(root):
    openssl = shutil.which("openssl")
    assert openssl
    def run(*args):
        return subprocess.run([openssl, *args], cwd=root, check=True, capture_output=True, timeout=10)
    (root / "leaf.cnf").write_text(
        "basicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature\n"
        "subjectKeyIdentifier=hash\nauthorityKeyIdentifier=keyid,issuer\n"
        "subjectAltName=IP:127.0.0.1\nextendedKeyUsage=serverAuth\n"
    )
    run("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=synthetic-root",
        "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign",
        "-addext", "subjectKeyIdentifier=hash", "-keyout", "root.key", "-out", "root.pem")
    run("req", "-new", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=127.0.0.1",
        "-keyout", "leaf.key", "-out", "leaf.csr")
    run("x509", "-req", "-in", "leaf.csr", "-CA", "root.pem", "-CAkey", "root.key",
        "-CAcreateserial", "-out", "leaf.pem", "-days", "1", "-extfile", "leaf.cnf")
    run("x509", "-in", "root.pem", "-outform", "der", "-out", "root.der")
    return digest(run("x509", "-in", "leaf.pem", "-outform", "der").stdout).upper()


@contextlib.contextmanager
def stock_gateway(dll, root, marker, manifest):
    with subprocess.Popen(
        ["dotnet", str(dll), "run", str(root), str(marker), digest(marker.read_bytes()), str(manifest)],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
    ) as process:
        try:
            assert process.stdout.readline().strip() == "ready"

            def observe():
                process.stdin.write("observe\n")
                process.stdin.flush()
                return process.stdout.readline().strip()

            yield observe
        finally:
            process.stdin.close()
            try:
                assert process.wait(timeout=10) == 0
            except subprocess.TimeoutExpired:
                process.kill()
                raise


def exercise(root, runtime, worker, issuer, certificate, old, replacement):
    marker = root / "credential-epoch.json"
    endpoint = f"https://127.0.0.1:{issuer.server_port}/v1/dispatch"
    policy = "hybrid-required" if os.environ.get("ORCHESTRIX_HYBRID_CURL_LIBRARY") else "tls13"
    qualification = ["dotnet", str(runtime), "qualify", str(root), endpoint, certificate, str(root / "root.der"), policy]
    subprocess.run(qualification, check=True, capture_output=True, timeout=15)

    def stage(secret, provider="fixture"):
        version = str(uuid.uuid4())
        selected_binding = "ORCHESTRIX_GATEWAY_TOKEN_" + digest(f"{provider}\n{endpoint}\n{certificate}".encode()).upper()
        result = subprocess.run(["dotnet", str(worker), "provider-credential-version", "stage", str(root), version],
                                input=encoded({"endpoint": endpoint, "certificateSha256": certificate,
                                               "provider": provider, "token": secret}),
                                check=True, capture_output=True, timeout=15)
        manifest = root / (version + ".json")
        manifest.write_bytes(encoded({"version": 1, "routes": [{"provider": provider, "model": "fixture-model",
            "binding": selected_binding, "credentialVersion": version, "commitment": result.stdout.decode().strip()}]}))
        return manifest, digest(manifest.read_bytes()), version

    def observe(secret):
        trust = ssl.create_default_context(cafile=str(root / "root.pem"))
        trust.minimum_version = ssl.TLSVersion.TLSv1_3
        with contextlib.closing(http.client.HTTPSConnection("127.0.0.1", issuer.server_port, context=trust, timeout=5)) as peer:
            peer.connect()
            assert digest(peer.sock.getpeercert(binary_form=True)).upper() == certificate
            peer.request("GET", "/observe", headers={"Authorization": "Bearer " + secret})
            response = peer.getresponse()
            response.read()
            return response.status

    def approved(operation, generation, artifact, *, observed=None, retirement=None, upstream=None, epoch_root=root):
        proof_path = epoch_root / f"{operation}-{generation}-proof.json"
        if observed is not None:
            checks = {"oldActivationFenced": True, "oldRuntimeDrained": observed,
                      "newScopedCredentialVerified": True}
            if upstream is not None:
                checks["oldUpstreamCredentialDenied"] = upstream
            proof_path.write_bytes(encoded({"version": 1, "generation": generation, "backends": {"provider": {
                "artifact": artifact, "observation": digest(encoded({"generation": generation, "checks": checks})),
                "checks": checks}}}))
        approval_path = epoch_root / f"{operation}-{generation}-approval.json"
        current = epoch_root / "credential-epoch.json"
        approval = {"version": 1, "generation": generation, "operation": operation,
            "prior": digest(current.read_bytes()) if current.exists() else None, "artifacts": {"provider": artifact},
            "proof": digest(proof_path.read_bytes()) if observed is not None else None}
        if retirement is not None:
            approval["providerRetirement"] = retirement
        approval_path.write_bytes(encoded(approval))
        return SimpleNamespace(operation=operation, root=epoch_root, approval=approval_path,
            approval_sha256=digest(approval_path.read_bytes()), proof=proof_path if observed is not None else None)

    def apply(args, expected=0):
        command = [sys.executable, "-I", "-B", str(COORDINATOR), args.operation, "--root", str(args.root),
                   "--approval", str(args.approval), "--approval-sha256", args.approval_sha256]
        if args.proof:
            command.extend(["--proof", str(args.proof)])
        assert subprocess.run(command, capture_output=True, timeout=10).returncode == expected

    passes = 0

    def check(ok, text):
        nonlocal passes
        assert ok, text
        passes += 1
        print("PASS " + text)

    old_file, old_pin, old_version = stage(old)
    new_file, new_pin, new_version = stage(replacement)
    retirement = {"version": 1, "custody": str(root), "credentialVersion": old_version,
                  "previousInventory": str(old_file), "replacementInventory": str(new_file)}
    old_envelope = root / (uuid.UUID(old_version).hex + ".cred")
    tombstone = old_envelope.with_suffix(".retired")
    original_envelope = digest(old_envelope.read_bytes())
    module_spec = importlib.util.spec_from_file_location("fixture_epoch_coordinator", COORDINATOR)
    coordinator = importlib.util.module_from_spec(module_spec)
    module_spec.loader.exec_module(coordinator)
    check(observe(old) == 204 and observe(replacement) == 401, "original upstream bearer alone is authorized on pinned TLS")
    apply(approved("initialize", 1, old_pin, observed=True))
    original_marker = marker.read_bytes()
    with stock_gateway(runtime, root, marker, old_file) as previous:
        baseline_status = previous()
        check(baseline_status == "Succeeded", "stock gateway sends the original admitted synthetic request over TLS 1.3"
              + (f" (status {baseline_status}, wire requests {issuer.send_count})" if baseline_status != "Succeeded" else ""))
        apply(approved("fence", 2, new_pin, retirement=retirement | {"credentialVersion": new_version}), expected=1)
        check(json.loads(marker.read_bytes())["phase"] == "active" and not tombstone.exists(),
              "an unrelated withdrawal cannot change the existing runtime or custody")
        empty = root / "empty-custody"
        empty.mkdir(mode=0o700)
        apply(approved("fence", 2, new_pin, retirement=retirement | {"custody": str(empty)}), expected=1)
        check(marker.read_bytes() == original_marker, "custody must hold both exact approved envelopes before fencing")
        fence = approved("fence", 2, new_pin, retirement=retirement)
        with ThreadPoolExecutor(max_workers=1) as outstanding:
            issuer.hold_dispatch = True
            in_flight = outstanding.submit(previous)
            try:
                assert issuer.dispatch_entered.wait(timeout=5), "stock dispatch did not reach the TLS peer"
                apply(fence, expected=1)
                still_active = marker.read_bytes() == original_marker and not tombstone.exists()
            finally:
                issuer.release_dispatch.set()
                issuer.hold_dispatch = False
            check(still_active and in_flight.result(timeout=7) == "Succeeded",
                  "the exclusive fence waits for actual in-flight gateway transport to drain")
        with patch.object(coordinator, "retain_provider_tombstone", side_effect=OSError("synthetic loss after fence")):
            try:
                coordinator.operate(fence)
            except OSError:
                pass
            else:
                raise AssertionError("retirement interruption was not observed")
        check(json.loads(marker.read_bytes())["phase"] == "fenced" and not tombstone.exists(),
              "interruption after fencing cannot admit the old provider or skip local retirement")
        apply(approved("activate", 2, new_pin, observed=True, upstream=True), expected=1)
        send_count = issuer.send_count
        check(previous() not in ("Succeeded", "AuthenticationUnavailable") and issuer.send_count == send_count,
              "fenced running adapter cannot send the previous bearer")
        apply(fence)
        check(tombstone.exists() and digest(old_envelope.read_bytes()) == original_envelope and observe(old) == 204,
              "exact fence replay retires local custody without changing retained bytes or upstream authority")
        inspection = subprocess.run(["dotnet", str(worker), "provider-credential-version", "inspect", str(root), old_version],
                                    capture_output=True, timeout=10)
        check(inspection.returncode == 2, "stock credential custody refuses the locally retired version")
        issuer.withdraw_old()
        check(observe(old) == 401 and observe(replacement) == 204, "independent upstream HTTPS authentication denies the withdrawn bearer")
        apply(approved("activate", 2, new_pin, observed=True, upstream=False), expected=1)
        apply(approved("rollback", 2, old_pin, observed=True, upstream=True), expected=1)
        check(json.loads(marker.read_bytes())["phase"] == "fenced",
              "false upstream evidence and a return to the retired credential leave runtime fenced")

        activation = approved("activate", 2, new_pin, observed=True, upstream=True)
        write = coordinator.rotation.write_json

        def before_marker(path, state):
            if path == marker:
                raise OSError("synthetic interruption after durable checkpoint")
            return write(path, state)

        coordinator.rotation.write_json = before_marker
        try:
            coordinator.operate(activation)
        except OSError:
            pass
        else:
            raise AssertionError("terminal interruption was not observed")
        checkpoint = root / "credential-2-active.json"
        terminal = checkpoint.read_bytes()
        check(json.loads(marker.read_bytes())["phase"] == "fenced" and json.loads(terminal)["artifacts"]["provider"] == new_pin,
              "terminal checkpoint survives loss before marker publication")
        apply(activation)
        apply(activation)
        check(marker.read_bytes() == terminal and checkpoint.read_bytes() == terminal and
              json.loads(terminal)["retiredProviderVersions"] == [old_version],
              "exact terminal replay preserves the selected credential and the approved retirement floor")
        send_count = issuer.send_count
        with stock_gateway(runtime, root, marker, new_file) as selected:
            check(selected() == "Succeeded" and issuer.send_count == send_count + 1,
                  "replacement stock gateway completes the bound request with the new bearer")
            rejected = retirement | {"credentialVersion": new_version, "previousInventory": str(new_file),
                                     "replacementInventory": str(old_file)}
            retained = tombstone.with_suffix(".fixture-retained")
            tombstone.rename(retained)
            try:
                apply(approved("fence", 3, old_pin, retirement=rejected), expected=1)
                new_tombstone = root / (uuid.UUID(new_version).hex + ".retired")
                check(marker.read_bytes() == terminal and not new_tombstone.exists() and selected() == "Succeeded",
                      "A to B to A is refused by the carried floor before fencing or retiring the current credential")
            finally:
                retained.rename(tombstone)
        send_count = issuer.send_count
        check(previous() not in ("Succeeded", "AuthenticationUnavailable") and issuer.send_count == send_count,
              "the fenced previous runtime cannot send again after replacement starts")
        check(observe(old) == 401, "recovery preserves independent upstream withdrawal")
        restored = root / "restored"
        restored.mkdir(mode=0o700)
        shutil.copyfile(old_envelope, restored / old_envelope.name)
        (restored / "rotation.lock").touch(mode=0o600)
        restored_marker = restored / "credential-epoch.json"

        def inspect_restored():
            return subprocess.run(["dotnet", str(worker), "provider-credential-version", "verify-active", str(restored),
                str(restored_marker), digest(restored_marker.read_bytes()), str(old_file), "fixture", old_version],
                capture_output=True, timeout=10).returncode

        restored_marker.write_bytes(original_marker)
        check(inspect_restored() == 0, "independent fixture verifies the retained envelope with its original selection")
        restored_marker.write_bytes(encoded(json.loads(terminal) | {"artifacts": {"provider": old_pin}}))
        check(inspect_restored() == 2, "retained original envelope cannot be reopened under the approved retirement floor")

    local_manifest, local_pin, local_version = stage(uuid.uuid4().hex)
    local_tombstone = root / (uuid.UUID(local_version).hex + ".retired")
    local_tombstone.write_bytes(encoded({"version": 1, "epoch": digest(terminal), "credentialVersion": local_version,
                                        "previousInventory": local_pin, "replacementInventory": new_pin}))
    local_plan = retirement | {"credentialVersion": new_version, "previousInventory": str(new_file),
                               "replacementInventory": str(local_manifest)}
    apply(approved("fence", 3, local_pin, retirement=local_plan), expected=1)
    check(marker.read_bytes() == terminal and not new_tombstone.exists(),
          "a retired local replacement is refused even when its UUID is absent from the active floor")

    alternate, alternate_pin, alternate_version = stage(uuid.uuid4().hex, provider="alternate")
    unaffected_tombstone = root / (uuid.UUID(alternate_version).hex + ".retired")
    unaffected_tombstone.write_bytes(encoded({"version": 1, "epoch": digest(terminal), "credentialVersion": alternate_version,
                                              "previousInventory": alternate_pin, "replacementInventory": new_pin}))
    unretired, _, _ = stage(uuid.uuid4().hex)
    for candidate, name in [(new_file, "previous-multiple"), (unretired, "replacement-multiple")]:
        manifest = root / (name + ".json")
        manifest.write_bytes(encoded({"version": 1, "routes": json.loads(candidate.read_bytes())["routes"] +
                                                   json.loads(alternate.read_bytes())["routes"]}))
    former_multiple = root / "previous-multiple.json"
    selected_multiple = root / "replacement-multiple.json"
    separate = root / "independent-epoch"
    separate.mkdir(mode=0o700)
    apply(approved("initialize", 1, digest(former_multiple.read_bytes()), observed=True, epoch_root=separate))
    original_multiple = (separate / "credential-epoch.json").read_bytes()
    plan = retirement | {"credentialVersion": new_version, "previousInventory": str(former_multiple),
                         "replacementInventory": str(selected_multiple)}
    apply(approved("fence", 2, digest(selected_multiple.read_bytes()), retirement=plan, epoch_root=separate), expected=1)
    check((separate / "credential-epoch.json").read_bytes() == original_multiple and not new_tombstone.exists(),
          "a tombstone on an otherwise unchanged route prevents publication of the fence")
    print(f"Stock provider withdrawal checks: {passes} passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="provider-runtime-withdrawal-") as directory:
        root = Path(directory).resolve()
        certificate = create_certificates(root)
        old, replacement = uuid.uuid4().hex, uuid.uuid4().hex
        with SyntheticIssuer(root, old, replacement) as issuer:
            thread = threading.Thread(target=issuer.serve_forever, daemon=True)
            thread.start()
            try:
                exercise(root, Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), issuer, certificate, old, replacement)
            finally:
                issuer.shutdown()
                thread.join(timeout=10)
