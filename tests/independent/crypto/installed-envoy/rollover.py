"""Rollover of the exact Worker ingress trust used by the qualified Envoy process."""
from contextlib import closing, contextmanager, ExitStack
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import re
import socket
import ssl
import subprocess
import sys
import tempfile
import time
from types import SimpleNamespace
from unittest.mock import patch
import uuid


def digest(data):
    return hashlib.sha256(data).hexdigest()


def load_coordinator(stock):
    path = stock.ROOT / "deploy/recovery/credential-epoch.py"
    spec = importlib.util.spec_from_file_location("installed_ingress_coordinator", path)
    coordinator = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(coordinator)
    return coordinator


def examine(options, receipt, stock):
    def check(condition, name):
        if not condition:
            raise AssertionError(name)
        receipt["passed"].append(name)

    with tempfile.TemporaryDirectory(prefix="orchestrix-ingress-rollover-") as temporary:
        root = Path(temporary).resolve()
        envoy = stock.prepare_binary(options.envoy, root)
        openssl, dotnet = stock.tool("openssl"), stock.tool("dotnet")
        if b"X25519MLKEM768" not in stock.run([openssl, "list", "-tls-groups"]).stdout:
            raise stock.Missing("OpenSSL TLS client lacks X25519MLKEM768")
        stock.run([dotnet, "build", "-m:1", "--nologo", "-c", "Release", stock.HERE / "IngressReceiver.csproj"], cwd=stock.ROOT)
        receiver = stock.HERE / "bin/Release/net10.0/Orchestrix.Workflows.Tests.dll"
        authority = root / "authority"
        state = root / "worker-state"
        versions = root / "trust-versions"
        for path in (authority, state, versions):
            path.mkdir(mode=0o700)
        marker = authority / "credential-epoch.json"
        coordinator = load_coordinator(stock)
        public, hop, service = stock.port(), stock.port(), stock.port()
        if len({public, hop, service}) != 3:
            raise RuntimeError("Distinct fixture ports unavailable")
        for name in ("former", "replacement"):
            (root / name).mkdir(mode=0o700)
            stock.certificate_material(root / name, openssl)

        def pin(directory):
            pins = [digest(stock.run([openssl, "x509", "-in", directory / name, "-outform", "DER"]).stdout)
                    for name in ("hop-root.pem", "hop-client-chain.pem")]
            descriptor = ("orchestrix-ingress-trust-v1\n" + "\n".join(pins) + "\n").encode("ascii")
            artifact = digest(descriptor)
            selected = versions / artifact
            selected.mkdir(mode=0o700)
            (selected / "trust.txt").write_bytes(descriptor)
            (selected / "root.pem").write_bytes((directory / "hop-root.pem").read_bytes())
            return artifact

        former, selected = root / "former", root / "replacement"
        former_pin, selected_pin = pin(former), pin(selected)

        def approval(operation, generation, artifact, verified=None):
            plan = authority / f"{generation}-{operation}.json"
            proof = None
            if verified is not None:
                proof = authority / f"{generation}-{operation}-proof.json"
                checks = {key: True for key in coordinator.CHECKS["ingress-trust"]}
                observed = digest(coordinator.rotation.encoded({"artifact": artifact, "observations": verified}))
                coordinator.rotation.write_json(proof, {"version": 1, "generation": generation, "backends": {
                    "ingress-trust": {"artifact": artifact, "observation": observed, "checks": checks}}})
            coordinator.rotation.write_json(plan, {"version": 1, "operation": operation, "generation": generation,
                "prior": digest(marker.read_bytes()) if marker.exists() else None, "artifacts": {"ingress-trust": artifact},
                "proof": digest(proof.read_bytes()) if proof else None})
            return SimpleNamespace(operation=operation, root=authority, approval=plan,
                                   approval_sha256=digest(plan.read_bytes()), proof=proof)

        def apply(plan):
            command = [sys.executable, "-I", "-B", str(stock.ROOT / "deploy/recovery/credential-epoch.py"),
                       plan.operation, "--root", plan.root, "--approval", plan.approval,
                       "--approval-sha256", plan.approval_sha256]
            if plan.proof is not None:
                command.extend(["--proof", plan.proof])
            stock.run(command)

        def wait_until(up, process, label):
            until = time.monotonic() + 12
            while not up():
                if process.poll() is not None or time.monotonic() > until:
                    raise RuntimeError(label)
                time.sleep(.05)

        def listening(port):
            try:
                with socket.create_connection(("127.0.0.1", port), timeout=.2):
                    return True
            except OSError:
                return False

        @contextmanager
        def composed(directory, active_marker):
            with ExitStack() as owned:
                ready = directory / "receiver.ready"
                ready.unlink(missing_ok=True)
                env = {**os.environ, "ORCHESTRIX_MANAGEMENT_INGRESS_VERSIONS": str(versions)}
                env.pop("ORCHESTRIX_MANAGEMENT_INGRESS_ROOT_PEM", None)
                env.pop("ORCHESTRIX_MANAGEMENT_INGRESS_CLIENT_SHA256", None)
                process = subprocess.Popen([dotnet, receiver, directory, str(hop), str(service), state,
                                            active_marker, digest(active_marker.read_bytes())], cwd=directory, env=env,
                                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                owned.callback(stock.stop, process)
                wait_until(ready.is_file, process, "Epoch-backed Worker ingress did not start")
                config = (stock.ROOT / "deploy/management/envoy-hybrid.yaml").read_text()
                config = re.sub(r"/etc/orchestrix/ingress/|9443|8444|8443", lambda match: {
                    "/etc/orchestrix/ingress/": str(directory) + "/", "9443": str(public), "8444": str(hop),
                    "8443": str(service)}[match[0]], config)
                path = directory / "exact-envoy.yaml"
                path.write_text(config)
                stock.run([envoy, "--mode", "validate", "-c", path])
                forwarder = subprocess.Popen([envoy, "-c", path, "--concurrency", "1", "--base-id", str(os.getpid())],
                                             cwd=directory, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                owned.callback(stock.stop, forwarder)
                wait_until(lambda: listening(public), forwarder, "Verified Envoy ingress did not bind")
                yield process, forwarder

        @contextmanager
        def open_hop(worker, client):
            tls = ssl.create_default_context(cafile=str(worker / "worker-root.pem"))
            tls.minimum_version = ssl.TLSVersion.TLSv1_3
            tls.load_cert_chain(client / "hop-client-chain.pem", client / "hop-client-key.pem")
            with closing(http.client.HTTPSConnection("127.0.0.1", hop, context=tls, timeout=5)) as connection:
                yield connection

        def private_request(connection):
            headers = dict(header.split(": ", 1) for header in stock.evidence(str(uuid.uuid4())))
            headers["Host"] = f"127.0.0.1:{service}"
            connection.request("GET", stock.TARGET, headers=headers)
            response = connection.getresponse()
            return response.status, response.read(512)

        def forwarded(directory):
            offered = str(uuid.uuid4())
            supplied = stock.evidence(offered) + [f"X-Request-ID: {offered}"]
            supplied[1] = "x-orchestrix-ingress-group: untrusted"
            result = stock.handshake(directory, openssl, public, public, "X25519MLKEM768", "public", supplied)
            match = re.search(rb"accepted [0-9]+ ([a-f0-9-]{36})", result.stdout)
            return (b"TLSv1.3" in result.stderr and b"X25519MLKEM768" in result.stderr and
                    b"HTTP/1.1 200" in result.stdout and match is not None and match[1].decode() != offered)

        def wrong_hop_refused(directory, other):
            with open_hop(directory, other) as wrong:
                try:
                    status, body = private_request(wrong)
                except (ssl.SSLError, ConnectionResetError, http.client.RemoteDisconnected):
                    return True
                return status == 403 and b"accepted " not in body

        def probe(directory, artifact, other, generation):
            # The candidate uses a separate disposable epoch. The actual authority remains fenced.
            isolated = root / "observation-epoch.json"
            coordinator.rotation.write_json(isolated, {"version": 1, "generation": generation, "phase": "active",
                                                       "artifacts": {"ingress-trust": artifact}})
            with composed(directory, isolated):
                check(forwarded(directory), f"observed {directory.name} exact TLS group and request-bound Envoy handoff")
                denied = stock.handshake(other, openssl, public, public, "X25519MLKEM768", "public", [])
                check(denied.returncode != 0 and b"certificate verify failed" in denied.stderr.lower() and
                      b"HTTP/1.1" not in denied.stdout, f"{directory.name} refuses the other public issuer")
                check(wrong_hop_refused(directory, other), f"{directory.name} Worker refuses the other exact hop client")
            check(not listening(public) and not listening(hop), f"{directory.name} observation releases both listeners")
            return receipt["passed"][-4:]

        initial = probe(former, former_pin, selected, 1)
        apply(approval("initialize", 1, former_pin, initial))
        with open_hop(former, former) as held:
            with composed(former, marker) as previous:
                check(private_request(held)[0] == 200 and forwarded(former), "initial approved epoch uses the original composed trust")
                original_socket = held.sock
                apply(approval("fence", 2, selected_pin))
                denied, body = private_request(held)
                check(original_socket is not None and held.sock is original_socket and denied == 503 and b"accepted " not in body,
                      "an already-authenticated former hop releases no private response after fencing")
            try:
                drained_socket = original_socket.recv(1) == b""
            except (ConnectionResetError, ssl.SSLEOFError):
                drained_socket = True
            check(drained_socket and all(process.poll() is not None for process in previous) and
                  not listening(public) and not listening(hop),
                  "the former socket closes, both processes exit and their listeners drain")
        drained = receipt["passed"][-1]
        uncommitted = [drained, *probe(former, former_pin, selected, 2)]
        apply(approval("rollback", 2, former_pin, uncommitted))
        with composed(former, marker) as restored:
            check(forwarded(former), "approved rollback restores the former exact composed trust")
            apply(approval("fence", 3, selected_pin))
        check(all(process.poll() is not None for process in restored) and not listening(public) and not listening(hop),
              "restored forwarder and Worker drain after the next fence")

        drained = receipt["passed"][-1]
        observed = [drained, *probe(selected, selected_pin, former, 3)]
        activation = approval("activate", 3, selected_pin, observed)
        write_json = coordinator.rotation.write_json

        def interrupt(path, payload):
            if path == marker:
                raise OSError("synthetic interruption before publishing the active marker")
            return write_json(path, payload)

        with patch.object(coordinator.rotation, "write_json", side_effect=interrupt):
            try:
                coordinator.operate(activation)
            except OSError as error:
                if str(error) != "synthetic interruption before publishing the active marker":
                    raise
            else:
                raise AssertionError("terminal interruption was not exercised")
        checkpoint = authority / "credential-3-active.json"
        retained = checkpoint.read_bytes()
        check(json.loads(marker.read_bytes())["phase"] == "fenced" and
              json.loads(retained)["artifacts"]["ingress-trust"] == selected_pin,
              "loss after the terminal checkpoint leaves real ingress fenced")
        apply(activation)
        apply(activation)
        check(marker.read_bytes() == retained and checkpoint.read_bytes() == retained,
              "exact activation replay restores only the approved replacement marker")
        with composed(selected, marker):
            check(forwarded(selected), "replacement starts on the committed epoch and forwards the exact hybrid request")
            check(wrong_hop_refused(selected, former), "the committed replacement denies the original hop peer")
