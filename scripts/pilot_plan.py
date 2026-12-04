#!/usr/bin/env python3
"""Read-only public deployment-plan validation. Never resolves references or deploys."""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path

MAXIMUM_BYTES = 65536
REF = re.compile(r"ref:[a-z][a-z0-9-]{2,63}\Z")
SHA256 = re.compile(r"[a-f0-9]{64}\Z")
IDENTITY = re.compile(r"orchestrix-[a-z][a-z0-9-]{1,31}\Z")
GATES = (
    ("production-composition", "platform-owner", "Implement and verify the production workflow catalog and trusted composition entry point."),
    ("remote-ingress", "platform-security-owner", "Verify remote ingress, exact host/callback binding and TLS on every hop; existing management is loopback-only."),
    ("worker-containment", "security-owner", "Verify Linux isolation, mounts, egress, metadata denial, cancellation and daemon privilege boundaries."),
    ("artifact-provenance", "release-owner", "Resolve and verify immutable image/binary/OS pins, licenses and build provenance."),
    ("identity", "identity-owner", "Verify registered clients, issuer CORS, live sign-in/revocation/rotation and crypto policy."),
    ("source-publication", "repository-owner", "Verify exact approved projects/repos, publisher credential scope, concurrent-ref controls and one disposable draft."),
    ("cloud-network-iam", "cloud-owner", "Verify region, network routes, IMDS isolation, scoped service roles and no shared host credentials."),
    ("model-price-usage", "finance-and-inference-owner", "Verify model capability, region, price version, preventive limit and observed usage before paid dispatch."),
    ("backup-restore", "database-owner", "Verify encrypted isolated restore, keys, retained lineage/checksums/grants and recovery objectives."),
    ("operations", "operations-owner", "Verify health, drain, redaction, retention, reconciliation and rollback under target supervisor."),
    ("live-authority", "repository-owner", "Obtain explicit authority for cloud spending/provisioning, live inference and hosted publication."),
)


class InvalidPlan(ValueError):
    pass


def demand(condition: bool, field: str) -> None:
    if not condition:
        raise InvalidPlan(field)


def keys(value: object, expected: str, field: str) -> dict:
    demand(type(value) is dict and set(value) == set(expected.split()), field)
    return value


def exact(value: object, expected: object, field: str) -> None:
    demand(type(value) is type(expected) and value == expected, field)


def reference(value: object, field: str) -> None:
    demand(type(value) is str and REF.fullmatch(value) is not None, field)


def bounded_int(value: object, minimum: int, maximum: int, field: str) -> None:
    demand(type(value) is int and minimum <= value <= maximum, field)


def optional(value: object, expression: re.Pattern, field: str) -> None:
    demand(value is None or type(value) is str and expression.fullmatch(value) is not None, field)


def unique_object(pairs: list[tuple[str, object]]) -> dict:
    result = {}
    for name, value in pairs:
        if name in result:
            raise InvalidPlan("duplicate-key")
        result[name] = value
    return result


def load(path: Path) -> dict:
    # Read at most one public file; no reference expansion, imports or environment reads.
    with path.open("rb") as stream:
        content = stream.read(MAXIMUM_BYTES + 1)
    demand(0 < len(content) <= MAXIMUM_BYTES, "file-size")
    try:
        value = json.loads(content, object_pairs_hook=unique_object,
                           parse_constant=lambda _: (_ for _ in ()).throw(InvalidPlan("nonfinite-number")))
    except (UnicodeError, json.JSONDecodeError, RecursionError) as error:
        raise InvalidPlan("json-format") from error
    validate(value)
    return value


