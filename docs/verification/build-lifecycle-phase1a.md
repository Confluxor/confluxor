# V1 Build lifecycle Phase 1A verification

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
