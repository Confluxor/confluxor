# V06 focused implementation closure

The clean starting checkout was `milestone/v06` at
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

Use the guarded adoption kit and preserve that revision clean. On the approved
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
