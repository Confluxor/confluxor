# V07 packaging, installation and distribution

V07 starts at `ee5e1e4ddf667988bf8a91e6e79eabc00adece44`. V06, V06.1 and
V06.2 acceptance keeps its original receipts. The V07 branch is
`v07-packaging-distribution`, created in a task-owned clone because the main
checkout's Git metadata is read-only in the development session. The prior
review artifacts are bound to `95b8b99e19fa159d973a3e1f5db2edc69d192630`.
The branch merged authoritative main `61e6339b80c46d79b5d0c2368694a5868172d6ae`
without rewriting history. The owner's exact README blob is
`0db83465e2cd181af57cfa215196eb299805879f`.

## Requirements and evidence

| Requirement | V07 delivery and acceptance boundary |
| --- | --- |
| R-DST-001–002, R-DOC-001 | Native package prerequisites, a bundled local/hosted onboarding guide, packaged configuration check, and stock readiness. Guided Apple Silicon provisioning implements private PostgreSQL and TLS preparation. Native personal enrollment and fresh authentication use a Secure Enclave key on Apple Silicon. The owner accepted the provider-free, unfunded native installation and onboarding. Operator preparation is supported for hosted and enterprise deployments. |
| R-DST-003, R-DST-007, R-T06-004 | Versioned self-contained .NET 10 CLI and Worker bundles. The CLI has its own archive and installs without SDK, source or portal. The existing SDK-dependent NuGet tool remains an optional channel. |
| R-DST-004–005 | Candidate commit, SHA-256 checksums, package and runtime inventories, attribution and explicit unsigned status. Reconcile the full supply chain at V09. Sign and attest the exact approved release bytes under V10/V11. |
| R-DST-006, R-DEP-005–006 | Use the existing service supervisors and migrator. Stage binaries separately from state. Inspect/rehearse start, readiness, stop, replacement, recovery and removal on disposable data. |
| R-DST-008 | Use the channel and architecture matrix in the [private distribution guide](../deployment/distribution.md). Scope claims to the evidence. |
| R-DST-009 | Owner-approved deferral for advanced enterprise and offline/unattended permutations. Retain secure prerequisite checks and diagnostics. |
| R-DST-010 | Owner-assisted onboarding is mandatory. Independent automated security and correctness verification retain their scope. |
| R-PLT-001–008 | Publish per runtime identifier and preserve historical native/platform evidence. The representative V07 Mac and container checks do not replace native qualification for each configuration. |
| R-DEP-001–004, R-DEP-007 | Reuse the existing PostgreSQL, backup, separate service identity and verified TLS procedures. Preserve the earlier evidence and V08.1/V08.2 target scopes. |
| R-GOV-007 | Existing installation grant and scoped personal-run authority, journal ordering, request correlation, continued installation pages and redacted JSON in both clients. Installation pages exclude workspace-recipient and privileged payloads. Personal-run pages return the latest applicable decision per request. A separate exact-grant history route uses the existing reauthenticated owner, activation actor and current workspace membership with a journaled response handoff. |

An installation cursor is a string representing the next exclusive journal
boundary. The query validates the anchor within the current deployment and
projection. Each request reauthorizes the disclosure. JSON exports contain
one returned page with its continuation and preserve row order. The Admin and
headless CLI use the same installation projection. The run panel and
`confluxor observe run-governance TASK RUN` use the same run projection.
The [V06 journal coverage](../audit/v06-governance-event-coverage.md) retains
the records and stricter authority for exceptional and expired effects.
The existing lifecycle table and nonpruned security decisions supply the
restricted route. Its cursor ties each page to the exact workspace and grant.
The portal and CLI use the same redacted, ordered projection. Independent
authority and exact artifact evidence are recorded separately.

## Nine binding owner decisions

1. Retain macOS PKG, Windows MSI, Linux portable archives, Homebrew,
   WinGet, DEB/APT, private GitHub release preparation and existing Docker
   packaging. The optional NuGet development tool may remain available.
2. Defer Chocolatey, Scoop, RPM/DNF, Arch/AUR, AppImage and duplicate
   installer formats without concrete benefit to a subsequent release.
3. Defer advanced unattended installation, fully offline graphical install,
   enterprise policy provisioning, elaborate configuration import/export and
   fleet management. Retain prerequisite validation, secure configuration,
   credential custody and actionable diagnostics.
4. Use one practical owner-assisted installation and onboarding rehearsal.
   Independent automated security and correctness verification remain mandatory.
5. Retain the previously approved platform reductions. Leave Windows and
   Linux native qualification, Intel Mac qualification, additional container
   qualification, controlled performance, remote transport, unattended and
   system launchd, and dedicated Firefox qualification in their historical
   dispositions. Build target artifacts where practical and report unbuilt
   or unvalidated channels without claiming availability.
6. Use explicit upgrades with binary compatibility checks, backup, recovery,
   rollback and data-preserving removal. An automatic updater is deferred.
7. Individual Apple Silicon onboarding must guide users through secure
   PostgreSQL and TLS preparation and require no SQL, certificate
   administration, raw config edits, SDK or source build. Hosted and enterprise
   installations retain operator-managed infrastructure. This replaces the
   earlier proposal to require operator-prepared infrastructure for individuals.
8. Preserve mandatory security, isolation, finance, custody, recovery,
   governance completeness, independent technical verification and exact
   publication authority.
9. Preserve README.md byte-for-byte from authoritative main. Record V07
   onboarding in dedicated guides. V09 owns comprehensive README reconciliation.

### Final owner acceptance and scope transfer

The owner accepted the provider-free and unfunded native installation on
`570000e4d779523a1bd709f3615419bf38124390`. Actual supported provider
authentication and explicit funding selection remain mandatory in V08.1.
The transfer preserves provider, financial, accounting and security
requirements and grants no live execution authority.
[Requirement dispositions](../audit/v07-requirement-dispositions.md) ·
[Final owner-assisted receipt record](../verification/v07-owner-native.md#final-owner-native-acceptance)

Owner decisions define scope. The [focused acceptance record](../verification/v07-distribution.md)
tracks implementation and evidence separately. V08 remains outside V07.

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


### Native personal identity

The packaged Apple Silicon Host enrolls one macOS device owner through the
installed Secure Enclave signer and explicitly selected native Worker profile.
Only the matching user’s protected key can answer a fresh Worker challenge.
The Worker uses the existing authority and audit interfaces, stable deployment
identity and durable owner fence. Owner bootstrap and exception proofs have
separate scopes and short lifetimes. Ordinary sessions expire or can be ended
explicitly. A withdrawn owner cannot be reactivated by restoring old public
enrollment bytes. The packaged portal verifies the exact literal loopback
origin using its local certificate anchor. Core and the hosted OIDC contract
remain independent of the macOS adapter. The owner-assisted native receipts cover enrollment, personal authentication
and the private service lifecycle across the exact tested packages.
