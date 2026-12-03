# Milestone P.2 · Offline verification

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

<!-- BEGIN ORCHESTRIX P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END ORCHESTRIX P LOCAL READINESS -->


<!-- BEGIN ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->

## Local acceptance update - 3 December 2026

Default/custom portable PostgreSQL checks, Linux ARM64 application-container checks, and real mounted-secret connection/rotation checks now have scoped acceptance evidence. See [local portable acceptance](local-portable-acceptance.md) for results, preserved failures and remaining gates. This updates earlier pending statements only for those verified scopes; full Milestone P acceptance remains incomplete.

<!-- END ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->


Historical P.2 checkpoint, 2026-12-03. Source restoration, the runner correction
and both final local governance patches were subsequently approved and applied.
The original results and approval-pending statements below describe this earlier
checkpoint. [Current application and verification evidence](../project-context.md#recovery-and-governance-evidence)
retains the reconstructed-suite limitation and open live/platform gates.

P.2 started from `e6420443430e8880272f952968fd78b0869584ff`
with the operator-approved workflow already applied. Local execution used
native macOS ARM64 and .NET SDK 10.0.404. Live, container runtime and
hosted platform acceptance remain open.

| Command | Exit and result |
| --- | --- |
| `bash scripts/verify-milestone-offline.sh` | 0. Nine solution projects. Solution build and .NET test exits 0. 231 application, 87 persistence and 74 PostgreSQL tooling tests passed. |
| `python3 -I -B tests/independent/governance/test_integrity.py` | 0. 30 existing governance tests passed. |
| `python3 -I -B scripts/check-portable.py tests` | 0. 25 existing portable tests passed. |
| `python3 -I -B scripts/check-portable-p2.py` | 0. 15 new .NET cases passed. Synthetic transaction fixtures covered real portable resource selection and recording, rollback, unknown commit and refusal of unexpected infrastructure. ARM64 macOS synthetic files covered ACLs, access modes, purpose separation, links, malformed input and size limits. |
| `python3 -I -B tests/independent/portable/test_schema_contract.py` | 0. Three new tests passed. Actual portable SQL resource hashes, application DDL and persistence grants match their expected contract. |
| `python3 -I -B scripts/check-portable.py check [file]` | 0 for each of built-in defaults, the Mac mini reference profile, the portable and container examples, and the explicit portable PostgreSQL test profile. |
| Historical database CLI conversion/build (retained as evidence only; do not repeat conversion on checkout source) | Conversion and build each exited 0. The built CLI exited 2 with `MissingMigrationAuthorisation` for offline `migrate … apply --environment test` without the apply flag. |
| `python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj` | 0. No detected Core dependency violations. |
| `docker compose -f deploy/compose.yaml config --quiet` | 0. Static manifest validation. |
| `git diff --check` and `git diff --cached --check` | 0 each. |
| Offline documentation validation | 0. Checked 429 local links and fragments across 29 Markdown files, the README navigation and diagram count, and whitespace in touched text files. |

The final builds reported 13 distinct projects across the solution and
the four file-based entry points (the latter each built three references
already in the solution). Build summaries reported zero compiler warnings
and errors. The package graph for the new CLI contains Npgsql 10.0.4 and
the existing Microsoft dependency-injection and logging abstractions
10.0.15. A preliminary conversion under the macOS `/tmp` alias computed
incorrect project-reference paths. Conversion under the physical directory
produced the successful build reported above. The SDK printed native
`CSSM_ModuleLoad` diagnostics during some restores. The builds reported
no compiler or NuGet warnings. The Orchestrix Keychain reader was unused.

All 447 existing tests passed with zero failures and skips. The 18 new
tests also passed with zero failures and skips. Named application,
persistence, PostgreSQL tooling and portable test sequences matched the
starting run. The governance suite retained its exact source and mode.

## Integrity

The 64 starting-state protected and immutable paths matched byte hashes
and modes, including the uncommitted portable harness, native transport
fixture and runner. The trusted checker with `--worktree` and the
starting commit returned 1 for the one already authorised workflow
difference from that commit. Its worktree blob is
`2d8f9d4a733e9c3d6603bd03dfb9001dc54c9042`. The supplied patch checksum
`793e4710d7ef4f001187b3c6e88c365092f3d7f38886bea276502dbcd5007f3a`
matched the archived patch. Reverse apply check exited 0.

| Immutable content | Verified SHA-256 |
| --- | --- |
| Apache-2.0 `LICENSE` | `cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30` |
| Legacy migration 1 | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` |
| Legacy migration 2 | `6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021` |
| Portable migration 1001 | `66a6824688eb62456c9aa3edb289a3bf0a6a84839e62d81681c4b059e2d9964e` |
| Portable migration 1002 | `6cc6f38a19835af29d4fc2366bd587799372d5a9b5135dfd10e7c98b4be6bae3` |

NOTICE and COPYRIGHT matched the starting commit. Synthetic Git
committed-tree and worktree runs verified the existing checker gap and
exercised the proposed rules. Both proposed patches passed
`git apply --check` against their exact starting files. The private
packages are under `diagnostics/milestone-p2/protected/`. The integrity
change and additional candidate .NET CI invocation require separate
explicit approval. The schema-contract Python suite follows the existing
candidate discovery convention.

## Acceptance still open

No PostgreSQL connection, real credential retrieval, inference, external
spending, container build or execution, remote CI, GitHub setting change,
or repository visibility change was performed. The migration transaction
evidence uses an offline fixture. It does not execute the SQL on a server.
The previous 48 operational checks and 11 live persistence groups remain
accepted at their original legacy test scope. Platform-specific native
interfaces stay inside the optional credential adapter. No inference
provider or system-architecture dependency was added to Core. The
original subscription-first Mac mini profile retains its defaults.

[Authorised test provisioning, runtime and Keychain procedures](../deployment/portable-postgresql.md) ·
[Container and clean environment commands](../deployment/portable-hosting.md) ·
[Milestone H public-release gate](../../ROADMAP.md#mandatory-public-release-governance-gate)
