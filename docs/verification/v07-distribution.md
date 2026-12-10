# V07 private qualification

Starting revision `ee5e1e4ddf667988bf8a91e6e79eabc00adece44`.
The isolated branch is `v07-packaging-distribution`. Original local and
remote main agreed. The private repository had no open PRs or other remote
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
| `tests/independent/distribution/test_installers.py` | Native package metadata, architecture, test-channel definitions and path protection. |

No live provider calls, deployment, credential changes, production migrations
or external product publication are part of this evidence. The full V06
qualification suites retain their original receipts. Native Windows installation,
package-manager publication, simultaneous post-schema rollback, public signing
and owner-assisted onboarding require their own evidence.
