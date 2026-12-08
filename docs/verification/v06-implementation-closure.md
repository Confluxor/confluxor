# V06 focused implementation closure

The earlier focused implementation checkout was `milestone/v06` at
`aa1dfd92b4c300b5670fce96f6f09eae1f3b352e`. Primary main was
`c4088d84b8ce9f28846b138abba3ae5d2a51d727`. The owner-authorized
reconciliation receipts are retained under
`~/orchestrix-v06-reconciliation.AbIrZnVb`. They include one executed and
failed guardrail body, one executed and failed installed prepaid body, two
passing issuer bodies, one passing joined-pilot refusal body, 15 passing P.2
checks, T01 membership, seven passing regression inventory checks and both
shared prerequisites. Those executions apply to the starting revision.

## Guardrail authority and expiry

The protected early-restoration driver's literal has 65 hexadecimal
characters. The legacy 16 and portable 1016 resources require 64. The
in-process PostgreSQL verifier applied the table schema in both lineages
and returned `23514` for the literal at the journal insert, before an early
restoration can be attempted. An early kind-5 row with a valid binding
succeeded. The fixture's wrapper frame did not establish this result.
The read/insert privilege probe observed no update, delete or truncate rights.

The implementation uses the same workspace transaction lock for manual
restoration and automatic expiry. Automatic processing skips a busy workspace
and rechecks the database clock after acquiring the lock. A scoped foreground
decision records any eligible expiry for that operation before evaluating
authority. Every successful decision requires exactly one lifecycle append.
A denied repeat with an occupied lifecycle key appends a typed operational
security event within the same transaction with the original request ID,
actor, attempted action and policy binding. Commit acknowledgement is
required before the method returns authority. The HTTP boundary rechecks
the same authenticated owner immediately before invoking the diagnostic.
The stock exception registry has no eligible rule.

The independent native driver covers both lineages, exact binding, wrongful
scope, actor, operation and policy, one concurrent winner, fresh previews,
restart, cancellation before transaction, journal refusal and automatic
expiry. Its restricted native verification is pending. Existing separate
owner-authentication and foundation tests passed locally. A fault injected
between the database commit and client acknowledgement is still needed to
verify actual uncertain recovery at this specific boundary.

## Prepaid-only installed clarification

The prepared prepaid route funds the generated author and reviewer stages.
The parent Build's deterministic verifier uses a local compute slot and a
zero-dollar quote. The protected fixture already seeds output and concurrency
references plus prepaid capacity and enrolled credit. It omits resource kind
10, `LocalComputeSlots`, which is required for this parent.

An independent in-process invocation of the real clarification endpoint with
the same funding and capacity kinds returned 404 for a wrong revision, 409
for a stale version, 202 with the original fixture-equivalent capacity, and
204 after a local verifier slot was available. The saved answer, stage graph
and zero parent charge were checked. The historical installed response status
is absent from the original receipt. The additive installed observer preserves
the original assertion and can record the real numeric status with its setup.
A second additive case supplies the missing capacity and runs the same
assertions, including both stage charges and CLI/API equality. No installed
provider acceptance is attributed to the in-process check.

The independent deployment contract covers provider, authentication, funding,
host, execution mechanism, OS, hardware and topology. Subscription-first
remains configurable. The existing synthetic Workflows suite ran locally.
Independent installed evidence for the four configured funding options and
all eight axes still needs qualification. Core acquired no concrete provider
or platform dependency.

## Protected transition proposals

