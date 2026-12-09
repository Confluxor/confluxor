"""Run the stock credential coordinator, OIDC operator, and runtime verifier on disposable signed tokens."""
import argparse
import base64
import copy
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import select
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

REPO = Path(__file__).resolve().parents[4]
EPOCH = REPO / "deploy/recovery/credential-epoch.py"
spec = importlib.util.spec_from_file_location("credential_epoch", EPOCH)
coordinator = importlib.util.module_from_spec(spec)
spec.loader.exec_module(coordinator)
ISSUER = "https://old-issuer.invalid/"
RESOURCE = "synthetic-management"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def write(path, value):
    data = (json.dumps(value, sort_keys=True) + "\n").encode()
    path.write_bytes(data)
    return digest(data)


def encode(value):
    return base64.urlsafe_b64encode(value).rstrip(b"=")


class Issuer:
    def __init__(self, root, name, issuer, principal, withdrawn):
        openssl = shutil.which("openssl")
        if openssl is None:
            raise ValueError("OpenSSL is required for disposable witness signing")
        self.openssl = openssl
        self.key = root / (name + ".pem")
        self.name = name
        self.issuer = issuer
        self.principal = principal
        self.withdrawn = withdrawn
        self.run("genpkey", "-algorithm", "RSA", "-out", self.key, "-pkeyopt", "rsa_keygen_bits:2048")
        self.public = self.run("pkey", "-in", self.key, "-pubout").decode()

    def run(self, *args, message=None):
        return subprocess.run([self.openssl, *args], input=message, capture_output=True, check=True, timeout=10).stdout

    def profile(self, root, live):
        profile = {"Resource": RESOURCE, "MaximumLifetimeSeconds": 300, "Transport": "Classical",
                   "Signature": "Classical", "RevocationFile": str(live),
                   "Issuers": [{"Issuer": self.issuer, "Provider": "auth0", "Clients": ["human"],
                                "Keys": [{"Id": self.name, "PublicKeyPem": self.public}]}],
                   "Links": [{"Issuer": self.issuer, "Subject": subject, "PrincipalId": principal, "Kind": "User"}
                             for subject, principal in ((self.name, self.principal), ("withdrawn", self.withdrawn))]}
        data = (json.dumps(profile, sort_keys=True) + "\n").encode()
        pin = digest(data)
        (root / pin).mkdir(mode=0o700)
        (root / pin / "identity.json").write_bytes(data)
        return pin

    def witness(self, *, withdrawn=False, expired=False):
        now = int(time.time()) - (400 if expired else 0)
        header = {"typ": "at+jwt", "alg": "RS256", "kid": self.name}
        subject = "withdrawn" if withdrawn else self.name
        claims = {"iss": self.issuer, "sub": subject, "aud": RESOURCE, "client_id": "human",
                  "scope": "identity:read", "iat": now, "exp": now + 120}
        signing = b".".join(encode(json.dumps(part).encode()) for part in (header, claims))
        signed = self.run("dgst", "-sha256", "-sign", self.key, message=signing)
        return {"principal": self.withdrawn if withdrawn else self.principal, "kind": "User",
                "bearer": (signing + b"." + encode(signed)).decode()}


