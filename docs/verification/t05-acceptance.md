# T05 local acceptance and private V1 continuation

Date: 4 December 2026. Source baseline `589f01b0ef0722b662116245f45fa13e596a2fc5`,
branch `feature/t05-draft-publication`, extending the full T05 branch over main
`4828896`. Host: macOS ARM64, .NET 10.0.404, Git 2.56.1, PostgreSQL 17.12.
This is scoped local acceptance, not hosted product publication or deployment acceptance.

The [earlier serialization receipt](t05-serialization.md) and its exact fixture patch
are retained as historical evidence. The standing [private V1 profile](../development/private-v1.md)
supersedes that receipt's session-only development approval boundary. No product-level
approval, budget, credential, containment or workspace requirement was relaxed.

## Findings and repairs

1. Anonymous/inferred JSON metadata failed under reflection-disabled file-app execution.
   Typed generated metadata retains v1 manifest/report/policy representations, candidate
   content references and scheduling JSON. Fixed historical manifest/report SHA-256:
   `6343D5295A92E60E3888B1C0C115BBE56BDEDED83DBDE3BC68252A4014C3204E` and
   `4E6BF2CC11476B23D0F8FD7FB34C447ECCF8B79548BFBE01BF42ACBD6D636815`.
2. A synthetic source-local `url.*.pushInsteadOf` redirected the original Git push.
   The new regression failed with exit 134 because the expected remote lacked the ref.
   Fresh disposable Git metadata now ignores source transport/configuration, helpers,
   hooks, grafts and replacement refs while reading source objects. SHA-1/SHA-256,
   quoted/colon source paths, exact transfer and non-overwrite checks now pass.
3. Durable claim acquisition introduced an avoidable wait between revision/authority
   checks and POST. A fresh post-claim fence now rechecks repository identity, base,
   candidate and authority. A new HTTP 201 must describe an open draft, whereas read-only
   reconciliation can observe a matching PR that later became ready or closed.
4. Portable migration 1009 failed with `UnexpectedInfrastructure`: expected-table entries
   included its table but the count stopped at 18. The count now expects 19 when `$12`
   is true. All SQL bytes and privilege checks remain unchanged; extra tables still deny.
5. The original persistence regression expected only migrations 1–7 despite baseline
   migrations 8 and 9. Its exact list is now 1–9 with checksum/privilege assertions intact.
6. Review found the new development release gate could bind a receipt to HEAD while
   reading an uncommitted strict-profile switch. It now requires a clean candidate,
   compares governance bytes with committed HEAD, and requires nonempty, distinct
   reviewer/implementer identities. Independent receipt provenance still requires
   operator verification; the private profile never permits public release.

## Acceptance evidence

Commands below exited 0 unless expressly marked otherwise. Detailed logs stay local
in `diagnostics/private-v1`, `diagnostics/t05-boundaries`, `diagnostics/t05-postgresql`
and the earlier serialization directory. Counts are not added across repeated runs.

| Gate | Command / evidence | Result |
| --- | --- | --- |
| Cumulative offline | `bash scripts/verify-milestone-offline.sh` | 14 projects; 2 NU1510 warning emissions; 0 errors. 416 tests passed, 0 failed/skipped: application 231, persistence 87, context 6, managed tools 8, routing 10, PostgreSQL scripts 74. |
| Serialization | `python3 -I -B tests/independent/serialization/test_t05_serialization.py` | 1 Python test; 25 checks passed, 0 failed/skipped; exact bytes/digests, candidate stage/readback/reference and all scheduling root formats. |
| Publisher fences | `python3 -I -B tests/independent/publication/test_t05_boundaries.py` | 1 Python test; 9 checks passed; post-claim repository/base/head/authority changes deny POST; 201 draft requirement; closed/no-PR reconciliation without mutation. |
| Direct API approval/publication | `dotnet run --file tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs` | Passed. Actual route handlers cover absent intent, review-only token, cross-workspace denial, explicit approval, one real scheduler claim/receipt via synthetic publisher, duplicate no second effect and stale base rejection. Existing revision/content/expiry coverage retained. |
| Git/HTTP publisher | `dotnet run --file tools/OrchestrixHost/tests/T05DraftPublisherChecks.cs` | Passed existing concurrency, branch collision, cancellation and lost-response/closed recovery; real local SHA-1 and SHA-256 object transfer, hostile source rewrite isolation and existing-ref non-overwrite. |
| Candidate review | `dotnet run --file tools/OrchestrixHost/tests/T05BuildReviewChecks.cs` | 10 checks passed in the earlier repaired state; no subsequent candidate-store changes. |
| Workflow | `dotnet run -c Release --project tests/Orchestrix.Workflows.Tests` | Exit 0 in the earlier repair; harness is silent, no fabricated assertion count. No subsequent workflow production change. |
| Disposable PostgreSQL | `python3 -I -B tests/independent/persistence/test_t05_postgresql.py` | 4 tests / 12 named groups passed, 0 failed/skipped. Real MigrationRunner all nine migrations, replay/checksums and runtime boundary for each lineage; actual SELECT/INSERT and denied UPDATE/DELETE/cross-database login; typed Npgsql reads/receipt writes; claim-only and receipt persistence through two server restarts. |
| Claim concurrency scope | Same PostgreSQL fixture | SQL-seeded valid-format evidence exercises storage uniqueness; deliberately incomplete workflow fails application claim authority. Positive application claim authorization is covered separately through the valid direct API workflow fixture. |
| Profile / restoration | `python3 -I -B tests/independent/governance/test_development_profile.py` | 8 tests passed, 0 failed/skipped. Private edits visible/permitted; strict review restored; private release denied; immutable LICENSE retained; malformed profile denied; strict code hashes retained; exact independent receipt/clean candidate required. |
| Strict tooling retained | `python3 -I -B tests/independent/governance/test_integrity.py` | 30 tests passed, 0 failed/skipped. Strict evaluator/remote workflows/ruleset unchanged. |
| Additional independent | Release receipt, portable schema, source-preservation and first-version signoff test files | Respectively 4, 3, 3 and 1 tests passed; each exit 0. |
| Core independence | `python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj` | Passed. |
| Development integrity | `python3 -I -B governance/development.py check --base 589f01b0ef0722b662116245f45fa13e596a2fc5 --worktree` | Passed under standing profile; protected deltas recorded, immutable files unchanged. Raw strict diagnostic remains available and is not relabeled as clean. |
| Independent review | Read-only review of full T05 branch and working tree | No remaining confirmed T05 correctness/security blocker; release-gate finding corrected and reviewed. |

