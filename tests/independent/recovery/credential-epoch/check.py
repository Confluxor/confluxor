"""Exercise the coordinator using synthetic observations without changing real credentials."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

REPO = Path(__file__).resolve().parents[4]


def bytes_for(payload):
    return (json.dumps(payload, sort_keys=True) + "\n").encode()


def run(root):
    current = root / "credential-epoch.json"
    proof = root / "proof.json"
    approval = root / "approval.json"
    count = 0
    old = {"postgres-login": "a" * 64}
    new = {"postgres-login": "b" * 64}

    def file_pin(path, value):
        path.write_bytes(bytes_for(value))
        return hashlib.sha256(path.read_bytes()).hexdigest()

    def step(operation, generation, artifacts, *, proof_data=None, status=0, prior=None):
        nonlocal count
        proof_pin = None if proof_data is None else file_pin(proof, proof_data)
        if prior is None and current.exists():
            prior = hashlib.sha256(current.read_bytes()).hexdigest()
        data = {"version": 1, "operation": operation, "prior": prior, "generation": generation,
                "artifacts": artifacts, "proof": proof_pin}
        arguments = [sys.executable, "-I", "-B", str(REPO / "deploy/recovery/credential-epoch.py"), operation,
                     "--root", str(root), "--approval", str(approval), "--approval-sha256", file_pin(approval, data)]
        if proof_pin:
            arguments += ["--proof", str(proof)]
        result = subprocess.run(arguments, capture_output=True, timeout=10)
        assert result.returncode == status, (operation, result.stderr)
        count += 1
        return prior

    def observed(generation, artifacts, absent=True):
        return {"version": 1, "generation": generation, "backends": {"postgres-login": {
            "artifact": artifacts["postgres-login"], "observation": "c" * 64,
            "checks": {"oldLoginDenied": True, "formerPhysicalSessionsAbsent": absent,
                       "newLoginVerified": True, "newCheckoutVerified": True}}}}

    step("initialize", 1, old, proof_data=observed(1, old))
    step("activate", 2, new, proof_data=observed(2, new), status=1)
    original = step("fence", 2, new)
    assert json.loads(current.read_text())["phase"] == "fenced"
    step("fence", 2, new, prior=original)
    step("fence", 3, old, status=1)
    step("activate", 2, new, proof_data=observed(2, new, absent=False), status=1)
    step("rollback", 2, old, proof_data=observed(2, old))
    assert json.loads(current.read_text())["generation"] == 2
    step("fence", 3, new)
    step("activate", 3, new, proof_data=observed(3, old), status=1)
    step("activate", 3, new, proof_data=observed(3, new))
    assert json.loads(current.read_text())["artifacts"] == new
    print(f"Credential epoch checks: {count} passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="ox-credential-epoch-") as directory:
        run(Path(directory).resolve())
