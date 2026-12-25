# V1 Build lifecycle Phase 1A verification

## C7 expired-credential recovery and rebind

The C6 activation stopped before any live step. The pilot's access token had
expired, so a closed Host start refused at the sender check. The credential
rotation's sender rebind refused while the never-sent review 3160fc84 was
still uncertain. C7 removes both blocks without weakening inference
authorization.

**Expired-credential local recovery (C7a).** Component checks in
`tests/independent/v08/PersonalCatalogueWorkerChecks` (registration
`native-personal-catalogue`, now 55 checks) cover the boundary. With the
grant expired:
- the ordinary read, the strict native load and catalogue opening refuse;
- the local-recovery read returns the exact rotated epoch, and an
  authenticated journal outcome readback succeeds (a wrong token gets 403);
- the recovery route registers disabled, no route is enabled or proposed,
  and installed provisioning still matches;
- an open-dispatch or metered recovery check refuses.

The checks also found and corrected a defect in the first C7a revision: a
recovery-only route had registered as enabled.

**Rebind guard on the real reconciled data (C7b).** An ordered pass replays
the continuation on a disposable copy of the verified cold copy of the
stopped pilot (2026-12-22), with the pilot's own scheduling plans:
1. Forward migration 1056 and the administrator reconciliation of
   3160fc84, from the sender's attested non-send.
2. The Host's generated rebind guard.
3. Renewal and one approved recovery.

The first C7b guard refused the legitimate reconciled state. Before the
attestation, 3160fc84 had also recorded a provisional `v02-invalid-output`
settlement, with unknown output and zero occupancy. The corrected guard
blocks only on:
- a terminal settlement with any other reference;
- a provisional record that reports usage;
- a retained or non-zero reservation;
- another provider, an ungoverned or unsettled attempt, a second attempt, or
  a settled original review.

Thirteen rolled-back data fixtures cover those cases. The registered
stopped-profile test `test_mixed_review_rebind.py --require-adopted-successor`
now also refuses four clause-tightening variants on the real history. The
guard SQL uses block comments, because operators run it with its lines
joined.

On that replica, reconciliation changes only the review's own rows, plus the
`eligible_at` and version of the pilot's capacity-deferred qualification job,
which released capacity wakes. The dispatch pump never acquires a personal
qualification job (`PostgreSqlEligibleScheduling`), so this opens no
provider path. The original uncertain review 26c02b78 and its holds, the
author adoption and all other reservations stay unchanged.

**Restart while awaiting approval (ACT-03).** Approval and publication check
GitHub currency and database deadlines, not provider currency. A closed
restart that enables only publication uses the local-recovery check, so an
expired access token does not block it. The existing installed
`DurableNativeDraftRecovery` journey verifies that the exact commit and
manifest survive a restart before approval.

**Not achieved.** No full joined acceptance on a replica of the pilot was
performed. A copy cannot continue run 063f3c8e, because the run is bound to
the physical installation identity. A fresh replica cannot complete a
personal credential and catalogue renewal against a synthetic provider
without a new seam; that work is deferred in the roadmap. These steps remain
verified only offline or by component tests:
- live OAuth refresh and activation;
- catalogue reads against the live provider;
- the live native review;
- GitHub source sync, commit and draft publication against the real
  repository.

The pilot procedure checks each step's prerequisites read-only and stops at
the first failed postcondition.

## C7c closed-start provisioning and resume

**Live finding (2026-12-22).** The C7 activation completed S1 (verified
backup), S2 (runtime bf005619) and S3 (migration 1056, historical fingerprints
unchanged). Its S4 closed recovery start then exited 2: the management service
failed `[configuration]` at `[personal-execution-provisioning]`. No
reconciliation, refresh, catalogue read, dispatch or publication occurred. A
read-only scratch copy matched the ledger snapshot taken just before the start
(11 of 11 facts).

**Cause (C7c-1).** C7a lets a closed start register a recovery-only route with
an expired qualification, so startup now reaches `LocalExecutionProvisioning.Read`.
The pilot provisioning grants 5120 output tokens (global and provider). The
route needs more, which only the pinned v2 personal output policy (original
limit 5120, output limit 288781, maximum response 45056) satisfies.
`MatchesPersonalOutputUpgrade` accepted that policy only while
`ModelQualificationCurrent` was true. The offline C7 evidence missed it: the
replica drove the store directly and the read-only pilot proof ran only the
Worker recovery check, so neither entered this Host stage.

**Correction.** `QualifiedGateway.RetainsPersonalOutputProvisioning` is true
while the qualification is current, or in a closed local-recovery process whose
credential epoch is current. Its only caller is startup provisioning. The route
availability, routing and every send path are unchanged.

**Component checks** (`native-personal-catalogue`, now 60 checks, exit 0):
- a closed recovery process of the current epoch keeps the pinned provisioning;
- a fenced or withdrawn epoch refuses, even when closed;
- an open process keeps it only while its qualification is current;
- the closed recovery route still refuses provider invocation;
- the pilot's 5120 baseline satisfies the route only through its v2 policy.

With bf005619's predicate restored, the run fails exactly the first of these
checks (exit 134), which reproduces the live refusal.

**Installed Host** (`PersonalClosedExpiredUnsentReviewInstalledJourney` in
`tests/independent/v08/test_legacy_review_installed_journey.py`).
It reuses the native unsent-review journey and stops once the review is committed
but never claimed. It then waits until the rotated grant and the catalogue
observation have both expired (grant 540 s; the 8-minute execution renewal ends
first, as a renewal may not outlive its grant).
1. The Host's startup provisioning read (`LocalExecutionProvisioning.Read`)
   runs in a closed recovery process with the journey's catalogue, personal
   Build policy and pinned v2 output policy. The provisioned output baseline is
   below the route requirement, as on the pilot. It passes only through the
   pinned policy; without it, or after the credential epoch is withdrawn, it
   refuses.
2. A Host with admission and dispatch enabled refuses before readiness and
   sends nothing.
3. The closed Host starts and reaches readiness. The owner's authenticated
   receipts request reconciles the review as an attested non-send at zero use.
4. Renewal and recovery refuse; no further provider call is made.

