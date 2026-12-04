# T08 acceptance ledger

Status: mandatory scoped offline acceptance passed; privately integrated at
`f5a9bd9e785335dd48d9ae89d8ac249a8fddab32`.
Baseline `a8554611bd68c4ec48938707aa3c3bc109d9e01b` (T07 privately integrated).
Environment: macOS ARM64, .NET 10.0.404, disposable PostgreSQL 17.12.
This receipt does not establish live issuer, vendor, production or cross-platform acceptance.

## Executed gates

| Gate | Evidence and result |
| --- | --- |
| T08-1 adoption | Pure projection verifies 6/10 eligible human activity and repeat 3/4, 24-hour eligibility union, exclusions and unknown classification. Disclosure separately suppresses sparse aggregate groups; raw arithmetic is not permission to publish. |
| T08-2 efficiency | Canonical immutable fixture: 12 tasks, 8 accepted, 14 attempts, 96,000 tokens = 12,000/accepted, including unsuccessful work. Partial metering, zero accepted, cache semantics, incompatible/unknown cohorts and overflow guards verified. |
| T08-3 provenance | Separately deserialized replay, late cutoffs, conflicting/forked corrections, initial requester/revision, template forks, mode switches and immutable run bindings verified. Old admissions cannot become new cohorts through recent retries after retention. |
| T08-4 reviewed causes | Owner decisions and system retries are not input gaps. Mature linked regression is 1/6 with 2 immature; missing tracking/binding remains unknown. Old-run follow-up cannot affect a newer accepted Build run. First review and later submissions remain distinct. |
| T08-5 disclosure | Real service/API tests cover self/named/resource rights, report-only scopes, cross-workspace/revoked access, audited named task reads, redaction interleaving and retention. Positive 11-eligible/10-active aggregate release, singleton outcome suppression, frozen updates and export parity verified. |
| T08-6 coaching | Three deterministic rule families; zero to five cards with cohort, counts, evidence, action, limitation and follow-up. Reproducing-test-first, sparse suppression and no unsupported blame verified. Illustrative onboarding/template-effect rules are not claimed implemented. |
| T08-7 clients | Actual CLI to real loopback Kestrel API parity with reflection disabled. Optional portal/CLI structured checks and 14 rendered Chromium checks: four disjoint weeks, table/chart values, partial/suppressed states, keyboard correction, revoked data and workflow isolation. Browser uses synthetic intercepted issuer/API responses, not a live deployment. |
| T08-8 adapters | Synthetic external confirmations replay through the actual projection; derived aggregate exact field allowlist verified. Real service DeliverAsync authorization/version/disabled gates exercised with a deduplicating synthetic receiver. No sink is registered for background or live delivery. |
| Persistence | Both additive migration lineages (10/1010), replay/checksums, runtime SELECT/INSERT/DELETE and denied UPDATE/excess or missing privileges, concurrency, restart, revoked replay, scheduler-locked redaction fence and retention. Full scheduler bytes unchanged by reporting pruning. Old SQL unchanged. |

`PLAYWRIGHT_MODULE=/private/tmp/orchestrix-t06-browser/node_modules/playwright
PLAYWRIGHT_BROWSERS_PATH=/private/tmp/orchestrix-t06-browser/browsers
bash scripts/verify-reporting.sh` exited **0**. The runner installs nothing and uses
new disposable database resources only. Detailed log: `diagnostics/t08/integrated-reporting-final.log`.

Counts are separate, not summed across wrapper and inner checks:

- 10 Python tests: Core 1, server 1, clients 2, PostgreSQL 6; 0 failed/skipped.
- Core: 24 scenarios; server: 64 checks including 19 aggregate checks.
- Client contracts: 22 CLI + 11 portal checks; rendered browser: 14 checks.
- PostgreSQL: 50 new reporting assertions across both lineages plus preserved T05
  acceptance groups. The 6 wrapper tests include the 4 existing T05 persistence tests.

## Regression and build

`bash scripts/verify-milestone-offline.sh` final exit **0**: 15 projects, 2 existing
NU1510 warnings, 0 errors; **416 passed**, 0 failed/skipped (231 application,
87 persistence, 6 context, 8 managed tools, 10 routing, 74 scripts).
`diagnostics/t08/regression-accepted.log` records the exact command outputs.

The affected existing client runner `bash scripts/verify-clients.sh` exited **0**:
6 Python tests / 148 internal checks and 20 rendered browser checks, 0 failed/skipped.
This was justified by T08 changes to shared CLI/portal behavior and the extra status
region. The original waiting-state assertion now targets its same `#status` element;
its expected behavior is unchanged. No unrelated completed milestone was restarted.

