# V07 packaging, installation and distribution

V07 starts at `ee5e1e4ddf667988bf8a91e6e79eabc00adece44`. V06, V06.1 and
V06.2 acceptance keeps its original receipts. The V07 branch is
`v07-packaging-distribution`, created in a task-owned clone because the main
checkout's Git metadata is read-only in the development session.

## Requirements and evidence

| Requirement | V07 delivery and acceptance boundary |
| --- | --- |
| R-DST-001–002, R-DOC-001 | Native package prerequisites, a bundled local/hosted onboarding guide, packaged configuration check, and stock readiness. Local workspace prerequisites use the existing operator configuration procedure. |
| R-DST-003, R-DST-007, R-T06-004 | Versioned self-contained .NET 10 CLI and Worker bundles. The CLI has its own archive and installs without SDK, source or portal. The existing SDK-dependent NuGet tool remains an optional channel. |
| R-DST-004–005 | Candidate commit, SHA-256 checksums, package and runtime inventories, attribution and explicit unsigned status. Reconcile the full supply chain at V09. Sign and attest the exact approved release bytes under V10/V11. |
| R-DST-006, R-DEP-005–006 | Use the existing service supervisors and migrator. Stage binaries separately from state. Inspect/rehearse start, readiness, stop, replacement, recovery and removal on disposable data. |
| R-DST-008 | Use the channel and architecture matrix in the [private distribution guide](../deployment/distribution.md). Scope claims to the evidence. |
| R-DST-009–010 | Proposed owner disposition below. |
| R-PLT-001–008 | Publish per runtime identifier and preserve historical native/platform evidence. The representative V07 Mac and container checks do not replace native qualification for each configuration. |
| R-DEP-001–004, R-DEP-007 | Reuse the existing PostgreSQL, backup, separate service identity and verified TLS procedures. Preserve the earlier evidence and V08.1/V08.2 target scopes. |
| R-GOV-007 | Existing installation grant and scoped personal-run authority, journal ordering, request correlation, continued installation pages and redacted JSON in both clients. Installation pages explicitly exclude workspace-recipient and privileged payloads. Personal-run pages return the latest applicable decision per request. No generic access to exception archives or cross-workspace timelines is granted. |

An installation cursor is a string representing the next exclusive journal
boundary. The query validates the anchor within the current deployment and
projection. Each request reauthorizes the disclosure. JSON exports contain
one returned page with its continuation and preserve row order. The Admin and
headless CLI use the same installation projection. The run panel and
`confluxor observe run-governance TASK RUN` use the same run projection.
The [V06 journal coverage](../audit/v06-governance-event-coverage.md) retains
the records and stricter authority for exceptional and expired effects.
Full exception/expiry timeline parity with the restricted archive is an open
R-GOV-007 acceptance item.

## Consolidated owner decision proposed

Keep PKG, Windows MSI, Linux tar.gz, Homebrew, WinGet, DEB/APT, private GitHub
release asset preparation, and the existing Docker build. Keep the existing
NuGet tool available for development. Under R-DST-008, verify a representative
Apple Silicon path and record platform or channel evidence individually.
Carry unsigned or unexercised external channels as unqualified through V07.

Under R-DST-009 and R-DST-010, replace independent participants and the
full offline, unattended and enterprise permutations with one owner-assisted
rehearsal. Use a clean personal profile and a prepared existing installation or
an operator-prepared native service. Rehearse installation, sign-in, an
authorized synthetic task, a seeded setup failure, recovery and data-preserving
removal. Record interventions. Keep operator provisioning, destructive data
removal, live inference and external publishing as separately authorized actions.
This also narrows the graphical clean-install language to package installation
and guided onboarding against prepared prerequisites. Interactive PostgreSQL,
TLS, issuer and secure credential provisioning remain operator duties. Binary
replacement is explicit and schema rollback follows the recovery runbook.

Defer Chocolatey, Scoop, RPM/DNF, Arch/AUR, AppImage, a duplicate disk-image
installer, advanced enterprise policy/import/export, and fully offline
graphical and elaborate unattended setup. This proposal supplements the existing
[qualification contract](../audit/v1-qualification-contracts.md#v07-installation-distribution-and-onboarding)
and requires owner disposition. V09, V10 and V11 retain their published gates.
V08 remains outside this milestone.

## Architecture and dependencies

The CLI depends on the .NET runtime shipped alongside it and the existing
public client contract. The Worker carries its own self-contained runtime.
The portal is an optional build input and runtime asset. Package managers and
supervisors are external adapters. Existing provider selection, authentication,
funding policy and the optional subscription-first reference configuration
retain their current meanings. No new .NET product package reference, migration,
credential store or background updater is introduced. Provider and platform
independence follow [ADR 0016](../adr/0016-opinionated-defaults-and-architectural-independence.md),
[ADR 0032](../adr/0032-optional-workspace-clients.md) and
[ADR 0044](../adr/0044-macos-client-transport-initialization.md).

[Private distribution instructions](../deployment/distribution.md) ·
[Focused qualification evidence](../verification/v07-distribution.md)