def validate(value: object) -> None:
    plan = keys(value, "schema profile target artifacts identities controls ingress database workers publisher inference backup telemetry migrationOrder publicConfiguration", "root-fields")
    exact(plan["schema"], 1, "schema")
    demand(plan["profile"] in ("api", "team", "local-rehearsal"), "profile")
    target = keys(plan["target"], "adapter architecture region machineImage instanceType encryptedVolumes metadataTokensRequired metadataHopLimit sshEnabled", "target-fields")
    exact(target["adapter"], "local-disposable" if plan["profile"] == "local-rehearsal" else "aws-ec2", "target-adapter")
    demand(target["architecture"] in ("arm64", "x64"), "target-architecture")
    optional(target["region"], re.compile(r"[a-z]{2}(?:-[a-z]+)+-\d\Z"), "target-region")
    optional(target["machineImage"], re.compile(r"ami-[a-f0-9]{17}\Z"), "target-image")
    optional(target["instanceType"], re.compile(r"[a-z][a-z0-9]*\.[a-z0-9]+\Z"), "target-instance")
    exact(target["encryptedVolumes"], True, "volume-encryption")
    exact(target["metadataTokensRequired"], True, "metadata-tokens")
    exact(target["metadataHopLimit"], 1, "metadata-hop-limit")
    exact(target["sshEnabled"], False, "ssh-disabled")
    artifacts = keys(plan["artifacts"], "worker cli supervisor database", "artifact-fields")
    for name, artifact in artifacts.items():
        artifact = keys(artifact, "reference sha256", "artifact-fields")
        reference(artifact["reference"], "artifact-reference")
        optional(artifact["sha256"], SHA256, "artifact-pin")
    identities = keys(plan["identities"], "api worker publisher migrator databaseRuntime databaseOwner backup ingress", "identity-fields")
    demand(all(type(identity) is str and IDENTITY.fullmatch(identity) for identity in identities.values()) and
           len(set(identities.values())) == len(identities), "distinct-service-identities")
    controls = keys(plan["controls"], "admissionEnabled dispatchEnabled publicationEnabled paidProviderEnabled unattendedApprovalEnabled", "control-fields")
    for name, setting in controls.items():
        exact(setting, False, "disabled-controls")
    ingress = keys(plan["ingress"], "publicEnabled minimumTls backendOrigin verifyBackendCertificate forwardedIdentityTrusted certificateRef privateKeyRef", "ingress-fields")
    exact(ingress["publicEnabled"], False, "public-ingress-disabled")
    demand(ingress["minimumTls"] in ("1.2", "1.3"), "minimum-tls")
    demand(type(ingress["backendOrigin"]) is str and re.fullmatch(r"https://127\.0\.0\.1:(?:[1-9][0-9]{3,4})", ingress["backendOrigin"]), "loopback-origin")
    bounded_int(int(ingress["backendOrigin"].rsplit(":", 1)[1]), 1024, 65535, "backend-port")
    exact(ingress["verifyBackendCertificate"], True, "backend-tls-verification")
    exact(ingress["forwardedIdentityTrusted"], False, "forwarded-identity-denied")
    for name in ("certificateRef", "privateKeyRef"):
        reference(ingress[name], "ingress-reference")
    database = keys(plan["database"], "major lineage hostRef port tls runtimeCredentialRef migratorCredentialRef ownerCredentialRef productionAccess", "database-fields")
    exact(database["major"], 17, "database-major")
    exact(database["lineage"], "portable-v1", "database-lineage")
    exact(database["tls"], "verify-full", "database-tls")
    exact(database["productionAccess"], False, "production-database-denied")
    bounded_int(database["port"], 1024, 65535, "database-port")
    for name in ("hostRef", "runtimeCredentialRef", "migratorCredentialRef", "ownerCredentialRef"):
        reference(database[name], "database-reference")
    demand(len({database[name] for name in ("runtimeCredentialRef", "migratorCredentialRef", "ownerCredentialRef")}) == 3, "database-credential-isolation")
    workers = keys(plan["workers"], "network readOnlyRoot noNewPrivileges hostDaemonSocket metadataAccess serviceCredentialAccess writableScope resources", "worker-fields")
    exact(workers["network"], "none", "worker-network")
    exact(workers["readOnlyRoot"], True, "worker-root")
    exact(workers["noNewPrivileges"], True, "worker-privileges")
    for name in ("hostDaemonSocket", "metadataAccess", "serviceCredentialAccess"):
        exact(workers[name], False, "worker-host-denial")
    exact(workers["writableScope"], "exact-disposable-workspace", "worker-write-scope")
    resources = keys(workers["resources"], "memoryMiB cpuMillis pids timeoutSeconds", "worker-resource-fields")
    for name, minimum, maximum in (("memoryMiB", 128, 65536), ("cpuMillis", 100, 16000), ("pids", 8, 512), ("timeoutSeconds", 1, 3600)):
        bounded_int(resources[name], minimum, maximum, "worker-resource-bound")
    publisher = keys(plan["publisher"], "adapter credentialRef repositoryPolicyRef draftOnly exactRevisionApproval requiredClaim noAutomaticClaimReset", "publisher-fields")
    exact(publisher["adapter"], "synthetic" if plan["profile"] == "local-rehearsal" else "github", "publisher-adapter")
    for name in ("credentialRef", "repositoryPolicyRef"):
        reference(publisher[name], "publisher-reference")
    for name in ("draftOnly", "exactRevisionApproval", "requiredClaim", "noAutomaticClaimReset"):
        exact(publisher[name], True, "publisher-control")
    inference = keys(plan["inference"], "adapter credentialRef model region priceVersion maximumUsd preventOverrun modelPolicyRef", "inference-fields")
    exact(inference["adapter"], "synthetic" if plan["profile"] == "local-rehearsal" else "bedrock", "inference-adapter")
    for name in ("credentialRef", "modelPolicyRef"):
        reference(inference[name], "inference-reference")
    optional(inference["model"], re.compile(r"[A-Za-z0-9][A-Za-z0-9._:/-]{0,255}\Z"), "model-id")
    optional(inference["region"], re.compile(r"[a-z]{2}(?:-[a-z]+)+-\d\Z"), "model-region")
    optional(inference["priceVersion"], re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,63}\Z"), "price-version")
    exact(inference["maximumUsd"], "0.000000", "no-spending")
    exact(inference["preventOverrun"], True, "preventive-financial-control")
    credential_refs = [database[name] for name in ("runtimeCredentialRef", "migratorCredentialRef", "ownerCredentialRef")]
    credential_refs.extend((publisher["credentialRef"], inference["credentialRef"]))
    demand(len(set(credential_refs)) == len(credential_refs), "cross-service-credential-isolation")
    backup = keys(plan["backup"], "encrypted keyRef destinationRef retentionDays restoreIsolation restoreBeforeEnable", "backup-fields")
    exact(backup["encrypted"], True, "backup-encryption")
    for name in ("keyRef", "destinationRef"):
        reference(backup[name], "backup-reference")
    bounded_int(backup["retentionDays"], 1, 365, "backup-retention")
    exact(backup["restoreIsolation"], "new-database-and-identities", "restore-isolation")
    exact(backup["restoreBeforeEnable"], True, "restore-gate")
    telemetry = keys(plan["telemetry"], "rawPayloads credentialValues retentionDays healthPaths exportEnabled", "telemetry-fields")
    for name in ("rawPayloads", "credentialValues", "exportEnabled"):
        exact(telemetry[name], False, "telemetry-disclosure")
    bounded_int(telemetry["retentionDays"], 1, 365, "telemetry-retention")
    exact(telemetry["healthPaths"], ["/health/live", "/health/ready"], "health-paths")
    exact(plan["migrationOrder"], ["quiesce", "encrypted-backup", "isolated-restore-check", "migrator-only", "immutable-checksums", "runtime-grants", "health", "operator-enable"], "migration-order")
    public = keys(plan["publicConfiguration"], "portal cliAvailable identityRef sourceScopeRef workflowCatalogRef", "public-configuration-fields")
    exact(public["portal"], "team" if plan["profile"] == "team" else "disabled", "portal-profile")
    exact(public["cliAvailable"], True, "headless-client")
    for name in ("identityRef", "sourceScopeRef", "workflowCatalogRef"):
        reference(public[name], "public-configuration-reference")


