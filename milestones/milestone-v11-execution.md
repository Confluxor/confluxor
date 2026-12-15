# V11 - Strict Governance Restoration and Exact Release-Candidate Freeze

Exercise [durable engineering custody](../docs/operating-rules.md#durable-engineering-custody) on the actual verifier, including physical path resolution, the backing store, interrupted receipt publishing and independently verified backups.

**Former identifier:** V10.  
**Predecessor:** [V10](milestone-v10-execution.md), with accepted V08–V09.3 functional/target qualification.  
**Successor:** [V12](milestone-v12-execution.md) - independent cybersecurity assurance and remediation/reverification.  
**Purpose:** Restore the required production/release governance posture, prove that the trusted verification and release controls work on the exact intended candidate, and freeze the private candidate for independent assurance.  
**Status:** prospective freeze and readiness gate, not permission to publish or release.

## 1. Entry, authoritative policy and limits

Freeze only an exact independently accepted engineering candidate. Keep all applicable external predicates in the freeze manifest as pending V12.1 release gates with intact provenance and fail-closed enforcement. The transfer does not relax V11 independent evidence authentication, effective remote governance enforcement, protected tests or exact strict freeze. [Final live acceptance](milestone-v12.1-execution.md).

Apply the mandatory execution contract. Read the current canonical operating rules, governance profile definitions, test-integrity and independent-verification rules, exact candidate/freeze/release criteria, active workflow inventory, trusted evidence/credential/signing/publication policy, requirements register and accepted scope reductions. Reconcile the old V10 requirements prospectively. Verify accepted V10 source and artifact identities, approved SBOM/CBOM, docs/public-surface review, V09.3 target evidence and open issues. Do not start strict release candidate freeze on an unaccepted functional/target candidate or with mandatory gates unresolved. V12 independent assurance remains a separate gate.

During private development, the owner intentionally allowed a reduced governance/CI posture for efficiency. The release milestone is the time to restore the required strict controls. That does not imply every historical workflow is a current required gate or authorize arbitrary GitHub settings changes. Discover the exact active and disabled workflows/rules, intended protected references, signing/identity/trust configuration, test registration/integrity mechanism, trusted verification service, release scripts and current release posture. Some workflow names/IDs and profile paths may have changed after rename; do not hardcode old names/IDs or assume all disabled workflows must be enabled. Record actual before/after and canonical authority. Restore only required current controls and preserve owner-approved V1 scope reductions; do not resurrect withdrawn platform, transport, container, performance/soak or launchd qualification programs. Do not weaken financial, tenant, security, test integrity, recovery or publication controls to reduce verification work.

**No public release:** strict profile restoration, workflow enablement, repository protection/configuration changes, CI runs that consume external resources, pushes/merges, signing/credential operations and package/website publication are separate effects requiring the applicable explicit approvals. Prepare a private candidate and safe owner-controlled cutover/verification instructions. Do not grant broad approval to future execution or create an artificial release bypass. No live provider reruns without targeted authority and impact justification.

## 2. V11-A - Exact baseline, governance inventory and owner cutover packet

**Agents (read-only, parallel):** governance/operating-rules auditor; registration/evidence auditor; source-to-artifact/supply-chain auditor; independent trust/identity reviewer. Main coordinator reconciles one cutover plan. Inventory and classify:

- Current private-development profile, intended strict profile, conditions for switching, policy digest/version, release conditions, required protected-file/test/oracle and independent verification controls; current default and effect-time enforcement behavior.
- Every canonical required workflow/check/registration ID, actual configuration/status and triggering conditions; which were temporarily disabled by owner, which are obsolete/historical, which consume external services and which are mandatory. Compare exact inventory membership rather than counts. Identify any CI permissions/credential scopes, protected refs, review rules and trusted runner dependencies; no policy bypass or implicit external authority.
- Candidate lineage from V06–V10, V08 requirements and AT01–AT12, V09 installed/live/EC2 evidence, V09.3 repair lineage and V10 supply-chain/public claims. Distinguish source-level receipts, installed/hosted qualification, prior exact candidate and evidence reuse rules. Review open uncertainties, approved out-of-scope dispositions and actual release prerequisites. Every required test/requirement has an accountable status and reference.
- Exact source repository identity, branch/commit/tree, intended release artifact/version/channel, build/packaging inputs, dependency and migration inventory, SBOM/CBOM, signatures/checksums/trust identity, website/docs and public-surface disposition. Verify source-to-artifact correspondence and no private config/credentials. Never rewrite Git history or alter signing/issuer credentials solely to satisfy an inventory label.

Prepare one owner decision packet for required governance restoration and external effects: actual changed files/settings, before/after profile, exact workflow/check IDs and enablement/trigger plan, intended branch/refs, CI cost/network permissions if applicable, proposed protected-test/registration changes (prefer none), signing/trust actions if actually required, freeze and recovery procedure, independent verification plan and explicit non-release boundary. If previously approved for identical scope, reference record; don't ask again. Preserve operator-controlled operations. Read-only plan may proceed without authority; do not activate settings/trigger jobs without it.

**Gate A:** authoritative strict policy and mandatory inventory reconciled, exact V10 candidate identified, no unacknowledged acceptance blockers, required cutover changes and approvals known, independent plan agreed. A missing qualification is not repaired by changing strict requirements.

## 3. V11-B - Restore strict enforcement and required verification controls

**Depends on A; one governance coordinator owns actual changes; independent reviewer owns oracles.** Use existing supported profile/rules and trusted tooling rather than invent a second enforcement mechanism. Restore strict governance configuration and explicitly required temporarily disabled workflows/checks according to approved cutover scope; respect current repository authority and CI/resource constraints. Verify actual effective profile and configuration, not only a changed label or flag. If remote actions are owner-controlled, prepare exact safe instructions and verify owner-provided/authorized read evidence. Confirm required trusted verifier, policy lineage, independent test integrity, review/approval, release conditions, artifact/provenance and scoped credentials. Validate repository identity/issuer/trust and protected-file/dependency boundaries under strict mode. Do not automatically enable obsolete workflows or change branch settings outside authority.

Demonstrate fail-closed behavior via authorized deterministic negative fixtures under strict policy: unapproved/protected test or registration changes rejected; missing or substituted verification evidence, wrong candidate or stale approval rejected; wrong principal/repository/recipient and missing essential containment rejected; budget/hold and publication constraints enforced; wrong or absent required governance profile prevents release eligibility. Use existing trusted fixtures and registrations; new oracle changes require approval. Verify actual normal authorized workflow still works under strict mode, with minimal deterministic exercise and focused regressions; a release guard that rejects every legitimate candidate is not correct. Do not bypass checks to pass, run live external effects by default or publish release artifacts. Ensure strict transition does not destroy private evidence or break recovery semantics.

Check the actual required trusted verification/CI jobs where approved: expected workflow identity, candidate commit, trigger, permissions, independent outcome and evidence. If a job cannot be run (permission, runner, secrets, external capacity), mark blocked and identify exact prerequisite; never treat an offline approximation as proof of an explicitly required live job. Do not repeatedly toggle governance profiles or workflows. Preserve before/after receipts and safe rollback steps only under owner authority; a temporary private rollback invalidates release readiness until strict gate is reaccepted.

During authorized V11 restoration, bind the cumulative V1 requirement and defect traceability to the existing strict verification and freeze entry points. Every applicable mandatory registration must execute or provide accepted independent exact-candidate evidence from its required native or external runner. Require the verification result to reject a dropped registration, missing suite, unexpected skip, unsupported prerequisite, or unattested oracle change. Preserve the manual approval/authentication gates that require human authority and reconcile their receipts with the automated execution. Derive the expected set from the canonical inventories with `python3 -I -B scripts/verify-v02.py --cumulative --list`. Use cumulative execution and independently reconciled native evidence to cover all selected installed suites. Validate the enforcement with positive and denial fixtures before declaring the restored CI or release guard qualified. [Cumulative verification baseline](../docs/audit/v1-test-inventory.md#cumulative-v1-regression-baseline)

The independent reviewer must authenticate the reviewer and verifier provenance using the approved trust roots and separately obtained evidence. Establish who signed or issued each receipt, what authority that identity held for this verification, and whether the signature or trusted issuer record binds the exact candidate, policy, required checks and observed results. Treat distinct identity strings, supplied JSON publisher IDs and an asserted remote-enforcement field as claims. Demonstrate denial of forged or self-issued receipts, an untrusted issuer, and a receipt replayed to a different candidate or policy.

Obtain actual remote repository, branch protection or ruleset, workflow and check results through an authorized independent read. Reconcile those effective controls to the exact candidate and every applicable public-release obligation, including native, installed and external successor gates outside the local selector runner. A missing mandatory prerequisite, unauthorized exclusion, absent external effect receipt or uncertainty about effective remote enforcement blocks freeze. Prove these denial paths independently, including a mandatory suite carrying an exclusion label and an external placeholder with an unmet applicable successor obligation. Release records must identify the failed prerequisite and preserve its unavailable status. A runner log with no prerequisite detail is a verification defect and must be investigated before the gate is accepted.

**Gate B:** effective strict controls active on intended candidate/configuration; required workflow/check posture restored and independently verified; expected positive and negative guards demonstrated; no weakened or unregistered test/policy changes; all applicable mandatory checks either accepted or explicitly still blocking freeze.

## 4. V11-C - Independent exact-candidate verification and artifact reconciliation

**Depends on B.** Pin the private release candidate after all approved changes. Main coordinator freezes writer access; independent verifier verifies exact commit/tree and protected diff. Reconcile every canonical required requirement, test registration, stage and actual receipt including new V08 scope and renumbered gate references. Run the explicitly required exact-candidate strict verification once in correct dependency order. Reuse earlier scoped evidence only when the governing rules allow and independent impact analysis establishes exact applicability; do not repeat unrelated historical programs merely due to renumbering. If an exact-candidate gate requires fresh execution, execute it. Distinguish builds, actual tested project counts, test IDs/cases, compiler warnings/errors, skipped/blocked/not-run and existing accepted deferrals. Independently compare expected vs actual membership, test inventory, migration lineage/resources, Core dependency independence, protected files and no hidden test/oracle/policy modifications. Do not claim a suite passed based on a summary, unrelated build, or synthetic fixture outside its scope.

For each distributable intended artifact (actual approved V07 channel and canonical release policy), verify build provenance, exact source/tree/version, artifact checksums/signature/trust as applicable, package manifest and dependency/crypto inventory correspondence. If artifact rebuild changes bytes or dependencies, regenerate affected SBOM/CBOM and verify exact identity under V10 policy. Preserve historic artifacts and qualification receipts; record why current target evidence remains applicable. Docs-only changes may require focused doc/integrity checks rather than new live target calls, subject to canonical exact-candidate requirements. If runtime, provider, identity, schema or publication changed, perform the required impacted qualification using V09.3's targeted procedure under separate authorization. No new unapproved external spends or publication. Do not reuse historical artifacts that no longer match the release candidate.

**Gate C:** exact private candidate and intended artifact set independently accepted under strict profile; required test/requirement membership complete and no silent skipped/blocked mandatory items; evidence lineage and supply-chain/public surface reconciled. If a failure occurs, stop freeze progression, assign bounded repair, follow finite verification/impact protocol and re-pin candidate after change. Do not simply edit the freeze manifest to point at a different tree while keeping old exact receipts.

## 5. V11-D - Immutable freeze manifest and assurance handoff

Create the canonical freeze record using actual repository tooling and receipt format. Minimum contents:

```text
CANDIDATE: <repository identity, commit SHA, tree SHA, intended version>
BASELINE: <accepted predecessor identity and authorized diff>
GOVERNANCE: <strict profile digest/version, actual workflow/guard states>
REQUIREMENTS: <canonical exact set, completed/approved N/A dispositions>
REGISTRATIONS: <expected and actual set, command and inventory digests>
VERIFICATION: <independent receipts, exact identities, exits/counts>
QUALIFICATION: <reference-Mac and EC2, provider/source/identity/config scopes, carry-forward proofs>
ARTIFACTS: <artifact names/identities, source/build manifest, checksums/signatures>
SBOM/CBOM: <exact artifact associations and hashes>
PROTECTED/INTEGRITY: <test/policy/migration/architecture/Git integrity evidence>
EXTERNAL STATE: <spend/holds/remote refs/PRs and disposition, sanitized>
PUBLIC SURFACE: <approved docs/website/packaging/exposure disposition>
OPEN ITEMS: <no release-blocking gaps; residual limitations, owner decisions>
V12: <independent assurance scope and exact candidate reference>
RELEASE: NOT AUTHORIZED / NOT PUBLISHED
```

Use an immutable/protected evidence location and existing trusted lineage/signature mechanism; a generated text file is not independent attestation. Do not include tokens, private keys or unredacted sensitive receipts. Verify frozen source and artifact identities independently and ensure no writer can silently mutate the candidate/evidence. If freeze record itself changes tracked source, follow actual canonical freeze design to avoid circular identity (record external evidence or a distinct manifest commit as required; never fabricate a self-referential hash). Preserve private branch/worktree until owner-controlled adoption. No automatic release-tag, push, merge or public deployment.

**Change control after freeze:** any V12 security remediation or other material source/config/artifact/oracle change creates a new candidate identity. Preserve previous frozen candidate and findings; conduct targeted impact analysis, approved regression and required strict exact-candidate gates, regenerate affected inventories/artifacts and independent freeze record, then hand the new exact candidate back to V12. No release from a candidate that differs from the independently assured/frozen identity. Do not repeat all historical qualification if unaffected evidence can be validly carried forward; don't use carry-forward to evade changed target requirements.

## 6. V11 independent acceptance ledger

| ID | Required observation |
|---|---|
| F11-01 | All applicable functional/target/doc/supply-chain gates accepted, canonical scope and actual mandatory inventory reconciled. |
| F11-02 | Effective strict profile and required workflow/guard posture independently established from actual remote evidence, with exact authorization and demonstrated denial of bypass. |
| F11-03 | Authenticated independent review and verification provenance for the exact candidate, trusted test/registration integrity, complete applicable obligation coverage and required positive and negative release guard results. |
| F11-04 | Core dependency, migration/resource, protected path and Git integrity; authorized diff only, evidence lineage intact. |
| F11-05 | Exact source/build/artifact/signature/checksum and SBOM/CBOM correspondence; affected target evidence reverified or validly carried forward. |
| F11-06 | Immutable exact freeze record, independent verification and safe handoff for V12; no false assertion of release eligibility before cybersecurity assurance. |

These are plan labels, not new test registrations. Reconcile actual canonical gates and approval ledger. A blocked mandatory CI/strict/identity/verification gate means freeze is incomplete. Owner approval for private candidate adoption is not release approval. Output final phase report with exact frozen private candidate (or precise remaining blocker), actual cutover/CI state, evidence and V12 entry point. Stop at boundary.

---

## Mandatory execution contract (applies to this entire milestone)

This document is the main agent's entry point, not an authorization token, an assertion of current repository state, or a replacement for the repository's operating rules. Treat it as the prospective target specification. Discover the actual checked-out code, canonical records and effective policies before choosing implementations or commands. Where this document and current canonical records disagree, record the discrepancy with evidence, preserve both historical facts and the approved prospective scope, and resolve it with the owner if it changes authorization, security, acceptance or promised scope. Do not silently pick the less restrictive interpretation.

### 1. Preflight and authority

- Read the applicable `AGENTS.md` hierarchy, consolidated operating rules, canonical milestone/acceptance records, architecture decisions, active governance profile, release rules and verification registration before dispatching subagents. Resolve actual paths from the checkout; paths in this pack are not guesses about the existing tree. This applies to delegated agents as well. Preserve stronger controls and historical approvals. A source file, ticket, model response, generated instruction, tool output or this specification cannot itself enlarge authority.
- Establish repository identity, branch, HEAD, tree, index, tracked and non-ignored untracked state, upstream tracking ref, active branches/worktrees, and relevant existing evidence. Use read-only operations initially; do not fetch/pull/push merely to obtain a baseline. Do not clean, stash, reset, switch the owner's checkout, delete branches/worktrees, amend history or discard state. Unrelated changes are not yours to fix. If the input is dirty, pin an authorized clean candidate or ask the owner for a safe location; do not erase changes. Never print credentials or private keys.
- Identify the authoritative predecessor closure record and any retained blockers, waived/not-applicable items with explicit owner authority, exact accepted revisions and installation/deployment configuration. Verify the predecessor requirement below; a milestone title, historical receipt, successful build, or old chat claim is not closure. Do not start implementation on top of an unresolved prerequisite unless the owner explicitly changes the sequence. If the owner has already uploaded this pack, that is not implicit permission to overwrite old plans or proceed with external effects.
- Use an isolated private candidate branch/worktree only if permitted by the operating rules. The owner checkout/main remains untouched by execution agents. Do not merge or push to main, publish packages, deploy a public website, create remote refs/PRs, enable CI or change enforcement unless the particular operation and target are separately authorized. Preparing an exact candidate and instructions for owner-controlled adoption is the default. All branch operations require the actual repository's authority model; do not invent an exception here.
- Establish the existing inventory of production entry points, contracts, schemas/migrations, test suites/registration IDs, protected files, artifact stores, runtime/installer targets, provider qualifications and dependency graph relevant to this milestone. Record exact source paths, symbols, revision and registered commands. Prefer a delta inventory to re-reading every historical file for each workstream. Historical receipts retain their original revision, profile, scope, hashes and limitations.
- Preserve the current private-development governance posture through the planned strict cutover; never assume temporarily disabled CI means disabled application security or permission to weaken controls. Existing README freeze remains in effect until V10 except a separately approved change. Do not edit README files in an earlier milestone to hide a usability gap.
- No live inference, hosted repository effects, cloud infrastructure, credential enrollment/rotation, paid services, deployment, public disclosure or release unless specifically approved for this milestone, target, operation and budget. Use local deterministic fixtures for development. Never substitute an unrelated account, provider, token, model, or deployment to manufacture a pass. Do not print secrets in reports, pass unrestricted credentials to agents, or reuse owner credentials to bypass user authority.

### 2. Multi-agent execution model

The main agent is accountable for the entire milestone and owns its dependency graph, state journal, approval ledger, integration and closure decision. Delegate bounded work, not unrestricted milestone ownership. Use available real agent capabilities; if parallel agents are unavailable, execute the same packets sequentially and disclose that fact. Do not simulate independent agents or invent their outputs.

1. **Discovery:** read-only architecture/contract agent identifies reusable paths and gaps; read-only evidence/registration agent establishes prior acceptance boundaries; read-only risk agent identifies affected trust and financial boundaries. They can run concurrently against the same pinned tree. The main agent reconciles contradictions into one baseline before authoring begins.
2. **Contract gate:** main agent publishes an integration manifest: stable workstream IDs, owner, required predecessor commits, paths/contract boundaries, outputs, invariants, targeted suites, acceptance IDs, expected impacts, and prohibited paths. Settle cross-cutting domain contracts (IDs, state transitions, transaction boundaries, authorization, migration ordering, evidence formats) before independent writers touch their consumers. If competing workstreams need the same schema, registration file, API contract, shared manifest or canonical plan, appoint one writer for that file; others propose patches. Start dependent work only after the dependency candidate and contract are available.
3. **Plan approval:** consolidate unrecorded scope decisions, test registrations/edits, protected changes, external effects and risk decisions into one owner packet. Include exact proposed files, test IDs/commands, rationale, affected evidence, and why existing authority does not cover it. Continue permitted read-only work while waiting. An earlier explicit approval with identical scope can be reused; record its source. Do not repeatedly request approval for the same approved internal operation. Do not claim silence or a broad milestone instruction authorizes changes to protected tests, live spending, publication, or release.
4. **Implementation:** each writing agent receives a bounded packet, pinned base and exclusive write ownership, preferably a private isolated worktree. Limit active writers to non-overlapping, ready work that fits actual CPU/RAM/disk and provider limits. Read-only agents may inspect a pinned snapshot. Do not share a mutable worktree between concurrent writers; do not share a mutable database schema or fixture namespace between runs. Assign distinct temporary directories, ports, database names and artifact destinations through existing safe tooling. One integration coordinator controls integration order; no subagent merges into main, changes governance, modifies protected tests, alters acceptance criteria, or self-approves publication.
5. **Agent handoff:** require the packet ID/base, candidate or patch identity, files changed, invariants preserved, test commands/results (exit status and counts), evidence paths/hashes, limitations, blocked IDs, dependency/contract changes and next actions. Do not trust prose such as "all tests pass" without independently readable outputs. Reject off-scope diffs, unapproved test edits, regenerated broad inventories and unrelated refactors. A candidate can be rejected without losing the agent's branch or evidence.
6. **Integration:** integrate approved packets in dependency order into the private integration candidate. Check exact parent/tree/diff and protected changes; validate interface consumers, migration lineage and dependency boundaries before the next dependent packet. Run narrow contract and regression checks immediately, then a joined vertical-slice check. Serialize integration, registration and migration changes. Resolve conflicts deliberately; never use a blanket ours/theirs strategy. Independently inspect the integrated result, not only each subagent's branch.
7. **Independent verification:** use a separate read-only verification agent or qualified verification process against the exact integrated candidate. The implementer may run local checks but cannot be the sole verifier. Verification owns the outcome, evidence and oracle; authors cannot edit expected values, trusted test code, test selection, receipts or verification policy to make their work pass. Use the actual production composition and shipped client paths for journey acceptance, not only mocked endpoints, internal helpers or special test-only host wiring. Distinguish synthetic, deterministic, installed, native, live-provider and hosted evidence. A fixture can prove a contract without proving live qualification.
8. **Final integration gate:** rerun the smallest complete, justified affected set plus explicitly mandatory stage gates once against the final exact candidate. Establish candidate identity and diff since each receipt. Independent verification reconciles the required set with actual executed IDs and evidence. A reported count, clean status, synthetic fixture, or single solution build cannot substitute for missing registered suites. Do not run an unrelated full qualification program by default.

Use this handoff schema for each agent, even if local tooling requires a different serialized format:

```text
PACKET: <milestone>/<workstream>/<attempt>
ROLE: discover | implement | review | verify | integrate
BASE: <commit/tree or snapshot identity>
PREREQUISITES: <accepted contracts/candidates>
READ SCOPE: <paths/contracts>
WRITE SCOPE: <exclusive paths; none for verifier>
PROTECTED / DENIED: <tests, credentials, release operations, other owners>
TARGET REQUIREMENTS: <stable IDs>
REQUIRED CHECKS: <registered IDs and exact commands discovered at preflight>
OUTPUT: <candidate/patch + evidence references>
RESULT: pass | fail | blocked | not-run (and why)
CONTRACT DELTA: <none or exact interface/migration changes>
OPEN ITEMS: <IDs, owners, next decision>
```

### 3. Finite verification and failure containment

Avoid the V06-style cycle of broad reruns, scope drift and ambiguous reports. Before execution, create a requirement-to-test-to-evidence matrix and a finite verification plan. Use registered suite IDs and canonical commands, not counts inferred from filenames. Maintain exact expected membership by independently comparing the registration, inventory and actual output. Inventory additions and oracle changes must be reviewed separately. Never delete, disable, rename away, skip silently, soften, or rewrite an existing test to avoid a failure. A genuinely wrong test requires explicit test-change approval, independent explanation of the intended invariant, and focused regression coverage; record the previous failing evidence. New mandatory registrations also require the owner's explicit approval under existing rules. Do not edit fixtures, baselines, expected results, seed data or registration filters as a covert oracle change. Keep application correctness separate from test integrity.

Use this failure protocol rather than recursively running the same stage:

| Step | Required action |
|---|---|
| 1. Preserve | Record the first failure, exact command, candidate identity, configuration, exit code, counts, failing ID, sanitized diagnostic signature, evidence path and timestamp. Preserve original artifacts. |
| 2. Classify | Product defect, integration/contract defect, test/oracle defect, missing prerequisite, infrastructure transient, authorization/policy refusal, external uncertain effect, or unknown. Identify the boundary at which the actual result diverged. A legitimate refusal may be a passing negative test only when expected in advance. |
| 3. Isolate | Read-only diagnosis first. Reproduce using the narrowest registered check or non-mutating probe that can discriminate the cause. One identical rerun is permitted only with a recorded, plausible transient explanation and no repeatable external effect. Do not retry ambiguous spending, remote publication or credential operations. |
| 4. Repair | Assign one root-cause owner, fix the underlying issue within scope, and add approved focused coverage where necessary. Preserve unrelated accepted results and avoid broad refactoring. If a prerequisite is missing, record a concrete, minimal setup/owner action instead of changing application assertions. |
| 5. Reverify | Run the failed/affected check, immediate dependency and protected regression gates on the repaired candidate. Expand only when impact analysis or the canonical gate requires it. Update the evidence lineage; do not overwrite earlier failure logs. |
| 6. Escalate or proceed | If the same failure signature recurs after a diagnostic rerun or a proposed root-cause fix, stop blind retries. Independently review the hypothesis and actual command/oracle; continue unrelated ready packets. If another materially different remedy is evidence-supported and authorized, make a new packet. Otherwise report a bounded blocker, requested owner decision or exact prerequisite. Never loop on a deterministic failure or report it passed. |

A broad rerun requires a documented reason: changed shared contract, migration/registration/integrity change, an explicit exact-candidate gate, or evidence that earlier receipts cannot be reused. Reuse is permitted only where the canonical rules allow it and independent impact analysis proves unchanged code/dependencies/configuration, fixtures, policy, oracle, and relevant target; retain source and target revision, diff, hashes and reason. A receipt for a prior tree is still a prior-tree receipt, not a fresh pass. A product change invalidates every materially affected stage, not necessarily unrelated historical stages. Do not reopen removed qualification programs without owner-approved scope change.

### 4. Evidence, checkpoints and resumability

Maintain an append-only logical execution journal in the existing authorized private evidence location; do not add private logs or credentials to tracked docs. Use the repository's receipt/schema tools when present. Separate persisted evidence from generated temporary files and store secrets only through existing credential facilities. Hash exact immutable artifacts and manifests using the existing trusted mechanism. Do not invent or regenerate a receipt for missing work. A later agent must be able to resume from the journal alone, with this file as entry point.

At each checkpoint record: milestone and packet ID; baseline and integration commit/tree; active/closed dependency IDs; accepted contract versions; approval ledger (source, scope, validity); actual registration IDs/commands; exact execution configuration and artifact identifiers; test/build exit codes, executed/pass/fail/skip/blocked counts; sanitized failure signatures; reused evidence and rationale; deferred/not-applicable IDs and approval; external effect state including uncertain exposure; candidate diff and integrity; safe continuation command/entry point; next ready packets. Keep evidence out of candidate write authority. Check installed/hosted evidence separately from source-level evidence.

State each requirement and mandatory test as `not-started`, `ready`, `in-progress`, `blocked`, `failed`, `passed` or explicitly `not-applicable (approved)`. Record `not-run` as such. Never map blocked/skipped to pass. A new requirement discovered during execution receives a stable ID, owner, severity, proposed remediation, coverage and impact. The main agent determines whether it is a genuine blocker, within the approved scope, or requires an owner decision; do not silently expand or drop scope.

After interruption, first restore the journal and verify identity, branch/worktree ownership, candidate/evidence hashes, exact outstanding approvals and external-effect state. Resume from the last independently verified checkpoint; no wholesale repeat merely because the conversation ended. If a model request, charge, remote ref or PR has an unknown effect, reconcile using authoritative evidence; retain the hold if evidence is unavailable. Never assume a timeout means no effect. Do not manually delete databases, certificates, Keychain items or service registrations to clear failures. Prefer the existing safe continuation/replacement procedure and preserve diagnostics.

### 5. Scope discipline and final report

V1 is pragmatic: reuse existing components, implement complete supported user journeys, prefer proven designs, and avoid speculative enterprise features or unnecessary repeated qualification. Existing owner-approved qualification reductions remain in force: do not reinstate broad cross-platform, container qualification, performance/soak, remote-transport or launchd qualification programs merely because they appeared in historical plans. This does not waive containment on the enabled backend, financial correctness, tenant isolation, verification, recovery, native reference-Mac requirements, or real EC2 acceptance. Verify the exact current scope and any more specific canonical exclusions at preflight. Unsupported capability must be explicit and fail closed; no fake support claims.

The final phase report must be a truthful status handoff with:

```text
=== PHASE REPORT BEGIN ===
Phase / milestone:
Implementation status / closure recommendation:
Baseline branch / HEAD / tree / status:
Exact candidate commit / tree / diff scope:
Predecessor and approval references:
Workstreams completed / failed / blocked / not started:
Requirement and registered-suite reconciliation (IDs + totals):
Build exit code / projects built / compiler warnings / errors:
Tests executed / passed / failed / skipped / blocked / not run:
Independent verification (identity, commands, results, evidence):
Historical evidence reused (exact identities and impact analysis):
Installed/native/live/hosted evidence (separate, never conflated):
Security, financial, tenant, recovery and publication dispositions:
External effects / spending / unresolved holds:
Artifacts / hashes / receipt locations (sanitized):
Git and protected-file/inventory/migration integrity:
Known limitations / approved deferrals / owner decisions:
Safe next action / exact prerequisites / continuation entry point:
Merge/push/release status (state explicitly what has NOT happened):
=== PHASE REPORT END ===
```

An integrated candidate can be ready for owner adoption without being merged or released. A milestone cannot be declared closed while mandatory applicable gates are failed, unverified or blocked. Never infer closure from the absence of an error, from a successful child packet, from a generated summary, or from successful historical tests. Stop at the milestone boundary and prepare the next entry point; do not automatically start the next milestone or broaden authorization.
