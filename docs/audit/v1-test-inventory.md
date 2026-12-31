# V01 verification inventory

For remaining V1 milestones, apply the [V1 qualification scope](v1-qualification-contracts.md#binding-v1-qualification-scope) when selecting mandatory suites. Historical inventory counts include suites from withdrawn programmes. Keep their actual outcomes and identify owner-withdrawn entries separately when deriving current mandatory totals. Preserve retained assertions in mixed suites.

Audit tree `31a1983e0129cfbbc1eea22dd165a013da769104`. These are historical outcomes and source-level checks. V01 did not rerun inference, database, browser or regression suites. Unbound results below must be verified against the future candidate.

## Count reconciliation

The common reference subtotal is 392 = 231 distinct application harness tests + 87 persistence harness tests + 74 Python database setup tests. B added 25 portable P tests, 15 P.2, 39 B (26 queue/accounting + 10 dispatch + 3 database catalog), and 36 independent Python (30 integrity + 3 schema + 3 source preservation). Thus 392 + 25 + 15 + 39 + 36 = **507**. Its 18 real disposable database groups were separate. For B candidate `d2f004784e7b2ac28ee64bd3fd1893ee73fde3d0` the hosted total of 890 counted 392 reference + 36 independent + six platform runs (79,79,78,78,74,74). The 12 capability skips belong to those repeated target runs. [B receipt](../verification/milestone-b.md)

T08 source `f5a9bd9e785335dd48d9ae89d8ac249a8fddab32` reported 392 + 6 context + 8 managed tools + 10 routing = **416**, zero failures/skips. The apparent decrease of 91 equals 115 separately run B/P/independent cases minus 24 additional solution cases. Neither a project deletion nor a reduction in the application/persistence counts explains it. All five test project entries exist in Orchestrix.slnx. scripts/verify.sh cross-checks distinct names for the application and persistence suites, but scripts/milestone_report.py does not require the three newer suite summaries. Thus future silent omission of one newer suite need not fail that count gate. Inspect each suite output. T08 additionally ran 10 reporting wrappers (including four inherited database tests), 14 rendered browser checks, six legacy client wrappers and 20 legacy browser checks. The 148 internal client assertions and 24 core, 64 server, 33 client and 50 database reporting checks describe coverage inside suites. Do not sum these as independent tests. [T08 receipt](../verification/t08-outcomes.md)

## Runner boundaries

Default local command is `bash scripts/verify-milestone-offline.sh`. This builds the solution, runs its test targets through scripts/verify.sh, invokes scripts/postgresql/test_offline.py, checks two immutable SQL resources, and checks whitespace. Dependencies include .NET 10 SDK, Bash, awk, Git, Python and restored packages. No live service is required. On private main CI is disabled. References below to CI describe checked-in workflow definitions, not execution. offline-regression.yml defines a macOS reference job, Linux architecture and independent jobs and six portable target jobs. The independent glob `tests/independent/*/test_*.py` omits deeper reporting folders, browser JS and governance/tests. Neither standalone reporting nor client shell runner is registered as a whole. Its Linux independent job builds the exact standalone CLI with the pinned .NET SDK and supplies its DLL to the CLI help regression; the job has a 25-minute timeout and does not install all underlying database/browser dependencies. Historical hosted success does not establish that this workflow would pass today.

## Protected behavioural contracts

Compared Git objects at B, 589f01b, 2d7be9f, 584354a, a855461 and f5a9bd9. From private-profile baseline 589f01b to audit HEAD the application test registrations and cumulative runner scripts were unchanged. Existing PostgreSqlRepositoryTests exact catalog expectation extended from seven to nine to ten. T05 publisher switched anonymous/reflection JSON to nodes/stream parsing, retained exact field semantics and Git object/ref rejection, added two object formats and hostile destination checks. T05 approval switched its persisted-intent roundtrip to generated metadata, kept authority/expiry/revision assertions and added cross-workspace, stale-base and unique effect assertions. T06 extended golden compatibility from 25 to 26 with an additional pinned report digest. T08 changed the browser selector to the same specific workflow status element when reporting introduced another status. Exact lists in T06JourneyChecks, T05ExactApprovalChecks, WorkflowControlChecks and counts in both PG fixtures gained migration 10/1010. test_issue_revision.py corrected printed checks from three to four. No deletion of an existing scenario identified in these deltas. This is a source comparison, not an equivalence proof for every historical assertion. Strict governance, semantic review and executed tests address different risks.

**Confirmed stale assertions outside the 416.** MilestoneBDatabaseChecks.cs lines 16–17 and 53–60 expect seven ordered rows and seven migrations applied. MilestoneP2Checks.cs lines 118–119 and 152 onward expect a plan ending at 1007 and transaction events through that migration. The catalog and T08 database acceptance include 10/1010. scripts/check-portable-p2.py discovers both files. Their literal expectations cannot match this catalog. V01 did not execute these tests or assign an exit code. Repair the exact lists and event sequence while preserving migration-3 accounting SQL, earlier checksums, fault and grant assertions, then rerun independently and on each claimed platform. The count reconciliation does not close this regression gap.

## Executable inventory

Paths below identify the registration root and executable command. Unless specified, fixtures are offline synthetic with no external credentials. A missing exact receipt means no result at this audit tree can be inferred. The historical database and HTTP fixtures exercise real local infrastructure with synthetic identities. They do not establish remote platform/provider behavior.

### SDK projects

| Contracts | Focused invocation (.NET 10) | Cumulative / defined CI | Recorded outcome |
| --- | --- | --- | --- |
| Context | `dotnet run --project tests/Orchestrix.Context.Tests/Orchestrix.Context.Tests.csproj` | solution + macOS CI | 6 passed at f5a9bd9 |
| ManagedTools | `dotnet run --project tests/Orchestrix.ManagedTools.Tests/Orchestrix.ManagedTools.Tests.csproj` | solution + macOS CI | 8 passed at f5a9bd9 |
| Management | `dotnet run --project tests/Orchestrix.Management.Tests/Orchestrix.Management.Tests.csproj` | explicit only | No current candidate receipt |
| MemberCredits | `dotnet run --project tests/Orchestrix.MemberCredits.Tests/Orchestrix.MemberCredits.Tests.csproj` | explicit only | No current candidate receipt |
| Observability | `dotnet run --project tests/Orchestrix.Observability.Tests/Orchestrix.Observability.Tests.csproj` | explicit only | No current candidate receipt |
| Persistence | `dotnet run --project tests/Orchestrix.Persistence.Tests/Orchestrix.Persistence.Tests.csproj` | solution + macOS CI | 87 passed at f5a9bd9 |
| Providers.Codex | `dotnet run --project tests/Orchestrix.Providers.Codex.Tests/Orchestrix.Providers.Codex.Tests.csproj` | solution + macOS CI | 231 passed at f5a9bd9 |
| Routing | `dotnet run --project tests/Orchestrix.Routing.Tests/Orchestrix.Routing.Tests.csproj` | solution + macOS CI | 10 passed at f5a9bd9 |
| WorkSources | `dotnet run --project tests/Orchestrix.WorkSources.Tests/Orchestrix.WorkSources.Tests.csproj` | explicit only | No current candidate receipt |
| Workflows | `dotnet run --project tests/Orchestrix.Workflows.Tests/Orchestrix.Workflows.Tests.csproj` | explicit only | Exit 0, silent, earlier T05 state |

### Portable file applications

| Fixture / behavioural domain | Last identified receipt or limit |
| --- | --- |
| `tools/OrchestrixHost/tests/CoreApiIdentityChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/CoreClarificationChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/CoreScheduledExecutionChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/CoreStepInputChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/MilestoneBChecks.cs` | 26 at B |
| `tools/OrchestrixHost/tests/MilestoneBDatabaseChecks.cs` | 3 offline +18 disposable groups at B; stale |
| `tools/OrchestrixHost/tests/MilestoneBDispatchChecks.cs` | 10 at B |
| `tools/OrchestrixHost/tests/MilestoneCChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/MilestoneGChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/MilestoneP2Checks.cs` | 15 macOS B candidate; stale |
| `tools/OrchestrixHost/tests/T01IdentityChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/T01MembershipChecks.cs` | No exact current-tree execution established |
| `tools/OrchestrixHost/tests/T05BuildReviewChecks.cs` | 10 earlier T05 state |
| `tools/OrchestrixHost/tests/T05DraftPublisherChecks.cs` | pass 2d7be9f, Git objects on Unix |
| `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs` | pass f5a9bd9; count unstated |
All these files are selected by scripts/check-portable-p2.py via PortableEntryPoint.csproj. Run with `python3 -I -B scripts/check-portable-p2.py`. They are outside the cumulative script and inside the disabled six-target workflow definition. Standalone T05 commands also support `dotnet run --file <path>`. The separate portable baseline `python3 -I -B scripts/check-portable.py tests` compiles verification/MilestonePChecks.cs with NativeInferenceFixture.cs, 25 historical B passes. Model execution here uses a fixture.

### Registration reconciliation, 25 December 2026

The cumulative runner refused to list its inventory, because eleven test files from the
Issue #50 work and PR #60 had no registration. All are registered now:

- `v1-cli-help` (103), `v1-native-ingress-window` (7) and
  `v08-legacy-review-installed-journey` (6) run as mandatory selectors.
- `v08-personal-build-inflight-authority` grew from 20 to 34 test bodies. The only class
  left out, `TypedNativeCarriedFAuthor`, replays a private artifact of a pilot run.
- Seven sender rebind checks need an authorized stopped pilot, and the timed revocation
  check needs the exact built native bridge. `MANUAL` in
  `scripts/v1_reference_extensions.py` lists each with its reason. They are registered and
  excluded, never counted as passed.

Three suites pin the exact migration list and stopped at migration 52. They now cover 61
and 1061, and `MilestoneP2` pins the bytes of the forward sender corrections. On macOS, run
the cumulative suites with a `TMPDIR` that has no symbolic link, and from a custody root
outside `~/Documents`. The product refuses linked paths and folders with access rules.

PR #60's follow-ups also changed `.github/workflows/offline-regression.yml` to build the CLI
before the help tests. The strict V1 baseline pins the approved bytes of that file, so the
consolidation keeps the approved version. The change is retained in commit `5db5a301` and
needs its own approval when the strict profile is restored. Until then the disabled remote
workflow would fail on the help tests. The local selector above is unaffected.

**Renewed retry window (Issue #56, 27 December 2026).** New file:
`tests/independent/v08/test_renewed_unsent_review_retry_window.py`, now six installed journeys
with synthetic GitHub and model fixtures. **It is not registered yet:** registration changes
protected files and needs its own approval. Until then `scripts/verify-v02.py` refuses to start
(`registration differs`), so the cumulative run, `v08-registration-contract` and the independent
CI groups that load the same inventory fail too, not only this test.

Tested on the reference Mac with the exact files later committed as `a50b5a34`, over `e9a9f645`.

| Test | Before the fix | With the final fix |
|---|---|---|
| `RenewedRunWaitsForItsApprovedRetry` | failed as intended | passed 11 of 12 runs |
| `RenewedRunBlocksAfterItsRetryWindow` | passed; fails as intended with the 28 December check below | passed, 1 run |
| `FreshReviewKeepsItsStartLimit` | not run | passed, 1 run |
| `RenewedUncertainRevisionWaitsForItsAuthorizedRetry` | failed as intended | passed, 1 run |

The failed run was an approved recovery refused with 422 (`WorkUnavailable`) inside its window.
The very likely cause is older than this fix: the Docker readiness check takes an exclusive
lock without waiting, so it refuses when the background worker holds the lock. Tracing showed
this refusal with and without the fix, but that failed run was not traced itself. The lock is not
corrected here, so this test can still fail occasionally.

An earlier version of the fix could block a run when the recovery registered its successor
between two reads. The final version closes that gap. There is no deterministic test for that exact
point; the evidence is the code order and the 12 repeated runs. A later gap is covered below.

Related existing tests:
- passed with the final fix: `PersonalNativeUnsentReviewInstalledJourney`, `TypedNativeUnsentReview`;
- passed with the first version only, not rerun: `TypedNativeUnsentAuthorBlocks`,
  `TypedNativeUncertainRevision`, `TypedNativeRetiredOutput` and
  `Confluxor.Workflows.Tests --build-lifecycle`.

Limits: the waiting test seals a 20 s retry window, because on this Mac a retry could miss the
10 s one. The sent, unresolved case is tested with a revision, not a review.

**After merging `dev` at `0d69ded2` (28 December 2026).** `RenewedRunBlocksAfterItsRetryWindow` now also
checks that the run blocks no earlier than its 10 s window. Without the fix it fails (blocked 5.07 s
after the renewal). With the fix it passes (10.46 s). All four new tests passed once on the merged files,
on the reference Mac. `Confluxor.Workflows.Tests` and `scripts/verify.sh` passed.

Related existing tests on the merged files:
- passed: `PersonalNativeUnsentReviewInstalledJourney`, `TypedNativeUnsentReview`,
  `TypedNativeUnsentAuthorBlocks`;
- `TypedNativeUncertainRevision` failed once at its first review (`PolicyDeferred`), before any
  renewal, and passed when rerun, with and without the fix. That step then passed 11 times with the
  fix and 10 times without it. The cause of the one failure is not known;
- `TypedNativeRetiredOutput`: the first run was interrupted when the Mac slept and
  failed; the rerun passed.

**Two more journeys after review (30 December 2026).** They are `RenewedRunWaitsUntilTheExactRetryCutoff`
and `RetryRegisteredJustBeforeTheFault`. Their driver sets the time that the worker observes, and can hold
real workers at a chosen point. The database keeps its own clock.

Before, a worker looked at the latest attempt, read the deadline and recorded the fault in separate steps, so
an old decision could block a run whose newer attempt was already registered. The fault now checks for a newer
attempt of that stage under the scheduler lock:

| What the older worker saw | Newer attempt registered |
|---|---|
| stage window closed (`ExecutionDeadlineExceeded`) | the run stays open |
| run deadline passed, but it has not passed now | the run stays open |
| run deadline passed, and it has passed now | the run blocks (`RunDeadlineExceeded`) |
| installation, project or principal revoked | the run blocks (`AuthorityRevoked`) |

Without a newer attempt nothing changes. The same check covers the older wait within one checkpoint, which has
no race test of its own.

Results on the reference Mac. The rows without the check and with a first version ran in private copies.

| Product code | `RetryRegisteredJustBeforeTheFault` |
|---|---|
| without this check | failed as intended: the run blocked, although its retry had been sent and answered |
| first version, which let a newer attempt override every reason | failed as intended: all three revocations and the passed run deadline were missed |
| final version | passed; the retry was sent once and the run went on to verification |

With the final version these also passed: `RenewedRunWaitsUntilTheExactRetryCutoff`; together in one run the
fresh-stage limit and the renewed retry (`FreshReviewKeepsItsStartLimit`, `RenewedRunWaitsForItsApprovedRetry`,
still waiting 7.15 s after the renewal, and `RenewedRunBlocksAfterItsRetryWindow`, blocked 10.59 s after it);
`TypedNativeUnsentReview`; `TypedNativeUnsentAuthorBlocks`; `Confluxor.Workflows.Tests`; `scripts/verify.sh`.
These passed with the first version and were not repeated: `RenewedUncertainRevisionWaitsForItsAuthorizedRetry`,
`PersonalNativeUnsentReviewInstalledJourney`, `TypedNativeUncertainRevision` and `TypedNativeRetiredOutput`.

Limits:
- in the journey the retry is sent before the real window closes, and the old decision arrives after it. A
  retry that is still queued when the window closes is not sent;
- the workers are held before the fault transaction starts, so waiting for the lock itself is not tested;
- a renewal alone, without a newer attempt yet, does not make an older deadline decision invalid;
- `tests/independent/persistence/test_t05_postgresql.py` could not start: this Mac has no PostgreSQL 17 tools.

Linux: the new tests stop at their first step, because the shared fixture driver runs only on macOS.

Not run: the full cumulative regression, other platforms, any live provider or live GitHub.

### Independent Python entry points

| Run python3 -I -B followed by path | Registration (all outside cumulative) | Historical source/receipt |
| --- | --- | --- |
| `governance/tests/test_first_version_owner_signoff.py` | outside independent CI glob | 2d7be9f, 1 |
| `tests/independent/clients/test_cli.py` | one-level independent CI glob | f5a9bd9, 6 wrappers together |
| `tests/independent/cli-help/test_cli_help.py` | `v1-cli-help` (103 tests) builds the CLI and sets `CONFLUXOR_CLI` | Issue #50 PR #60 and the consolidated command catalogue; run natively on the reference Apple Silicon Mac, 103 tests |
| `tests/independent/clients/test_t06_journey.py` | one-level independent CI glob | f5a9bd9, 6 wrappers together |
| `tests/independent/clients/test_t06_server.py` | one-level independent CI glob | f5a9bd9, 6 wrappers together |
| `tests/independent/clients/test_team_portal.py` | one-level independent CI glob | f5a9bd9, 6 wrappers together |
| `tests/independent/governance/test_development_profile.py` | one-level independent CI glob | 2d7be9f, 8 profile / 30 integrity |
| `tests/independent/governance/test_integrity.py` | one-level independent CI glob | 2d7be9f, 8 profile / 30 integrity |
| `tests/independent/persistence/test_t05_postgresql.py` | one-level independent CI glob | f5a9bd9 via reporting, 4 inherited wrappers; V1 `T05CarriedBuildAuthorAcceptance` checks the input-limit reason, carried-author renewal refusals, evidence replay, author re-registration denial, review registration and unchanged reservations on both lineages; V1 `T05LegacyBuildAdoptionAcceptance` registers completed-author import, review-only lease and unchanged original accounting on both migration lineages |
| `tests/independent/v08/test_legacy_review_installed_journey.py` | one-level independent CI glob; explicit Issue #50 installed regression | Synthetic four-process Host journey through typed successor admission with dispatch closed, legacy author adoption, distinct review, Docker verification, commit and native draft; confirms the original uncertain review and held unknown usage remain intact. Slow-review variants cover a client-driven continuation beyond the CLI header deadline and a pump-driven renewed review. `PersonalNativeUnsentReviewInstalledJourney` covers the Issue #50 pilot shape: a one-attempt successor review committed but never claimed, refused renewal and retry while it is uncertain, administrator reconciliation in which the restricted native sender fences and attests it as not sent (zero-use settlement), renewal, and one approved recovery under the renewed checkpoint sent through the native sender, then pump-driven Docker verification, candidate and synthetic draft. `PersonalClosedExpiredUnsentReviewInstalledJourney` (C7c) stops after that uncertain review, lets the rotated grant and catalogue observation expire, runs the Host's startup provisioning read in a closed recovery process (a baseline below the route requirement passes only through the pinned v2 output policy; without it, or with a withdrawn credential epoch, it refuses), requires an open start to refuse before readiness, then starts the Host closed, reaches readiness, reconciles the review as an attested zero-use non-send and confirms that renewal and recovery refuse without any further send. Every variant asserts that the run never records an `ArtifactIntegrityError` continuation fault. No live provider or GitHub effect. |
| `tests/independent/v08/test_personal_build_inflight_authority.py` | one-level independent CI glob; `scripts/v1_reference_extensions.py` (34 tests); explicit Issue #50 installed regression | Run 160 in-flight cancellation and typed personal catalogue journeys through the real restricted sender role. `TypedNativeUncertainRevision` seals one attempt per stage and drops the revision's connection after it is sent, leaving it `ReconciliationRequired`/`UncertainDispatch`. Both an ordinary and an uncertain recovery are refused, as is a stage renewal without a later grant. After an execution renewal and catalogue sync, `renew-admitted-stage` names the dispatch (replayed idempotently). A pump continuation before the recovery neither sends nor registers. The run's principal is a workspace administrator, as the recovery requires. It refuses a recovery without `uncertain`, accepts exactly one successor and refuses a second. The final review and verification then accept the successor. The test checks five requests, an identical resent request, one accepted output per stage, none for the dropped dispatch, and an unchanged ledger and history for that dispatch. `TypedNativeLaterRoundRecovery`, `TypedNativeLapsedRound` and `TypedNativeExhaustedRevisions` cover sealed multi-round runs: recovery in round 2, a grant that lapses between rounds, and rejection after the last round (registered; not yet passed). `TypedNativeUncertainRevision` passed on 24 December 2026 at the working tree on `ece20176`: 1 test, exit 0, 1,246.9 s. `CatalogueRenewedInFlight` renews the qualification receipt about every 10 ms during an in-flight author and requires the same request to complete with no revocation (replacement F's race; the previous runtime cancels it at once). `TypedNativeLongAuthor` proves that a sealed 900 s window (migration 1057) admits a 330 s author and that the database refuses expired, beyond-window, wrong-epoch, wrong-dispatch, runtime-role and settled requests. `TypedNativeUnsentAuthorBlocks` proves that a database-refused, attested-unsent author blocks with `ExecutionDeadlineExceeded` once no recovery fits, with no new attempt, send or reservation. `TypedNativeCarriedAuthor` blocks an undispatched review, syncs the catalogue, renews it with bounded operator evidence and carries the completed author through review, revision, final review and verification. It checks four calls with no second author, evidence in the three later requests, literal markup in every prompt and unchanged author reservations. It runs at pilot timing (900 s route): a 12-minute renewal is refused without change and a 50-minute one is accepted. `TypedNativeCarriedFAuthor` (optional, not registered) repeats it on replacement F's sealed source, issue text, policy shape and 262,144-byte route with F's recorded author edits; it runs only when `INFLIGHT_F_AUTHOR` and `INFLIGHT_F_ISSUE` name the digest-pinned private inputs and otherwise skips; `INFLIGHT_F_EVIDENCE` optionally supplies the recovery's pinned reviewer evidence. It found the default-escaped sender permit that exceeded its bound for F's review. `TypedNativeUnsentReview` (not registered) refuses the second round's review before it is sent, renews the blocked run without a dispatch and retries that review once under an approved recovery; it passed on 25 December 2026: 1 test, exit 0, 1,246.7 s. `TypedNativeContinuedRun` and `TypedNativeContinuedDamaged` (not registered) seal a replacement that continues from the last candidate of a rejected run, and refuse one whose recorded digest was altered. `TypedNativeFailedChecks` accepts a wrong candidate, fails it in the contained check and expects the next round to receive the recorded report and pass; `TypedNativeFailedChecksExhausted` expects `RequiredChecksFailed` after the last sealed round. |
| `tests/independent/v08/QualificationRefreshChecks` | `scripts/v1_reference_extensions.py` (`native-qualification-refresh`, 18 checks); macOS native fixture | Real receipt store, Worker route and in-flight predicate under catalogue renewal: rename-superseded receipt reads, a renewal after the sampled instant (stage authority, quote, routing), concurrent publishers and continuous real-time renewal never refuse; withdrawal, credential rotation, a removed receipt, expiry, an expired run grant, future evidence, a pre-activation instant and a hard link still refuse; signed evidence keeps its verification instant. Each corrected gap fails on the previous code. |
| `tests/Confluxor.Workflows.Tests/SourceEquivalenceChecks.cs` (`--source-equivalence`) | explicit V1 affected regression | Verifies independently hashed source artifacts across distinct run IDs, permits only capture-local run/time differences, and rejects changed file bytes. Run with an owner-private `CONFLUXOR_SOURCE_TEST_ROOT`. |
| `tests/independent/pilot/test_mixed_review_rebind.py` | explicit authorized stopped-pilot native check | Generates the Host's actual mixed-history SQL for prior and review-inclusive policies, requires the prior refusal and corrected acceptance under PostgreSQL read-only mode, and retains private stderr receipts. It needs a stopped isolated profile and real owner-private historical evidence; it is not part of unattended CI. With `--require-adopted-successor` it also requires the adopted-successor exception to accept the reconciled history, and to refuse when the adoption is absent and under each of four tightened clauses: a non-send receipt for another dispatch, a provisional zero-occupancy or unknown-usage record counted as usage, and zero use counted as retained. |
| `tests/independent/pilot/test_uncertain_stage_run_rebind.py` | explicit authorized stopped-pilot native check | Generates the Host's actual mixed-history SQL and evaluates it on a private single-user copy of a stopped pilot whose history holds a Build run waiting, uncancelled, at its revision with a sent and unresolved attempt (replacement F). It accepts the real history and the run blocked (resumable to `Revising`) for `UncertainDispatch`, `ExecutionDeadlineExceeded` or `RunDeadlineExceeded`. It refuses 21 shapes: a claimed or ungoverned run, `Verifying`, an integrity or rejection block, and an unresolved attempt that is live, has an unexpired lease, is terminally settled, confirmed or from a foreign provider. It also refuses a completed attempt that is unconfirmed, unsettled, holding or foreign, a live later stage, a run reservation or draft intent, and four weakened clauses, including removal of the run or request exemption. Like the other rebind regressions it is not in the cumulative glob registration (pre-existing gap). 4 accepted / 21 refused, exit 0, on the verified cold copy of 2026-12-24. |
| `tests/independent/pilot/test_resumable_run_rebind.py` | explicit authorized stopped-pilot native check | Generates the Host's actual mixed-history SQL and evaluates it on a private single-user copy of a stopped pilot whose history holds a Build run Blocked at Review after a settled author (waiting for a carried-author renewal). It requires the real history, the RunDeadlineExceeded reason and a second settled author to be accepted, and 20 shapes to be refused: a claimed or ungoverned run, another lifecycle, stage, reason or resume target, an unconfirmed, unsettled, holding, reconciling, ungoverned or foreign author, a settled or live review attempt, no attempt, a run reservation or draft intent, and three weakened clauses. Like the terminal, blocked and unresolved rebind regressions it is not in the cumulative glob registration (pre-existing gap); the F recovery procedure runs it in `validate`. 3 accepted / 20 refused, exit 0, at the candidate source on 2026-12-23. |
| `tests/independent/pilot/test_issue_revision.py` | one-level independent CI glob | a855461, 17 wrappers together |
| `tests/independent/pilot/test_operational_controls.py` | one-level independent CI glob | a855461, 17 wrappers together |
| `tests/independent/pilot/test_pilot_plan.py` | one-level independent CI glob | a855461, 17 wrappers together |
| `tests/independent/pilot/test_t07_postgresql.py` | one-level independent CI glob | a855461, 17 wrappers together |
| `tests/independent/portable/test_runner_source_preservation.py` | one-level independent CI glob | 2d7be9f, 3 each |
| `tests/independent/portable/test_schema_contract.py` | one-level independent CI glob | 2d7be9f, 3 each |
| `tests/independent/publication/test_t05_boundaries.py` | one-level independent CI glob | 2d7be9f, 1 wrapper/9 inner |
| `tests/independent/release/test_release_evidence.py` | one-level independent CI glob | 2d7be9f, 4 |
| `tests/independent/reporting/clients/test_reporting_clients.py` | outside independent CI glob | f5a9bd9, reporting runner above |
| `tests/independent/reporting/core/test_outcomes.py` | outside independent CI glob | f5a9bd9, reporting runner above |
| `tests/independent/reporting/postgres/test_reporting_postgresql.py` | outside independent CI glob | f5a9bd9, reporting runner above |
| `tests/independent/reporting/server/test_reporting_server.py` | outside independent CI glob | f5a9bd9, reporting runner above |
| `tests/independent/serialization/test_t05_serialization.py` | one-level independent CI glob | 584354a, 1 wrapper/26 inner |

The clients runner also runs Node source/contract checks and PortalBrowserChecks.mjs. Reporting uses four explicit discovery roots plus ReportingPortalBrowserChecks.mjs. Both require isolated Playwright/Chromium for rendered checks. Server/CLI checks exercise loopback Kestrel. Database suites need disposable PostgreSQL tools and the .NET SDK. Pilot tests exercise isolated restart and restore, both lineages and controlled stop, not an EC2 deployment. Shell entry points are `bash scripts/verify-clients.sh`, `bash scripts/verify-reporting.sh`, and `python3 -I -B -m unittest discover -s tests/independent/pilot`. T05/T06/T07/T08 individual receipts contain wrapper and nested counts.

## Other gates and residual coverage

- governance/architecture.py checks Core project dependencies. governance/integrity.py, governance/github_gate.py and governance/development.py cover strict Git identities, remote evaluation and active development profile respectively. Historical failed App-token creation is not enforcement evidence. scripts/check-release-evidence.py validates release evidence format. A passing validator does not establish that an actual release artifact qualifies.
- scripts/postgresql/verify-milestone.sh and verify-security.sh are live operational paths with host/database prerequisites. See [A final receipt](../verification/milestone-a-final.md). B database harness takes explicit --fresh-isolated-test and a loopback port. Pilot/reporting disposable databases avoid production mutations. tools/CodexProbe and tools/CodexSmokeTest expose discovery and policy-bound smoke entry points. Nine synthetic single-control omissions plus the production descriptor denial verify that strict dispatch stops before acquisition. [Codex receipt](../verification/phase-07.7.2.md). [Historical database receipt](../verification/phase-08.3-live.md) reports 551 mixed offline and operator-reported live assertions across five checkpoints. These cannot be added to subsequent regression totals.
- benchmarks/ManagementQueue.cs is an explicit file-app measurement, outside cumulative and CI. [H implementation](../implementation/milestone-h.md) gives the Release invocation. It does not measure a deployed telemetry backend, Mac idle footprint, representative engineering load or retention/query performance.
- Missing acceptance includes real provider/context/tool/review handoff, end-to-end denial before external effects, concurrent reservation plus provider-side exposure, lost remote acknowledgements, explicit recovery, current six-RID negative paths, supported container lifecycle, resource limits, alert delivery/loss, independent candidate and release artifact testing. Real disposable PG races, Git transfers and synthetic Kestrel/Chromium coverage reduce specific risks only.
- Reproduce inventory with git ls-files, compare git diff 589f01b..31a1983 and per-milestone diffs (including newly added fixtures subsequently changed), inspect Orchestrix.slnx and script discovery roots. Historic diagnostics outside the authorized workspace were not consulted. Source diff and inventory commands exited 0.

## V03 regression extension

The installed-worker suite adds qualified funding profiles. The registered Workflows executable covers stage grants, scope-bound context, native protocol fixtures, capacity, replacement runs and multiple concurrent authors. Runtime and infrastructure results have independent counts. [V03 regression inventory and exact revision](../verification/v03-runtime-acceptance.md)

## V04 candidate verification

The registered inventory preserves all 55 V03 applicable suites and adds `sdk-RuntimeTelemetry`, `v04-qualified-runtime-probe` and `v04-paired-runtime`. Existing authenticated API, CLI, portal, PostgreSQL, workflow and T08 fixtures extend their assertions. Six separately gated categories retain distinct status. [Exact local results and native verification](../verification/v04-runtime-acceptance.md)

The independent V04 run at `ee0057e9f3002deda1023c6833b6d07fb6b7f4b9` passed 57 of 58 applicable suites. The corrective inventory retains those suite identities, adds a deterministic PostgreSQL prerequisite/lifecycle suite and exercises both installed benchmark orders. A shared prerequisite failure is recorded against every affected mandatory suite. [Current acceptance](../verification/v04-runtime-acceptance.md)

## V04 closure and V04.1 extension

V04 passed all 59 mandatory native suites on `c80903ea4e4c30c9cb37896f344d09450667bdac` and integrated into private main at `008cf2482a19a285f591667ead21a1d1c29afc4f`. Six separately gated categories remain excluded. Both ordered benchmarks passed all eight original thresholds with 100 measured workflows per arm and 60-second idle windows. The new milestone adds growth and contention scenarios, bounded reads, multi-tenant invariant checks and sanitized partial startup evidence. New requirements remain open until the exact candidate receipts demonstrate their scenarios. [V04.1 scope](../implementation/milestone-v04-1.md)

V04.1 registers the native scheduling-growth suite and deterministic attribution tests alongside all 59 V04 mandatory suites. The persistence executable covers negative probes and independent reservation conservation. Member-credit checks compare scoped authority to reference behavior, including revocation, a foreign workspace and lease fencing. The SQL-only PostgreSQL 17 fixture also exercises selection, late replay identities and runtime-role locks. [Growth workloads and limitations](../verification/v04-1-scalability.md)

### V04.1 and V05 candidate coverage

The inventory now includes the native four-size scheduling growth run, growth scorer and sanitized startup fixtures. V05 adds the registered financial recovery executable, PostgreSQL process interruption fixture and issuer-lifecycle fixture, and extends the existing MemberCredits, Workspace API, Workflows, publication, CLI and portal suites. The two-worker V04 benchmark remains mandatory. SQL-only growth uses the actual queries, schemas and synthetic ledger on PostgreSQL 17.5 WebAssembly. The native executable covers actual connection, lock and process behavior. [Growth comparison](../verification/v04-1-sql-growth.md) · [Security and recovery suites](../implementation/milestone-v05.md)

## Cumulative V1 regression baseline

The existing [requirements matrix](v1-requirements-matrix.csv), the [versioned qualification contracts](v1-qualification-contracts.md), the [V06 closure ledger](v06-closure-ledger.csv), the [V07 dispositions](v07-requirement-dispositions.md), and the executable registrations remain authoritative at their respective layers. Generate the joined audit from the exact candidate:

```bash
python3 -I -B scripts/audit/v1-regression-coverage.py --summary
python3 -I -B scripts/audit/v1-regression-coverage.py
```

The complete view produces one record per existing requirement ID, historical commands and evidence with their recorded revisions, exact current registration links where available, and unresolved links. It also emits each supported selector and the command, prerequisites, expected scenario count where declared, and invocation mode from the actual registry. The audit performs no tests. At V11 compare the candidate with the independently
approved full audit using `--compare-baseline /absolute/verified-baseline.json`.
The comparison fails on removed requirement links, missing registered suites or
changes to recorded commands, expected counts and withdrawals. It complements
strict integrity, provenance verification and actual scenario receipts. A
deliberate approved change needs an independently reconciled baseline. An exact link still requires semantic review and an applicable passing receipt. A missing link calls for evidence inspection and cannot, by itself, establish that a test is absent.

Use the following dispositions in semantic review. **Registered and executed** requires an actual applicable receipt, **registered and excluded** requires the exact execution mode or withdrawal, **automated but unregistered** requires the path and a candidate registration, **historical-only** retains the exact evidence and technical reason it cannot be repeated, **manual-only** names the required operator and why automation is unsafe or technically unavailable, **partial** describes the missing predicate, and **uncovered** requires an explicit checked scope.

| Historical scope | Authoritative review inputs | Current audit priority |
|---|---|---|
| V01 | Historical inventory above, matrix, ADRs and V1 completeness audit | Reconcile stale commands and assertions with today's registry and corrected evidence. |
| V02 and V02.8 | [V02](../implementation/milestone-v02.md) and [V02.8](../implementation/milestone-v02-8.md), matrix `v02*` evidence | Stock installed workflow, exact run and source/provenance, provider dispositions and legacy command names. |
| V03 | [V03](../implementation/milestone-v03.md), matrix `v03*` evidence and live acceptance register | Admission and isolation, qualified routing, upstream effect and uncertain accounting. |
| V04 and V04.1 | [V04](../implementation/milestone-v04.md), [V04.1](../implementation/milestone-v04-1.md) and [final dispositions](v04-final-dispositions.md) | Effective attribution, operational observations and retained scheduling integrity after accepted performance withdrawals. |
| V05 | [V05 implementation](../implementation/milestone-v05.md), [requirement dispositions](v05-requirement-dispositions.md) and independent recovery/financial suites | Reconciliation, migration privileges, restore, cancellation, credit and evidence provenance. |
| V06 and V06.1 | [V06 ledger](v06-closure-ledger.csv), [V06 report](../implementation/milestone-v06.md), [scope and portal parity](../frontend/v06.1/integrated-management.md) | Management/portal API parity, identity, revocation, effect custody and actual execution modes. |
| V06.2 | [Technical transition](../implementation/milestone-v06-2.md) and referenced regressions | Rename integrity, installed tool identity and preserved product contracts. |
| V07 | [V07 report](../implementation/milestone-v07.md), [requirement dispositions](v07-requirement-dispositions.md), retained V07 selectors | Exact installation, service supervision, and manual graphical ownership and platform handoffs. |
| V08 | [V08 qualification](../../milestones/milestone-v08-execution.md) and explicit AT01–AT12 runner suites | Retain installed and fixture scope distinctions and isolate publication, containment and restore predicates. |
| V09 and V09.1 | [Defect-to-regression reconciliation](../verification/v09-defect-regression.md), V09 acceptance ledger and provider preparation | Installed client end-to-end, exact scope, source, provider-grant and funding transitions, and urgent automation gaps. |

Do not use a test-count subtotal or passing historical aggregate as a coverage determination. Treat this join as the starting inventory for retrospective semantic review. Before V09 closes, reconcile each linked requirement, mandatory journey and demonstrated defect, publish any still-uncovered predicates, and reconcile all applicable mandatory registrations. Additive registrations are authorized under the final V09/V09.1 mandate. Material changes to protected behavioral predicates and noncritical deferrals still require exact owner approval.

### Approved cumulative execution

Use `python3 -I -B scripts/verify-v02.py --cumulative --list` to inspect the
mandatory inventory on the exact candidate. Run the same command without
`--list` for cumulative execution. This includes the retained V07 selectors,
the V09 installed selections and the owner-approved additive registration
definitions. V09.1 adds its own definitions on the successor. The historical
reference mode and older inventory readers preserve their original scope.
Use the exact registered fixtures and read each receipt for actual
applicability, exit, counts and cleanup. Missing prerequisites are non-passing.

R-SEC-050 now has the mandatory `v06-exact-crypto-compiler` selector in this
inventory for the approved four-case exact compiler, resolved dependencies,
artifact provenance and redaction regression. The registered compiler slice
does not expand qualification to scanner release policy or unexercised
native targets.

### Additional executable coverage

V1-009 adds `v1-009-local-token-accounting` (30 checks) to the cumulative
registration. It uses the pinned GPT-OSS tokenizer artifact and synthetic proof,
credentials, provider responses and debit evidence. [Qualification and artifact requirements](../deployment/metered-local-token-accounting.md)

| Requirements or defect | Mandatory selector | Actual evidence and residual scope |
| --- | --- | --- |
| R-CORE-002 | `v02-postgresql-paused-trigger-convergence` (3) | Authenticated CLI and operator requests converge on one durable prerequisite, deny foreign and stale answers after host recreation, and produce one resumed execution and zero-dollar settlement. The stock signed webhook Build supplies its prerequisite automatically and retains separate replay coverage. |
| R-RUN-027 and R-SEC-025 | `v03-qualified-chat-loopback-transport` (3) | Qualified local Chat Completions through the production adapter over real TLS. Wrong target, wrong pin and method-preserving redirect deliver no prompt to the denied receiver. Installed third-party model acceptance retains its own scope. |
| R-RUN-043 and R-RUN-044 | `v03-postgresql-stock-context-qualification` (3) | Stock context qualification over sealed Git and VerifyFull PostgreSQL, stable order and stable exact receipt on recreation. Committed source revision changes provenance and recipient or source mismatch denies context. Live provider and tokenizer qualification remain distinct. |
| R-SCL-001 and R-SCL-002 | `v041-postgresql-bounded-financial-transitions` (3) | Exact lease renewal, settlement and cancellation with an unrelated history decoder fault. The full VerifyFull PostgreSQL readback confirms conserved accounting and preserved history after recovery. |
| R-OBS-001 and R-OBS-006 | `v06-postgresql-process-trace` (3) | Persisted trace lineage across separate continuation processes, exact workspace separation and no new dispatch or settlement effects. Native exporter qualification remains separate. |
| R-GOV-001 and R-GOV-002 | `v06-postgresql-work-source-membership-fence` (3) | Current source write authority under concurrent membership revocation, foreign requester and workspace denial, and rollback when authority changes after import staging. Other effect adapters retain their specific gates. |
| R-SEC-048 and R-T07-003 | `v06-postgresql-recovered-membership-atomicity` (3) | Concurrent exact recovery, acknowledgement failure rollback and stale recovery refusal, checked against independent production PostgreSQL readback. |
| R-DST-005 | `v07-artifact-dependency-evidence` (3) | Manifest-pinned payload graph reconciliation for the CLI, Worker, host and database operations. Portal checks the exact committed production npm lock and shipped notice bytes. This checks the published graph and unresolved NuGet audit diagnostics. V10/V11 retain complete signed SBOM, vulnerability adjudication and release review. |
| V09 foreign-account procedure | `v09-foreign-witness-command-rendering` (4) | Actual macOS Bash and zsh run the guarded witness command on a disposable capsule. Verify quoting, manifest and witness tamper refusal, and propagation of nonzero witness exit. The foreign-account isolation witness still requires a distinct graphical account. |

Run any row with `python3 -I -B scripts/verify-v02.py --cumulative --only ID`.
The JSON registration declares prerequisites and counts. The artifact suite
requires independently pinned manifests on the two expanded payloads and
their source revision. It reads the supplied payloads without altering them.

### Semantic findings from the first no-reference review

These entries refine the existing inventory and leave the underlying requirement
IDs and historical dispositions intact. The 30 rows without matrix references
span V04.1 through V11. A functional check can cover a retained piece without
reinstating an owner-withdrawn campaign.

| Scope | Observed protection and remaining gap |
| --- | --- |
| R-SCL-001–004 | `v1-postgresql-scheduling-structure` verifies scoped production reads and the functional mutation projection. `portable-CoreScheduledExecution` exercises command authorization and scheduling without PostgreSQL. Review installed empty-poll cost and revocation across processes separately. |
| R-SCL-005–008 | Functional scheduling, resource contention and settlement have separate domain and PostgreSQL checks. The dedicated V04.1 performance campaign is withdrawn. Current schema query shapes alone leave ambiguous commits, exact recovery and concurrency predicates to their own executable fixtures. |
| R-SCL-009 | The scheduling-growth harness self-tests cover partial startup and preservation in its harness. Pre-cleanup installed Worker failure evidence across all native procedures remains partial. |
| R-ARC-001, R-GOV-001–006 | Core dependency and audit-custody regression checks cover separable pieces. The enforcement map remains a review artifact. Current authority, journal durability and every enabled effect require their specialized registrations and probes. A Core dependency pass alone does not qualify any provider combination. |
| R-SEC-050–051 | Preserve the original cryptographic inventory and selective-adaptation scope. Presence of a crypto suite gives no evidence of scanner policy exception expiry or exact upstream attribution. These predicates need their own semantic reconciliation. |
| R-DST-008–010, R-GOV-007 | Channel qualification limits and the V07 native rehearsal have explicit dispositions. Ship artifact checks, current native profile checks and scoped installed API verification cover parts of the contract. Real Installer interaction and the owner-assisted onboarding journey retain their historical observation bounds. |
| R-SCL-010 | Actual scoped read and checkout authorization remain applicable. The controlled measurement portion is withdrawn. |
| R-QLT-001–002, R-DOC-005–006, R-DST-011, R-GOV-008–009 | V10/V11 obligations remain in their approved gates. Current release and integrity checks protect specific inputs. Independent human comprehension and final exact candidate qualification are not inferred from these checks. |

Four additive executable checks in `scripts/audit/v1-regression-coverage-checks.py`
exercise preservation of a baseline under addition, refusal of a removed
requirement link or suite, and refusal of changed commands, counts, declared
tools, platform, PostgreSQL prerequisite, execution kind or withdrawal.
These checks are registered as `v1-regression-baseline-integrity` in cumulative mode.

A cumulative offline slice selected eleven existing registrations. Ten passed.
The protected regression-runner suite reproduced two independent integration
issues. Its V06 exact inventory oracle needs the approved archive registration
in its allowlist. Its synthetic runner tests replace `inventory`, but the
current runner consumes `reference_inventory`, which appends the six V08
suites to the isolated synthetic fixture. Fixing the fixture seam and exact
allowlist requires protected-oracle approval. The negative cases for invalid
receipts, skips, PostgreSQL unavailability and child failures remain required.

### Exact-link and historical-path findings

The 77 exact-link rows use six distinct selectors. An exact selector gives
a reproducible command, but the scope of its actual assertions controls the
semantic disposition.

| Exact selector | Linked rows | Scope established from the test body |
| --- | ---: | --- |
| `sdk-Workflows` | 59 | The executable runs deterministic catalog, prompt and context cases, accounting, recovery, and native provider protocol fixtures. The exact fixture subset establishes local behavior and denial. Real provider eligibility, upstream funding and installed end-to-end execution need their own evidence. |
| `tests-independent-engineering-test_installed_runtime` | 35 | Real local Worker and CLI with synthetic identity and provider peers. Explicit assertions include paginated import, owner revocation before dispatch, stale clarification, terminal state and restart. Its original qualification supplies no transparent personal identity or external provider authority. |
| `solution-and-db-scripts` | 22 | Offline application, persistence, context, managed-tool, routing and database script tests, plus a historical migration-hash check. Use its component evidence for the corresponding behavior. The script neither exercises independently authenticated installed clients nor establishes external deployment effects. |
| `sdk-WorkSources` | 6 | Scoped work-source snapshots and management routes, including membership, reader fences and pagination. Pair with fresh installed SCM acquisition where the requirement crosses that boundary. |
| `tests-independent-pilot-test_issue_revision` | 6 | The synthetic reference writer and current production reader cross-check the historical issue revision and four invariants. The test cannot substitute for all six import and ownership contracts. |
| `portable-MilestoneC` | 1 | Exercises a synthetic loopback inference adapter, endpoint eligibility, capabilities, verified no-dispatch health failures, usage, cancellation and timeout. This covers local provider behavior rather than subscription entitlement or metered financial controls. |

Several selectors overlap. Mechanical path triage across all 141 historical
rows found 60 with all extracted paths still present, 37 with current or
candidate technical-rename paths, 41 with at least one unresolved path and
three with no extractable path. These are path dispositions. Reviewing an
assertion at its current path and reconciling applicable execution remains
mandatory before attributing semantic coverage.

On the V09 semantic review revision, the targeted WorkSources and historical
issue-revision suites each corroborated one registered completion, and the
portable C suite corroborated 11 cases. The nested issue-revision assertions
remain inside the one unittest body. The V09.1 successor also passed two
focused native provider contract groups. The current full SDK workflow suite
has a separate run and must provide its own terminal receipt.

### Additive retrospective regression implementation

The first implementation pass below adds specific assertions where earlier
tests used synthetic history, omitted an independent predicate, or did not
exercise the native boundary. The protected registrations and assertions
retain their existing definitions. The new suites require approval before
they count toward mandatory automation. A passing suite does not resolve
every requirement in its milestone.

| Milestone | New executable coverage | Cases passed | Remaining qualification |
| --- | --- | ---: | --- |
| V01 | `V01MigrationHistory`: historical Git blobs for both original lineages, ordered upgrades, retained data and cross-lineage denial. | 4 | The remaining initial requirements and historical defects still need semantic mapping. |
| V02 | `V02BuildVerification`: actual JSON verifier, duplicate-field denial, exact file, bounded input and authority revocation. | 5 | Remaining component and integrated reporting, orchestration and governance predicates. |
| V02.8 | `V028SourceVerification`: exact multi-file hashes, second-file staleness, rename and unrelated bytes, deterministic ordering and frozen configuration input. | 5 | Remaining manually witnessed runtime authority and external-effect predicates. |
| V03 | `V03KnowledgePromotion`: concurrent conflicting or repeated promotion, immutable provenance and cancelled-review denial. | 3 | Broader provider, recipient and external control evidence. |
| V04 | `V04TraceCorrelation`: current and persisted admission links, invalid-header denial and operation-scoped or ambient telemetry isolation. | 4 | Current infrastructure coverage across remaining observability predicates. |
| V04.1 | `V041PollFaults`: transient combined read, no fallback or write, recovery next poll, nontransient propagation and cancellation. | 3 | Native PostgreSQL and multi-process behavior for remaining functional scheduler contracts. |
| V05 | `V05SettlementFence`: worker, token and epoch checked independently, restart/expiry replay and one settlement without duplicate changes. | 4 | Full durable recovery, credential rotation and approval replay mapping. |
| V06 | `V06ReadPrecision`: submicrosecond read behavior before and after expiry, tenant isolation, no mutation and unchanged write-timestamp denial. | 4 | Complete mediation and coverage of the enabled production boundaries. |
| V06.1 | `v061-stream-custody.retrospective.ts`: partial body revocation, stale-session 401 isolation and split UTF-8 decoding. | 3 | Production graphical journey and current installed portal rendering evidence. |
| V06.2 | `V062PersistedNames`: exact pre-rename stop and continuation digest vectors, changed authority denial and scoped continuation. | 3 | Full current artifact and identity lineage reconciliation. |
| V07 | `v07-installed-cli-refusals.py`: the verified installed CLI in a disposable home, with four denial cases checking connection and credential custody. | 4 | Repeatable graphical installer and onboarding journey. |
| V08 | `V08SourceCustody`: actual Worker snapshot persistence, source scope and byte changes, symlink denial and revoked capture cleanup. | 5 | Current installed concurrency, independent executor containment and restore. |
| V09 | `V09ManagedCallback` and `v09-diagnostic-custody-checks.py`: actual CLI PKCE replay and native replacement custody with absent, unrelated, active and refused shutdown cases. | 14 | Remaining installed engineering and foreign-account gates, plus graphical automation and exact registrations. |

C# test projects above are under `tests/independent/distribution/`. The
V06.1 test uses a separate Vitest configuration to keep the existing
integrated portal's exact protected case inventory intact. V09 native
replacement uses the original verified package payload. The V09.1
provider-specific cases are tracked in the
[provider preparation record](../verification/v09.1-provider-preparation.md).

A registry failure still blocks cumulative closure. The current protected
runner requires exact approval for its synthetic function seam and the
already approved archive entry. The new focused suites have explicit
registration proposals. Their current dispositions remain separate from
installed, browser, provider and final cumulative results.

The V06 additive `V06JournalLifecycle` suite covers six R-GOV-005 cases
under disabled telemetry. It exercises stock scheduler, reconciliation
and PostgreSQL event projection logic across typed dispatch, uncertain
cancellation, foreign and stale denial, restart and exact replay.
The modeled history store keeps the offline contract distinct from
native PostgreSQL archive insertion and lost commit acknowledgement.
A separate exact registration is pending.

### Full requirement review and remaining execution scope

The V09 semantic pass reconciled all 248 requirement IDs, including the 77
exact links, 141 historical references, and 30 rows with no listed automated
reference. The retained per-requirement review is identified by SHA-256
`f8b2820d30ddb506b778b478a5ccb64df178d5a429c7b7d0fe4be4ac8fbe898a`.
Its 210 partial dispositions identify both a concrete covered assertion and a
remaining scope. The other 38 distinguish retained historical platform risk
(8), withdrawn residuals (5), unimplemented optional capabilities (5),
explicitly deferred optional scope (3), planned artifact gates (9),
documentary and provenance obligations (5), and manual observations with
remaining automation work (3). The requirement matrix retains its IDs and
historical evidence.

The dedicated retrospective fixtures added 118 passing cases through this
review. Subsequent verification is tied to their exact suites and execution
inputs. V09 installed regression witnesses and the V09.1 offline production
and provider fixture cases are tracked in their existing ledgers. A pending
mandatory registration, absent native prerequisite or partially covered
requirement cannot be counted toward closure.
[V09 defect regression](../verification/v09-defect-regression.md) ·
[V09.1 provider preparation](../verification/v09.1-provider-preparation.md)

The first V04 SQL attempt failed before subsequent SQL predicates because
of a literal format placeholder in its protected fixture. The approved
correction, permanent selector and subsequent 36-check pass supersede that
failing disposition in their tested scope. The final sealed portal is within
its existing transfer budget. Stock TLS source-level passes remain distinct
from the installed managed browser and native export gates.


### Final V09 scoped verification updates

The exact native archive and scheduling result at `1c3eb1fe` passed both
selectors independently. The prior 57 successful original reference receipts
and 10 successful targeted receipts remain intact. The strict native hybrid
failure has a verified scratch-path correction and two passing original test
bodies against a disposable PostgreSQL replay. The registered native
PostgreSQL run still belongs to final installed qualification. Record the
fixture distinction in the exact candidate manifest.

`v04-member-retry-projection` adds three R-OBS-007 Core regression assertions.
A confirmed prior dispatch seeds retries only in the same project, task and
mode across the UTC range boundary. Unconfirmed evidence does not seed a
retry, and each observed dispatch retains the exact execution version.
This covers grouping and outcome attribution. Installed restart, durable
reporting, and portal evidence retain their own scope.

The historical V04 SQL fixture now has a permanent
`v04-historical-sql-structure` registration and a retained 36-check pass
in its tested scope. This does not supply native export from the final
installed Worker.


The additive R-CORE-006 selector `v02-third-issuer-api-custody` exercises
three signed issuer adapters using production Workspace and Clarification
handlers. It checks exact internal principal attribution, rejects a wrong
audience, signature, transport requirement and foreign member, and proves
the authorized third adapter resumes a paused task without bearer or
external subject material in the durable handoff. The in-process fixture
does not supply stock installed TLS or independent outbound executor
capture. Keep that composed acceptance predicate open.


The R-RUN-056 selector `v03-verification-policy-authority` covers changed
review policy over an identical diff, contradictory protected results,
and effect-time withdrawal during the verifier. The direct replay
receives no new verifier call after authority withdrawal. The installed
escalation journey with independently authenticated, non-conflicted human
reviewers remains separate.


The additive installed WebKit selector `v09-installed-managed-dashboard`
adds the first live-response-to-rendered overview and usage assertions
for this managed fixture. It compares the real run count to the dashboard,
opens an exact reviewed run through keyboard navigation, and compares the
visible per-mode outcome cells to the actual activity response. Disabled
telemetry must be visible while the activity table remains available.
This advances R-OBS-005 and R-OBS-023, and the rendered portion of
R-OUT-009. The CLI/chart parity, revoked in-flight scope, quality/drift
and keyboard clarification predicates remain separate. Type checking
and discovery of both bodies do not count as the native installed pass.


The R-SCL-008 selector `v041-postgresql-shared-member-capacity` races
claims over real independent PostgreSQL runtime connections with
VerifyFull, across global, provider and member ceilings. It checks
cancel/replay, reopening and reuse of exactly released holds, and complete
accounting conservation with no dispatch or settlement. The installed
service interruption and separately reconciled retained live holds remain
independent acceptance predicates.

## Build lifecycle foundation

The Build lifecycle contracts run in `sdk-Workflows`. The existing
`v04-historical-sql-structure` fixture also exercises the 1051→1052 upgrade
with seeded uncertainty, checks independent occupancy and consumption
classification, and proves that the reason 17 predicate advances without
accepting 18. `v08-imported-build-successor-safety` retains the original
race, restart and hold assertions and additionally requires a losing
successor's exact reason-17 audit record. `v1-engineering-custody` tests the
new repository-only scope and the unchanged default refusal.
