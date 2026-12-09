"""Serialize operator-controlled credential cutover and rollback with exact backend receipts."""
import argparse
import hashlib
import importlib.util
from pathlib import Path
import sys

spec = importlib.util.spec_from_file_location("archive_set", Path(__file__).with_name("archive-set.py"))
storage = importlib.util.module_from_spec(spec)
spec.loader.exec_module(storage)
rotation = storage.rotation

LOGIN_OBSERVATION = "independently-staged-v1"

CHECKS = {
    "postgres-login": {"oldLoginDenied", "formerPhysicalSessionsAbsent", "newLoginVerified", "newCheckoutVerified"},
    "postgres-trust": {"oldRootDenied", "formerPhysicalSessionsAbsent", "newVerifyFullVerified"},
    "management-tls": {"oldListenerStopped", "oldPeerDenied", "newChainHostnameAndEndpointVerified"},
    "ingress-trust": {"formerHopDrained", "oldRootAndPeerDenied", "newRootAndPeerVerified", "requestEvidenceVerified"},
    "oidc": {"oldIssuerOrKeyDenied", "withdrawnIdentityDenied", "mixedEvidenceDenied", "newIdentityVerified"},
    "provider": {"oldActivationFenced", "oldRuntimeDrained", "newScopedCredentialVerified"},
}


def seal(value):
    return hashlib.sha256(rotation.encoded(value)).hexdigest()


def validate_artifacts(artifacts):
    if not isinstance(artifacts, dict) or not artifacts or not artifacts.keys() <= CHECKS.keys():
        raise ValueError("invalid credential backend set")
    for pin in artifacts.values():
        storage.digest(pin)


def backend_proofs(path, pin, expected, generation):
    proof = storage.load(path, storage.digest(pin))
    storage.expect(proof, ("version", "generation", "backends"))
    if proof["generation"] != generation or not isinstance(proof["backends"], dict) or proof["backends"].keys() != expected.keys():
        raise ValueError("credential proofs differ from the approved epoch")
    for backend, entry in proof["backends"].items():
        if not isinstance(entry, dict) or set(entry) != {"artifact", "observation", "checks"} or entry["artifact"] != expected[backend]:
            raise ValueError("credential proof identifies another artifact")
        storage.digest(entry["observation"])
        if not isinstance(entry["checks"], dict) or entry["checks"].keys() != CHECKS[backend] or any(
                value is not True for value in entry["checks"].values()):
            raise ValueError("credential proof did not demonstrate all backend conditions")


def require_completed_login_cutover(root, state, operation):
    prefix = f"credential-{state['generation']}-postgres-login-"
    paths = {name: root / (prefix + name + ".json") for name in ("activate", "rollback")}
    if not any(rotation.present(path) for path in paths.values()):
        return  # Existing independently operated credential backends supply their own proof.
    if operation == "activate" and rotation.present(paths["rollback"]):
        raise ValueError("a rollback superseded the pending PostgreSQL cutover")
    receipt = storage.load(paths[operation])
    storage.expect(receipt, ("version", "epoch", "approval", "direction", "target", "observation", "confirmed"))
    storage.digest(receipt["approval"])
    storage.digest(receipt["target"])
    if (receipt["epoch"] != seal(state) or receipt["direction"] != operation or
            receipt["observation"] != LOGIN_OBSERVATION or
            type(receipt["confirmed"]) is not int or receipt["confirmed"] != 3):
        raise ValueError("PostgreSQL cutover has an unconfirmed backend operation")


def publish(root, state):
    # Each exact transition has its own durable checkpoint. If publication is interrupted,
    # replay checks the retained checkpoint before publishing the same state.
    receipt = root / f"credential-{state['generation']}-{state['phase']}.json"
    if rotation.present(receipt):
        if storage.load(receipt) != state:
            raise ValueError("credential transition conflicts with a retained checkpoint")
    else:
        rotation.write_json(receipt, state)
    rotation.write_json(root / "credential-epoch.json", state)


def operate(args):
    root = args.root
    path = root / "credential-epoch.json"
    with rotation.rotation_lock(root):
        approval = storage.load(args.approval, storage.digest(args.approval_sha256))
        storage.expect(approval, ("version", "operation", "prior", "generation", "artifacts", "proof"))
        if approval["operation"] != args.operation:
            raise ValueError("credential operation differs from approval")
        artifacts = approval["artifacts"]
        validate_artifacts(artifacts)
        generation = storage.epoch(approval["generation"])
        state = storage.load(path) if rotation.present(path) else None
        if state and state["approval"] == args.approval_sha256:
            return state
        if args.operation == "initialize":
            if state is not None or approval["prior"] is not None or generation != 1:
                raise ValueError("credential epoch is already initialized")
        elif state is None or seal(state) != storage.digest(approval["prior"]):
            raise ValueError("credential transition started from a different state")
        elif args.operation == "fence":
            if (state["phase"] != "active" or generation != state["generation"] + 1 or
                    artifacts == state["artifacts"] or artifacts.keys() != state["artifacts"].keys() or approval["proof"] is not None):
                raise ValueError("cutover requires exact next epoch and a changed backend artifact")
            fenced = {"version": 1, "phase": "fenced", "generation": generation, "artifacts": artifacts,
                      "priorArtifacts": state["artifacts"], "approval": args.approval_sha256, "proof": None}
            publish(root, fenced)
            return fenced
        else:
            if state["phase"] != "fenced" or state["generation"] != generation:
                raise ValueError("cutover must follow the acknowledged fence")
            require_completed_login_cutover(root, state, args.operation)
            expected = state["artifacts"] if args.operation == "activate" else state["priorArtifacts"]
            if artifacts != expected:
                raise ValueError("the credential artifacts differ from the fenced cutover or rollback")

        if args.proof is None:
            raise ValueError("independently obtained backend proof is required")
        backend_proofs(args.proof, approval["proof"], artifacts, generation)
        active = {"version": 1, "phase": "active", "generation": generation, "artifacts": artifacts,
                  "approval": args.approval_sha256, "proof": approval["proof"]}
        publish(root, active)
        return active


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=("initialize", "fence", "activate", "rollback"))
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--approval", required=True, type=Path)
    parser.add_argument("--approval-sha256", required=True)
    parser.add_argument("--proof", type=Path)
    args = parser.parse_args()
    try:
        state = operate(args)
        print(f"Credential epoch {state['generation']} {state['phase']} SHA-256 {seal(state)}")
    except (OSError, KeyError, ValueError, RuntimeError, TypeError):
        print("Credential epoch transition refused or could not be confirmed.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
