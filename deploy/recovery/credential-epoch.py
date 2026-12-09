"""Serialize operator-controlled credential cutover and rollback with exact backend receipts."""
import argparse
import hashlib
import os
import importlib.util
from pathlib import Path
import stat
import sys
import uuid

spec = importlib.util.spec_from_file_location("archive_set", Path(__file__).with_name("archive-set.py"))
storage = importlib.util.module_from_spec(spec)
spec.loader.exec_module(storage)
rotation = storage.rotation

LOGIN_OBSERVATION = "independently-staged-v1"
LISTENER_LEASE = "management-listener.lock"
LISTENER_OBSERVATION = "orchestrix-management-tls-loopback-v1"
OIDC_OBSERVATION = "orchestrix-management-oidc-v1"
OIDC_WITHDRAWAL_OBSERVATION = "orchestrix-management-oidc-principal-v1"
OIDC_WITHDRAWAL_CHECKS = {"priorTargetAuthorized", "withdrawnIdentityDenied", "controlIdentityVerified"}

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


def backend_proofs(path, pin, expected, generation, *, principal_withdrawal=False):
    proof = storage.load(path, storage.digest(pin))
    storage.expect(proof, ("version", "generation", "backends"))
    if proof["generation"] != generation or not isinstance(proof["backends"], dict) or proof["backends"].keys() != expected.keys():
        raise ValueError("credential proofs differ from the approved epoch")
    for backend, entry in proof["backends"].items():
        if not isinstance(entry, dict) or set(entry) != {"artifact", "observation", "checks"} or entry["artifact"] != expected[backend]:
            raise ValueError("credential proof identifies another artifact")
        storage.digest(entry["observation"])
        checks = OIDC_WITHDRAWAL_CHECKS if principal_withdrawal else CHECKS[backend]
        if not isinstance(entry["checks"], dict) or entry["checks"].keys() != checks or any(
                value is not True for value in entry["checks"].values()):
            raise ValueError("credential proof did not demonstrate all backend conditions")
    return proof["backends"]


def listener_configuration(listener, artifacts):
    if (not isinstance(listener, dict) or set(listener) != {"port", "minimumTls", "versions"} or
            "management-tls" not in artifacts or "ingress-trust" in artifacts or
            type(listener["port"]) is not int or not 1024 <= listener["port"] <= 65535 or
            listener["minimumTls"] not in ("1.2", "1.3") or not isinstance(listener["versions"], str)):
        raise ValueError("invalid managed listener configuration")
    versions = Path(listener["versions"])
    if not versions.is_absolute() or str(versions.resolve(strict=True)) != listener["versions"] or not versions.is_dir():
        raise ValueError("managed listener versions require a canonical directory")


def listener_journal(root, generation, direction):
    return root / f"credential-{generation}-management-tls-{direction}.json"


def require_completed_listener_cutover(root, state, direction, proof):
    if ("managementListener" not in state or
            state["artifacts"]["management-tls"] == state["priorArtifacts"]["management-tls"]):
        return
    generation = state["generation"]
    if direction == "activate" and rotation.present(listener_journal(root, generation, "rollback")):
        raise ValueError("management TLS rollback superseded this activation")
    receipt = storage.load(listener_journal(root, generation, direction), proof["management-tls"]["observation"])
    storage.expect(receipt, ("version", "epoch", "approval", "direction", "artifact", "trust", "observation", "confirmed"))
    storage.digest(receipt["approval"])
    storage.digest(receipt["trust"])
    if (receipt["epoch"] != seal(state) or receipt["direction"] != direction or
            receipt["artifact"] != proof["management-tls"]["artifact"] or
            receipt["observation"] != LISTENER_OBSERVATION or receipt["confirmed"] is not True):
        raise ValueError("management TLS cutover lacks a confirmed listener observation")


def oidc_configuration(configuration, artifacts):
    if (not isinstance(configuration, dict) or set(configuration) != {"versions", "revocationFile", "revocationVersions"} or
            "oidc" not in artifacts):
        raise ValueError("invalid managed OIDC configuration")
    for key, value in configuration.items():
        if not isinstance(value, str):
            raise ValueError("managed OIDC requires canonical custody paths")
        path = Path(value)
        if not path.is_absolute() or str(path.resolve(strict=True)) != value:
            raise ValueError("managed OIDC requires canonical custody paths")
        if not (path.is_file() if key == "revocationFile" else path.is_dir()):
            raise ValueError("managed OIDC custody does not exist")


def principal_id(value):
    if not isinstance(value, str):
        raise ValueError("invalid withdrawn principal")
    identity = uuid.UUID(value)
    if identity.int == 0 or str(identity) != value.lower():
        raise ValueError("invalid withdrawn principal")
    return identity