The status in this subsection is historical. The two exact corrections were subsequently approved and applied in `8dad2175`. The deferred registration remains a separate proposal. [Recorded owner approval](v06-migration-test-transition.md#v06-native-fixture-input-corrections)

Both proposals are in the local adoption kit and were checked with
`git apply --check`. They remain unapplied.

| Proposal | Change | SHA-256 |
| --- | --- | --- |
| `guardrail-binding.patch` | Remove the extra hexadecimal character from the protected synthetic driver input. The original test still requires an exact actor/scope/policy and exactly one early kind-5 event. Preserve the database check and all stored history. | `3c7eb8a3987dbce42513e01d29be1662b72e688547e92a8414dd3949c6ae7abf` |
| `prepaid-local-verifier-capacity.patch` | Add one USD-independent local verifier slot for the fixture provider. The two USD 0.25 charges and final workspace/member debit, scope, graph and no-hold assertions remain identical. | `ae4ef4050ab60609169643a121383983cd9fd4811f6c5a17ca4cc9748e2867bb` |

Neither correction applies the deferred registration patch. No historical
migration or existing protected assertion, registration or fixture was changed.

## Scoped verification and remaining work

| Work | Verification and limits |
| --- | --- |
| Guardrail SQL | `node tests/independent/persistence/v06-guardrail-sql.mjs /absolute/path/to/pglite/dist/index.js` ran eight assertions across both lineages. Native PostgreSQL preflight returned `sandbox-restriction`. Native bodies tracked separately. |
| Clarification and owner actions | Build/run `tests/independent/engineering-clarification/V06ClarificationCapacity.csproj` and `tests/independent/governance/OwnerGuardrails/OwnerGuardrails.csproj`. Four status checks and four reported owner/governance groups passed. |
| Regression | Release solution build and console regression entry points passed. The test summaries record 349 passed in five suites and no failures or skips. Portable P.2 reported 15 passed, regression inventory seven, archive key links one and Workflows exited 0. The Workflows program reports scenario groups with heterogeneous counts. |
| Windows | The candidate store holds private verified fixed-NTFS ancestor directories through publication. It requires a single-link leaf and reads ACLs via the same handle. The additive fixture tests concurrent content-addressed creation, hard-link and overbroad ACL denial under an unprivileged identity. Windows Git scratch/objects, preventative engineering containment, delegated process identity and reconciliation, restricted database SCM and NTFS CMS recovery remain open. |
| Cryptography | `SslStream` and the ASP.NET Core handshake feature in the installed .NET 10.0.15 reference packs supply protocol, cipher and legacy key exchange information. Neither provides a named group. Strict profiles continue to fail closed without trusted actual-connection evidence. An external OpenSSL session supplies no evidence for a separate application session. The managed inventory captures each project's SDK inputs and runtime observations. Independent approval and all-platform shipped package input coverage remain open. |
| Recovery and supervision | Existing CMS and archive custody are preserved. Native duration and recoverable cutoff remain needed for a matched recovery. The owner selects RTO/RPO after measurements. Intel provenance and authority, Windows SCM/recovery and full native supervisor drain/fencing remain open. |
| Mediation and clients | The historical joined refusal pass remains scoped. Full delegated mediation, exact approval, quota/conflict balances, lost acknowledgement and isolated recovery of the same joined workflow still need closure. |
| Performance | Existing turnover measures observed CPU lower bounds and sampled summed RSS. It cannot attribute never-observed backends or produce whole-system totals. Matched two-tenant checkout/SQL, polling, routing, whole workflow, both orders, registered growth sizes and crash recovery remain necessary for the original R-OBS-026 and R-SCL-010 gates. No new paired benchmark ran. |

For local discovery, restore and build `Orchestrix.slnx` in Release and build
`tools/CryptoInventory` in Release. An independent reviewer supplies the
policy and SHA-256.

```bash
python3 -I -B scripts/collect-crypto-inputs.py "$(git rev-parse HEAD)" \
  /absolute/private/new-inventory tools/CryptoInventory/bin/Release/net10.0/CryptoInventory.dll \
  /absolute/private/policy.json "$POLICY_SHA256"
```

Exit 1 leaves unapproved findings or unresolved compiler errors. Check the
separate counters. Exit 2 records incomplete collection or invalid inputs.
Review the exact managed distribution alongside deployment scripts,
native packages, enabled crypto providers and runtime negotiation. The
collector itself supplies no approval.

## Native command

For this historical package, use its guarded adoption kit and preserve that revision clean. On the approved
Apple Silicon Mac normal terminal, run the following with a canonical owner-only
existing directory outside the checkout for persistent evidence.

```bash
export ORCHESTRIX_NATIVE_STATE=/absolute/private/native-evidence
bash scripts/platform/v06-focused-native.sh "$(git rev-parse HEAD)" reference-mac
```

Use the optional final argument `gui` or `user` for the respective launchd
domain. The unattended user-domain result must be collected separately from
GUI evidence. The runner records each disposition and independently propagates
failed statuses. The original protected fixture and the additive positive
probe have separate receipts. An expected stock fixture failure remains a
failure. Shared PostgreSQL and browser prerequisites gate only dependent
checks. The package leaves paired performance and cumulative acceptance for
the appropriate candidate. Intel execution also requires the separate browser
provenance approval and host allocation.

On an already-authorized Windows x64 or ARM64 native target, build the additive
`tests/independent/platform/windows-candidate-storage/WindowsCandidateStorageChecks.csproj`
and run its DLL under the designated restricted identity with the existing
private state parent as the only argument. A local cross-build is compilation
evidence. Existing native host start and SCM authority rules apply.

## Owner-executed Mac evidence at 8dad2175

Both owner manifests name `8dad2175f86e8eb0346f91dc2210b7aa6d3b6ed1`
on `milestone/v06`. The prior binding and local verifier capacity
corrections are part of that commit. Earlier results in this document
remain attributed to their original revisions.

| Batch retained by the owner | Invocations | Exit 0 | Exit 1 | Passing bodies | Failing bodies | Blocked |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `~/orchestrix-v06-native-closure.AmGhFJEP` | 12 | 11 | 1 | 14 | 2 | 0 |
| `~/orchestrix-v06-focused.x9TI9fHU` | 5 | 5 | 0 | 4 | 0 | 0 |
| Total | 17 | 16 | 1 | 18 | 2 | 0 |

The successful invocations include two PostgreSQL preflights and one pinned
browser prerequisite. Those three contribute zero test bodies. The first
batch's `results.tsv` SHA-256 is
`1c738347e09da1de9211301a903d4efd6a47ebffdd22f08dd993ec81ac5f3782`.
The second batch's is
`a3bbda6342c9aae5fadb8768dc8c1b6fb1a42cd2a24c6bfc10a4ad4a1894de75`.
The owner’s before and after governance receipts in the first batch matched
byte for byte.

| Workload | Bodies and observed scope |
| --- | --- |
| Original guardrail revocation | 1 passed. Exact early restoration under the isolated diagnostic. |
| Additive guardrail authority | 2 failed. Legacy stopped before restore. The portable driver reported cancellation before transaction and a successful restore, then failed during journal refusal. The later restart, expiry and archive-count assertions did not complete. |
| Installed prepaid-only HTTPS | 1 passed. Local verifier capacity was seeded in the tested commit. The installed authenticated journey retained its exact author/reviewer charges and CLI/API checks. |
| Prepaid observers | 2 passed. Observed and provisioned each returned HTTP 204. The observed case inherited the corrected parent capacity, so retain the earlier in-process HTTP 202 as the missing-capacity observation. |
| Existing guardrail lifecycle | 1 passed. Separate existing privileged-exception lifecycle evidence. |
| Governance retention, archive and attribution | 2, 3 and 1 passed, respectively. Setup applied both complete lineages. Exercised portable boundary refusal, archive durability and write fencing, and typed archived attribution. |
| Joined pilot refusals | 1 passed. No-portal access, disabled provider, member removal, replay and accounting. Joined quota exhaustion and lost acknowledgement followed by recovery remain open. |
| Stock HTTPS issuer | 2 passed. Stock HTTPS and synthetic handshake routes. |
| CMS authority links and launcher receipt isolation | 1 passed each. Synthetic key-link and receipt eligibility. Live launcher interruption retains its separate historical receipt. |
| Installed provider profiles | 1 passed. Synthetic subscription, metered, mixed and local funding paths. Prepaid has its own installed evidence above. |
| Encrypted recovery | 1 passed. Synthetic workflow restored in isolation with separately staged recovery material, obsolete DB credentials denied, prior V05 portable data upgraded through 1018 and rollback rehearsed at the original cutoff. |

The batches establish scoped functional verification on the reference Mac.
Full platform coverage, independent review and the exact-candidate cumulative
run remain open. The requirement dispositions remain 1 verified, 25
implemented with verification outstanding and 13 partially implemented.
See the [39-row ledger](../audit/v06-closure-ledger.csv) and
[remaining verification schedule](v06-local-verification-schedule.md).

### Authority fixture findings

- **Legacy construction.** `test_legacy_restoration` passes
  `RequireDecisionRetention=true` to a legacy `PostgreSqlConnectionSource`.
  Constructor validation requires the portable lineage for that option and
  throws before a connection opens, outside the driver's phase try block.
  The fixture already provisions the complete legacy catalog. The first
  proposal selects this option only on the portable lineage. The legacy
  retention, journal and archival assertions still run on the legacy schema.
- **Portable checkout.** `test_portable_restoration` revokes journal INSERT.
  The portable checkout verifies the minimum relation grants and refuses the
  connection after the read-only check. The persistence wrapper sanitizes that
  state failure, supplying a null SQLSTATE and an unattempted application commit.
  The receipt reports `sqlstate=unreported commit=rollback`. The second proposal
  checks the specific checkout refusal directly and requires the guardrail API
  to fail without returning authority, SQLSTATE or commit uncertainty. The
  legacy branch retains the actual database `42501` requirement. Both fixed
  diagnostic filters allow the new synthetic checkout marker. The phase
  success, restart, expiry, one-winner, exact journal rows and seven archived
  denials remain required. Commit acknowledgement fault injection is separate.

### Historical proposal identities at 8dad2175

All three historical proposals were prepared against
`8dad2175f86e8eb0346f91dc2210b7aa6d3b6ed1`. The owner authorized and applied
the two ordered fixture corrections. Patch 03 remains deferred. The
replacement proposal below starts from the reconciled revision.

| Patch | Files and intent | SHA-256 |
| --- | --- | --- |
| `01-guardrail-lineage.patch` | Synthetic C# driver selects the lineage-compatible setting. | `35919b671e4d51012b519000fb8cefb94cd22fc1d36ce7802bf7290d8fdc9d01` |
| `02-guardrail-journal-refusal.patch` | Synthetic C# driver and the two fixed receipt filters preserve and distinguish journal refusal by lineage. | `dd040455a9e198a3a69df26252ab8a7e23ad16b5310cbdb1d8858c993382cb27` |
| `03-register-v06-fixtures.patch` | Explicit suite registrations and additive changes to the exact PostgreSQL prerequisite oracle. | `5c682454c745507297e37cf2083e24ba330e31f592ad9b9b517dd151ec241736` |

The proposals passed `git apply --check`. Discovery found nine Python test
cases through the proposed registrations. The amended exact PostgreSQL set
matched the new suite inventory in memory. The corrected authority fixture
later passed in a separate owner run. [Registration details and adoption](v06-local-verification-schedule.md#registration-proposal)

### Historical documentation and proposal verification

On the unchanged tracked implementation at `8dad2175`, the offline
`test_regression_runner.py` and `test_native_closure.py` suites exited 0
with seven and five passing bodies respectively, and zero failures or
skips. The proposal's first draft failed Python syntax validation in a
receipt regex. The corrected patch passed syntax and applicability checks.
The documentation checks confirmed unchanged acceptance predicates and dispositions for all 39 V06 rows, all 248 canonical IDs, and the owner manifest totals. Git integrity, the protected-path diff against the starting revision and the Core dependency check each exited 0. At that checkpoint, the proposed native fixture corrections had yet to run on PostgreSQL.

### Corrected native authority evidence at 35081cf

The owner approved the two fixture corrections and reconciled them in
`110afe971fecadd780f9ff0dd34c4bc1f61085aa` and
`35081cf6237e4dce4f1c798ebc80fda50b5d62e1`. The following native receipts are
bound to the latter revision in the owner's retained evidence directory
`~/orchestrix-v06-authority.e7r7iM81`.

| Check | Exit | Evidence |
| --- | ---: | --- |
| Disposable PostgreSQL preflight | 0 | Owner `results.tsv`. |
| Focused guardrail authority | 0 | Two selected and two entered bodies, zero errors, failures and skips. Both lineages completed restoration, journal refusal, restart, expiry and final database cardinality, including one early restoration among two kind-5 rows and seven correlated archived denials per lineage. |
| Separate owner cardinality check | 0 | Exactly one legacy journal SQLSTATE `42501` rollback marker and exactly one portable checkout refusal marker with no reported SQLSTATE and no attempted commit. |

`guardrail-authority.log` SHA-256 is
`a1d77c0074e4aed0b2974119259e06a46500d4f2aaf2c2a4770b99ac2a07d96e`.
`results.tsv` SHA-256 is
`4941630e83d1578c24a3118e0413905aa134ba12ebdd485715d0dedc2e534846`.
The historical receipt predates the proposed `testsRun` field.
The two failures at `8dad2175` remain historical evidence. The corrected
run leaves post-checkout journal failure, commit-acknowledgement
uncertainty, exact-candidate cumulative regression and the remaining
canonical acceptance predicates open. The 39 V06 dispositions stay at
1 verified, 25 implemented with verification outstanding and 13 partial.

### Replacement registration proposal

Exact base `35081cf6237e4dce4f1c798ebc80fda50b5d62e1`. The patches are
unapplied on the working branch. The owner can verify `SHA256SUMS` and
apply A, B and C in order in an isolated clean checkout. A supplies the
receipt contract, B consumes it and C independently verifies the full
registration and reporting behavior. [Adoption and verification commands](v06-local-verification-schedule.md#registration-proposal)

| Patch | Scope | SHA-256 |
| --- | --- | --- |
| `A-focused-execution.patch` | Focused count agreement, shared redacted prerequisite and receipt handling, native PostgreSQL fixture cardinality. | `be65c6bbadd4526af92c788081c9854159b097527d5eefe050f406f075ea5931` |
| `B-mandatory-registrations.patch` | Seven explicit focused Python registrations and the clarification executable. | `5627cd2de8f0b3ecdc6e2f8346645f7a4e9bf7115880ea928b02857593889f4e` |
| `C-independent-verification.patch` | Registration inventory oracle and synthetic ordinary and native verification cases. | `4bf15cd7fe1356f4b82303e18229c09d60d4cbd1e301d0da54e0f4205e5ccd0e` |

On the isolated patch stack, the ordinary registry exited 0 for four
suites. The regression and receipt modules passed 15 and 18 bodies,
respectively. The two offline V06 fixtures passed one body each. The
existing PostgreSQL runner redaction case separately passed. No tests
failed or skipped in these final invocations. Both independent modules also passed
under Python 3.15. Discovery selected nine bodies across all seven added
Python registrations. The widened inventory contained 112 entries,
36 PostgreSQL-dependent entries and five browser-dependent entries. The
old runner incorrectly exited 0 after one of two selected bodies.
The proposed runner exited 1 with one unittest run and one entered body.
Synthetic native capture and reevaluation confirmed both lifecycle records,
shared prerequisite handling, redaction and rejection of invalid evidence.
The new registered PostgreSQL and browser workloads and the clarification
executable await an exact-candidate native run. No performance or live
provider workload was run.

Draft verification exposed a shared unittest description bug when a
failing method was named `test_case`. It mistook that method for a
subtest's parent and prevented error reporting. The proposal corrects the
type check and preserves the redaction check. Further draft failures came
from an overbroad Git mock and a native error matcher that omitted
`or stale`. The corrected independent suites passed on the final patch
stack.

## Product completion batch 1

The owner's exact Batch 1 receipt reported seven failed consolidated steps and a separate historical gateway failure. Current findings, remediation and the normal-terminal script are recorded in the [native regression report](v06-batch1-native-regressions.md). The managed fixes do not close the installed acceptance gate.

### Reconciled owner receipts

All four owner evidence directories were readable. At `6fe32cfbab454bc552c5941177fc02d4850e0f51`, the registration and local qualification manifests record 43 distinct suites, with 41 initial passes and two failures. All eight new mandatory registrations passed. Nine native governance/attribution suites and both installed clients/pilot suites passed. Browser checks passed 23 team and 14 reporting assertions. The installed provider profile receipt records one selected, started and entered passing body. The crash receipt records all nine boundaries with `passed=true`.

The combined checkout/crash invocation failed that revision because its checkout fixture expected 16 migrations. The standalone crash result remains valid for its exercised boundaries. PostgreSQL transport initially failed TLS authentication on the default macOS backend. The unchanged test then passed two bodies at the same revision and input digest with `DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK=1`.

The owner-approved checkout patch SHA-256 is `98bb8d8767af1ca4b7889fc5bf169f14315c9a43108a3969f2a7e2e23402f0e5`. Its digest was independently recomputed from the retained patch file. Legacy migrations 1–18 and portable migrations 1001–1018 are independently specified in the two lineages. At `5aa6ea07091d8eb04465baaabdf1814e978b6796`, the combined checkout/crash and opt-in PostgreSQL transport each exited zero with two passing bodies. Git, protected and immutable integrity passed and primary main remained at `c4088d84b8ce9f28846b138abba3ae5d2a51d727`. The 43 results remain scoped across two revisions. [Approved transition](v06-migration-test-transition.md#v05-checkout-migration-inventory-reconciliation)

### Implementation and requirement boundaries

The portable runtime scopes subscription controls to the selected registration and preserves no-purchase policy. The installed catalog and route grants cover the eligible independent provider, authentication, funding, host, execution mechanism, OS, hardware and topology axes. Supported execution uses verified capabilities. Native provider auth/funding evidence covers API-key and scoped AWS in synthetic .NET paths. Approved launch profiles, platform availability, egress, fresh funding evidence and exact grants still control deployed behavior. The Mac TLS change is confined to composition and adapter/runtime processes. No provider dependency, third-party library, Core platform dependency or reference default changed.

R-ARC-001 moves from disposition 3 to 2 because supported deployment choices are implemented and the portable host now applies the subscription controls only to the selected subscription registration. Cross-target installed evidence, explicit capability and fallback refusals on the installed candidate and final acceptance still remain. The tally is 1 verified, 26 implemented with verification outstanding and 12 partial. Other touched dispositions retain their classification. Native Windows engineering and recovery, negotiated hybrid and comprehensive governance assurance have independent implementation gates.

The installed pilot recovery fixture archives a database and artifacts while a draft effect has no receipt, exercises the existing reconciliation and refusal path on the source, and tests isolated restore against newer revocation authority. It uses existing product storage, accounting and publication mechanisms. The startup digest check proves a supplied withdrawal snapshot matches the independently confirmed bytes. Review and reconciliation of workspace-specific post-cutoff membership remain operator obligations. The fixture covers output quota and resource settlement. A monetary reservation and settlement on the imported draft trajectory remains separate.

Portal selection now clears state before membership validation, allows newer selection to supersede in-flight requests and ignores stale results. Separate synthetic and installed tests cover the published CLI, exact digest, direct refusals, credits and shared totals. The additive installed fixture compares browser chart totals to CLI and API projections on that same database. Its native execution and authenticated Windows CLI verification remain open.

[Requirements and classifications](../audit/v06-requirement-dispositions.md) · [Native platform obligations](v06-native-platforms.md) · [Transport ADR](../adr/0044-macos-client-transport-initialization.md)

### Managed reference Mac evidence

The 15-project solution build exited zero with zero compiler warnings and errors, one SDK package-reference warning and eight NuGet vulnerability-cache permission warnings. Restore exited zero. The separate Workflows executable emitted its pre-existing CS9124 fixture warning and exited zero. It exercised API-key and scoped AWS authentication, scoped metered and prepaid execution, an uncertain debit, isolated local execution, resource and quota rules, and explicit paid fallback. Portable P reported 25 passed, zero failed and zero skipped. The local CLI NuGet package included the runtime configuration, installed to a temporary tool path from a local-only feed and printed help. Package signing remains a separate distribution check.

At `8137af54b5777c0742b7296992c6062f2aa843fa`, the eight focused unittest invocations exited zero. They reported ten passing bodies, zero failed and zero skipped. The published CLI and management readiness check connected to a TLS 1.3-only peer with no inherited backend override. The CLI refused unrelated trust and unattended approval, returned waiting and conflict, timed out on a stalled body, refused truncated content and completed a subsequent request. The additive framed gateway check used the same backend through the unchanged direct adapter driver, accepted TLS 1.3 and refused the wrong hostname. The existing gateway fixture passed under its historical default backend. The standalone client checks, shipped portal contract, overlapping workspace selection, synthetic issuer and recovery cutoff all passed.

An opt-in run of the unchanged HTTP/1.0 gateway fixture still failed one body in two positive subcases after requests reached the TLS 1.2 and TLS 1.3 peers. Its backend returned an interrupted write or premature response while the peer was closing. The framed check also reproduced the premature response before the macOS connection-lifecycle correction. The published CLI initially reproduced the fast-close failure against an HTTP/1.0 peer. The supported positive test exercises a correctly framed HTTP/1.1 peer. The original assertions and error results are retained. Affected attempts require receipt reconciliation and gain no retry authority. [Transport decision](../adr/0044-macos-client-transport-initialization.md)

An intermediate synthetic issuer regression caught the missing reflected one-argument loader entry point. Restoring the original overload corrected it. The new portal race fixture's first import failed on quoting in the embedded script. Its corrected test passed. The first eight-suite registered invocation recorded eight passing suites then exited 1 because the added browser chart fixture was committed during execution. Its follow-up ran on a fixed revision. Browser dependency setup initially looked at the default checkout cache. The existing checker passed with the explicitly staged Playwright 1.65.2 and Chromium 159.0.8154.6 build 1255. Chromium itself exited before the first browser assertion when the managed sandbox denied Mach rendezvous.

The PostgreSQL preflight exited 1 due to denied System V IPC inspection. Four new PostgreSQL bodies were discoverable and remained blocked. Portable file-app probing also hit the managed write restriction in the SDK's application-support cache. Linux, Intel macOS, native Windows, stable on-host benchmarks, independent custody and exact-candidate cumulative acceptance remain separate. The cumulative performance benchmark was outside this batch.

The stable registered subset at `0d2cd785cc4eb2e0f945a3a5c0234c8379513e33` exited zero with 8 of 8 selected suites passed, 442 reported check units, zero suite failures, zero skips and stable inputs. The registry retains 112 entries and 106 mandatory on this host. Product source and focused test bodies had reached their batch revisions. Final documentation and the normal-terminal script's browser summaries were recorded afterward. No exact-candidate cumulative credit applies.
