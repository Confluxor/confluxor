# V06 migration fixture transition

The closure starting at `aa1dfd92b4c300b5670fce96f6f09eae1f3b352e` keeps both migration lineages at 18/1018. The two new protected proposals correct a malformed synthetic digest and add a local Build verifier capacity account. Neither proposal modifies migration expectations or applies the deferred registration patch. [Evidence and exact patch scope](v06-implementation-closure.md#protected-transition-proposals)

The two historical input corrections were applied in `8dad2175`. The
owner later approved and applied the separate authority-fixture pair.
The former registration proposal from that revision remains deferred.
[Current proposals](v06-implementation-closure.md#replacement-registration-proposal) · [Registration scope](v06-local-verification-schedule.md#registration-proposal)

Migrations 15 and 1015 protect the existing security-decision stream on legacy and portable databases. They preserve earlier migration bytes. A fixture that applies the embedded catalog now sees fifteen migrations per lineage. Updating an existing protected fixture requires the owner's explicit session authorization. The owner explicitly authorized the fixture updates after cce9b1b. The exact before/after diff is recorded in the two fixture commits.

| Protected path | Exact before and after |
| --- | --- |
| `tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs` | In `MigrationTwoEmbedsRelationalAndPrivilegeBoundaries`, append `15L` to the exact legacy ID list. Keep the first two SHA-256 assertions and every relational and privilege assertion. The native macOS offline persistence run at 8604583 passed 93 of 94 cases and failed this exact catalog sequence. |
| `tools/OrchestrixHost/tests/MilestoneP2Checks.cs` | Append 1015 to both expected pending-ID lists in `PortablePlanRejectsUnknownLegacyAndChangedRows` and the committed IDs in `PortableApplyRecordsRealResourcesInTheSameTransaction`. Insert the expected sequence `write, sql:1015, record:1015, commit` ahead of `unlock`. The migration uses the deployment-bound runtime role, preserving `PortableBootstrapAndGrantsUseDistinctHistoryAndBoundRuntime` unchanged. |
| `tools/OrchestrixHost/tests/MilestoneBDatabaseChecks.cs` | Append 15 / 1015 to the two complete lineage sequences. Expect 15 pending, committed and replay-applied rows. Preserve the empty second-commit assertion. |
| `tools/OrchestrixHost/tests/T01MembershipChecks.cs` | Extend both exact ID/name lists with 15 / 1015 named `security_decision_retention`. |
| `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`, `tests/independent/clients/T06JourneyChecks.cs`, `tests/independent/pilot/WorkflowControlChecks.cs` | Check the final eight catalog IDs explicitly as 8 through 15 and 1008 through 1015, preserving the preceding seven exact values. |
| `tests/independent/engineering/Program.cs`, `tests/independent/pilot/T07PostgreSqlJourney.cs` | Expect exactly 15 commits on an empty target. |
| `tests/independent/persistence/test_t05_postgresql.py` | Expect 15 committed on apply and 15 applied on validate, and update its successful diagnostic count. Preserve checksum, replay and other behavioral checks. |
| `tests/independent/persistence/V05Checkouts/Program.cs` | Extend the exact contiguous ID range on fresh application to 15 on both lineages. |
| `tests/independent/persistence/v04-schema-check.mjs` | Expect exactly 15 migrations. Compare catalog drift against stage 15 after all migrations have been applied. Keep the exact historical stage loop, existing rollback/restore probes and prohibited-grant checks. |
| `tests/independent/persistence/v05-runtime-boundary.mjs` | Expect exactly 15 migrations. Pass the nullable row-policy stage flag to the schema query. Exercise the existing 1014-to-1013 reversal at the actual 1014 stage, and then verify runtime acceptance at 1015. Preserve the expected successes and rejections at historical stages. |

A blanket acceptance of additional migrations or replacing fixed expectations with the catalog's own count would remove detection of an unexpected resource. The proposed updates keep the independently specified new tip. Failure of a historical exact-count assertion records a contract transition. A failure involving schema authority, grants, migration drift, or execution order must be diagnosed independently.

The registered preflight inventory in `tests/independent/governance/test_regression_runner.py` received an additive update. In `test_only_real_database_suites_need_shared_preflight`, retain the eight existing IDs and append the four new PostgreSQL suites: `tests-independent-engineering-test_v06_clients_postgresql`, `tests-independent-persistence-test_v06_governance_postgresql`, `tests-independent-persistence-test_v06_transport_postgresql` and `tests-independent-pilot-test_v06_archive_postgresql`. The existing exact-set assertion detected all four at development revision ad805f9's parent series. Six of seven tests passed in that run. Omitting these real database suites from preflight would misclassify them.

Two screenshot destinations in `tests/independent/clients/PortalBrowserChecks.mjs` still assume a macOS temporary directory. The protected edit creates a private per-execution directory below the host's temporary root, passes its two output paths to the existing screenshot calls, and reports that directory. It preserves the browser actions and assertions.

## Authorized continuation

`ccd2f689581ccffe7aa0b3ce1868bfa0e7c134e8` and `7e307fb98007c40c97947e69f6896e0671663234` apply the owner-authorized protected corrections above. Native x64 passed the installed client journey and all 23 browser assertions at 7e307fb. Native ARM64 passed the T05 and T07 wrappers. The synthetic PostgreSQL catalog check passed 32 cases.

`c11d1d09464f0cf815d1632af207bf426528657c` adds migrations 16 and 1016 for append-only privileged exception evidence. It extends exact full ID lists and counts from 15 to 16, last-eight list checks from 8–15 and 1008–1015 to last-nine checks through 16 and 1016, and the T01 exact name lists with `guardrail_exception_events`. The P.2 commit sequence appends `write, sql:1016, record:1016, commit`. The catalog fixtures now test 16 migrations, pass the exact new lineage-stage predicate, and target final drift checks at 16. The 1014 reversions stay at 1014. The regression runner's exact native database list adds `tests-independent-persistence-test_v06_guardrail_postgresql`. Use `git diff cce9b1b c11d1d0 -- tests tools/OrchestrixHost/tests` for the precise before/after protected-file changes. Earlier migration bytes, checksums, authority, order and negative assertions remain intact.

## Governance archive continuation

Migration 17/1017 appends to the two catalogs. No historical SQL bytes, ordering assertions or checksum assertions changed. The repository and Milestone B legacy sequences append `17`. The Milestone B and P.2 portable sequences append `1017`, including pending and applied expectations. The exact approval, client and workflow suffixes grow from nine to ten entries and retain the former expected entries followed by the new tip. The native governance and installed-runtime migration fixtures expect 17 instead of 16. The Compose migration probe expects portable tip 1017. The isolated upgrade expects `[1015,1016,1017]` instead of `[1015,1016]`. The verifier inventory adds the native archive, draft effect fence and cancellation fixtures.

## Policy-attribution continuation

Migration 18/1018 adds a nullable metadata field to both the operational row and its transactional archive copy. Applied migration fixtures append 18 or 1018 to their exact prior lists. Exact suffix sizes grow from ten to eleven. Pending and applied counts grow from 17 to 18, including the native installed seed. The archive upgrade expects 1015 through 1018 in order. No ordering or checksum check was replaced. The verifier inventory adds the focused native attribution cases and offline custody contract cases.


## Overnight additive fixtures

The registered runner rejects unexpected `test_*.py` paths. Early development checkpoints added three paths it would reject before any suite could start. The continuation uses the existing explicit-discovery pattern and restores the exact registered inventory. Owner restoration, installed prepaid HTTPS, joined pilot refusals, guarded archive key reads and launcher receipt isolation remain separate focused checks.

The unchanged protected assertion `test_only_real_database_suites_need_shared_preflight` expects 14 entries. The registered baseline contains 31. Seventeen already-registered V06 PostgreSQL suites are missing from that hard-coded oracle. The focused test module reports 6 passed and 1 failed. The transition ledger documents the existing suite additions. The overnight adoption package includes an exact proposed assertion patch. It preserves the original 14 entries and all six independent behaviors in that verifier module. The package also includes a separate optional patch to register the new focused fixtures after the baseline is reconciled. Neither patch is applied to the continuation.

## Overnight V06 protected-oracle reconciliation

- Authorisation date: 2026-12-08T08:40:12Z
- Authorising principal: repository owner, Moe.
- Exact approved base: 38013df946bf6693e2b6c5066a2416a11fbfb8d3
- Approved patch: reconcile-p2-and-membership-oracles.patch
- Patch SHA-256: 14dd21507429aec18ba5e0a1f7dac893346ea3090dd00f54db660c8a19f82145
- Approved patch: restore-exact-postgresql-inventory.patch
- Patch SHA-256: 447aa246f70e6967a6e167c4eb2250307e2fbe4ff6c40cb9ceac000f7f43b0d1

Explicit owner authorisation:

> I explicitly approve the two exact protected patches,
> reconcile-p2-and-membership-oracles.patch and
> restore-exact-postgresql-inventory.patch, against candidate
> 38013df946bf6693e2b6c5066a2416a11fbfb8d3.
> Defer the third patch. Continue with application,
> governance recording and focused native verification.

The P.2 and T01 changes extend exact migration sequences
through 18/1018 and preserve the original migration history.

Portable migrations 1017 and 1018 are pinned by their exact
checksums and must introduce no additional GRANT statements.
Earlier runtime-role assertions remain unchanged.

The PostgreSQL preflight inventory retains the original
exact-set assertion and adds the 17 previously registered
V06 suite IDs.

No historical migration bytes are authorised to change.
No blanket protected-test modification authority is granted.

The optional overnight fixture registration patch remains
deferred. All five focused fixtures retain their outstanding
verification obligations.

This entry records authorisation, not successful verification.
Native execution receipts and effective privilege checks
remain separate acceptance evidence.

## V06 native fixture input corrections

- Authorisation date: 2026-12-08T09:49:32Z
- Authorising principal: repository owner, Moe.
- Exact approved base: ede38e51b666554a5e709f6a63d541535995b314
- Approved patch: guardrail-binding.patch
- SHA-256: 3c7eb8a3987dbce42513e01d29be1662b72e688547e92a8414dd3949c6ae7abf
- Approved patch: prepaid-local-verifier-capacity.patch
- SHA-256: ae4ef4050ab60609169643a121383983cd9fd4811f6c5a17ca4cc9748e2867bb

The owner explicitly approved both exact patches against the
specified candidate, including their SHA-256 identities.

The guardrail correction changes the malformed 65-character
synthetic binding to a 64-character hexadecimal value.
Existing restoration, concurrency, replay, scope, expiry
and durable evidence assertions remain unchanged.

The prepaid fixture correction adds one synthetic capacity
account with resource kind 10 and capacity 1. The existing
provider configuration, HTTP expectations, signed route,
dispatch, settlement and exact accounting assertions remain
unchanged.

The optional cumulative fixture registration patch remains
deferred.

No historical migration changes, additional protected
changes, acceptance changes or general test modification
authority are granted.

This records owner authorisation, not native acceptance.
Actual verification receipts remain independently required.

## Extended guardrail authority fixture reconciliation

- Authorisation date: 2026-12-08T10:47:02Z
- Authorising principal: repository owner, Moe.
- Exact approved base: 8dad2175f86e8eb0346f91dc2210b7aa6d3b6ed1
- Approved patch: 01-guardrail-lineage.patch
- SHA-256: 35919b671e4d51012b519000fb8cefb94cd22fc1d36ce7802bf7290d8fdc9d01
- Approved patch: 02-guardrail-journal-refusal.patch
- SHA-256: dd040455a9e198a3a69df26252ab8a7e23ad16b5310cbdb1d8858c993382cb27

The owner explicitly approved both exact patches against the
specified candidate and deferred patch 03 pending improvements
to registration integrity.

The legacy correction aligns the fixture with the supported
connection configuration. Portable verified retention remains
required. Legacy storage compatibility does not establish the
portable verified-journal guarantee.

The journal-refusal correction separately exercises portable
checkout refusal and preserves SQLSTATE 42501 for the legacy
journal operation. Both cases must refuse to return authority.

The focused diagnostic vocabulary is extended only for the
specific checkout-refusal observation.

All substantive restoration, concurrency, actor, scope, replay,
expiry, restart and exact archived-denial assertions remain.

No production implementation, historical migration, acceptance
contract or additional protected change is authorised.

Post-checkout journal failure and uncertain commit acknowledgement
remain separate outstanding qualification obligations.

This entry records owner authorisation, not successful execution.

### Application and scoped native verification

The owner applied the ordered pair in
`110afe971fecadd780f9ff0dd34c4bc1f61085aa` and
`35081cf6237e4dce4f1c798ebc80fda50b5d62e1`. The PostgreSQL preflight, both
native authority bodies and the independent owner cardinality check exited
zero on the latter revision. The earlier failures remain tied to
`8dad2175`. [Exact receipt attribution](v06-implementation-closure.md#corrected-native-authority-evidence-at-35081cf)

The replacement A/B/C registration proposals await exact owner approval.
The original patch 03 remains deferred. This transition leaves the
accepted fixture bytes, production code, migrations and the canonical
acceptance criteria unchanged.

## Owner-approved replacement registration adoption

- Authorisation date: 2026-12-08T11:09:54Z
- Authorising principal: repository owner, Moe.
- Exact approved base: 35081cf6237e4dce4f1c798ebc80fda50b5d62e1

Approved in the following order:

| Patch | SHA-256 |
| --- | --- |
| A-focused-execution.patch | be65c6bbadd4526af92c788081c9854159b097527d5eefe050f406f075ea5931 |
| B-mandatory-registrations.patch | 5627cd2de8f0b3ecdc6e2f8346645f7a4e9bf7115880ea928b02857593889f4e |
| C-independent-verification.patch | 4bf15cd7fe1356f4b82303e18229c09d60d4cbd1e301d0da54e0f4205e5ccd0e |

The owner explicitly approved all three exact patches as one
coordinated change set. The earlier deferred registration
patch 03 is superseded and remains unapplied.

The adopted changes require exact agreement between registered,
selected, started and entered test-body counts, successful
execution and zero unexpected skips.

Ordinary and native receipt corroboration share the same
bounded execution-accounting contract.

The approved registration expansion contains 112 inventory
entries, including 36 PostgreSQL-dependent suites and five
browser-dependent suites. The seven new focused Python suites
require nine bodies. The clarification executable requires
four specific HTTP outcome assertions.

The original product assertions, immutable migration history,
existing mandatory acceptance contracts and documented platform
exceptions remain unchanged.

This authorisation does not extend to unrelated protected
modifications, external operations or integration into main.

This entry records adoption authority, not successful native
verification. Native evidence must be recorded separately.

## V05 checkout migration inventory reconciliation

- Authorisation date: 2026-12-08T12:25:12Z
- Authorising principal: repository owner, Moe.
- Approved base: 6fe32cfbab454bc552c5941177fc02d4850e0f51
- Approved patch: 01-checkout-migration-inventory.patch
- SHA-256: 98bb8d8767af1ca4b7889fc5bf169f14315c9a43108a3969f2a7e2e23402f0e5

The owner explicitly authorised changing the exact expected
migration count from 16 to 18 per lineage.

Legacy migrations 1–18 and portable migrations 1001–1018
remain independently specified.

All other fixture assertions and historical migrations remain
unchanged. Native acceptance requires separate execution evidence.

The approved change landed at `5aa6ea07091d8eb04465baaabdf1814e978b6796`. The owner checkout/crash and opt-in PostgreSQL suites each reported exit 0 and two passed bodies. The separately retained pre-correction failure and independent crash-boundary receipt remain attributable to `6fe32cfbab454bc552c5941177fc02d4850e0f51`. [Receipt reconciliation](v06-implementation-closure.md#reconciled-owner-receipts)

## V06 portable file-based publish reconciliation

- Authorisation recorded: 2026-12-08T13:37:49Z
- Authorising principal: repository owner, Moe.
- Approved application candidate: 69ca03684c16fb2795004c804325ab77ec5600f7
- Approved patch: 01-portable-file-publish.patch
- Patch SHA-256: 912b2d111412ad7bbfa6a74244d305b4c308de140625c78997428da224c82ab8
- Protected fixture: tests/independent/persistence/v06_portable_postgresql_tls.py
- Approved post-image SHA-256: f0db68bb6b8e32802c678d88d4920e47505aadab6108da6fc8cb6c0c774f4612

The owner explicitly authorised removal of the unsupported
-m:1 argument from the file-based SDK publish invocation.

All existing functional, TLS, migration inventory, credential
purpose, peer authentication and hybrid refusal assertions
remain unchanged.

Patch 02 remains unauthorised pending native clarification
checkpoint evidence.

Patch 03 has explicit owner approval but remains unapplied
pending collection of the unchanged activity comparison.

Native execution evidence is required separately.

## V06 joined capacity-deferral reconciliation

- Authorisation recorded: 2026-12-08T13:43:57Z
- Authorising principal: repository owner, Moe.
- Approved candidate: 69ca03684c16fb2795004c804325ab77ec5600f7
- Approved application descendant: 7cf3fd3c359ab6c777bf325c4d22209b249c4714
- Protected patch: 02-joined-capacity-deferral.patch
- Patch SHA-256: 0a9e8fc2bde28c146d30281602c03e035f0fc9a1e06982533bb35e767a3308c5
- Protected fixture: tests/independent/engineering/v06_joined_pilot_restore.py
- Approved post-image SHA-256: c82a3e0826d83d0924401b99ddceb5b4e65dc1f95061b910e7f2d94e6b8d0060

The existing clarification API maps synchronous scheduling
deferral to HTTP 202.

Native before-state evidence at 7cf3fd3c359ab6c777bf325c4d22209b249c4714 confirmed HTTP 202
followed by HTTP 200, AwaitingClarification and CapacityExhausted.

The owner explicitly authorised the exact fixture correction.

The corrected fixture retains zero provider dispatches and
unchanged financial balances, and requires a newer budget
clarification. All downstream recovery, membership and
publication assertions are preserved.

## V06 shared activity freshness reconciliation

- Authorisation recorded: 2026-12-08T13:43:57Z
- Authorising principal: repository owner, Moe.
- Approved candidate: 69ca03684c16fb2795004c804325ab77ec5600f7
- Application descendant: 7cf3fd3c359ab6c777bf325c4d22209b249c4714
- Protected patch: 03-shared-usage-freshness.patch
- Patch SHA-256: 577f5f78b59c6e2b41642c61327ca18b9c5362370657164eb5f04f606e273861
- Protected fixture: tests/independent/engineering/v06_shared_client_balances.py
- Approved post-image SHA-256: 43a595afb2c35dd9685fb1379f21ec8ff0213ba6f422a5f2942cb7c7ee595cf0

Native before-state evidence confirmed exact equality of every
stable API and CLI activity response field, with independently
generated freshness timestamps differing.

The owner explicitly authorised the exact fixture correction.

The corrected fixture requires UTC, bounded and ordered
freshness timestamps and exact equality of every stable field.
Completed Build count, financial and portal chart assertions
remain unchanged.

Native acceptance of both corrected fixtures requires separate
execution evidence. No product acceptance requirement is waived.

## V06 reporting observer publication classification reconciliation

- Authorisation recorded: 2026-12-08T15:31:19Z
- Authorising principal: repository owner, Moe.
- Approved application candidate: 16a0dac70bcaf92cc7008b9f974bb3c384fae759
- Approved patch: 01-reporting-observer-preserve-period.patch
- Patch SHA-256: 43936032b746b35735f32837a4efbe490ce306b006284d82aeb56f6a3520ce3d
- Protected fixture: tests/independent/engineering/v06_build_activity_observer.py
- Approved post-image SHA-256: 139a8c8a5f5228b9acf9e3123ef171b8765cc71a4f3d62643971c9308572c7ef

The original observer conflated publication-related operational
events with confirmed external publication.

Owner-native evidence recorded two publication-kind events and
one completed Build. Source review identified review-presentation
events without an external publication request.

The owner explicitly authorised the replacement correction,
which preserves the candidateSettlementsInUtcPeriod assertion
and all other unaffected predicates.

The replacement independently asserts distinct requested,
produced and completed Builds, review presentation, zero
publication claims and zero confirmed publication effects.

The earlier proposal removing the settlement-period assertion
is superseded and was not authorised or applied.

The consolidated Batch 2 verifier still references that
superseded proposal's post-image. Its integrity check must
be reconciled separately. Targeted verification independently
checks the approved replacement post-image.

Native acceptance requires separate execution evidence.

## V06 macOS Background launchd lifecycle reconciliation

- Authorisation recorded: 2026-12-08T15:31:19Z
- Authorising principal: repository owner, Moe.
- Approved application candidate: 16a0dac70bcaf92cc7008b9f974bb3c384fae759
- Application descendant: aa103aef88f816d76a5ca2f87583fb8f8b3673b3
- Approved patch: 02-launchd-background.patch
- Patch SHA-256: 3280788a5af769989d3672fac9984838c9581e0814cdaa9198b63c68bb3ea114
- Protected fixture: tests/independent/deployment/launchd-lifecycle.py
- Approved post-image SHA-256: 348ef99877be856144123e63383231fc4a3f033cd55f900eaeaf771bb422b0bf

The owner-native minimal launchd probe confirmed that the
user domain was accessible but refused default-session
bootstrap with exit 5. Explicit Background bootstrap,
execution and cleanup succeeded.

The owner explicitly authorised session selection in the
existing disposable lifecycle fixture.

Existing readiness, admission, dispatch suspension, abrupt
interruption, grant rotation, revoked access refusal,
admission fencing and queued continuation assertions remain.

The correction strengthens exact disposable job cleanup.

GUI, user Background and system LaunchDaemon qualification
remain distinct scopes. No permanent system installation,
pre-login execution claim or new exception is authorised.

Native acceptance requires separate execution evidence.

## V06 Batch 3 bounded launchd cleanup and verifier reconciliation

- Authorising principal: repository owner, Moe.
- Approval recorded UTC: 2026-12-08T16:12:53Z
- Exact patch base: d11c45aabdb65f10b8982d9bf8fd064ce61258c0
- Product candidate: efd829dcbb94367973a93bb55d5dfe029fb3a865
- Native qualification revision: 809ad9e283c33540103fffd2e5c4b761922501b4
- Native verifier exit: 1

The owner explicitly authorised the following three exact
protected corrections in the recorded application order.

### Bounded launchd cleanup

- Patch: 01-launchd-bounded-cleanup.patch
- Patch SHA-256: 15fab5b8512199b85fcf41cfe9169dce22fd01bdb42c89b5d008c18019ffa3aa
- Protected path: tests/independent/deployment/launchd-lifecycle.py
- Approved post-image SHA-256: 9e1ab4edeb946d8d2e252c97b43f7d56bb80337de7424b9dfebd740db074c1af

The correction retains successful bootout and requires confirmed
disappearance of the exact disposable service against a bounded
monotonic deadline. It preserves the original lifecycle exception,
existing functional assertions and separate session scopes.

### Native lifecycle receipt classification

- Patch: 02-launchd-phase-wrapper.patch
- Patch SHA-256: 4150dc78756aa1e0132570d8181b85d81762711f61447392f24b5824b338cde1
- Protected path: scripts/platform/v06-launchd-domain-probe.py
- Approved post-image SHA-256: d0e938b8fa62d7ccdf6748d1e34c9dcd9c0b813dc8d8ea488ed20f16586289be

The correction requires both disposable service removals,
preserves session selection and lifecycle completion predicates,
and records bounded cleanup outcomes.

### Batch 2 verifier identity reconciliation

- Patch: 03-batch2-verifier-identities.patch
- Patch SHA-256: af04900de365f8084b6ec6db331944b3e887a7108ccdb81406cd6c1da58d30b9
- Protected path: scripts/platform/v06-product-batch2-native.sh
- Approved post-image SHA-256: 3d324c97fe1952b28cbb07f2968b2f495c472e4e757643128a3d789f15789ab6

The correction pins the previously approved reporting observer
replacement and the newly approved bounded lifecycle fixture.
Exact identity validation remains mandatory.

The three corrections were committed independently.
The repository documentation recording this approval was committed
after the native qualification execution to preserve the verifier's
exact three-path change boundary.

The earlier failed lifecycle receipts remain historical evidence.
Native results are scoped to the recorded qualification revision.
No mandatory registration, immutable migration, production policy
exception or cumulative acceptance change is authorised.

### Scoped native results

| Workload | Exit | Disposition |
| --- | --- | --- |
| distribution-provenance | 0 | passed |
| membership-transitions | 0 | passed |
| postgres-prerequisite | 0 | passed |
| commit-authority | 1 | failed |
| joined-monetary | 0 | passed |
| browser-prerequisite | 0 | passed |
| recovered-membership | 0 | passed |
| launchd-domain | 0 | passed |
| launchd-gui | 0 | passed |
| launchd-user-background | 0 | passed |
| final-immutable | 0 | passed |
| final-core | 0 | passed |
| final-exact | 0 | passed |
| final-git | 0 | passed |

- Strict body receipt, distribution-provenance: passed.
- Strict body receipt, commit-authority: open.
- Strict body receipt, joined-monetary: passed.
- Strict body receipt, recovered-membership: passed.
- Strict cleanup receipt, launchd-gui: passed.
- Strict cleanup receipt, launchd-user-background: passed.
- Offline membership scenario count requires receipt review.
- Cumulative acceptance and private integration remain open.

## V06 residual commit-authority and OwnerGuardrails reconciliation

- Authorising principal: repository owner, Moe.
- Recorded UTC: 2026-12-08T16:56:58Z
- Exact protected base: b6a665ea375d91591bcc970883941001437cd712
- Product candidate: d76f47a4f38cf28564c22bc963e5f7069b2f9cbb
- Qualification revision: 694ab1656626c8de98e3d71f348262274c23dc80

### Commit-authority fixture

- Approved patch: proposals/01-commit-authority-fixture.patch
- Patch SHA-256: 47a9d662d629ef4dd3df6b85b4a559e853496e7bc224f4e36890cbc6ff76e20d
- Application commit: eca45f6ff29669c2bd7be9f497355c5a269990e5
- Protected Python fixture: tests/independent/persistence/v06_commit_authority_postgresql.py
- Approved post-image SHA-256: 557df6a439ec49a808a0340a625e848a68653e55c8b77b0c5571d8eafd626f8d
- Protected C# driver: tests/independent/persistence/V06CommitAuthority/Program.cs
- Approved post-image SHA-256: 4036ef39f6b3f72cccb4685ecc14b96cd4587cd91356b447ad5eebca7d01260b

The historical native suite entered three bodies and reported
four failures. The portable guardrail journal case passed.
The four scheduler fault scenarios failed at prerequisite
admission because the standalone task was not registered.

The owner authorised the exact fixture correction to seed
the required task and strengthen reservation cardinality,
lease identity, replay, settlement evidence and accounting
assertions.

The correction retains both journal refusal predicates,
commit acknowledgement uncertainty and the original fault
injection boundaries.

### OwnerGuardrails fixture build

- Approved patch: proposals/02-owner-guardrails-build.patch
- Patch SHA-256: be1c980123bfad70fd5bb45b790e889875872f81f8ba686c0fd0949a8d7bf86b
- Application commit: 694ab1656626c8de98e3d71f348262274c23dc80
- Protected project: tests/independent/governance/OwnerGuardrails/OwnerGuardrails.csproj
- Approved post-image SHA-256: d9bc0bca1c823ae200ee90667a4bbd0cb8ac8ef20ccb8cac520e36e2baeab244

The owner authorised inclusion of the two existing production
source dependencies required by the linked identity code.

No original scenario body or acceptance predicate changed.

### Scope

All ten active approved post-images were independently checked.
The original historical receipts remain preserved.
No mandatory registration or immutable migration was changed.
The seven remaining partial V06 requirements remain binding.

### Targeted native results

| Workload | Exit | Disposition |
| --- | --- | --- |
| postgres-prerequisite | 0 | passed |
| commit-authority | 0 | passed |
| publication-commit-authority | 1 | failed |
| owner-guardrails | 0 | passed |

- Strict body receipt, commit-authority: passed.
- Strict body receipt, publication-commit-authority: open.
- OwnerGuardrails executable exit: passed.
- OwnerGuardrails scenario count requires receipt review.
- Cumulative verification and private integration remain open.

## Focused recovery protected preflights

The owner-native publication setup reached the inherited Seed build but neither selected body. The focused delivery contains an exact unapplied correction for the nested companion Compile glob, a separate protected Workflow synthetic Docker protocol correction, and an exact RecoveryChecks nested-project Compile exclusion. The financial correction was prompted by an actual affected-suite failure in this batch. No proposal changes registrations or immutable SQL. Each complete diff and every expected post-image are pinned in the delivery manifest. [Evidence and application procedure](v06-focused-recovery.md)

## V06 focused execution recovery and fixture reconciliation

```text
Authorising principal: Repository owner, Moe
Recorded UTC: 2026-12-08T20:05:34Z
Exact protected base: 7cf0d7e8a8ada256263b6f3b71d118bca00664e3
Application candidate: 62ed282c1d5af7d7210232553981c5923cff669b

The owner explicitly approved the publication, Docker and financial
fixture patches in that order, with the following exact identities.

Publication patch:
56ed8c1be801d772347e8f3b8a784ffa72a01d6e023130081e5d3b84e6b05d58

Docker patch:
bfca2f295b8d00e9c5d3991395b33c9faf83022cbbb12cd2d712dd2bfc2da088

Financial patch:
3b9795fb7175554ab0ae24805c599aaafbe8f4e5836774a56e403b27efe9e2b8

Approved post-images:
0bc9930c729b8414787d3281342c790f30683be327dbf9680bc4ad45bcab603b  tests/independent/engineering/Seed.csproj
a46277979e7c7154b20915f9d9334625e653b26dc0716d58de427b4fb5090e8d  tests/independent/engineering/V06PublicationCommit/Program.cs
89fb2e29bd46a9c984fd3dc514e253c1afc099d27fb2354ab221fcd61513d621  tests/independent/engineering/v06_publication_commit_ack_postgresql.py
a00c83aea67d0d63149f2ba417cd55aa749d488854a9cc9ecbc367477da107e3  tests/Orchestrix.Workflows.Tests/DockerContainment.cs
4edb4a85d4b6c7014fc5f4d7c64d939ddc71abbc7f8e147ce20581a289390c8d  tests/independent/recovery/RecoveryChecks.csproj

Operational recovery script:
scripts/recover-container-launcher.py

Previous SHA-256: cda33a1a303410aeaeef944f54c2835c2bccaf899c9de823502b016cf6a60161
Candidate SHA-256: ac7e70c9ed5bde713394a764900e6fdd670cb4ffc35f7928c717ec678170dc1a

The existing private development classifier reports only three
additive protected fixtures and no immutable violations.
The operational recovery component is not classified as a protected
verification runner. Its exact transition is independently pinned.

No other existing protected change, registration change, new
exception or private integration is authorised.
```

- Qualification revision: 9d2a9425677442528d37f980f4f59ae668630e84
- Approved publication commit: 015ec2ee1d1719eb4616f414522bad9ab3b56401
- Approved docker commit: 4f74496f51ee75383fcd18416867d93c2e49418f
- Approved financial commit: 9d2a9425677442528d37f980f4f59ae668630e84

The publication correction preserves the original fault predicates and strengthens exact draft and commit evidence. The Docker correction verifies durable intent and exact create/start/removal ownership. The financial correction excludes only the nested companion source subtree.

The operational recovery script transition is pinned under standing development authority. The existing verification mechanisms and immutable assets remain protected.

The preliminary archive digest comparison was inconclusive because its representation differed from the delivered tree manifest. Adoption verified the pinned bundle, exact commit, Git tree object, ancestry and original adoption procedure.

### Native results

| Workload | Exit or disposition |
| --- | --- |
| postgres-preflight | 0 |
| publication | 1 |
| docker-ownership | 0 |
| polling-failure | 0 |
| guest-effect-receipts | 0 |
| historical-launcher-ownership | 0 |
| guest-ownership | 0 |
| supervisor-drain | 0 |
| affected-regressions | 0 |

- Strict body receipt, publication: open.
- Strict body receipt, docker-ownership: passed.
- Strict body receipt, polling-failure: passed.
- Strict body receipt, guest-effect-receipts: passed.
- Strict body receipt, historical-launcher-ownership: passed.
- Strict body receipt, guest-ownership: passed.

Individual executable and registered regression receipts require review. Historical failures remain preserved. Native engine containment, cumulative acceptance and private integration remain open.

### Focused execution evidence reconciliation

The final native receipt records publication as two selected and entered,
two failures, zero errors and skips. Checkout rejected the fixture's
fault-injection function and trigger on the proxy restarts. Initial import
and both qualified-catalog launches reached readiness. The independent
Docker (11), polling-failure (2), guest-effect (3), historical launcher (1),
guest lifecycle (12), supervisor drain (2) and six affected registered
regressions passed on the qualification revision. See the [complete scoped
evidence and proposed fixture correction](v06-execution-recovery-completion.md).