def revocation_floor(state, pin):
    path = Path(state["managementOidc"]["revocationVersions"]) / (storage.digest(pin) + ".json")
    with rotation.archive.private_input(path, single_link=True) as source:
        data = source.read(64 * 1024 + 1)
    if not 0 < len(data) <= 64 * 1024 or hashlib.sha256(data).hexdigest() != pin:
        raise ValueError("revocation floor differs from its approved version")
    value = rotation.decode(data)
    if (not isinstance(value, dict) or set(value) != {"Version", "Issuers", "Keys", "Principals"} or
            type(value["Version"]) is not int or value["Version"] != 1 or
            any(not isinstance(value[field], list) for field in ("Issuers", "Keys", "Principals"))):
        raise ValueError("invalid revocation floor")
    issuers = value["Issuers"]
    keys = value["Keys"]
    if (any(not valid_revocation_name(issuer) for issuer in issuers) or
            any(not isinstance(key, dict) or set(key) != {"Issuer", "Id"} or
                not all(valid_revocation_name(v) for v in key.values()) for key in keys)):
        raise ValueError("invalid issuer or signing-key withdrawal")
    return set(issuers), {(key["Issuer"], key["Id"]) for key in keys}, {principal_id(v) for v in value["Principals"]}


def valid_revocation_name(value):
    return isinstance(value, str) and bool(value.strip())


def require_linked_non_owner(state, principal):
    pin = storage.digest(state["artifacts"]["oidc"])
    path = Path(state["managementOidc"]["versions"]) / pin / "identity.json"
    if path != path.resolve(strict=True):
        raise ValueError("OIDC profile custody is redirected")
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as source:
        info = os.fstat(source.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or
                info.st_uid not in (0, os.getuid()) or info.st_mode & 0o022):
            raise ValueError("OIDC profile custody permits another writer")
        data = source.read(256 * 1024 + 1)
    if not 0 < len(data) <= 256 * 1024 or hashlib.sha256(data).hexdigest() != pin:
        raise ValueError("OIDC profile differs from its approved version")
    profile = rotation.decode(data)
    owner = profile.get("Owner")
    if ((owner is not None and principal_id(owner["Principal"]) == principal) or
            not any(principal_id(link["PrincipalId"]) == principal for link in profile["Links"])):
        raise ValueError("principal withdrawal requires a linked non-owner identity")


def check_principal_withdrawal(state, withdrawal):
    storage.expect(withdrawal, ("version", "principal", "revocations"))
    principal = principal_id(withdrawal["principal"])
    require_linked_non_owner(state, principal)
    prior_issuers, prior_keys, prior_principals = revocation_floor(state, state["oidcRevocations"])
    issuers, keys, principals = revocation_floor(state, withdrawal["revocations"])
    if (issuers != prior_issuers or keys != prior_keys or principal in prior_principals or
            principals != prior_principals | {principal}):
        raise ValueError("OIDC floor must add exactly the approved principal")


def require_completed_principal_withdrawal(root, state, proof):
    withdrawal = state["oidcWithdrawal"]
    if state["artifacts"] != state["priorArtifacts"]:
        raise ValueError("principal withdrawal cannot change approved backend artifacts")
    check_principal_withdrawal(state, withdrawal)
    receipt = storage.load(root / f"credential-{state['generation']}-oidc-principal.json", proof["oidc"]["observation"])
    storage.expect(receipt, ("version", "epoch", "generation", "approval", "artifact", "revocations",
                             "witnesses", "principal", "observation", "confirmed"))
    storage.digest(receipt["approval"])
    storage.digest(receipt["witnesses"])
    pin = withdrawal["revocations"]
    if (receipt["epoch"] != seal(state) or type(receipt["generation"]) is not int or receipt["generation"] != state["generation"] or
            receipt["artifact"] != proof["oidc"]["artifact"] or receipt["revocations"] != pin or
            receipt["principal"] != str(principal_id(withdrawal["principal"])) or
            receipt["observation"] != OIDC_WITHDRAWAL_OBSERVATION or receipt["confirmed"] is not True):
        raise ValueError("OIDC withdrawal lacks its confirmed principal observation")
    storage.load(Path(state["managementOidc"]["revocationFile"]), pin)
    return pin


def require_completed_oidc_cutover(root, state, direction, proof):
    if state["artifacts"]["oidc"] == state["priorArtifacts"]["oidc"]:
        return state["oidcRevocations"]
    generation = state["generation"]
    prefix = f"credential-{generation}-oidc-"
    if direction == "activate" and rotation.present(root / (prefix + "rollback.json")):
        raise ValueError("OIDC rollback superseded this activation")
    receipt = storage.load(root / (prefix + direction + ".json"), proof["oidc"]["observation"])
    storage.expect(receipt, ("version", "epoch", "approval", "direction", "artifact", "revocations", "observation", "confirmed"))
    storage.digest(receipt["approval"])
    pin = storage.digest(receipt["revocations"])
    if (receipt["epoch"] != seal(state) or receipt["direction"] != direction or
            receipt["artifact"] != proof["oidc"]["artifact"] or receipt["observation"] != OIDC_OBSERVATION or
            receipt["confirmed"] is not True):
        raise ValueError("OIDC cutover lacks a confirmed identity observation")
    floor = Path(state["managementOidc"]["revocationVersions"]) / (pin + ".json")
    storage.load(floor, pin)
    return pin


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


