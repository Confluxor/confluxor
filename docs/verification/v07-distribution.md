# V07 private qualification

Starting revision `ee5e1e4ddf667988bf8a91e6e79eabc00adece44`.
The isolated branch is `v07-packaging-distribution`. The prior review candidate was `95b8b99e19fa159d973a3e1f5db2edc69d192630`.
The continuation fetched and merged authoritative main `61e6339b80c46d79b5d0c2368694a5868172d6ae`
and preserved README blob `0db83465e2cd181af57cfa215196eb299805879f` exactly. The private repository had no open PRs or other remote
branches. Offline verification, Trusted test integrity and Pre-T05 focused
reconciliation workflows were disabled. Website delivery remains separately
managed.

## Focused verification

Use the local artifact directories and checksums for the exact revision.
The [implementation handoff](../implementation/milestone-v07.md) records
individual scope and remaining acceptance decisions. All development checks
use synthetic data or public package metadata.

| Command or check | Evidence |
| --- | --- |
| `governance/development.py check --base FULL_BASE --worktree` | Private standing authorization checks protected deltas and immutable evidence. |
| `tests/independent/portable/test_schema_contract.py` | Three schema and migration checks. |
| `tests/independent/distribution/installation-timeline.mjs` | Production PostgreSQL query in a disposable PostgreSQL WASM fixture. Exact deployment and workspace exclusion, descending journal order and continuation anchor. |
| `tests/independent/personal-governance/projection.mjs` | Existing scoped personal query, retention behavior and bounded capacity. |
| `tests/independent/installation-reads/InstallationReads.csproj` | Existing management HTTP authorization, revocation and durable acknowledgement. Set a disposable private TMPDIR and umask 077 for the native custody fixture. |
| `tests/independent/personal-governance/Governance.csproj` | Existing personal-governance HTTP scenarios, including denied workspace access. |
| `frontend/portal` governance unit checks and portal type checking | Scope-local redaction, pagination, allowed downloads and denial behavior. |
| `tests/independent/distribution/native-smoke.py` | Reference Mac extracted payload, standalone CLI, packaged host probe, runtime TLS readiness and binary directory replacement/removal. |
| `tests/independent/distribution/schema-recovery.py` | Real PostgreSQL 17 on a disposable isolated Linux container. Portable 1034 cutoff, denial before apply, existing 1035 apply, rejection by the old migrator, separate cutoff restore and credential withdrawal. |
| `tests/independent/distribution/loopback-login.py` | Interactive loopback management anchor isolation from the issuer trust store and denial of redirected sign-in. |
| `tests/independent/distribution/test_installers.py` | Native package metadata, architecture, test-channel definitions and path protection. |

No live provider calls, deployment, credential changes, production migrations
or external product publication are part of this evidence. The full V06
qualification suites retain their original receipts. Native Windows installation,
package-manager publication and public signing retain their existing prerequisites.
The owner accepted the provider-free and unfunded native Mac journey. Prior native
failures and their corrective receipts remain at their original revisions.
[Final owner-native acceptance](v07-owner-native.md#final-owner-native-acceptance) ·
[Requirement dispositions](../audit/v07-requirement-dispositions.md)