Core dependency verification and private-profile Git integrity exited **0**. Exact
approval fixture catalog validation (`dotnet run --file tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`)
exited **0** after its required migration-list extension; all approval, stale-revision,
isolation and concurrent-replay assertions remained unchanged. All previous migration, LICENSE and strict-tool bytes are
retained. No package dependency was added.

## Failures and corrections

The first cumulative run exited **1**: `MigrationTwoEmbedsRelationalAndPrivilegeBoundaries`
in `tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs` expected migrations
1–9, while the actual catalog correctly included new 10. Only its exact list and
explanation were extended; historical checksum and SQL privilege assertions remain.
Final regression passed. A targeted restore attempt stalled before any assertions;
it was cancelled and is not test evidence, even though its wrapper returned 0.

Focused development failures were retained and corrected:

- New fixture prerequisite, enum, occupancy, expected evidence count and source-layout
  mistakes; wrapper count updated only when an additional scenario actually ran.
- Zero-duration invite/accept membership intervals rejected by the projection: adapter
  omits empty intervals. Known noninvoked dispatch records no longer inflate metering. Final review also
  found interrupted completions could default to zero; they now remain expected,
  incomplete attempts. Both explicit-zero and default-unknown interrupted cases pass.
- Default ImmutableArray fingerprint serialization and new example's working-directory
  path; the latter now resolves the repository root. New CS8602 fixture warning fixed.
- Real CLI membership read exposed implicit JSON metadata in WorkspaceApi. Generated
  Web-default metadata preserves its response representation. Automatic review rejected
  removing the fixture's reflection-disabled setting; that change was not applied.
- Denied HTTP/1 requests on the zero-default-body listener could abort during draining;
  rejection closes the connection. Synthetic bearer text collided with a fixture audience
  label; the fixture label was changed, credential redaction retained.
- Initial PostgreSQL retention assertion compared nested ImmutableArray references;
  full source-generated scheduler byte comparison now verifies no ledger/history mutation.

Independent review corrected named-task access/audit bypasses, aggregate regime-label
leakage, insufficient contributor-cell checks, unsafe before/after refresh, redaction
races, retention attribution, first-review semantics and accepted-run follow-up binding.
No assertion was weakened merely to pass. Final integrated checks cover these repairs.

Existing warning families remain unsuppressed: NU1510 Hosting reference and CA1416
UnixCreateMode sites. Some linked historical fixtures emit CS9124; no new compiler
warning remains in the final Core or CLI builds. Native AOT publication is not claimed.

## Boundaries and review

Reporting is disabled by default. Configuration and new migrations are opt-in; grants
never create execution, spending or publication authority. Human-reviewed outcomes
remain distinct from PR publication. Existing subscription-first macOS defaults are
unchanged, Core has no vendor SDK and new reporting adds no platform dependency.
The original platform evidence remains scoped; new T08 execution is verified on
macOS ARM64 only. Windows/Linux T08 runtime and live tenant paths remain unverified.

Aggregate releases are deliberately conservative: sparse groups are fully suppressed;
first safe weekly release is immutable and changes suppress subsequent disclosure.
This may withhold updated aggregates while authorized self reports remain current.
Retention drops a whole reporting correction stream when its oldest record expires.
Run-bound follow-up needs explicit observable tracking; missing historical facts stay
unknown. No formal differential privacy, causation or personnel score is claimed.

Concurrent external changes after the final authorization check cannot be atomically
undone. No background sender or live vendor connector is configured. Sink receivers
must honor the stable workspace/delivery idempotency key; no exactly-once network
claim is made. Product deployment composition/ingress and other T07 live gates remain
open. See [V1 readiness](v1-readiness.md) and [configuration](../../deploy/reporting/README.md).

ADRs 0016/0020/0029/0032/0033 were reviewed; ADR 0034 records reporting choices.
README, roadmap, changelog, configuration, CLI guide, architecture diagrams, crypto
inventory, troubleshooting and canonical context were updated. Supplied target assets
and historical evidence were preserved. Detailed logs stay local under diagnostics.
No live inference, external spending, hosted publication, production database operation,
CI activation or public release occurred.

[Repository-relative changed-file inventory](t08-files.txt). The accepted source tree is bound
to the integration commit above. Subsequent receipt-only edits do not change production
or test artifacts.


## Private integration receipt

Feature push, fast-forward integration, main push and remote-ref verification exited 0.
Local main, remote main and the preserved feature branch matched `f5a9bd9` immediately
after integration. The working tree was clean. Three repository verification workflows
remained disabled and private visibility was verified. This closing documentation
commit records the result without changing the accepted production/test tree.
The task stops at the pre-release boundary; strict governance, CI and visibility are
unchanged under the latest explicit operator directive.
