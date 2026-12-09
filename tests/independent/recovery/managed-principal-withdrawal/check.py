"""Rehearse restart-durable same-profile OIDC withdrawal with stock verification."""
import argparse
import fcntl
import importlib.util
import json
import os
from pathlib import Path
import select
import subprocess
import sys
import tempfile
import time
import uuid

fixture = Path(__file__).resolve().parent.parent / "management-oidc-cutover/check.py"
spec = importlib.util.spec_from_file_location("oidc_fixture", fixture)
stock = importlib.util.module_from_spec(spec)
spec.loader.exec_module(stock)
coordinator = stock.coordinator
ROTATION_CHECKS = ("oldIssuerOrKeyDenied", "withdrawnIdentityDenied", "mixedEvidenceDenied", "newIdentityVerified")
WITHDRAWAL_CHECKS = ("priorTargetAuthorized", "withdrawnIdentityDenied", "controlIdentityVerified")
TLS_CHECKS = ("oldListenerStopped", "oldPeerDenied", "newChainHostnameAndEndpointVerified")


def exercise(root, worker, boundary, *, restore_preimage):
    marker = root / "credential-epoch.json"
    plan = root / "plan.json"
    approval = root / "approval.json"
    witnesses = root / "witnesses.json"
    proof = root / "proof.json"
    versions = root / "profiles"
    floors = root / "floors"
    live = root / "revocations.json"
    versions.mkdir(mode=0o700)
    floors.mkdir(mode=0o700)
    target, control, owner, prior_principal, other = (str(uuid.uuid4()) for _ in range(5))
    issuer = stock.Issuer(root, "stock-key", stock.ISSUER, control, target)
    profile = json.loads((versions / issuer.profile(versions, live) / "identity.json").read_text())
    profile["Links"].append({"Issuer": issuer.issuer, "Subject": "owner", "PrincipalId": owner, "Kind": "User"})
    profile["Owner"] = {"Principal": owner, "Issuer": issuer.issuer, "Client": "human", "Resource": "owner-only",
                        "AuthenticationContext": "fixture-owner", "MaximumAgeSeconds": 120}
    profile_data = (json.dumps(profile, sort_keys=True) + "\n").encode()
    profile_pin = stock.digest(profile_data)
    directory = versions / profile_pin
    directory.mkdir(mode=0o700)
    profile_path = directory / "identity.json"
    profile_path.write_bytes(profile_data)
    profile_path.chmod(0o644)
    artifacts = {"oidc": profile_pin, "management-tls": "a" * 64}
    running = []
    count = 0

    def check(label, condition):
        nonlocal count
        assert condition, label
        count += 1
        print("PASS " + label)

    def floor(principals, *, issuers=(), keys=()):
        value = {"Version": 1, "Principals": list(principals), "Issuers": list(issuers), "Keys": list(keys)}
        data = (json.dumps(value, sort_keys=True) + "\n").encode()
        pin = stock.digest(data)
        (floors / (pin + ".json")).write_bytes(data)
        return pin

    def stage(pin):
        pending = live.with_suffix(".pending")
        pending.write_bytes((floors / (pin + ".json")).read_bytes())
        pending.replace(live)

    def receipt(generation, observation, *, initial=False, rotation=False):
        def entry(backend, checks):
            return {"artifact": artifacts[backend], "observation": observation, "checks": dict.fromkeys(checks, True)}
        backends = {"oidc": entry("oidc", ROTATION_CHECKS if initial or rotation else WITHDRAWAL_CHECKS)}
        if initial:
            backends["management-tls"] = entry("management-tls", TLS_CHECKS)
        return stock.write(proof, {"version": 1, "generation": generation, "backends": backends})

    def approve(operation, generation, observation=None, *, rotation=False, **extra):
        proof_pin = receipt(generation, observation, initial=operation == "initialize", rotation=rotation) if observation else None
        prior = stock.digest(marker.read_bytes()) if marker.exists() else None
        return stock.write(approval, {"version": 1, "operation": operation, "prior": prior, "generation": generation,
                                     "artifacts": artifacts, "proof": proof_pin, **extra})

    def operate(operation, pin, status=0):
        command = [sys.executable, "-I", "-B", stock.EPOCH, operation, "--root", root, "--approval", approval,
                   "--approval-sha256", pin]
        if operation != "fence":
            command += ["--proof", proof]
        result = subprocess.run(command, capture_output=True, text=True, timeout=12)
        assert result.returncode == status, (operation, result.returncode, result.stderr)

    def signed_witness(*, withdrawn=False, expired=False):
        now = int(time.time()) - (400 if expired else 0)
        claims = {"iss": issuer.issuer, "sub": "withdrawn" if withdrawn else issuer.name, "aud": stock.RESOURCE,
                  "client_id": "human", "scope": "identity:read", "iat": now, "exp": now + 120, "jti": str(uuid.uuid4())}
        header = {"typ": "at+jwt", "alg": "RS256", "kid": issuer.name}
        signing = b".".join(stock.encode(json.dumps(part).encode()) for part in (header, claims))
        signature = issuer.run("dgst", "-sha256", "-sign", issuer.key, message=signing)
        return {"principal": target if withdrawn else control, "kind": "User",
                "bearer": (signing + b"." + stock.encode(signature)).decode()}

    def prepare(floor_pin, *, expired=False, wrongly_bound=False):
        value = {"version": 1, "priorTarget": signed_witness(withdrawn=True, expired=expired),
                 "selectedTarget": signed_witness(withdrawn=not wrongly_bound), "control": signed_witness()}
        witness_pin = stock.write(witnesses, value)
        return stock.write(plan, {"version": 1, "operation": "management-oidc-withdraw-principal",
                                  "epoch": stock.digest(marker.read_bytes()), "principal": target,
                                  "revocations": floor_pin, "witnesses": witness_pin})

    def observe(pin, expect=0):
        result = subprocess.run(["dotnet", worker, "management-oidc-cutover", root, plan, pin, witnesses],
                                capture_output=True, text=True, timeout=12)
        assert result.returncode == expect, (result.returncode, result.stderr)
        if expect == 0:
            assert result.stdout.startswith("Management OIDC observation SHA-256 ")
            return result.stdout.strip().split()[-1]
        assert not result.stdout
        return None

    def response(child):
        assert select.select([child.stdout], [], [], 10)[0], "identity verifier timed out"
        return child.stdout.readline().strip()

    def launch():
        child = subprocess.Popen(["dotnet", boundary, marker, stock.digest(marker.read_bytes()), profile_path],
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        running.append(child)
        return child

    def admitted(child, witness):
        child.stdin.write(witness["bearer"] + "\n")
        child.stdin.flush()
        classification = response(child)
        assert classification in ("allowed", "denied"), "unexpected verifier classification"
        return classification == "allowed"

    issuer_withdrawals = ("https://unrelated.invalid/",)
    key_withdrawals = ({"Issuer": stock.ISSUER, "Id": "withdrawn-unrelated-key"},)

    def staged(*principals):
        return floor(principals, issuers=issuer_withdrawals, keys=key_withdrawals)

    def fence(pin, principal=target, *, expect=0):
        candidate = approve("fence", 2, oidcWithdrawal={"version": 1, "principal": principal, "revocations": pin})
        operate("fence", candidate, expect)

    try:
        before = staged(prior_principal)
        selected = staged(prior_principal, target)
        stage(before)
        initial = approve("initialize", 1, "b" * 64, oidcRevocations=before,
                          managementOidc={"versions": str(versions), "revocationFile": str(live), "revocationVersions": str(floors)})
        operate("initialize", initial)
        previous = launch()
        assert response(previous) == "ready"
        check("stock verifier admits the linked target and control on the approved preimage",
              admitted(previous, signed_witness(withdrawn=True)) and admitted(previous, signed_witness()))
        operate("fence", approve("fence", 2), 1)
        fence(before, expect=1)
        fence(staged(target), expect=1)
        fence(staged(prior_principal, target, other), expect=1)
        oversized = {"Version": 1, "Principals": [prior_principal, target], "Issuers": issuer_withdrawals, "Keys": key_withdrawals}
        oversized_bytes = (json.dumps(oversized) + " " * (64 * 1024)).encode()
        oversized_pin = stock.digest(oversized_bytes)
        (floors / (oversized_pin + ".json")).write_bytes(oversized_bytes)
        fence(oversized_pin, expect=1)
        fence(floor((prior_principal, target), keys=key_withdrawals), expect=1)
        fence(floor((prior_principal, target), issuers=issuer_withdrawals), expect=1)
        check("fence refuses same-floor no-ops, regressions, additional principals and trust-set changes",
              json.loads(marker.read_text())["generation"] == 1)
        fence(staged(prior_principal, owner), owner, expect=1)
        fence(staged(prior_principal, other), other, expect=1)
        check("owner and unlinked principal denials preserve the still-active epoch", json.loads(marker.read_text())["phase"] == "active")
        fence(selected)
        fenced = json.loads(marker.read_text())
        check("valid withdrawal fences the previous process while preserving all artifact pins",
              fenced["phase"] == "fenced" and fenced["artifacts"] == fenced["priorArtifacts"] == artifacts and
              not admitted(previous, signed_witness(withdrawn=True)) and not admitted(previous, signed_witness()))

        action = "rollback" if restore_preimage else "activate"
        operate(action, approve(action, 2, "d" * 64), 1)
        stage(selected)
        journal = root / "credential-2-oidc-principal.json"
        stale_probe = prepare(selected, expired=True)
        with (root / "rotation.lock").open("rb") as rotation_lock:
            fcntl.flock(rotation_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            observe(stale_probe, 1)
        check("a competing rotation holder prevents observation from writing its journal", not journal.exists())
        observe(stale_probe, 1)
        incomplete = stock.digest(journal.read_bytes())
        operate(action, approve(action, 2, incomplete), 1)
        check("expired evidence remains pending and cannot publish either terminal state",
              json.loads(journal.read_text())["confirmed"] is False and json.loads(marker.read_text())["phase"] == "fenced")
        observe(prepare(selected, wrongly_bound=True), 1)
        check("a genuine token for the control cannot stand in for the selected target",
              json.loads(journal.read_text())["confirmed"] is False)
        exact_plan = prepare(selected)
        confirmed = observe(exact_plan)
        check("the confirmed receipt binds the witness digest and exact selected floor",
              confirmed == stock.digest(journal.read_bytes()) and
              json.loads(journal.read_text())["witnesses"] == stock.digest(witnesses.read_bytes()) and observe(exact_plan) == confirmed)
        alternate = prepare(selected)
        observe(alternate, 1)
        check("fresh witnesses cannot replace the already confirmed evidence",
              stock.digest(journal.read_bytes()) == confirmed)
        operate(action, approve(action, 2, confirmed, rotation=True), 1)
        stage(before)
        operate(action, approve(action, 2, confirmed), 1)
        check("normal cutover assertions and live preimage regression cannot satisfy publication",
              json.loads(marker.read_text())["phase"] == "fenced")

        stage(selected)
        terminal = approve(action, 2, confirmed)
        original = coordinator.rotation.write_json
        def lose_marker(path, value):
            if path == marker and value["phase"] == "active":
                raise OSError("synthetic interrupted marker acknowledgement")
            original(path, value)
        coordinator.rotation.write_json = lose_marker
        try:
            try:
                coordinator.operate(argparse.Namespace(operation=action, root=root, approval=approval,
                                                       approval_sha256=terminal, proof=proof))
            except OSError as error:
                assert "synthetic interrupted marker" in str(error)
            else:
                raise AssertionError("expected interrupted publication")
        finally:
            coordinator.rotation.write_json = original
        check("the terminal receipt survives loss before marker publication",
              json.loads(marker.read_text())["phase"] == "fenced" and (root / "credential-2-active.json").exists())
        opposite = "activate" if restore_preimage else "rollback"
        operate(opposite, approve(opposite, 2, confirmed), 1)
        replay = approve(action, 2, confirmed)
        assert replay == terminal
        operate(action, replay)
        operate(action, replay)
        active = json.loads(marker.read_text())
        check("exact terminal replay preserves the approved floor and all preimage artifact pins",
              active["artifacts"] == artifacts and active["oidcRevocations"] == selected and active["generation"] == 2)
        replacement = launch()
        check("fresh stock verifier denies the target, admits control and never reauthorizes the old process",
              response(replacement) == "ready" and not admitted(replacement, signed_witness(withdrawn=True)) and
              admitted(replacement, signed_witness()) and not admitted(previous, signed_witness()))
        stage(before)
        restarted = launch()
        check("a fresh process refuses an on-disk rollback to the earlier approved floor", response(restarted) == "" and restarted.wait(timeout=10) != 0)
        stage(selected)
        recovered = launch()
        check("restoring the exact selected floor admits control while the target stays withdrawn",
              response(recovered) == "ready" and admitted(recovered, signed_witness()) and
              not admitted(recovered, signed_witness(withdrawn=True)))
    finally:
        for child in running:
            child.stdin.close()
            try:
                child.wait(timeout=10)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait(timeout=10)
            child.stdout.close()
            child.stderr.close()
    return count


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("worker", type=Path)
    parser.add_argument("boundary", type=Path)
    args = parser.parse_args()
    os.umask(0o077)
    counts = 0
    for restore_preimage in (False, True):
        with tempfile.TemporaryDirectory(prefix="ox-principal-withdrawal-") as temporary:
            counts += exercise(Path(temporary).resolve(), args.worker.resolve(strict=True),
                               args.boundary.resolve(strict=True), restore_preimage=restore_preimage)
    print(f"Same-profile OIDC withdrawal checks: {counts} passed, 0 failed, 0 skipped.")