Result: 1 test passed, 0 failed, 0 skipped, exit 0 (659 s). No live provider or
GitHub effect. With bf005619's predicate restored, the same test fails at
step 1 ("closed recovery startup keeps the pinned personal output provisioning
of its epoch", exit 1). This is the installed-level reproduction of the live
S4 refusal.
The whole registered file then ran at the candidate source: 6 passed, 0
failed, 0 skipped, exit 0 (1577 s). This includes the refactored
`PersonalNativeUnsentReviewInstalledJourney`. An earlier full-file run failed
the new test against a stale build: the reproduction had restored the
original source with its older timestamp, so MSBuild reused the reverted
binary. Touching the file and rerunning resolved it.

**Pre-existing regression defect (corrected).** Five registered suites
asserted exactly 53 committed portable migrations. That has been stale since
1054 (498d0c8d, 2026-12-20); the catalogue now has 56. Each therefore aborted
at setup, before any check ran. `v09.1-qualified-direct-intent-grant` also
calls `LocalExecutionProvisioning.Read`. The count is now 56, an exact count
of the full catalogue as before. Results at the candidate:
- `v09.1-qualified-direct-intent-grant`: 44 passed, exit 0;
- `v07-guardrail-history-handoff`: 3 passed, exit 0;
- at the clean commit e8857eaf, which has the same code as the candidate:
  `v09-personal-execution-provisioning` passed 16/16,
  `v09-managed-execution-capacity` 12/12 and
  `v09.1-personal-metered-capacity` 7/7, each exit 0.

**Gemini findings C7c-2 and C7c-3.** The pilot database is already at 1056.
The C7c procedure (`issue50-c7c-activation.py`, private evidence) never repeats
S1 or S3. C0 re-verifies the S1 backup (inventory digest, `pg_checksums`) and
confirms the ledger still matches the pre-start snapshot. C1 validates
migrations with the C7c runtime: 1001-1056 applied, nothing pending, and the
1056 checksum identical to the C7 record. Docker readiness is checked before
the S4 and S10 Host starts, as well as before S6.

**Limitation.** The rehearsal Host has no native OS identity, so it never
enters the native provisioning stage. That decision is covered at component
level; the full native closed start is first exercised at S4 on the pilot,
where a refusal is pre-effect and stops the procedure.

## Attested non-send recovery
## Terminal-run sender rebind

**Cause.** C7c's review returned `revise`. With no revision round allowed, run
063f3c8e ended Rejected (lifecycle Failed, ReviewRejected). The replacement run's
credential rotation then failed at `rebind-disabled-subscription-sender`:
`MixedSubscriptionHistory` admitted no terminal Build run, so it refused the
parent. Its two stages were already Completed and settled. At C7c's own rotation
the same run was still Queued and inert, which is why that rebind passed.

**Correction.** The guard has a fourth exemption, matching Gemini's §16
invariants. It applies only when all of the following hold:
- the job is Rejected or Cancelled, governed and never claimed;
- the run's intent is this owner's remote-git Build with a source baseline;
- the lifecycle is Failed or Cancelled, with a policy digest;
- the run has no reservation, settlement or draft intent;
- every stage is Completed, governed, dispatched, confirmed and terminally
  settled for the same provider, with nothing held.

The quarantine manifest, the qualification quarantines, the inert-successor
clause and the rest of the transaction are unchanged.

**Verification.** `tests/independent/pilot/test_terminal_run_rebind.py` copies
the stopped pilot database into a private evidence directory. It evaluates the
exact generated guard there in single-user mode, with no listener, and rolls
back each mutation.
- **Accepted:** the real history, and the same run marked Cancelled.
- **Refused:**
  - a stage that is Queued, Deferred, Leased, Dispatching or
    ReconciliationRequired;
  - a stage that is unconfirmed, unsettled, holding, foreign, ungoverned or
    undispatched;
  - a run that has a reservation, settlement or draft intent, has been claimed
    or confirmed, has job state Completed or Queued, or has lifecycle Reviewing
    or AwaitingApproval;
  - a settled F1 quarantine (26c02b78);
  - the exemption removed (the original defect), and each of four exemption
    clauses tightened.
- **Outcome:** 2 accepted, 26 refused, exit 0. The pilot database inventory is
  unchanged.

## Blocked-run sender rebind

**Cause.** The replacement run 5ddfbba7 was sealed at 16:47:05Z. Its author stage
had to start by 16:52:05Z: the 600 s schedule-to-close window minus a 300 s
attempt. The launch reached the scheduler at 16:53:58Z, so Confluxor blocked the
run with ExecutionDeadlineExceeded. No stage job, claim, reservation or dispatch
existed. The successor needs a sender rotation, and `MixedSubscriptionHistory`
treated the Blocked run as live history. On a private copy, the existing guard
regression refused the real history.

**Correction.** The finished-run exemption also covers a lifecycle that is
Blocked by ExecutionDeadlineExceeded or RunDeadlineExceeded. It applies when the
job is Cancelled and terminally confirmed and no stage job exists for the run.
`run cancel` confirms an undispatched job terminal (`SchedulingTransaction.Cancel`),
so only that branch accepts a confirmed job; Failed and Cancelled lifecycles
still require an unconfirmed one. The remaining clauses are unchanged: governed,
never claimed, no dispatch or lease, this owner's remote-git Build with a
source baseline and policy digest, and no reservation, settlement or draft
intent.

**Verification.** `tests/independent/pilot/test_blocked_run_rebind.py` evaluates
the exact generated guard on a private single-user copy, as the terminal-run
regression does.
- **Accepted:** the blocked run after exactly the row change `run cancel`
  makes, for either deadline reason.
- **Refused:**
  - the job Queued (the real pre-cancel history);
  - the cancellation unconfirmed;
  - the job Rejected, confirmed or not;
  - another block reason, or the lifecycle Revising;
  - a confirmed job whose lifecycle is Failed;
  - a claim, a stage job, a reservation or a draft intent;
  - six weakened variants of the new clauses.
- **Not tested:** a lease or dispatch on a Cancelled job. The schema forbids
  both (`scheduled_jobs_check1`, `_check5`).
- **Outcome:** 2 accepted, 17 refused, exit 0, both on the stopped pilot and on
  a private copy with the cancellation applied. The pilot database inventory is
  unchanged.
- **Terminal-run regression:** on that cancelled copy, 2 accepted and 26
  refused, exit 0. On the live pre-cancel history its two accepted cases
  refuse, because the blocked run's job is still Queued.

## Unresolved-request sender rebind

**Cause.** Replacement run 751070f6's author request (dispatch 142190ac) reached
the provider transport. The sender's fixed 300 s native transport bound cut it
off after 298 s, so the stage is ReconciliationRequired (UncertainDispatch).
The sender claim exists but has no outcome, so `ReadOutcomeAsync` and
`FenceUnclaimedSubscription` return nothing and reconciliation answers
Conflict. The scheduler already settled the exposure at the assumed ceiling
(45,056 output tokens on both accounts). Replacement C needs a sender rotation,
and `MixedSubscriptionHistory` refused the run's unresolved stage and its
Queued run job, before and after a simulated `run cancel`.

**Correction.** This is a general rule, not a run-specific exception. Two
self-contained exemptions sit before the finished-run exemption:
- **Run exemption.** It requires all of the following:
  - the run job is exactly what `run cancel` leaves: Cancelled, confirmed,
    governed, never claimed, with no dispatch or lease;
  - this owner's remote-git Build with a source baseline and policy digest;
  - lifecycle Admitted through Revising, or Blocked for a recoverable reason
    with one of those as its resume target;
  - at least one stage attempt;
  - no reservation, settlement or draft intent of the run;
  - every stage attempt either Completed, confirmed and terminally settled with
    nothing held, or an unresolved personal subscription request.
- **Request exemption.** The unresolved request itself is accepted only while
  its own run job is such a confirmed cancellation.

An unresolved request is:
- ReconciliationRequired (UncertainDispatch), governed and subscription-funded;
- claimed once, unconfirmed, with a dispatch and an expired lease;
- bound by its latest event, the exact Dispatched binding, with
  `PersonalProviderManagedSubscription` and the recomputed
  `orchestrix-provider-reservations-v1` digest;
- holding output-token assumed-ceiling rows on both the policy's global and
  provider accounts, with nothing held at its lease epoch;
- free of terminal settlements, reported usage and legacy adoption.

Nothing is settled, released or attested. The request stays uncertain and
counted at its ceiling, and the sender claim still refuses a second send.

**Verification.** `tests/independent/pilot/test_unresolved_run_rebind.py`
evaluates the exact generated guard on a private single-user copy and rolls
back each mutation. It applies exactly the row change `run cancel` makes.
- **Accepted:** the cancelled run with lifecycle Authoring or Reviewing, or
  Blocked by ExecutionDeadline, RunDeadline or UncertainDispatch.
- **Refused:**
  - the run job Queued, unconfirmed, Rejected or claimed, ungoverned, or with a
    reservation or draft intent;
  - the lifecycle Verifying, CandidateReady, AwaitingApproval, Publishing or
    Failed, or Blocked for CustodyLost, ArtifactIntegrityError or a Verifying
    resume target;
  - the stage holding, reported, reconciliation-pending or single-scope;
  - the stage with tampered reservations, held occupancy, allowance exposure,
    a terminal settlement or provisional usage;
  - the stage confirmed, its lease current, metered, ungoverned, foreign, not
    personal, Dispatching or Leased;
  - an unrelated stage Leased or unsettled, or a second attempt of the same
    run Leased or unsettled;
  - the run or request exemption removed, and the assumed-ceiling basis
    excluded.
- **Outcome:** on the live pre-cancel history, 5 accepted and 40 refused,
  including the current Queued history, exit 0. On a copy with the
  cancellation applied, the current history is accepted as well: 6 accepted
  and 39 refused, exit 0. The pilot inventory is unchanged.
- **Other regressions on that cancelled copy:** terminal-run 2 accepted and
  26 refused; mixed-review prior refused and review-inclusive accepted.
  Blocked-run is 3 accepted and 17 refused: `blocked-run-with-stage`, a
  completed and settled stage, moved to accepted under the new run exemption,
  and `blocked-run-with-unsettled-stage` was added as a refusal.
- **Pre-inference replica rehearsal (23 December 2026):** the product store
  code ran against a cold copy of the stopped pilot with its five quarantine
  plans and output policy. Supported reconciliation of the cut-off author
  answered Conflict and changed nothing. `run cancel` answered Not Found with a
  stale source or an edited issue, and it applied with a fresh source and the
  sealed issue text. A repeat answered AlreadyApplied, and the lifecycle stayed
  Authoring. After cancellation, nothing could lease or retry the cut-off
  request or the run, including an approved recovery retry. Successor output
  admission, with the cut-off exposure counted, was refused at 312,992 and
  358,047. It was admitted at exactly 358,048, which leaves 180,224 free, the
  four-call demand. All 33 steps passed (exit 0). F1, the qualification job
  (inert) and every unrelated record were unchanged.
- **Configurable transfer bound (23 December 2026):** offline only, with no provider contact.
  - The rebuilt bridge (SHA-256 `7b4990c9…88f9`) passes
    `tests/independent/crypto/native-curl/test_timed_revocation_transfer.py`, 8 cases:
    - a silent peer ends with code 28 after 2.0 s;
    - a 3 s response completes within a 6 s bound;
    - 900 is accepted, and 0, −1 and 901 are refused before any connection;
    - a revoked leaf is refused;
    - version 1 still works.
  - The managed fixture `subscription_timed_transfer_fixture.py` passes 7 checks:
    - version 2 is selected and applied;
    - a cancelled transfer reports exactly its 1,000 received bytes;
    - 901 is refused;
    - the unchanged reference bridge `672c738b…` refuses 301 and still serves 300.
  - `test_connection_window.py` passes 7 cases, confirming that the ingress accepts 41–910 s.
  - Also passing:
    - the existing OAuth revocation fixture, 10 checks on the rebuilt bridge;
    - the Build lifecycle checks;
    - the dedicated provider sender suite, 56 checks, including the real ingress window;
    - the solution suites: app 231/231 and persistence 94/94;
    - the default Workflows suite, exit 0.
  - The persistence count of 94 needed one fix. The embedded migration identity
    check had listed only migrations 1–52 since 0e5a81bc and was failing as a
    result; it now covers 1–56.
  - The default Workflows suite was run from a copy outside `~/Documents`.
    Inside `~/Documents` it stops at `StockCatalogChecks`, because the macOS
    file-consent guard refuses Docker paths there. That guard behaves as designed.
- **Installed journeys on the candidate:** these five pass:
  - `PersonalRevision`;
  - `DurableFundedImportedBuild`;
  - `DurableNativeDraftRecovery`;
  - `DurableVerificationFailure` (2 tests);
  - `PersonalClosedExpiredUnsentReviewInstalledJourney`.
  `PersonalRevision` had raised AttributeError: the recipient reads the
  interruption fields, but the personal and mixed workflows start it without
  `run_build`. That fixture defect dates from 2a84800b. `FundedImportedBuild`
  now declares no-interruption class defaults, and `run_build` still replaces
  them for each run. No assertion changed.


The fourth pilot activation committed the successor review, but the native
sender refused its permit before sending it: the Worker had stamped the
installed stable route on a run admitted without one. The refusal looked like
a provider 403. The review stayed `ReconciliationRequired` with its holds,
blocking renewal, and a retry would have exceeded the one-attempt policy.

**Pilot replica replay.** A copy of the stopped pilot database taken after
activation 4 ran with the pilot Worker's five pinned quarantine plans and its
output admission policy (copied read-only and checked against their pins).
The replay applied migration 1056. It then confirmed the review was uncertain,
and its binding carried the stale route and met every condition the sender
journal checks. Renewal was refused. Operator reconciliation with an attested
non-send settled each review reservation at zero use, while the frozen
original review's holds stayed unchanged. Renewal created a new checkpoint
and reopened the review window. A third attempt was refused. One approved
retry registered under the renewed checkpoint, and a duplicate was refused.
After a fresh work-source sync, the retry acquired capacity at the pilot
ceilings, with the original exposure still held. All 19 steps passed
(exit 0). The replay used a stub outcome authority and did not exercise the
native sender, so sender behaviour is covered by the installed journey.
The replica is disposable, and the pilot was not changed.

Two more replica checks covered concurrency. When the Build stage runner
settled the attested non-send first, whether before the operator request
or during its lookup, the operator request was treated as an idempotent
replay. The installed journey found that the HTTP route still answered 409
after a committed provider-outcome settlement. Its response check accepted
only recorded-receipt resolutions. The corrected check mirrors the scheduler's
replay rule. On the settled replica it accepts the successor review at its
reconciled version and rejects a wrong version and the unsettled original
review.

**Installed native journey.** `PersonalNativeUnsentReviewInstalledJourney`
runs the installed Host, Worker and the real restricted native sender against
a synthetic provider. Like the pilot, it admits the successor on the exact
route, and the run owner is the workspace's sole administrator. The sender
never claims the first successor review, so it stays uncertain with its
holds. Renewal is refused with `checkpoint`. The owner reconciles the receipt,
the sender fences the permit, and the review settles as `build-not-sent` at
zero use. A replay returns the same answer. Recovery is refused before
renewal. After renewal, one approved recovery (attempt 2) is dispatched
through the native sender and settles under `execution:`. The pump then runs
Docker verification, and the journey reaches a shown candidate and a
synthetic draft. No further run is created, and the native journal looks up
only the unclaimed review.

The installed runs exposed three more problems:
- The disclosure check above was a product defect.
- In about one run in three, the run became blocked with
  `ArtifactIntegrityError` before renewal. The cause was the `run continue`
  that dispatched the dropped review: it outlived its client, and its
  identity check, which binds the TLS connection, lapsed. The adopted-author
  path read that as an unreadable artifact. Timestamped fault traces and a
  per-predicate log confirmed every integrity condition held except
  identity. A lapsed caller now leaves the continuation unavailable without
  recording a fault. The same applies to the accepted-output path.
- The fixture's first `run continue` after recovery raced the pump's Docker
  verification. That was a test-flow error; the recovery request is the
  review dispatch.
- The typed in-flight scenarios showed that the first stamping correction
  read the route from the stage's own inputs, which never carry the run's
  binding. Stable-route runs were then denied at the commit point. The stamp
  now comes from the parent run's current checkpoint, the one the commit
  point checks. Exact-route runs, including the pilot's, are unaffected.

After the corrections, the complete native journey passed five consecutive
runs (exit 0, about 225 seconds each). Every installed journey now also
asserts that the run never records an integrity fault. Runs are offline: no
live provider, GitHub effect or pilot mutation.

**Regression on the final tree.** All of these were offline and passed:
- the full solution build: exit 0, 15 projects, 0 errors, 2 NU1510 package
  notices;
- all five installed-journey classes: 5 tests, 928 s;
- the in-flight scenarios, run by class: 10 tests, including the typed
  stable-route, S7, composite and oversized cases;
- the full Workflows suite (exit 0) and its Build lifecycle checks;
- t05 (11 tests) and both V06 PostgreSQL receipt suites;
- reconciliation disclosure (11 checks), its PGlite SQL check (21, ten of
  them new for the provider replay rule) and correlation (4);
- recovery receipts (7);
- all 13 V09.1/V1 sender and outcome registrations (196 assertions);
- the pilot-replica replay (18 steps, `failures=0`).

The native outcome registration had pinned 53 portable migrations, which was
already stale at the 55-migration baseline. It now pins exactly 56.

Some suites depend on the host environment:
- On macOS, the Workflows suite must run from a directory outside
  `~/Documents`, because Docker containment refuses consent-gated paths.
- Private-storage suites need `TMPDIR` resolved past the `/var` symlink.
- The additive runner needs a custody root that contains the repository,
  and `NO_COLOR` under Python 3.14.

**Pilot facts checked read-only.** The pilot ledger holds a claim for the
original review, so a lookup can never fence it as not sent; its binding is
also bound to an older epoch. The successor review has no claim. Its stable
route hashes the installation, sender authority epoch, route and grant
binding, not the credential, so it survives a token refresh but not sender
re-enrolment. The stage runner also reads the outcome of an uncertain stage
when it revisits the run. Once the corrected runtime starts, that review may
therefore be fenced and settled before any operator request.

## Long-running review continuation

A pilot-faithful reconciliation of the 61794d87 candidate found that offline
fixtures answered instantly while a real review takes minutes. The prepared
pilot procedure drove the renewed review with `run continue`. That command used
the CLI's ordinary ten-second private-loopback header deadline. The `/continue`
route linked the provider effect to the HTTP request. A slow reviewer therefore
left a review `ReconciliationRequired` with unknown usage.

`PersonalSlowReviewInstalledJourney` delays the synthetic review by 14 seconds
and slows the pump so the CLI dispatches it. That delay is longer than the
header deadline and inside the fixture's 20-second review stage. At 61794d87 it
failed: the CLI reported HTTP 503 and the review stayed `ReconciliationRequired`
with `terminalConfirmed: false`. With the correction, the continuation and
recovery routes stop a committed effect only on Host drain, and
`run`/`assist continue` use the existing bounded extended deadline. The same
test passed. `PersonalSlowPumpReviewInstalledJourney` sends no client request.
The installed engineering pump dispatches the renewed slow review and drives
Docker verification to a shown candidate and a synthetic native draft. Both
variants passed together in 416.6 seconds (exit 0). All runs are offline, with
no live provider or GitHub effect.

The original 88a3b549 review loss was a separate mechanism. The pump
dispatched that review; the in-flight watcher revoked it 0.64 seconds after
its work-source projection freshness expired. Commit 20dd1c22 corrected that
before this candidate.

## Admitted review renewal verification

Forward migrations 55/1055 extend the existing clarification checkpoint
constraint. A disposable PostgreSQL regression on both lineages passed for
an adopted author, expired undispatched review, blocked deadline, compatible
renewal, unchanged historical reservations, idempotent replay and refusal
after a successor review child exists. The installed four-process personal
credential rotation, deadline recovery and native synthetic draft journey
passed offline as two installed tests in 315.761 seconds (exit 0, zero
failures or skips). The targeted native PostgreSQL case passed on both
migration lineages (exit 0). The accepted intent and credential continuity
executable passed (exit 0). A direct invocation of the optional PGlite schema
script lacked its required PGlite path; native PostgreSQL covered both actual
migration lineages, and the portable migration inventory and script syntax
passed separate checks. The pilot has not received this runtime.

## Resumable blocked-run sender rebind

**Finding.** Replacement F (run `8c5a8283`) is Blocked at Review with
ExecutionDeadlineExceeded. Its only stage job is a Completed, confirmed and
terminally settled author, and it holds nothing. Its review was never
dispatched. The carried-author recovery renews that review, but the credential
must be refreshed first, and a refresh needs a sender rebind. On a private copy
of the stopped pilot, `MixedSubscriptionHistory` rejected exactly one row: the
run's own Queued job. No exemption covered a run that waits, uncancelled, for a
renewal.

**Correction.** A new exemption accepts that shape and nothing wider:
- the job is Queued, governed, never claimed, dispatched or leased, and
  unconfirmed;
- the run is this owner's remote-git Build with a source baseline and policy
  digest;
- the lifecycle is Blocked at Review on ExecutionDeadlineExceeded or
  RunDeadlineExceeded and resumes to Reviewing;
- at least one stage attempt exists, and every attempt is an author attempt
  that is Completed, governed, confirmed and terminally settled for this
  provider, with nothing held;
- the run itself has no reservation, settlement or draft intent.

Such a run cannot send under the new qualification: its sealed policy names the
former one until `renew-admitted-review` proves continuity from it.

**Verification.** `tests/independent/pilot/test_resumable_run_rebind.py`
evaluates the exact generated guard on a private single-user copy of the
stopped pilot.
- **Accepted:** the real history; the RunDeadlineExceeded reason; a second
  settled author attempt.
- **Refused:**
  - the run claimed or ungoverned;
  - the lifecycle Reviewing, another reason, stage or resume target;
  - the author unconfirmed, its settlement unconfirmed, holding, in
    reconciliation, ungoverned or for another provider;
  - a settled or live review attempt;
  - no attempt at all;
  - a run reservation or draft intent;
  - three weakened variants of the new clauses.
- **Outcome:** 3 accepted, 20 refused, exit 0, with the pilot database inventory
  unchanged.
- **Other guard regressions:** on the corrected guard, all exit 0 on the same
  history:
  - `test_unresolved_run_rebind.py`: its current-history case is accepted
    again, 40 refused;
  - `test_terminal_run_rebind.py`: 26 refused;
  - `test_blocked_run_rebind.py`: 17 refused.

## Qualification refresh during an in-flight call

**Finding.** On the pilot (2026-12-24), replacement F's author revision
(dispatch `557ebd3d`) streamed 3,215,406 bytes for 263.8 s and was then
cancelled. A catalogue observation had replaced
`personal-subscription-qualification.json`. The in-flight authority poll
recorded `dispatch-input` Denied 48 ms later, and the request stayed
ReconciliationRequired with `UncertainDispatch`. Permit, lease, grant,
credential, stream limit and receipt cover were all current.

**Causes.**
- `OpenReceipt` opens a receipt and then checks it has exactly one link. A
  reader that opened the former receipt just before the atomic rename saw no
  remaining link and refused it.
- The stage authority check samples `now` once and then reads the receipt again
  through several properties. `GrantedEngineeringGateway.Current` required
  `VerifiedAt <= now`. A renewal observed after the sample failed it. `Quote` and
  `RoutingFor` had the same comparison.
- Separate processes published the receipt through one fixed stage file, so one
  publisher could remove or rename the other's partly written stage.

**Correction.**
- `OpenReceipt` reads the name again, at most eight times, only when the opened
  receipt has no remaining link.
- `QualifiedGateway.QualifiedBy(now)` bounds a catalogue route renewed in place by
  its epoch's activation instant. Every receipt read still refuses an observation
  later than its clock. Signed evidence keeps its exact verification instant.
- `RoutingFor` reads the observation and expiry together (`QualifiedGateway.Status`)
  and evaluates at the renewed observation instant when that is later.
- `ObserveAsync` publishes with `uniqueStage`. Other publishers are unchanged.

**Verification** (`dotnet run --project
tests/independent/v08/QualificationRefreshChecks/QualificationRefreshChecks.csproj`,
exit 0): 18 passed, 0 failed, 0 skipped. Each part was then reverted alone and
rebuilt; every revert fails its check:

| Reverted part | Result on the previous code |
| --- | --- |
| superseded receipt read | 44 of 25,493 reads refused during 614 replacements |
| in-flight instant (deterministic) | a renewal 7 ms after the sampled instant fails every stage |
| in-flight instant (real time) | 139 of 311 polls refused during 570 renewals |
| quote and routing | quote refused and route not proposed after the renewal |
| unique stage files | 403 publisher or reader refusals in 690 publications |

With the correction all of these are 0. Withdrawal, credential rotation, a
removed receipt, catalogue expiry, an expired run grant, future evidence, an
instant before activation and a hard link are still refused.

**Installed** (`test_personal_build_inflight_authority.py
CatalogueRenewedInFlight`, disposable PostgreSQL and Docker): the receipt is
renewed about every 10 ms from t=25 s while the author is in flight.
- Corrected runtime: exit 73, reply at t=40.0 s, no revocation, author Completed
  and terminally settled.
- Previous runtime (`INFLIGHT_EXPECT=baseline`): exit 75, the call closed at
  t=25.45 s, one revocation.

**Recovery of F.** No duplicate accepted result is possible for `557ebd3d`. The
sender journals an outcome only with attributable usage; the cancelled stream had
none, and the outcome journal accepts only Succeeded output with usage. The job
keeps its hold, and the per-job sender claim prevents a resend. A stage recovery
cannot retry it, however:
- F's sealed policy allows one attempt on every stage, and
  `BuildStageRecovery.Matches` refuses attempt 2 after a sent attempt (in the
  workflow and in the scheduler transaction);
- the revision stage closed at its availability plus 1,020 s;
- a Revising run has no execution renewal or sender rebind path.

## Recovery of a sent, unresolved stage

The general recovery for a stage that was sent but never resolved needs two
explicit operator steps. Each is refused unless its exact preconditions hold.
The procedure is in
[the sender guide](../deployment/dedicated-provider-sender.md#recovering-a-stage-that-was-sent-but-never-resolved).

1. `renew-admitted-stage` names the unresolved dispatch. Under the later admitted
   grant it carries every accepted earlier stage to a new `AuthorityRenewed`
   checkpoint. The checkpoint records `RenewedUncertainDispatch`.
2. `continue/recovery` with `uncertain=true` registers exactly one successor. The
   successor has the predecessor's exact request digest.

What stays the same:
- The predecessor keeps its `ReconciliationRequired` state, its
  `UncertainDispatch` reason and its assumed-ceiling hold.
- An attested-unsent attempt can never use the uncertain flag. The ordinary
  recovery cannot retry a sent attempt.
- The attempt cap counts an unresolved predecessor:
  `attempt - unsent - 1 <= MaximumAttempts`.
- Outputs are accepted only under the current checkpoint, and stage outputs are
  insert-only per run, stage and ordinal. A late result for the predecessor can
  therefore never become a second accepted output.
- The renewal fences the predecessor, so a late outcome settles only the
  predecessor's own accounting. Before registration, the recovery still binds the
  predecessor's exact version, whether the predecessor is unresolved, completed
  late, or awaiting reconciliation of incompletely reported usage. After
  registration, a late outcome neither withdraws nor blocks the successor
  (Gemini register §63, BUG-2).
- A later stage renewal treats a fenced attempt, unresolved or resolved late,
  like an attested non-send: superseded and never carried (§63, BUG-3). This
  path is covered by code review only; no installed test renews the same run's
  stage twice.
- Replaying the same stage renewal operation returns "already renewed". An
  earlier build refused the replay with `grant-not-later` before reaching the
  store's idempotent branch.

No migration is added.

**Unit** (`Confluxor.Workflows.Tests --build-lifecycle`,
`CheckUncertainPredecessorRecovery`): PASS, exit 0. The checks cover:
- authorized and unflagged recoveries;
- the fence is required; a fenced predecessor that resolved late (completed, or
  awaiting usage reconciliation) registers at its exact version only; other
  predecessor states are refused; an unsent attestation never combines with the
  flag;
- a registered successor stays current through a late outcome or version change,
  but still needs the fence, dispatch, successor, attempt and unexpired
  authorization; an ordinary unsent recovery keeps its exact version;
- attempt 3 refused, with earlier unsent attempts counted;
- binding to the version, dispatch, successor and expiry;
- JSON durability (the flag is omitted when false);
- `BuildStageCarryover` validity.

**Replica of the stopped pilot** (cold copy `issue50-fb-replica-source-20261224`,
private replica driver, runtime from the working tree at `ece20176` plus these
changes): `failures=0`, 46 checks.
- 58 migrations validate with nothing pending, and the plans load at their pins
  (output limit 448,247).
- Run `8c5a8283` is as recorded: the revision is sent and unresolved, not
  attested unsent, and the policy allows one attempt.
- 7 stage-renewal refusals (unknown, review or author dispatch; grant not later;
  another operator; another stage; stale checkpoint). The refusals change
  nothing.
- The renewal is accepted. It carries the same author and the exact review,
  names the dispatch, replays idempotently and refuses a superseded renewal.
- 6 registration refusals: no recovery, no flag, stale version, other dispatch,
  attempt 3, different inputs.
- The successor registers as attempt 2. A second successor and an attempt-3
  retry are refused.
- The successor leases 45,056 on both output accounts. 59,751 stays free, which
  covers the final review.
- The predecessor's output is refused under the renewed checkpoint. History,
  outputs, observations, the original review `26c02b78` and other runs are
  unchanged.

Four late-outcome modes apply a late *successful* provider outcome with retained
output to the dropped revision, the most adversarial case. Each mode passes 49
checks with `failures=0`. The modes vary when the outcome arrives (after the
renewal and before registration, or after registration and before the lease) and
what usage it reports:
- *Partial* (output tokens only): the revision becomes `ReconciliationRequired`
  with `UnknownConsumption`.
- *Full* (input, output, total, one attempt): the revision becomes `Completed`.
  It is labelled `ResourceOverrun` because the aggregate check compares the stored
  account definition; the pinned personal increment applies only to a current
  lease. This label is pre-existing and was not changed.

In every mode:
- the outcome settles only the revision's own reservations;
- no stage output is added;
- the author, the review and F1 are unchanged;
- recovery at the version from before the outcome is refused;
- recovery at the current version registers, and the successor leases one stage.

The only change outside F is one deferred `CapacityExhausted` job of another
run, woken by the released capacity (version 25 to 26, state unchanged). Logs:
`issue50-resume/replacement-f/fb-replica-20261224`. For `557ebd3d` itself no late
outcome can arrive: the sender journals an outcome only with attributable usage,
and the cancelled stream had none.

**Host rebind guard** (`tests/independent/pilot/test_uncertain_stage_run_rebind.py`
on the same cold copy): accepted in 4 shapes; 21 negative cases refused; pilot
unchanged. The 4 accepted shapes are current history and three blocked reasons:
`UncertainDispatch`, `ExecutionDeadlineExceeded` and `RunDeadlineExceeded`.
Removing the new exemption refuses the run, so the exemption is required.

**Contract change in `test_unresolved_run_rebind.py`.** The validate gate of
the live procedure found that this earlier test failed on the stopped pilot at
`2b046375`. Before option B it expected every live run with an unresolved
request to be refused. Its subject is now F, the one live such run, so four
cases were accepted by the new waiting-run exemption:
- current history;
- the run live with lifecycle Authoring;
- each of the two cancelled runs (`2b0246b1`, `751070f6`) made live again.

The test now evaluates those cases twice:
- with the waiting-run exemption disabled, which keeps the original refusals;
- with the complete guard, which accepts them.

Every other expectation is unchanged. Result on the cold copy: exit 0, 9
accepted, 42 refused, 0 errors. `test_terminal_run_rebind.py` (26 refused) and
`test_blocked_run_rebind.py` (17 refused) pass unchanged at `2b046375`.

**Installed journey** (`test_personal_build_inflight_authority.py
TypedNativeUncertainRevision`, disposable PostgreSQL and Docker):
1. The run's principal is a workspace administrator, as the recovery requires.
   The receiver drops the first revision connection after reading the request,
   so it stays `ReconciliationRequired`.
2. Before the stage renewal, both recovery forms and a renewal without a later
   grant are refused.
3. After grant expiry, the renewal is accepted and replays idempotently.
4. A pump continuation between renewal and recovery neither sends nor registers.
5. The unflagged recovery is refused, the flagged one registers, and a repeat is
   refused.
6. The run then revises, reviews, verifies and creates its candidate.

It passed on 24 December 2026 (1 test, exit 0, 1,246.9 s):
- 5 calls;
- the successor resent the dropped request's exact 194,338 bytes;
- one accepted output per stage;
- the ledger history is unchanged.

Earlier runs:
- run 1 found the replay refusal;
- runs 2–5 found that the fixture's run principal was an Engineer. The store
  correctly refused that principal as recovery operator; tagged temporary probes
  located the refusal and were removed.

**Run `8c5a8283`.** The live recovery is
`issue50-replacement-f-uncertain-recovery.py` (offline procedure test 36 passed,
0 failed). It needs 2 subscription calls, the revision successor and the final
review, at 45,056 output tokens each. 104,807 is free at the unchanged 448,247
ceiling, so no capacity increase is needed.

## Configurable revision rounds

Replacement F ended `ReviewRejected`: its second review found genuine defects,
but its policy could seal only one revision round. The policy now seals 0–8
rounds. Verified offline on the working tree on `e08830f6`, 24 December 2026:

| Check | Result |
|---|---|
| `Confluxor.slnx` build | exit 0, 0 errors, 3 warnings |
| Workflow suite, including `configurable Build revision rounds` | exit 0 |
| `RevisedImportedBuildChecks` | 19 passed |
| Persistence suite, before the optional-dispatch renewal was added | exit 0 |
| Six sender rebind guard regressions on private copies of pilot histories | exit 0 each |

The T05 PostgreSQL suite and the installed journey `TypedNativeExhaustedRevisions`
passed later the same day on the tree with migration 1060 (exit 0 each). The first
runs of that journey failed on its fixture: it repeated the original candidate,
which the product correctly refuses, and then read the wrong reason column. The
journeys `TypedNativeLaterRoundRecovery` and `TypedNativeLapsedRound` had no
result when this section was written.

## Failed checks as a revision round

A review-accepted candidate that fails its required checks now returns to its
author while a sealed round is left. Verified offline, 24 December 2026:

| Check | Result |
|---|---|
| `Confluxor.slnx` build | exit 0, 0 errors, 3 warnings |
| Workflow suite, including the transition, claim, report and completion cases | exit 0 |
| `RevisedImportedBuildChecks` | 20 passed |
| Persistence harness | 94 passed |

The installed journey `TypedNativeFailedChecks` passed (exit 0): a failed check
returned the run to its author, and the corrected candidate was verified.
`TypedNativeFailedChecksExhausted` failed on its fixture, which repeated an
identical candidate; the fixture is corrected and its rerun was pending when this
section was written. `DurableVerificationFailure` is unchanged: its scripted review
uses the only sealed round first, so a failed check still ends that run. A trial
edit that sealed no round there failed and was reverted. The `schema` check did not
run (exit 77): its pinned PGlite assets are not on this host.

A failed check leaves the run job claimed once with a released, zero-use local
reservation. The sender rebind guard refused every claimed run job, so a credential
rotation after a failed check would have been blocked. The guard now accepts a claim
only when it has its own released reservation and no reservation of the run job
holds or used anything. Independent review found this gap (finding VF-1).

### Requests over the input limit

Replacement run G stopped before its fourth revision: the request was 262,501 bytes
and the route limit is 262,144. A stage request that exceeds the limit as compact
JSON is now sent in a sectioned form. Its long strings follow the JSON line in
marked sections, so they are escaped once instead of twice. The content is
complete. A request that fits keeps its earlier bytes, so registered stages
resolve unchanged. A revising author also receives `editRoom`, the edited text the
same limit can still hold, unless that note would itself exceed the limit. If the sectioned form exceeds the limit too, the run
still blocks with `InputLimitExceeded`. An admitted stage renewal without a
dispatch, and the sender rebind guard, now accept that block when the stage was
never registered.

### Answers over the response limit

Run G then stopped at its fifth author revision. Complete replacement files no
longer fitted the sealed response limit, and `BudgetExhausted` had no supported
continuation. Three corrections apply to any Build run:

- An admitted stage renewal may name the current stage's latest attempt when that
  attempt is confirmed output-limited: completed, settled with
  `build-output-limit:<dispatch>`, claimed once, nothing held, no accepted output.
  It appends a `RetiredBuildStages` record to its checkpoint. The attempt itself does
  not change. The scheduler checks the same facts again when it registers the next
  attempt and when it dispatches it. One attempt per stage round can be retired. An
  unresolved, accepted, unsent or differently settled attempt is refused, and the
  rules for uncertain predecessors are unchanged.
- From the earliest retired round on, requests carry `responseLimit`, `editRoom`
  also states it, and a revising author receives `revisionAnswer`. It may return, per
  file it changed before, at most 256 exact replacements. Each `find` must occur
  exactly once in the previous text. Overlapping, empty and no-op replacements are
  refused, and all existing path, preimage, excerpt and text rules apply to the
  result. The candidate is always recomputed from the stored answers.
- The sender rebind guard accepts such an attempt at the waiting stage only while the
  run is blocked on it or its checkpoint names it as retired.

The record decides the request form, so registered inputs keep their bytes: a run
without it is unchanged, nothing is registered after a retired attempt, and a later
retirement cannot move the starting round back. Literal digests of the earlier
request forms are pinned in `V093CompactStageRequest`. Attempt numbers, the sender's
authority function and the live-step indexes already allow a second attempt after a
completed one, so there is no migration.

### Compact revisions from the first round

Run G ended when one of 20 replacements in a revision misquoted its text: the whole
answer was refused with `ArtifactIntegrityError`. A new run can be sealed with
`"compactRevisions": true` in its `buildPolicy`. The field is optional, is omitted
when false and is part of the policy digest. It needs at least one revision round.

- Every revision author and reviewer receives `responseLimit`, and every reviser
  receives `revisionAnswer`, from round 1 on. The initial author and review requests
  do not change.
- A replacement applies when its `find` occurs exactly once in the previous text and
  overlaps no other match. Both sides of an overlap are left out. The others apply.
- Left-out replacements are listed in `unappliedEdits` for that round's reviewer and
  the next author: `path`, `index`, `reason` (`missing`, `repeated`, `overlapping`),
  at most 120 characters of `find`, its full length and the total. At most 16 entries
  and 3,072 bytes are listed.
- Unknown paths, wrong preimages, another policy, base or version, malformed JSON,
  control characters, excerpt limits and the response limit still refuse the answer.
- The engine withholds approval from a candidate with an unapplied replacement and
  from one that was already sent back. An `accept`, or a `reject` of an unchanged
  candidate, is recorded as `revise` with an error finding, so the lifecycle, the
  carried history and the final candidate evidence cannot treat it as approved. A
  `reject` of a changed candidate and an invalid review still end the run.
- Without a sealed round left, the run ends before the review: `ArtifactIntegrityError`
  with an unapplied replacement, otherwise `ReviewRejected`.

The review call is kept instead of going straight to the next author. The scheduler,
the sender's database function and the final evidence all require a settled review
before the next revision, and skipping it would weaken those checks.

Nothing new is stored. The candidate and the list are recomputed from the stored
answers on every continuation, and the registered stage input digest confirms them.

### Request and response bounds

| Bound | Before | Now | Basis |
| --- | --- | --- | --- |
| Request bytes and words (`RequestBytes`) | 262,144 | 524,288 | The native bridge has no body limit. The managed transport applied the constant. |
| Final response bytes (`ArtifactBytes`) | 262,144 | 262,144 | Already supported. A policy selects its own value. |
| Stored installation override (`StoredInputBytes`) | 262,144 | 262,144 | Database CHECK of migration 49/1049. An override can only tighten a route. |

The local model catalogue records a 500,000-token context for `gpt-6.2-sol`. Run G's
largest answer used at least 3.7 bytes per token, so 524,288 bytes are about 141,000
tokens. The provider's own request-body limit is not documented to us and was not
tested live. A sealed 45,056-token answer is about 168 KB at that ratio.

Only a personal Build route selects a request above 256 KiB in the strict transport.
Other callers keep that default. The bound is enforced in the route configuration, the sealed
policy, the stage request, the permit, the sender authority and the transport.
`subscription_timed_transfer_fixture.py` sends exactly 524,288 bytes through the real
bridge and refuses one byte more.

Offline verification at commit c51f61e0 from clean clones, 24 December 2026. No live
inference was used.

| Check | Result |
| --- | --- |
| Solution build; workflow suite | exit 0; exit 0 |
| `V093CompactStageRequest` | 45 passed |
| `subscription_timed_transfer_fixture.py` with the version 2 bridge (7b4990c9) | 12 passed |
| `TypedNativeCompactRevisions`: partial, unchanged and complete rounds | exit 0 |
| `TypedNativeCompactExhausted`: partial last round, no review or verification | exit 0 |
| `TypedNativeCompactLapsedRound`: partial round rebuilt after a renewal | exit 0 |
| `TypedNativeRetiredOutput`, t05 | exit 0 |
| Input-limit, preventive, sender, output-limit, persistence and CLI checks | exit 0 |
| Six sender rebind guard fixtures; development integrity check | exit 0 |

In the journeys a loopback server stands in for the provider. The PGlite schema check
was not run.

## Legacy author adoption

The installed Host regression `tests/independent/v08/test_legacy_review_installed_journey.py`
passes with a disposable PostgreSQL database, pinned loopback GitHub fixture,
synthetic qualified recipient and Docker verifier. It creates a real legacy
author and uncertain reviewer, retains the review's unknown output-token holds,
registers a typed successor through Host with dispatch closed, seals its source,
admits it and adopts the original author through the administrator API. After
restart, Host dispatches one distinct independent review, verifies the accepted
artifact in Docker, creates the reviewed commit and publishes one native draft
against the disposable GitHub fixture. The final readback confirms the original
review remains uncertain and its held output tokens remain unknown. This is
offline installed-product evidence, not pilot or public-release evidence.
Adoption accepts a predecessor with no `engineering_runs` row because legacy
runs predate that table; if such a row exists, its terminal-state restriction
still applies. Historical reservations with NULL `reservation_class` qualify
only when they represent held consumption with unknown actual usage. A verified
author response is rebound only after its predecessor source revision matches
the original sealed artifact; the successor uses its separately verified source
revision. F1 late original-review settlement remains deferred to the public
release gate; the pilot must not reconcile that review before the successor
review settles.

The stopped pilot exposed a later disabled-sender rebind gap: the adopted
successor parent was queued and inactive but absent from the retained-history
classification. The focused guard now accepts it only with a sealed source,
recorded adoption, verified original review and no child or effects. A read-only
pilot regression accepts that history and refuses it when the adoption link is
removed. Sender activation and live review remain separately gated.


The isolated pilot reached a retained-history rebind boundary after its author
settled and review became uncertain. The Host's mixed-history guard now admits
an explicitly listed reviewer only with a terminally settled same-run author;
it still requires the original review dispatch, reservation digest, unknown
usage hold and absence of an unlisted active sibling. The old eight-entry
manifest fails against the installed history. A proposed nine-entry manifest
passed the corrected guard as read-only SQL on the stopped pilot. This is
focused pre-activation evidence; the revised Host is not installed yet.

A superseding typed run with a legacy predecessor waits before author dispatch.
Admission of a sealed imported successor with a predecessor and accepted Build
policy is permitted while dispatch is closed, so the verified author can be
adopted before any continuation. Admission still requires current identity,
source, qualification, capacity, and an enabled provider; a provider revocation
or admission stop denies it. Only the later review continuation may dispatch.
The administrator-only `POST /api/v1/workspaces/{workspace}/backlog/{task}/runs/{run}/adopt-legacy-author`
action verifies the predecessor's exact completed author receipt, retained
response, uncertain reviewer identity, both immutable source artifacts and unresolved consumption
exposure (a held amount or assumed ceiling). It
records one immutable link and advances only the successor to Review. Replay
requires the same evidence. The Worker rereads and hashes the original
response after restart, validates its edits and source preimages under the
successor policy, and does not send another author request. The graph shows
the imported author and predecessor link. Review needs its own current
authority and capacity; the predecessor's unknown use remains reserved.
The database stage-authority check revalidates the original completed author
and uncertain review at registration and dispatch. A late confirmed original
review prevents another reviewer effect.

The pilot exposed a cross-run hash defect: source artifacts include the run ID
and capture time, so a typed successor cannot have the predecessor's complete
artifact SHA-256. Adoption now validates each artifact independently and
compares all serialized source content after excluding only those two
capture-local fields. The database checks both distinct artifact hashes in the
same adoption transaction. A typed successor may contain
the issue instruction that an older legacy artifact did not seal; adoption
accepts that addition only when the instruction names the successor's pinned
content revision. Both complete artifact hashes remain independently verified.
A focused source-capture regression rejects changed file bytes and a mismatched
accepted issue revision. The legacy and portable PostgreSQL adoption regressions pass
with distinct hashes while preserving the original unknown-usage holds.
The affected checks are `dotnet tests/Confluxor.Workflows.Tests/bin/Debug/net10.0/Confluxor.Workflows.Tests.dll --source-equivalence`
and `python3 -I -B tests/independent/persistence/test_t05_postgresql.py T05LegacyBuildAdoptionAcceptance`.

Migrations 54 and 1054 add the link without changing historical migration
hashes or existing rows. The portable SQL boundary and both native migration
lineages are verified. A disposable native transition on each lineage reopened
the exact adoption receipt at Review, registered and leased independent review,
and verified unchanged original review identity, reservations and settlement
observations. The original installed
pilot has not yet been adopted;
its source and output must pass the exact preflight before live continuation.

Policy-bound Build intake records the exact policy and source position under
the scheduler-state lock. Source capture uses its original database admission
time and the policy's schedule and execution deadlines. A repeated request
cannot extend that window or replace a sealed source. Generated inference jobs bind `(run, stage,
ordinal, attempt)` and the input digest to the existing queue. Output
acceptance is serialized under the scheduler-state lock and the run row.
It requires the exact settled dispatch and, for review, the recorded
independent disposition. Acceptance writes the output pointer and digest
with the next run position. Once accepted, identical output can be read back
and reused after reopening storage. A conflicting digest cannot replace it.

An uncertain policy-bound attempt releases local occupancy. Metered charges
and member allowances retain their reservations until exact usage can settle
them. Unknown token usage for local and subscription attempts stays unknown.
Its ceiling moves from the active hold to assumed exposure. Both global and
scoped admission account for confirmed use, assumed exposure and active holds.
A late exact receipt replaces the assumed exposure with reported consumption.
The historical execution path continues to preserve all unresolved reservations.

Offline checks for this increment use a synthetic scheduler and disposable
loopback PostgreSQL 17 with restricted runtime roles on both lineages.
The fixture exercises admission, source sealing, refusal of a second author
job, occupancy release, preservation of unknown use, exact reconciliation,
withdrawn identity, and stage-output readback and replay. It also checks the
exposure after reloading PostgreSQL and proves that it limits admission in a
separate transaction. Fixture diagnostics
distinguished missing provider occupancy and an incorrect internal allowance
resource key from a product failure. Both fixtures were corrected using the
existing scheduler contract.

The short-window source fixture independently verifies that an expired
capture cannot seal after reopening, while the existing exact sealed source
replays without another capture. This covers the durable deadline boundary.
The installed GitHub transport and renewal scenarios remain separate gates.

The existing run API has a `POST /continue/recovery` action. The operator
identifies the approval, original job, dispatch and version, successor job,
attempt number, and UTC expiry. The action requires current workflow and
workspace-administrator authority, checks the same stage input and queues at
most one successor. Admission reserves capacity at lease acquisition. The
durable predecessor checks run again before dispatch. A late exact result
can advance the original stage without consuming the successor authority.
The disposable PostgreSQL fixture exercises duplicate refusal, recovery of
an uncertain reviewer, preservation of the accepted author, and the need for
a separate durable review decision before verification.

Policy-bound inference-free verification uses the existing local compute
slot. The scheduler requires accepted author and reviewer outputs and a
durable verification position before leasing the slot. A second verifier
waits for local capacity. The inference accounts are outside that lease.
Provider-catalogue independence at the verification entry point and Docker
recovery still require integrated Phase 1C acceptance.

The initial Phase 1B policy binding seals the exact issue instruction with
the remote source. The scheduler derives each eligible attempt window from
the database clock, the original run admission and the durable stage start.
An explicitly approved successor receives its own queue window within the
original stage and run deadlines. The runtime rechecks the launch boundary
inside the scheduler transaction. Installation, project, actor and run
revocation records deny new starts and output acceptance. Durable evidence
remains readable after a revocation. Separate sender and in-flight authority,
genuine route and credential revocation, and catalogue and credential
renewal remain part of Phase 1B integration.

The dedicated personal subscription sender retains a known-usage outcome in
its existing private, non-reclaimable permit directory before acknowledging it.
The journal binds the exact dispatch, lease epoch, reservation digest, request
digest and permit digest. Local readback rejects an altered binding, missing
receipt or conflicting replacement. The Worker keeps an unacknowledged remote
Build dispatch uncertain when its local attempt counter reports zero. The
native subscription receiver can authenticate a read of the original journal
entry over the existing listener. It returns exactly the matched dispatch and
receipt, including when the short catalogue observation has expired. The read
route has no provider dispatch callback. The Worker uses the pinned receiver
credential and certificate to recover the exact binding and observed usage.
It writes valid output to the existing private artifact store before submitting
the reported usage for settlement. A retained output can then be read locally
without an active catalogue observation. Sender-attested no-send classification
and full restart acceptance remain part of the integration.

The budgeted personal catalogue path can open a pinned selection after the
catalogue receipt expires. Sender startup may establish private custody in
this state. A new handoff still requires a fresh receipt covering the launch
window. Renewal uses the existing single-flight lock and requires the original
installation, route, activated grant and listener identity. The old catalogue
expiry does not bound renewal. The underlying grant still bounds it, and a
changed grant or failed catalogue check leaves dispatch closed. This covers
the Worker and receiver qualification components.

The policy-bound imported Build continuation reconstructs the admitted local
parent plan from its saved graph, configured route identities and sealed
source. It verifies the original policy digest before using the plan. The
graph and source read require current workspace authority while each new child
still needs current source and launch authorization. Provider readiness is
checked at the child launch boundary, where the personal catalogue can renew.
The focused contract verifies the digest of the reconstructed plan, including
its egress scope. Full continuation and local verification acceptance remain
pending.

The in-flight watcher checks the recorded imported issue, workspace membership,
project and source enablement against the original dispatch. Expiry of the
projection observation alone cannot revoke an already committed dispatch.
The registration, lease and sender handoff paths still need fresh source
authority. An observed content or assignment change, source withdrawal,
membership withdrawal or explicit run revocation still stops the invocation.

The policy-bound dispatch carries one absolute finish time from the durable
stage clock. Time already spent coordinating reduces the remaining provider
window. The coordinator, gateway and native provider cannot start a new
duration beyond that boundary. The sender still enforces the earlier of its
signed permit deadline and the caller's cancellation. Local verification and
publication deadlines require separate Phase 1C acceptance.

The native credential refresh path records the exact replacement digest before
atomically installing it. If a process stops after the replacement reaches
disk, the next refresh command verifies the recorded digest and clears the
pending fence locally. A pending operation without its exact replacement
continues to block reuse of the old refresh token. Proactive refresh and
credential-generation continuity through the Build runtime remain open.

The existing refresh command accepts `--build-policies <absolute-inventory>
<sha256>` for a Build installation. It uses the largest allowed provider
stage execution window plus the settlement margin, with the registration's
two-minute compatibility window as a floor. It verifies the policy
inventory before attempting a refresh. The existing pending-grant fence
and exact account binding still apply.

New policy-bound personal Build profiles can pin the stable Build route
digest printed by the authenticated catalogue observation as their
`qualifiedEvidence`. The digest binds the installed account, route,
sender authority and permit ledger. Every dispatch still pins the exact
current qualification. Credential or listener rotation therefore leaves
the accepted stage evidence usable for the same route. The receiver
requires the exact original journal binding for readback. Profiles that
pin an exact qualification epoch retain that requirement.

Policy-bound dispatch records the observed dispatch instant and the opaque
credential generation selected by the existing file-backed custody. The
Worker's durable dispatch admission and invocation checks recognize route
and credential-generation revocation. Historical attempts retain their
original records. The native regression confirms that revoking a different
generation leaves the current invocation alone and that revoking the recorded
generation preserves the original dispatch for reconciliation. Enforcement
at the independent sender handoff and rotation through installed runtime
selection require further integration.

An authenticated workspace administrator can revoke a policy-bound Build
through its existing run API. The revocation marks the durable run
blocked and fences its active attempts in the scheduler transaction. An
already committed dispatch remains in reconciliation with its exact
identity and exposure. The restricted sender cannot start an attempt
after that fence. Replaying the operation ID does not create a second
revocation. Other revocation scopes still need complete native acceptance.

A budgeted subscription response distinguishes a proven token or response
byte limit from an unparseable stream. A limit blocks the Build pending a
policy change. Trusted reported usage can still settle the original attempt.
When usage is absent, uncertainty remains accounted for. The late receipt
path preserves the limit reason so continuation can block without replay.

The native subscription sender can attest that its final authority check
stopped a request before it entered transport. It writes this proof only
after acquiring and syncing the original exclusive permit. An authenticated
read matches the proof to the original dispatch. A duplicate claim or a
failure after entering transport leaves the prior outcome unchanged.
The proof carries no provider usage observation. Accounting can clear a
typed Build attempt's assumed exposure only upon exact sender evidence
that the attempt never entered transport. The stored disposition is
separate from a successful stage artifact, and it cannot change untyped
historical attempts. The existing recovery action can authorize a distinct
successor from this exact disposition. It checks the recorded predecessor
version and configured attempt limit and must acquire fresh capacity. The
original attempt and its non-send proof remain durable. Automatic retry
classification and integrated restart acceptance remain open.

The PostgreSQL lease transaction checks the pinned output ceiling per
attempt and per Build run. It counts an original attempt's held, reported
or assumed exposure once even when the attempt uses overlapping accounts.
The same scheduler lock covers the budget check and reservation. The
native fixture verifies that assumed exposure can block a successor.
Metered lease admission also checks the run's USD allowance and the
workspace's UTC-day allowance under the same lock. The registered native
fixture verifies both migration lineages. Outstanding metered exposure
crosses UTC midnight. An exact late receipt puts the previous day's
confirmed charge in its original window. The next stage still faces the
independent per-run ceiling, with no partial lease on refusal.

An operator-pinned engineering profile can supply a versioned `buildPolicy`.
The policy is included in the profile identity, and invalid ceilings fail
profile loading. Existing profiles without that field retain their established
identity. Installed activation, end-to-end recovery through the native sender,
historical exposure maintenance and complete restart acceptance remain open.
The AT-01 through AT-32 and A0 results are tracked for the integrated
candidate. No installed pilot or live requests were used for this increment.

Once a policy-bound personal Build has durable author and review evidence,
its independent local verifier no longer renews provider visibility or
consults a provider-specific dispatch stop. The global stop, authenticated
principal, pinned policy, local capacity and containment checks remain
mandatory. Complete offline continuation through the installed verifier
still requires its dedicated acceptance fixture.

The verifier reserves the local compute slot without acquiring a
member inference allowance. A definite required-check failure keeps its
failed receipt. Incomplete containment defers and releases the local slot
without accepting a candidate. The stage's absolute deadline governs the
verification call. The verified completion and durable run position
commit in the same scheduler transaction.
# Isolated pilot review occupancy correction (20 December 2026)

The mixed-history sender rebind accepts the original uncertain reviewer, but
the scheduler's local qualification quarantine previously recognized only
historical author stages. A source-free qualification therefore deferred for
capacity before dispatch. The scheduler now recognizes a reviewer only when it
is explicitly pinned in the version 2 policy, is still an uncertain expired
dispatch with unchanged holds, and has a same-run completed, terminally settled
author. No historical reservation is released or marked as consumed. The
qualified installation and review-only successor still require live acceptance.
The next stopped-pilot rebind exposed an additional no-effect qualification
record: `Deferred` for capacity, expired, with zero claims and no dispatch,
reservation or settlement. The mixed-history guard now excludes only that
inert state from required dispatch bindings. A read-only native regression
checks that the previous eight-entry policy still refuses and the nine-entry
policy accepts this preserved state. Qualification remains pending.

# Listener certificate renewal (24 December 2026)

Preparing the next pilot run showed that the enrolled personal receiver accepted
only an ingress change, so its expiring listener certificate could not be renewed.
The comparison now also accepts a certificate with the enrolled key and name and a
later end, checked against the retained enrolled certificate. The enrollment checks
passed (25, exit 0): ten new checks cover the accepted renewal and the refusals for
a missing, wrong or unreadable retained certificate, another key, another name, an
earlier end, another changed setting and a different installed certificate.

The first installed start with a renewed certificate then failed on 24 December 2026,
before any run was sealed or any request was sent. The handoff credential's binding
and its stored certificate digest name the enrolled certificate, and two later checks
compared them with the renewed one. The enrollment checks did not reach those checks.
The Worker now compares both with the enrolled certificate once the renewal is
verified. TLS still pins the renewed certificate.

`TypedNativeRenewedListener` enrolls one certificate, renews it with the same key and
completes all four Build stages through the signed sender over TLS with the enrolled
credential (exit 0). It failed as expected without the correction, and with only the binding
corrected. A read-only check of the pilot's own files refused the binding with
runtime 1060.7 and accepted the binding and credential with the correction. The
corrected installed start then worked: on 24 December 2026 the pilot sealed a run and
completed four inference stages through the renewed listener.

# Detailed reviews (24 December 2026)

That run then ended `ReviewRejected` with seven revision rounds left. Its second
review had answered `revise`, but one of its four findings had 518 characters. The
parser refused any text above 512, a limit the request never stated, and the decision
was recorded as invalid. The run stays as recorded.

A qualified personal review may now contain longer texts, line breaks, more than eight
findings and a finding about a supplied file that the candidate left alone. The
decision keeps the eight most severe findings, and the next author receives the
complete review. `CompactRevisionChecks` covers each accepted and refused form and the
unchanged rules of other routes. `TypedNativeCompactRevisions` uses findings above the
former limit.

The same survey found that an author ended a run by repeating an unchanged file or by
listing no replacement for a file. A first proposal of a qualified personal Build and a
compact revision now ignore such an edit. This replaces one earlier check in
`CompactRevisionChecks`, which had required an empty replacement list to be refused.

# A stage that was never sent (25 December 2026)

The next pilot run completed its author, eight revisions and seven later reviews. Its
last review was then refused before it was sent. A source synchronization had stored
its first page and not yet its second, and the source counts as stale in between. The
sender attested that nothing was sent, and the run blocked with
`ExecutionDeadlineExceeded`. After the credential refresh, the Host refused to rebind
the sender (exit 2), because the waiting stage already had an attempt. The stage
renewal would have refused it too.

Both now accept attempts that the sender attested as never sent. The scheduler already
accepted an approved recovery of such an attempt, so it did not change.

| Check | Result |
| --- | --- |
| `test_waiting_revision_run_rebind.py`, on a private copy of the stopped pilot | exit 0: 18 shapes accepted, 63 cases refused |
| The same history with the previous Host guard | refused, as on the pilot |
| `TypedNativeUnsentReview` | 1 test, exit 0, 1,246.7 s |

`TypedNativeUnsentReview` seals one attempt per stage and refuses the second round's
review before it is sent. The blocked run is renewed without a dispatch, and one
recovery registers the successor. The run then finishes with seven requests, one of
which was refused. The renewal is refused when the settlement names another outcome or
dispatch, when the attempt is unresolved, and when it has an output. The unsent attempt
keeps its history and zero settlement. A first execution stopped at the recovery,
because the fixture had not made the requester a workspace administrator.

Known limitation: a synchronization that starts between the dispatch record and the
handoff can still cause such a refusal. Nothing is sent, but the retry needs an
operator. The check before sending is unchanged.

# Continue from a rejected candidate (25 December 2026)

The resumed pilot run sent its eighth later review once. The answer asked for three more
changes, and no sealed round was left, so the run ended `ReviewRejected`. Its nine
reviews had 6, 6, 5, 5, 4, 5, 4, 3 and 3 findings. A replacement would have started
again from the source, without the eight rounds of corrections.

A new run can now be sealed with `"continuePredecessor": true` in its `buildPolicy`. It
needs `compactRevisions` and a run to supersede. The field is optional, is omitted when
false and is part of the policy digest.

- The author request carries `previousEdits`, `review` and, when present,
  `unappliedEdits` of the rejected run, with the compact revision contract and the
  response limit. The review names the new policy, because its findings are the input.
- The candidate is rebuilt from the stored answers on every continuation. Each answer
  needs its accepted digest, exact receipt, attempt, stage reference and recorded source
  revision. Each round must reproduce the diff that its recorded review names, against
  the source of the new run.
- The superseded run must be rejected, its last reviewed round must have asked for
  changes, and its workspace, task, principal, repository and source policy must match.
  A later answer that was never reviewed is ignored.
- If any of this fails, the run is blocked with `ArtifactIntegrityError` before its first
  request.
- No earlier stage is adopted. The new run makes its own author and review requests and
  its own verification, so the final evidence rules are unchanged. The rejected candidate
  counts as sent back: an author that changes nothing cannot be approved.
- A run that itself continued another can be continued too.

`TypedNativeContinuedRun` rejects a run in its last round and seals the replacement. The
first answer misquotes one replacement, so an accepting reviewer cannot approve it. The
next round completes and verifies. The rejected run and its accounting stay unchanged.
`TypedNativeContinuedDamaged` alters the recorded digest: nothing is sent.

The same reader was run on a private copy of the stopped pilot database and its stored
answers (exit 0). It rebuilt the candidate that the last review names, with its three
findings, and refused four other lineages. That run includes a review whose first attempt
was never sent.

# Findings of all earlier reviews (25 December 2026)

Replacement J continued from the rejected candidate in a live run. It made 18 requests
without a technical fault, and its last review again asked for changes. Its nine reviews
had 3, 3, 3, 2, 2, 3, 3, 2 and 4 findings, most of them other occurrences of a few causes.
Each author had seen only the latest review and each reviewer none.

A new run can now be sealed with `"reviewHistory": true` in its `buildPolicy`. It needs
`compactRevisions`, is omitted when false and is part of the policy digest.

- Every reviser and reviewer receives `reviewHistory`: the findings of all earlier
  reviews, oldest first, with those of the continued runs. A review without findings
  adds nothing.
- At most 98,304 bytes are listed. The latest reviews are kept, and `total` states how
  many there were.
- The list is rebuilt from the stored answers on every continuation. Nothing new is
  stored, and the registered stage input digest confirms it.
- The reviewer is told to verify the findings, to judge independently, not to lower a
  severity because of earlier reviews and to report every defect it can establish.
  Dispositions, withheld approvals and the final evidence rules do not change.

`CompactRevisionChecks` covers the policy identity, order and bound.
`TypedNativeContinuedRun` covers a continued run's findings and the growth within a run.

# Checks before the review and text around excerpts (25 December 2026)

Replacement K received all earlier findings. It made 18 requests without a technical
fault, and its last review again asked for changes. Its last candidate was then rebuilt
from the stored answers and run in the pinned verifier image, offline. The `offline-help`
check passed. The `regression-and-docs` check failed: 31 of 79 tests. Most of these tests
expected output that a function outside the writable excerpt never writes. Authors and
reviewers could not see that function, and no review had seen a test result.

Two optional fields of the `buildPolicy` correct this. Both need `compactRevisions`, are
omitted when false and are part of the policy digest.

| Field | Effect |
| --- | --- |
| `candidateChecks` | The required checks run on each candidate before its review. The reviewer and the next author receive the result of exactly that candidate. A failed check withholds approval. |
| `excerptContext` | Every author and reviewer receives the original text before and after each writable excerpt. No grant covers it. |

- The checks run in the same contained verifier, without a verification claim. The checks
  after an approval, their claims and the final evidence do not change.
- `orchestration.engineering_candidate_checks` (migration 61/1061) keeps the first result
  of each round. The runtime can only add rows. A continuation reads the stored result.
- If the verifier is unavailable, nothing is recorded and no review is sent. The run is
  deferred. A check that uses its whole time, or writes more than 1 MiB to one stream, is
  recorded as incomplete and not passed.
- Each execution before a review has its own identity in the verifier. The verifier keeps
  exit codes but no output, so a replayed outcome would have no report.
- The largest personal request is now 786,432 bytes, because a continued candidate with
  its history already used 504,000 of 524,288. A route must still select its own limit.

`CompactRevisionChecks` covers identity, bounds and the exact surrounding text.
`TypedNativeCheckedCandidates` covers an accepted candidate with a failed check, its
correction, and the reuse of stored results across processes.

# Only errors block a checked candidate (25 December 2026)

Replacement L ran with the checks above. Four of its nine candidates passed every check
and had no error, but each review asked for changes because of new warnings. The run
used its sealed rounds and was rejected. The owner decided that only errors and failed
checks block, and that the remaining warnings are listed in the draft pull request.

`"warningsDoNotBlock": true` in the `buildPolicy` applies that rule. It needs
`candidateChecks`, is omitted when false and is part of the policy digest.

- A `revise` answer without an error is recorded as `accept` when the checks passed and
  the whole revision applied. Otherwise it stays a revision request. `reject` ends the
  run as before. The stored answer never changes.
- The reviewer is told the rule. An unmet requirement or acceptance criterion, incorrect
  or unsafe behavior and a regression are errors. It must report every finding, and may
  not change a severity to influence the outcome.
- The open findings of an accepted review become `OutstandingRisks` of the candidate,
  also when the reviewer accepted it itself. The report digest and therefore the approved
  manifest digest cover them.
- The publisher reads them from exactly the approved candidate before it creates the
  branch. If it cannot, it creates nothing. It quotes them in a code block, so reviewer
  text cannot add a link, a mention or a marker to the pull request.

`CompactRevisionChecks` covers the policy, the decision, the bounds and the quoting.
`TypedNativeOpenFindings` covers a failed check with a warning, an accepted candidate
with a warning, its approval and the published draft.

# Open errors listed for the approver (25 December 2026)

Replacement M used the rule above. Its first three reviews reported different new errors
each time, although the author corrected the earlier ones. The owner then decided that a
draft does not need zero errors, because a person reviews it before a merge.

`"openErrorsFromRound": N` in the `buildPolicy` applies that decision from round N, where
0 is the first candidate. It needs `warningsDoNotBlock`, is omitted when absent and is
part of the policy digest.

- The checks must pass and the whole revision must apply. A `reject` still ends the run.
- The review is recorded as `accept` with its error count. The final evidence check
  refuses such a record unless the run was sealed for that round.
- The reviewer is told the rule of its round. The severity definitions do not change.
- The candidate, the approved digest and the draft carry the errors, listed first. The
  draft says that they are open.

`TypedNativeOpenErrors` covers a failed check with an error, an accepted candidate with
an open error, its approval and the published draft.

# A verification that could not start (25 December 2026)

Replacement M was accepted by its fourth review. Its final verification was then refused
for 120 seconds, because the pilot had a provider `LocalComputeSlots` account and no global
one, and the run was blocked with `ExecutionDeadlineExceeded`. Startup had not reported the
missing account, and an approved provisioning plan cannot be changed.

- Provisioning adds the global account. Its limit is the sum of the approved provider
  slots, an existing global account is kept, and the plan's approval digest is unchanged.
- `renew-admitted-stage` without a dispatch accepts a run blocked on a deadline at its
  verification. It needs a later grant and an unused claim, and it proves and carries every
  accepted stage. Naming a dispatch is refused.
- The startup guard treats such a run like one that waits between revision rounds.

- Export, approval and publication confirm the carried accepting review against the
  checkpoint it ran under. Every earlier stage must be carried too, and no later one.

`TypedNativeLapsedVerification` covers the refusal, the block, the renewal, completion,
approval and publication with each stage requested exactly once. `RevisedImportedBuildChecks`
covers rounds 0, 1 and 2 with their refused variants.

# A commit request that was cut off (25 December 2026)

Replacement M then passed its final contained verification. `candidate manifest` creates the
commit and fetched 42 MB of source for it. The CLI gave up after its ordinary 10 seconds, and
the 120 second start window of the commit stage passed before another request could be made.

- The CLI uses its extended 150 second deadline for the manifest and for its approval.
- No worker schedules the commit stage, so its attempt starts with the request. Its own time
  limit and the sealed run deadline still apply, and only the latter ends the waiting run.

`CliChecks`, `BuildLifecycleChecks` and the `TypedNativeOpenFindings` journey cover this.