def checkpoint(root, generation, phase):
    return root / f"credential-{generation}-{phase}.json"


def publish(root, state):
    # Each exact transition has its own durable checkpoint. If publication is interrupted,
    # replay checks the retained checkpoint before publishing the same state.
    receipt = checkpoint(root, state["generation"], state["phase"])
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
        fields = ("version", "operation", "prior", "generation", "artifacts", "proof")
        if args.operation == "initialize" and isinstance(approval, dict):
            if "managementListener" in approval:
                fields += ("managementListener",)
            if "managementOidc" in approval:
                fields += ("managementOidc", "oidcRevocations")
        if args.operation == "fence" and isinstance(approval, dict) and "oidcWithdrawal" in approval:
            fields += ("oidcWithdrawal",)
        storage.expect(approval, fields)
        if approval["operation"] != args.operation:
            raise ValueError("credential operation differs from approval")
        artifacts = approval["artifacts"]
        validate_artifacts(artifacts)
        generation = storage.epoch(approval["generation"])
        state = storage.load(path) if rotation.present(path) else None
        if state and state["approval"] == args.approval_sha256:
            return state
        enrolled = {}
        if args.operation == "initialize":
            if state is not None or approval["prior"] is not None or generation != 1:
                raise ValueError("credential epoch is already initialized")
            if "managementListener" in approval:
                listener_configuration(approval["managementListener"], artifacts)
                enrolled["managementListener"] = approval["managementListener"]
            if "managementOidc" in approval:
                oidc_configuration(approval["managementOidc"], artifacts)
                pin = storage.digest(approval["oidcRevocations"])
                floor = Path(approval["managementOidc"]["revocationVersions"]) / (pin + ".json")
                storage.load(floor, pin)
                enrolled.update(managementOidc=approval["managementOidc"], oidcRevocations=pin)
        elif state is None or seal(state) != storage.digest(approval["prior"]):
            raise ValueError("credential transition started from a different state")
        elif args.operation == "fence":
            if (state["phase"] != "active" or generation != state["generation"] + 1 or
                    artifacts.keys() != state["artifacts"].keys() or approval["proof"] is not None):
                raise ValueError("cutover requires an exact next fenced epoch")
            principal_withdrawal = "oidcWithdrawal" in approval
            if principal_withdrawal:
                if artifacts != state["artifacts"] or "managementOidc" not in state:
                    raise ValueError("principal withdrawal requires unchanged enrolled OIDC artifacts")
                check_principal_withdrawal(state, approval["oidcWithdrawal"])
            elif artifacts == state["artifacts"]:
                raise ValueError("cutover requires a changed backend artifact")
            fenced = {"version": 1, "phase": "fenced", "generation": generation, "artifacts": artifacts,
                      "priorArtifacts": state["artifacts"], "approval": args.approval_sha256, "proof": None}
            for field in ("managementListener", "managementOidc", "oidcRevocations"):
                if field in state:
                    fenced[field] = state[field]
            if principal_withdrawal:
                fenced["oidcWithdrawal"] = approval["oidcWithdrawal"]
            publish(root, fenced)
            return fenced
        else:
            if state["phase"] != "fenced" or state["generation"] != generation:
                raise ValueError("cutover must follow the acknowledged fence")
            require_completed_login_cutover(root, state, args.operation)
            expected = state["artifacts"] if args.operation == "activate" else state["priorArtifacts"]
            if artifacts != expected:
                raise ValueError("the credential artifacts differ from the fenced cutover or rollback")
            if "managementListener" in state:
                enrolled["managementListener"] = state["managementListener"]

        if args.proof is None:
            raise ValueError("independently obtained backend proof is required")
        principal_withdrawal = args.operation != "initialize" and "oidcWithdrawal" in state
        expected = {"oidc": artifacts["oidc"]} if principal_withdrawal else artifacts
        proofs = backend_proofs(args.proof, approval["proof"], expected, generation, principal_withdrawal=principal_withdrawal)
        if principal_withdrawal:
            enrolled.update(managementOidc=state["managementOidc"],
                            oidcRevocations=require_completed_principal_withdrawal(root, state, proofs))
        elif args.operation != "initialize":
            require_completed_listener_cutover(root, state, args.operation, proofs)
            if "managementOidc" in state:
                enrolled.update(managementOidc=state["managementOidc"],
                                oidcRevocations=require_completed_oidc_cutover(root, state, args.operation, proofs))
        active = {"version": 1, "phase": "active", "generation": generation, "artifacts": artifacts,
                  "approval": args.approval_sha256, "proof": approval["proof"], **enrolled}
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
