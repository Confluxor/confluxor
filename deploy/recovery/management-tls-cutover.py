"""Observe a fenced POSIX management listener cutover using retained private versions."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import importlib.util
import os
from pathlib import Path
import socket
import ssl
import sys

spec = importlib.util.spec_from_file_location("credential_epoch", Path(__file__).with_name("credential-epoch.py"))
epoch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(epoch)
storage, rotation = epoch.storage, epoch.rotation

HOST = "127.0.0.1"
DEADLINE = 3


def read_custody(source, limit):
    value = source.read(limit + 1)
    if not 0 < len(value) <= limit:
        raise ValueError("TLS material exceeds its custody bound")
    return value


def server_context(versions, artifact, policy):
    directory = versions / artifact
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.minimum_version = policy
    context.options |= ssl.OP_NO_TICKET
    # Pass already checked descriptors. The native adapter must never reopen an
    # unchecked leaf or key by its original pathname.
    with (rotation.archive.private_input(directory / "listener.pem", single_link=True) as leaf,
          rotation.archive.private_input(directory / "listener.key", single_link=True) as key):
        pem = read_custody(leaf, 262144).decode("ascii")
        if pem.count("-----BEGIN CERTIFICATE-----") != 1 or not 0 < os.fstat(key.fileno()).st_size <= 65536:
            raise ValueError("expected one listener leaf and a bounded private key")
        rotation.archive.check_digest(hashlib.sha256(ssl.PEM_cert_to_DER_cert(pem)).hexdigest(), artifact)
        leaf.seek(0)
        context.load_cert_chain(f"/dev/fd/{leaf.fileno()}", f"/dev/fd/{key.fileno()}", password=lambda: "")
    return context


def client_context(path, pin, policy):
    with rotation.archive.private_input(path, single_link=True) as source:
        pem = read_custody(source, 262144)
    rotation.archive.check_digest(hashlib.sha256(pem).hexdigest(), pin)
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.minimum_version = policy
    context.load_verify_locations(cadata=pem.decode("ascii"))
    return context


def serve_connection(server, connection, reject):
    with connection:
        connection.settimeout(DEADLINE)
        try:
            with server.wrap_socket(connection, server_side=True) as secured:
                if not reject:
                    secured.sendall(b"\x01")
                    secured.unwrap().close()
        except ssl.SSLError:
            if not reject:
                raise


def observe_connection(client, connection, artifact, reject):
    with connection:
        connection.settimeout(DEADLINE)
        try:
            with client.wrap_socket(connection, server_hostname=HOST) as secured:
                if reject:
                    raise ValueError("former trust still admits the selected listener")
                rotation.archive.check_digest(hashlib.sha256(secured.getpeercert(binary_form=True)).hexdigest(), artifact)
                if secured.recv(1) != b"\x01":
                    raise ValueError("the TLS endpoint did not complete the verified exchange")
                secured.unwrap().close()
        except ssl.SSLCertVerificationError:
            if not reject:
                raise


def probe_contexts(listener, previous, selected, former_trust, selected_trust, former_artifact, selected_artifact):
    # First prove the negative control actually trusts the superseded artifact.
    # The superseded key never opens a listening socket.
    with ThreadPoolExecutor(max_workers=1) as worker:
        local_server, local_client = socket.socketpair()
        with local_server, local_client:
            served = worker.submit(serve_connection, previous, local_server, False)
            observe_connection(former_trust, local_client, former_artifact, False)
            served.result()

        def serve_loopback(reject):
            peer, _ = listener.accept()
            serve_connection(selected, peer, reject)

        for trust, reject in ((selected_trust, False), (former_trust, True)):
            served = worker.submit(serve_loopback, reject)
            with socket.create_connection((HOST, listener.getsockname()[1]), timeout=DEADLINE) as client:
                observe_connection(trust, client, selected_artifact, reject)
            served.result()


def probe(listener_config, former_artifact, selected_artifact, former_root, selected_root):
    policy = ssl.TLSVersion.TLSv1_3 if listener_config["minimumTls"] == "1.3" else ssl.TLSVersion.TLSv1_2
    versions = Path(listener_config["versions"])
    previous = server_context(versions, former_artifact, policy)
    selected = server_context(versions, selected_artifact, policy)
    former_trust = client_context(*former_root, policy)
    selected_trust = client_context(*selected_root, policy)
    # The lifetime lease rules out enrolled Worker sockets. A separate process
    # occupying the endpoint is also grounds for refusing the observation.
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.settimeout(DEADLINE)
        listener.bind((HOST, listener_config["port"]))
        listener.listen(1)
        probe_contexts(listener, previous, selected, former_trust, selected_trust, former_artifact, selected_artifact)


def operate(root, approval, pin, prior_trust, next_trust):
    with rotation.rotation_lock(root):
        plan = storage.load(approval, storage.digest(pin))
        storage.expect(plan, ("version", "operation", "direction", "epoch", "priorTrust", "nextTrust"))
        state = storage.load(root / "credential-epoch.json", storage.digest(plan["epoch"]))
        direction = plan["direction"]
        if (state["phase"] != "fenced" or plan["epoch"] != epoch.seal(state) or
                plan["operation"] != "management-tls-cutover" or direction not in ("activate", "rollback")):
            raise ValueError("TLS observation requires the exact fenced transition and direction")
        listener = state["managementListener"]
        epoch.listener_configuration(listener, state["artifacts"])
        prior = storage.digest(state["priorArtifacts"]["management-tls"])
        next_artifact = storage.digest(state["artifacts"]["management-tls"])
        roots = [(prior_trust, storage.digest(plan["priorTrust"])), (next_trust, storage.digest(plan["nextTrust"]))]
        if prior == next_artifact or roots[0][1] == roots[1][1]:
            raise ValueError("the managed TLS cutover requires different leaf and client trust")

        generation = storage.epoch(state["generation"])
        active_checkpoint = epoch.checkpoint(root, generation, "active")
        targets = state["artifacts"] if direction == "activate" else state["priorArtifacts"]
        # A lost final publication may leave a committed direction beside the
        # fenced marker. An opposite probe must not supersede that commitment.
        if rotation.present(active_checkpoint):
            pending = storage.load(active_checkpoint)
            if pending["phase"] != "active" or pending["generation"] != generation or pending["artifacts"] != targets:
                raise ValueError("finish publishing the retained active checkpoint before changing direction")
        journal = epoch.listener_journal(root, generation, direction)
        activate = epoch.listener_journal(root, generation, "activate")
        rollback = epoch.listener_journal(root, generation, "rollback")
        trust = epoch.seal({"prior": roots[0][1], "next": roots[1][1]})
        if direction == "activate" and rotation.present(rollback):
            raise ValueError("rollback has superseded this activation")
        if direction == "rollback" and rotation.present(activate):
            forward = storage.load(activate)
            if forward["epoch"] != plan["epoch"] or forward["trust"] != trust:
                raise ValueError("rollback must address the same client trust material")

        former, selected = (prior, next_artifact) if direction == "activate" else (next_artifact, prior)
        expected = {"version": 1, "epoch": plan["epoch"], "approval": pin, "direction": direction,
                    "artifact": selected, "trust": trust, "observation": epoch.LISTENER_OBSERVATION, "confirmed": False}
        if rotation.present(journal):
            retained = storage.load(journal)
            if type(retained.get("confirmed")) is not bool or retained != dict(expected, confirmed=retained["confirmed"]):
                raise ValueError("another approval owns the TLS observation journal")
            if retained["confirmed"]:
                return epoch.seal(retained)
        else:
            rotation.write_json(journal, expected)

        # The same private lock is held by the real Worker through host disposal.
        # It is independent of the rotation gate so publication can fence a live Worker.
        with rotation.rotation_lock(root, epoch.LISTENER_LEASE):
            if direction == "rollback":
                roots.reverse()
            probe(listener, former, selected, *roots)
            expected["confirmed"] = True
            rotation.write_json(journal, expected)
        return epoch.seal(expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--approval", type=Path, required=True)
    parser.add_argument("--approval-sha256", required=True)
    parser.add_argument("--prior-trust", type=Path, required=True)
    parser.add_argument("--next-trust", type=Path, required=True)
    args = parser.parse_args()
    try:
        receipt = operate(args.root, args.approval, args.approval_sha256, args.prior_trust, args.next_trust)
        print(f"Management TLS listener observation SHA-256 {receipt}")
    except (OSError, KeyError, ValueError, RuntimeError, TypeError):
        print("Management TLS observation refused or interrupted. Preserve the fence and its exact journal.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