Existing CA1416 Unix file-mode and fixture CS9124 warnings remain. The isolated
historical reflection oracle retains two IL2026 and two IL3050 warnings without
suppression; production verification uses explicit metadata. Native AOT publication
is not claimed from managed execution with AOT analyzers enabled.

The precommit whitespace check initially exited 2 on a one-space empty context
marker in the preserved historical unified diff. A format-specific `.gitattributes`
rule for that exact patch path preserves its original bytes; source/test whitespace
checks are unchanged.

New fixture setup failures were corrected transparently: sandbox network/loopback
access, macOS socket-path length and transitive project-path aliases, and positional
multi-command SQL seeding. Interrupted restore exited 130 before assertions; successful
reruns used authorized execution. Disposable clusters were stopped and removed.

## Recovery and external race boundaries

The claim/no-receipt/no-PR state is unresolved. Do not delete/reset/expire a claim or
blindly repeat POST. A stale post-claim fence also retains its claim. Quiesce the exact
manifest and inspect stable repository ID, branch SHA and all-state PR marker read-only.
At this historical T05 revision receipt recovery required current full approval evidence.
The V05 candidate adds an authenticated lookup for an existing claim, including after a
local ref has moved. Current authority, original membership revision and exact remote
evidence are still required.
[Runbook](../implementation/milestone-t05.md#claim-exists-but-no-matching-pull-request-is-visible).

GitHub branch-based creation has no atomic expected base/head condition. Rechecks narrow
races and response validation refuses mismatches, but cannot undo an external effect.
Hosted enablement requires controls over concurrent privileged repository/ref changes
and a repository-scoped credential. This local acceptance does not certify an external
race-free service. Receipt status is historical observed state, not permanent remote state.

No hosted product publication, live inference, deployment, production database operation
or external spending occurred. Local disposable PostgreSQL ran real synthetic transactions.
Windows/Linux publisher and Windows PostgreSQL-fixture execution are not accepted here.
Symbolic review refs, commondir and non-files ref storage remain unsupported and deny.

## Documentation, independence and integration

ADRs 0030 and 0031 record the authorized development profile and isolated Git boundary.
ADRs 0016, 0017, 0020, 0021 and 0029 were reviewed. README, roadmap, changelog, canonical
context, operating rules, governance, contribution guidance, architecture/diagrams,
T04/T05 implementation, deployment and troubleshooting scope were reconciled.
T04 PR #3 records historical macOS containment and queued recovery at `22f2de0`; that
revision is an ancestor of its merged `a79cf54`. Linux containment/internal-step recovery
and concrete deployment-plan composition remain open; no historical acceptance is invented.

No new package, provider or platform dependency was introduced. Git stays in Worker,
PostgreSQL stays in its adapter, no new runtime default was added, and the original
configurable subscription-first native macOS profile is preserved. Existing Unix candidate
storage and optional GitHub transport remain explicit adapters. Product controls are intact.

Private integration completed: candidate `2d7be9f9315e912afed05e18f6cdd8ce30ef6bb1`,
merge `70c5eff3cc8305b417b6aff78d6224d2276b5ffa`. Feature push, merge, main push and
remote-main verification exited 0. The merge tree equals the tested candidate; working
tree was clean. Initial sandbox DNS failure was retried through authorized execution. Remote verification workflows were confirmed disabled;
private visibility was verified. The private-plan branch-rules endpoint returned 403,
so independent strict remote enforcement remains a mandatory pre-release gate, not an
assumption. No history rewrite or historical branch/worktree deletion is authorized.