def render(plan: dict) -> dict:
    validate(plan)
    canonical = json.dumps(plan, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("ascii")
    return {
        "schema": 1, "mode": "read-only-plan", "profile": plan["profile"],
        "adapter": plan["target"]["adapter"], "configurationSha256": hashlib.sha256(canonical).hexdigest(),
        "publicConfigurationValid": True, "deploymentReady": False,
        "networkCalls": 0, "credentialsResolved": 0, "mutations": 0,
        "runtimeEnvironment": {"ORCHESTRIX_MANAGEMENT_ADMISSION": "disabled",
                               "ORCHESTRIX_MANAGEMENT_DISPATCH": "disabled",
                               "ORCHESTRIX_MANAGEMENT_PUBLICATION": "disabled",
                               "ORCHESTRIX_MANAGEMENT_PORTAL": plan["publicConfiguration"]["portal"]},
        "unresolvedArtifactPins": sum(value["sha256"] is None for value in plan["artifacts"].values()),
        "migrationOrder": plan["migrationOrder"],
        "gates": [{"id": name, "ownerRole": owner, "state": "open", "requiredEvidence": evidence} for name, owner, evidence in GATES],
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=("plan", "check", "require-ready"))
    parser.add_argument("configuration", type=Path)
    args = parser.parse_args(argv)
    try:
        result = render(load(args.configuration))
    except (InvalidPlan, OSError, ValueError, TypeError, RecursionError) as error:
        # Never print user input, filesystem paths, reference values or parser payloads.
        field = str(error) if isinstance(error, InvalidPlan) else "unreadable-or-invalid"
        print(json.dumps({"schema": 1, "status": "invalid", "field": field}, separators=(",", ":")))
        return 2
    print(json.dumps(result, sort_keys=True, separators=(",", ":")))
    return 3 if args.command == "require-ready" else 0


if __name__ == "__main__":
    sys.exit(main())