def exercise(root, worker, boundary):
    counts = 0
    witnesses = root / "witnesses.json"
    plan = root / "plan.json"
    approval = root / "approval.json"
    proof = root / "proof.json"
    marker = root / "credential-epoch.json"
    live = root / "live-revocations.json"
    profiles = root / "profiles"
    revocations = root / "revocations"
    profiles.mkdir(mode=0o700)
    revocations.mkdir(mode=0o700)
    withdrawn = str(uuid.uuid4())
    additional = str(uuid.uuid4())
    added_during_retry = str(uuid.uuid4())
    first = Issuer(root, "first-key", ISSUER, str(uuid.uuid4()), withdrawn)
    second = Issuer(root, "next-key", ISSUER, str(uuid.uuid4()), withdrawn)
    third = Issuer(root, "third-key", "https://other-issuer.invalid/", str(uuid.uuid4()), withdrawn)
    first_pin = first.profile(profiles, live)
    second_pin = second.profile(profiles, live)
    third_pin = third.profile(profiles, live)
    oidc = {"versions": str(profiles), "revocationFile": str(live), "revocationVersions": str(revocations)}
    running = []

    def check(name, ok):
        nonlocal counts
        assert ok, name
        counts += 1
        print("PASS " + name)

    def floor(*principals):
        pin = write(live, {"Version": 1, "Issuers": [], "Keys": [], "Principals": list(principals)})
        if not (revocations / (pin + ".json")).exists():
            (revocations / (pin + ".json")).write_bytes(live.read_bytes())
        return pin

    def epoch(operation, generation, artifact, observation=None, expect=0, *, in_process=False, **enrolment):
        sign = None
        if observation:
            checks = dict.fromkeys(("oldIssuerOrKeyDenied", "withdrawnIdentityDenied", "mixedEvidenceDenied", "newIdentityVerified"), True)
            sign = write(proof, {"version": 1, "generation": generation, "backends":
                                 {"oidc": {"artifact": artifact, "observation": observation, "checks": checks}}})
        pin = write(approval, {"version": 1, "operation": operation, "prior": digest(marker.read_bytes()) if marker.exists() else None,
                               "generation": generation, "artifacts": {"oidc": artifact}, "proof": sign, **enrolment})
        if in_process:
            return coordinator.operate(argparse.Namespace(operation=operation, root=root, approval=approval,
                                                           approval_sha256=pin, proof=proof if sign else None))
        command = [sys.executable, "-I", "-B", EPOCH, operation, "--root", root, "--approval", approval, "--approval-sha256", pin]
        if sign:
            command += ["--proof", proof]
        result = subprocess.run(command, capture_output=True, text=True, timeout=12)
        assert result.returncode == expect, (operation, result.returncode, result.stderr)

    def prepare(direction, floor_pin, former, selected, revoked, *, expired=False):
        witness_pin = write(witnesses, {"version": 1, "former": former.witness(expired=expired),
                                        "selected": selected.witness(), "withdrawn": revoked.witness(withdrawn=True)})
        return write(plan, {"version": 1, "operation": "management-oidc-cutover", "direction": direction,
                            "epoch": digest(marker.read_bytes()), "revocations": floor_pin, "witnesses": witness_pin})

    def observe(pin, expect=0):
        result = subprocess.run(["dotnet", worker, "management-oidc-cutover", root, plan, pin, witnesses],
                                capture_output=True, text=True, timeout=12)
        assert result.returncode == expect, (result.returncode, result.stderr)
        if expect == 0:
            assert result.stdout.startswith("Management OIDC observation SHA-256 ")
            return result.stdout.strip().split()[-1]
        assert not result.stdout
        return None

    def read_classification(child):
        assert select.select([child.stdout], [], [], 10)[0], "stock identity boundary timed out"
        return child.stdout.readline().strip()

    def launch(profile):
        child = subprocess.Popen(["dotnet", boundary, marker, digest(marker.read_bytes()), profiles / profile / "identity.json"],
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        running.append(child)
        assert read_classification(child) == "ready", "stock identity boundary did not start"
        return child

    def admits(child, issuer, **options):
        child.stdin.write(issuer.witness(**options)["bearer"] + "\n")
        child.stdin.flush()
        value = read_classification(child)
        assert value in ("allowed", "denied"), "stock identity boundary did not classify the witness"
        return value == "allowed"

    try:
        base_floor = floor()
        epoch("initialize", 1, first_pin, "1" * 64, managementOidc=oidc, oidcRevocations=base_floor)
        previous = launch(first_pin)
        check("running stock validator admits its issuer/key and rejects the staged key",
              admits(previous, first) and not admits(previous, second))
        check("the demonstration principal authenticates before withdrawal", admits(previous, first, withdrawn=True))
        epoch("fence", 2, second_pin)
        check("a retained stock identity instance refuses old credentials as soon as the epoch fences", not admits(previous, first))
        active_floor = floor(withdrawn)

        epoch("activate", 2, second_pin, "a" * 64, expect=1)
        check("asserted backend checks alone cannot activate managed OIDC", json.loads(marker.read_text())["phase"] == "fenced")
        invalid = prepare("activate", active_floor, first, second, second, expired=True)
        observe(invalid, expect=1)
        journal = root / "credential-2-oidc-activate.json"
        check("an expired former token cannot stand in for a genuine prior positive observation",
              json.loads(journal.read_text())["confirmed"] is False)
        epoch("activate", 2, second_pin, digest(journal.read_bytes()), expect=1)
        check("an independently pinned but pending receipt still cannot authorize activation",
              json.loads(marker.read_text())["phase"] == "fenced")
        floor()
        downgraded = prepare("activate", base_floor, first, second, second)
        observe(downgraded, expect=1)
        check("an interrupted observation retains the pending withdrawal floor",
              json.loads(journal.read_text())["revocations"] == active_floor)
        active_floor = floor(withdrawn, added_during_retry)
        pin = prepare("activate", active_floor, first, second, second)
        observation = observe(pin)
        check("newly approved fresh witness tokens resume the same interrupted transition",
              observation == digest(journal.read_bytes()) and json.loads(journal.read_text())["confirmed"] is True)
        check("completed observation replays the exact bound receipt", observe(pin) == observation)

        original = coordinator.rotation.write_json
        def lose_marker(path, value):
            if path == marker and value["phase"] == "active":
                raise OSError("synthetic lost marker publication")
            original(path, value)
        coordinator.rotation.write_json = lose_marker
        try:
            try:
                epoch("activate", 2, second_pin, observation, in_process=True)
            except OSError as error:
                assert "synthetic lost marker" in str(error)
            else:
                raise AssertionError("activation should have lost its publication acknowledgement")
        finally:
            coordinator.rotation.write_json = original
        check("an interrupted final publication keeps the approved active checkpoint",
              (root / "credential-2-active.json").exists() and json.loads(marker.read_text())["phase"] == "fenced")
        reverse = prepare("rollback", active_floor, second, first, first)
        observe(reverse, expect=1)
        check("an opposite probe cannot strand a committed activation",
              not (root / "credential-2-oidc-rollback.json").exists())
        epoch("activate", 2, second_pin, observation)
        replacement = launch(second_pin)
        check("restarted stock validator accepts the new key, denies the old key and withdrawn principal",
              admits(replacement, second) and not admits(replacement, first) and not admits(replacement, second, withdrawn=True))
        check("the old identity instance stays fenced after activation", not admits(previous, first))
        floor()
        check("regression below the persisted withdrawal floor fails closed", not admits(replacement, second))
        floor(withdrawn, added_during_retry)
        check("restoring the approved floor restores eligible access", admits(replacement, second))

        epoch("fence", 3, third_pin)
        later_floor = floor(withdrawn, added_during_retry, additional)
        forward_plan = prepare("activate", later_floor, second, third, third)
        forward = observe(forward_plan)
        floor(withdrawn, added_during_retry)
        unsafe = prepare("rollback", active_floor, third, second, second)
        observe(unsafe, expect=1)
        check("rollback refuses to remove a withdrawal already confirmed in the forward observation",
              not (root / "credential-3-oidc-rollback.json").exists())
        floor(withdrawn, added_during_retry, additional)
        rollback_plan = prepare("rollback", later_floor, third, second, second)
        rollback = observe(rollback_plan)
        epoch("activate", 3, third_pin, forward, expect=1)
        check("confirmed rollback supersedes forward publication", json.loads(marker.read_text())["phase"] == "fenced")
        epoch("rollback", 3, second_pin, rollback)
        restored = launch(second_pin)
        check("rollback restores eligible prior trust in a fresh epoch and retains principal withdrawal",
              admits(restored, second) and not admits(restored, third) and not admits(restored, second, withdrawn=True) and
              json.loads(marker.read_text())["oidcRevocations"] == later_floor)

        floor(withdrawn, added_during_retry, additional, str(uuid.uuid4()))
        check("the live trust reader can observe an additive withdrawal without restarting", admits(restored, second))
        floor(withdrawn, added_during_retry, additional)
        check("removing a live withdrawal observed by this process denies access", not admits(restored, second))

        alias = copy.copy(second)
        alias.name = "same-key-new-label"
        alias_pin = alias.profile(profiles, live)
        epoch("fence", 4, alias_pin)
        alias_plan = prepare("activate", later_floor, second, alias, alias)
        observe(alias_plan, expect=1)
        check("changing the key identifier cannot establish withdrawal of the same signing material",
              json.loads((root / "credential-4-oidc-activate.json").read_text())["confirmed"] is False)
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
    print(f"Managed OIDC checks: {counts} passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("worker", type=Path)
    parser.add_argument("boundary", type=Path)
    args = parser.parse_args()
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="ox-oidc-cutover-") as directory:
        exercise(Path(directory).resolve(), args.worker.resolve(strict=True), args.boundary.resolve(strict=True))
