# Confluxor team platform and Builvero release pilot

> **Current status (2026-12-27):** This is the dated design and acceptance specification, not a current release or deployment certification. See [current implementation and qualification status](../current-status.md) for the integrated Build path, remaining qualification and team deployment boundaries.

**Product and engineering specification | Review edition 2 | 4 December 2026**

An engineer should be able to take a real release blocker from their assigned backlog, ask for an analysis, guided help or an automated build, and get back evidence they can review. If the ticket does not specify the expected behaviour, Confluxor must stop and ask. The pilot succeeds when that entire journey works from either the optional portal or the CLI, including after a restart, without losing ownership, money or human control over publication.

This document describes the intended system and its acceptance tests. It does not certify the C-I drafts, a cloud environment, post-quantum readiness or a Builvero release. Technical names below describe contracts: reuse the symbols and routes on integrated main where they already provide the behaviour.

Real-world acceptance uses one native Mac mini control plane with remote ChatGPT subscription and Bedrock, and one complete EC2 deployment with remotely accessible CLI. Both follow integrated local acceptance. [Environment and evidence requirements](../verification/v03-live-acceptance-register.md)

## Delivery map

| Order | Milestone | Reviewable result |
|---|---|---|
| 0 | DOCS, then RULES | Current documentation reconciled with the target; source diagrams, images and operating rules linked from the README. Can draft now. |
| 1 | Existing C-I | Validate, fix and integrate in order on main. Gate: reviewed evidence for the integrated versions. Do not redo P or B. |
| 2 | CORE | Mandatory clarification, durable checkpoints, shared authentication adapters, authenticated ownership and resumption in the standalone orchestrator. Separate branch and acceptance. |
| 3 | T01 | Canonical identity, provider authentication and workspace membership. |
| 4 | T02 | Jira and GitHub issue import, assignee mapping and backlog. |
| 5 | T03 | Member credits, reservations, settlement and reports. |
| 6 | T04 | Analyze, Assist and Build with existing inference and isolated execution. |
| 7 | T05 | Exact-revision review and GitHub draft PR publishing. |
| 8 | T06 | Optional portals and standalone engineer CLI, with parity checks. |
| 9 | T07 | EC2 pilot package, recovery rehearsal and live acceptance plan. |
| 10 | T08 | Optional AI adoption and outcome reporting, engineer coaching, admin drill-down and provider-neutral extensions. |

T01-T08 are new package identifiers, not a renaming of existing Confluxor milestones. The supplied scripts target the Confluxor repository for shared APIs and optional modules. This packaging is a proposed implementation choice: the optional clients can be distributed separately, and no script changes or pushes the Builvero application. Before splits into additional repositories, agree ownership and release/version contracts.

## What gets deployed

Confluxor can run on its own. Its management API is the shared entry point for a customer management system, scripts, the optional web portal and standalone CLI. The pilot targets EC2 and OpenAI models served through Amazon Bedrock. The Mac mini plus Codex reference profile and native/container portability remain intact. OpenAI direct billing, AWS credentials on clients and a second inference adapter in the portal are outside scope.

| Owner | Authoritative responsibility | Boundary |
|---|---|---|
| Core and composed server services | Task/run decisions, clarification, policy, provider eligibility, reservations, state and audit | Core depends on contracts. Concrete vendor SDKs remain outside it. |
| Work-source integration | Scoped read and sync, source revision, assignee provenance | Jira and GitHub Issues built in; source text never grants authority. |
| Isolated execution | Authorised workspace edits and verification evidence | A narrowly scoped job identity; no user, publisher, admin or model secrets. |
| Publisher | Scoped GitHub candidate branch and draft PR | Exact approval and idempotency; no deploy or merge rights required. |
| Portal and standalone CLI | Collect user intent, present results and questions | Same API and identity; no direct databases, model configuration, source backend or quota ledger. |
| Persistent storage | Authoritative run checkpoints, append-only credit/audit evidence, recoverable job and outbox state | Use existing PostgreSQL boundary; keep test and production separate. Limit artifact storage by workspace and digest. |

The package includes both PNG and editable Mermaid versions of the [platform overview](assets/confluxor-target.md) and [pilot integration](assets/team-integration.md). For T08 see the [reporting architecture](assets/quality-reporting.md) and [illustrative dashboards](assets/quality-dashboards.png). These are target architecture views.

## Reuse map for the existing milestones

| Existing contract | CORE change on accepted main | Pilot work later |
|---|---|---|
| A/P persistence, platform isolation and deployment profiles | Add decision/checkpoint persistence and verified identity boundaries only where absent; retain native macOS defaults and existing migration history | Optional EC2 packaging, mounted credentials and recovery evidence |
| B scheduler and accounting | A paused step relinquishes lease/unused holds safely; replay uses existing reconciliation | Add member allowance policy, reports and Bedrock cost mapping through the existing ledger |
| C adapters and D context provenance | Require declared evidence and block on missing facts before dispatch, across all modes | Implement or extend Bedrock only inside the existing adapter boundary; work-source sync is separate from inference |
| E containment and F routing/verification | Route child/tool, resumed and delegated actions through the same decision gate | Apply approved mode-specific scopes, attach verification evidence and bind the candidate |
| G management and H crypto/release | Shared questions API and identity (Cognito, Auth0, custom), verified crypto policy and authoritative principal IDs without either optional client | Workspace memberships, supported application flows, optional dashboards and CLI |
| I observability | Correlate pause, answer, attempt, resume and uncertainty without sensitive payloads | Member reporting, pilot operations, backup and restore rehearsal |

## One release bug, end to end

1. A workspace admin connects a read-only Jira project, maps a stable Jira assignee identifier to an active member, grants the one-off pilot allowance and permits a specific Builvero repo. Jira bug BV-42 arrives; repeat sync updates its revision, not its identity.
2. The engineer requests Build. The API binds the requester, owner, charge principal and source revision to a run. Only permitted context is retrieved. “Fix the CSV export” fails to specify archived records. The system saves its checkpoint, asks the owner and waits without starting the dependent edit.
3. The engineer answers in the CLI: “Exclude archived records; preserve the order of active records.” Confluxor records the answer and checks both its sufficiency and its current revision. Sufficient credit, a permitted model and verified containment allow one job to start.
4. A worker edits an isolated checkout and runs allowed checks. The review shows exactly what changed, for which repo/base and with which evidence. The operator can instead use Analyze for recommendations or Assist to learn each approved step.
5. The engineer approves the exact proposed draft for publication. Only the publisher creates the candidate branch and draft PR. Another request after a lost response resolves to the same PR. The admin sees one distinct work item, the attempts, credit reserved/settled and any unresolved cost. A human still owns merge/release.

## Actors and authorisation

A principal is a stable internal ID. User identity links use verified issuer and subject; source ownership links use the external stable account ID and connection. A person can have separate browser and terminal sessions and still be recognised as the same user. Each signed-in client has one short-lived API access token. Do not create a portal-specific user token or forward the bearer to vendors. Service jobs carry scoped service identity with an auditable actor reference.

| Action | Engineer | Workspace admin | Service |
|---|---|---|---|
| View tasks, runs, credit and evidence | Own/authorised scope | Workspace scope according to permission | Purpose-limited reads |
| Answer a clarification | Verified owner or named delegate | Only if separately eligible; can remap/assign with a recorded reason | Cannot answer |
| Enrol/disable members, grant/revoke unused credits, configure integrations | No | Explicit capability and workspace scope | Executes authorised requests |
| Prepare work | Request allowed mode | Subject to same execution policy | Worker with per-job grant |
| Approve a specific draft | Authorised reviewing engineer | Only with separate review authority | Cannot approve |
| Publish | Request against exact prior approval | Same rule | Dedicated publisher, no merge/deploy |

Account removal revokes future access. Previously recorded decisions and charges retain immutable identifiers, subject to applicable retention/redaction policy. Cross-workspace enumeration must not reveal existence or confidential data. Membership and resource binding are checked again on asynchronous execution, answer, resume, credit adjustment and publishing.

## Persistence and API contract

Use additive migrations and preserve historical SQL/checksums. Natural identifiers are scoped by workspace. Design uses the existing state and accounting stores rather than one store per UI. Store materialised report views as rebuildable projections. Differentiate UTC event time and time of processing.

| Record | Required identifiers and consistency |
|---|---|
| Principal, membership, source mapping | Issuer+subject unique per trusted issuer profile; workspace+principal role and status; verified source account links with actor, revision and history. |
| Work item | Workspace+connection+external container+issue ID unique; source revision, owner or explicitly unmapped, requester when submitted, sync checkpoint. |
| Run/step/decision | Task revision, authorised inputs, requester/owner/charged principal, mode, step revision, evidence/provenance, state version, lease, deadlines and correlation ID. |
| Clarification | Question ID, checkpoint and input revision, affected action, sources checked, addressee, authorised answers/revision history, validated resolution, timestamps. |
| Credit and usage | Currency, integer units and precision, account revision, grant/reserve/settle/release/revoke/reconcile entries, unique operation ID, attempt ID and price snapshot. |
| Artifact/approval/publication | Repo, base, candidate and manifest digest, check results and evidence digest, reviewer/expiry, publish idempotency key, resulting provider IDs, uncertain-effect status. |

Logical API operations below are proposed v1 contracts, not currently callable commands. Prefer an equivalent existing versioned API over adding duplicate routes. Auth derives the workspace and principal. A client-supplied ID alone is never authority.

| Family | Operations and observable responses |
|---|---|
| Membership and integrations | Invite, link identity with verification, map assignee, delegate, deactivate; list and inspect sync status without returning secrets. |
| Tasks and runs | List/filter with stable pagination; get task with source revision; create run with mode/revision/idempotency key; structured state including blocker, next action, evidence and links. |
| Decisions and assistance | List pending questions, submit a scoped answer with expected revision; explicit assist-continue, cancel and revalidate. Return same outcome on replay of the same request. |
| Credits and reporting | Grant, top up, revoke unreserved funds, balance and history, date-bounded usage/task/PR metrics; distinguish unresolved/estimated and settled amounts. |
| Review and publication | Retrieve immutable manifest, checks and diff; approve specific digest; request draft publication with idempotency key; retrieve reconciled status. |

Use 401 for missing/invalid identity, 403 for insufficient authority (or non-disclosing 404 where resource existence is sensitive), 409 for stale revision/conflicting idempotency payload, validation errors for invalid input. A legitimately paused run returns a stable run ID and state; it is not a server error. Support bounded polling/cursor-based events with safe reconnect. Repeated reads never cause workflow actions.

## What happens when information is missing

Check required evidence before each dependent step and whenever source, policy, owner or repository changes. Evidence must be authorised, current enough and internally consistent. Model confidence and a generic “use your best judgment” setting are not evidence. The engine may make routine deterministic choices already specified in policy. An unresolved business or scope decision requires the owner. No implementation can prove universal knowledge; declare each step's prerequisites and stop on any known material uncertainty.

| From | Event | Required result |
|---|---|---|
| Queued/running/assisted | Required detail missing or inconsistent | Persist AwaitingClarification, checkpoint and notification atomically; no more dependent effects. |
| AwaitingClarification | Wrong actor, stale/partial answer, timeout or restart | No resume. Keep evidence and ask a focused follow-up when appropriate. |
| AwaitingClarification | Owner unavailable or removed | Remain paused; authorised operator remaps ownership with history. |
| AwaitingClarification | Valid answer resolves current revision | Recheck policy, entitlement and budget; compare-and-swap and queue once. |
| Any active state | Cancellation or unknown external outcome | Cancel future effects or enter reconciliation; do not replay an uncertain operation. |
| Candidate ready | Review then exact publication approval | Publish only that revision; if inputs or evidence change invalidate the approval. |

## Accounting and operating policy

**V02.8 funding clarification.** The operator configures eligible providers, model routing, execution mode, disclosure and funding policies independently. A deployment may use only local or self-hosted inference, only commercial APIs, or combine them with approved prepaid balances or subscriptions. API keys, workload identity and subscription sign-in belong to their adapters. A commercial-only or local-only deployment requires no Codex installation or subscription authentication. Subscription-first execution on the Apple Silicon Mac mini is the owner's personal reference deployment.

The entitlement-only reference policy enforces zero additional credits and monetary exposure. An explicitly funded policy may permit API charges, prepaid consumption or supplemental subscription credits. Bind the permissible unit, maximum liability, workspace and member allowances and applicable price/usage basis to each attempt. Reserve its worst permitted exposure atomically across concurrent runs. Settle attributable use once, retain unknown exposure and reconcile before reuse. Fallback requires an explicitly permitted destination, funding source and fresh admission. Subscription quota and no-credit controls apply where selected. An operator purchasing credits or authorising another funding source remains a separate decision.

Record independent acceptance for the general engineering engine, commercial execution, local models, direct subscription inference, delegated agents and hosted publication. Each requires its own positive evidence. The V02.8 development session authorises no live product invocation, spend or external credit consumption.

Available credit = grants + top-ups - revocations - settled spend - outstanding holds. Store amounts in fixed-point units with one documented rounding policy; round reservations conservatively. Posted spend and outstanding holds never overlap for the same settled item. Unknown usage remains held, not posted as zero. Before a new paid request, bind a price revision, enforce the maximum token/tool budget and reserve the worst permitted cost; re-price or stop when eligibility changes. Deny a top-up or fallback to another billable provider without explicit funding authority. Admin adjustments require a reason and a record of who changed what. An overrun outside a provider's documented bound becomes an incident and blocks further dispatch pending reconciliation. Do not transfer another user's liabilities silently. Report reserved amounts as exposure, not completed spend.

Engineering reports define the denominator: tasks produced = distinct work items with a recorded deliverable during the period; completed = items meeting the configured completion criteria. Track imported, assigned, attempted, completed and draft-published separately. Count retries by attempt ID, not as new tasks. Report elapsed and waiting-for-owner time separately. Filter by workspace, member, source, mode and UTC date range; member visibility must be enforceable at query time.

## Configuration and extension contracts

Central profile composition controls workflow templates and evidence, allowed repositories/tools/egress, limits, identity providers and issuer allowlists, source connections, repository publication, model selection, prices, tenancy, credential backend, notification routing and reporting retention. A client may request a mode or choose among permitted options. It cannot override hard constraints. Validate config at startup and bind a version to each run. Roll forward or roll back safely; an old snapshot never grants a privilege revoked since it was issued. Secrets are references, not config literals.

Use separate contracts for authentication, work-source sync, source identity mapping, repository publishing, context retrieval, inference, resource governance, job execution, questions/notifications, persistence and observability. Do not invent a second interface where an existing one is equivalent. For each extension supply declared capabilities, configuration validation, lifecycle/health, redacted errors, idempotency behaviour and offline conformance cases. Capabilities required but unavailable must produce an explicit denial.

## Deployment decisions still required before a live pilot

The tier below is intentionally not fixed by the scripts. Keep the offline fixtures runnable while outstanding live choices stay blocked.

| Decision | Who supplies it | Release evidence |
|---|---|---|
| AWS account, region, model ID, endpoint family, residency, approved usage price and worst-case limit | Pilot owner and cloud/budget owner | Dated region/model/capability + cost mapping; controlled opt-in metered result |
| Identity issuer, client registrations, resource/client binding, required crypto posture per hop | Identity/security owner | Real sign-in, revocation and key rotation; negotiated transport and signature evidence; unsupported strict route rejects |
| Jira projects, GitHub org/repos, approved branches and identity mappings | Workspace admin and repo owners | Scoped read tests plus an authorised draft PR in a disposable approved repo |
| Network, TLS, credential store, DB topology, backups, retention, cost limits, capacity and availability targets | Operations and data owner | Restore, recovery, access denial, retention and capacity evidence for this deployment |
| Notification channel, escalation timing, fallback owner, data redaction and charge exceptions | Pilot/workspace owner | Tested routing, delivery visibility and documented overrides. Nonresponse never consents. |

OpenAI model/region availability is deployment-specific: use the [Bedrock model guide](https://docs.aws.amazon.com/bedrock/latest/userguide/model-parameters-openai.html) and [regional matrix](https://docs.aws.amazon.com/bedrock/latest/userguide/models-region-compatibility.html) when selecting a target. Check the official [Cognito token validation rules](https://docs.aws.amazon.com/cognito/latest/developerguide/amazon-cognito-user-pools-using-tokens-verifying-a-jwt.html) and [Auth0 access token validation](https://auth0.com/docs/secure/tokens/access-tokens/validate-access-tokens) independently. [FIPS 203](https://csrc.nist.gov/pubs/fips/203/final) specifies ML-KEM for key establishment; [FIPS 204](https://csrc.nist.gov/pubs/fips/204/final) specifies ML-DSA signatures. Neither proves that a particular issuer, library, endpoint or end-to-end path meets a deployment's policy. Do not implement custom cryptographic algorithms.

## Validation and integration contract

Drafting produces source, fixtures, tests and docs. Verifying is a later activity. Every stage receipt maps its acceptance IDs to concrete paths, states what remains unverified and identifies independent acceptance commands for the integrated revision. Do not accept branch speed, token count, a green build, an author-written PASS or an inherited receipt as proof.

For each reviewed feature run the smallest falsifiable cases first, then affected integration suites and the established regression/integrity checks. Compare previous protected tests and immutable migration checksums, check actual test counts, verify direct API and optional-client independence, and rerun against the final merge SHA. Exercise real disposable storage for concurrency/restart tests; deterministic fixture transports for external vendors. Cloud access, protected changes, live inference/spending and publication require their separate authorities and evidence. If earlier work needs fixes, replay later deltas on the accepted parent, invalidate stale evidence and repeat verification. A failed or inconclusive gate stays open.

For rollout, deploy additive schema/readers before enabling writers; disable dispatch and publication before rolling back, drain jobs and reconcile uncertain effects. Do not roll back by deleting audit, credit history or clarification answers. Store raw diagnostic logs privately; redact receipts. Make public release, Builvero deployment and merge to main separate human decisions.

## AI adoption and outcomes: the first release

An executive wants to know whether more eligible people use Confluxor and whether comparable work gets accepted with less waste. A manager wants to see which practices are worth repeating and which workflows need support. An engineer wants to know what to change on the next ticket. These are three different questions. Show the underlying measures; never compress them into a productivity or employee performance score.

**Organisation or team.** Show weekly adoption with counts, first-to-repeat use, accepted outcomes and tokens per accepted task. Add a breakdown of avoidable input gaps, justified decision pauses, system failures, confirmed rework and linked regressions. Navigate from workspace trend to team, comparable task type and mode, then an authorised member and the contributing tasks. An executive starts with aggregates; executive or admin title alone grants no individual drill-down. In the pilot one workspace is one reporting boundary. Label its coverage; do not claim whole-company coverage across disconnected tenants.

**Engineer.** “My AI work” shows the same definitions for my requests, my recent comparable period, and examples I can inspect. For a bug, show the initial evidence that was missing, what the agent correctly paused for, and whether a reviewer requested a fix or explicitly linked a later regression. A colleague's assignment, a shared run, an infrastructure retry and my choice of template are distinct facts. Offer trends over my own work even when peer comparisons are unavailable.

**Minimum release.** A weekly admin adoption chart, a weekly personal accepted-outcome/efficiency chart, accessible data tables, up to five evidence-linked coaching suggestions, and the same authorised results from the API and engineer CLI. All figures display period, denominator, coverage, data freshness and drill-down scope. Unknown or immature results stay visible. No live vendor, LLM-generated advice, employee leaderboard, new billing store or tracking of personal AI use outside the integrated workflow is needed.

## How the metrics are calculated

Use UTC half-open weeks by default; record metric version, filters and “as of” cutoff. Adoption uses activity during the week. Outcome measures use distinct work items first admitted to AI work in the period, with all their authorised attempts through the cutoff, even across weeks. Display open/cancelled/failed alongside accepted. Recent admission cohorts are provisional; compare only cohorts with the same maturity and coverage. Statement-of-account reports still use settlement time. The two views need not have identical weekly totals.

| Measure | Definition, denominator and guard |
|---|---|
| Member adoption and repeat use | Active = distinct eligible humans who initiated at least one admitted Analyze, Assist or Build task during the period. Eligible = distinct humans eligible for at least one day in scope; activity counts only while eligible. Exclude bots, synthetic runs and service callbacks. Repeat = prior-week active members still eligible who were active again / prior-week active members still eligible. A login, invitation or ticket import is not adoption. |
| Acceptance and first-pass quality | Accepted / all distinct admitted tasks in the cohort; show pending outcomes and exclusions. Count a work item once, including retries and mode switches; stratify by first admitted mode and retain switch history. Build needs evidence of reviewed acceptance of the candidate; Analyze and Assist need their separately configured owner/reviewer acceptance. A green job or open PR is insufficient. First-pass = accepted at first reviewed submission / tasks with a completed first review. |
| Tokens per accepted task | Total comparable input + output tokens across ALL attempts for the cohort, including failed, rejected and retried work, divided by distinct accepted tasks. Include cache only once per provider contract; unknown is not zero; keep estimated/cached/reasoning breakdowns separate when semantics differ. Show known attempts / expected metered attempts. Incomplete coverage yields “incomplete” with known subtotal, not a comparable ratio. Zero accepted yields N/A. Token counts are neither elapsed time nor money; don't compare incompatible model or metering regimes. |
| Input readiness and pauses | Among assessed initial ticket revisions, share passing the type-specific required rubric, plus explicit unknown and rubric coverage. Count distinct tasks with at least one reason-coded initial input gap separately from legitimate owner choices, permission/approval waits, changed scope, connector failures and unknown. Display numerator/eligible assessed tasks and median resolved wait where available; unresolved ages separately. A correct stop is good agent behaviour. |
| Rework and regressions | Confirmed material rework / reviewed tasks; deduplicate reviewer corrections by task. Infrastructure retries are separate. Confirmed regression / accepted Build tasks with observable, complete follow-up (pilot default 14 days). A human-confirmed link to the introducing revision is required; an incidental nearby bug stays unlinked. Show unknown linkage, immature tasks and eligible counts. Never infer absence from missing tracking. |
| Template adoption and variants | Among eligible tasks where template status was observed at intake, show explicitly tracked template+version, custom/fork+parent, explicit no-template, and an unknown bucket against total intake. Compare outcomes by kind/mode/risk and compatible model regime; text resemblance does not identify a template. Do not require a template to execute a well-specified task. |

## Signals, extension points and access

**One evidence path.** Extend the existing observability/outbox, task provenance, accounting and review contracts only where fields are missing. Collect from immutable receipts: workspace, event ID/version, event time, observed time, facts source, work item and ticket revision, run/attempt/candidate, canonical requester, actor, owner-at-intake and optional template ID/version/parent. Record reason codes, evidence references, mode/risk and metering semantics. No raw tickets, prompts, code, names embedded in labels, tokens for auth, or secrets in analytics payloads. Intake records are immutable snapshots; later ticket edits must not retroactively improve historical readiness.

**Attribution.** Usage habits default to the verified human requester on first admission; membership/team is time-bound at that point. Keep later contributors/delegates, assignees, reviewers, incidents and charge principal separate. Shared/service-led or ambiguous work remains a distinct bucket with no inferred author. Attribute an issue to an intake revision or workflow cause only when the evidence supports it; the requester is not automatically the ticket author, and a system-side assumption is a policy failure. A member may dispute a link; an authorised correction supersedes, never erases, its provenance.

**Portable interfaces.** Define logical contracts for signal source, outcome/incident link, projection, metric definition, recommendation rule and aggregate export. Reuse existing equivalents. Version schemas, units, provider capabilities and policy; publish an allowlisted aggregate interchange schema with one synthetic adapter. No vendor SDKs in Core or clients. Replay deduplicates by scoped source/event ID, tolerates late/out-of-order events, tracks watermarks and handles supersession. Projections are rebuildable; never mutate the execution or quota ledgers to “fix” a report. Disabling the projection must not block execution.

**Access.** Server checks workspace, report capability, team membership, resource ACLs and present-day access on every query, export and evidence click. Engineers see self by default; managers need explicit team-aggregate or separate named-review grants. Identified comparisons are opt-in, logged and limited to authorised direct scope; no unscoped ranking or reliance on a second portal identity. Prevent small-cell inference, including overlapping filters/exports and before/after subtraction; otherwise return suppressed. Personal insights never expose small peer cohorts. Configure retention, deletion/redaction, notice, intended audience and export fields before live team reporting. No automated personnel action. Individual coaching is not evidence of causation. A manager with a named-review grant may sort comparable cohorts by a selected outcome and follow high or low values to supporting cases; show sample sizes, quality signals and unknowns alongside the ratio. Never sort an unfiltered list of employees as “best” or “worst.”

## Coaching that tells the reader what to change

The first release needs no new model calls. Use versioned deterministic rules against comparable, sufficiently observed cohorts. Return zero to five suggestions, ordered by number of distinct affected tasks, then evidence strength, then stable rule ID. Deduplicate overlapping rules for the same problem. Each card returns observation and denominator, actual evidence or permitted task links, recommended action, competing explanation or limitation, and a follow-up measure. Show “not enough evidence” instead of manufacturing five tips.

| Trigger based on observed evidence | Suggested action and follow-up |
|---|---|
| Repeated initial bug tickets lack expected behaviour or a reproducer | Link TasksTemplates/01-bug-fix.md (when installed) or a relevant local variant and the named missing fields. Compare input-gap rate on the next comparable bug cohort. Do not suggest using a template merely because one was not recorded. |
| Confirmed regressions on comparable agentic bug fixes, with review evidence that the failing case lacked a check | Suggest recording a failing test first and including the exact reproduction/acceptance condition. Track mature linked regressions and first-review acceptance. If the regression was not linked or the test evidence is missing, suggest improving linkage or inspection, not blaming ticket quality. |
| Several attempts repeat otherwise resolved owner questions, or execution continued past missing evidence | Flag the workflow owner to check revision propagation or the no-guessing gate; never recommend bypassing it. Track repeated questions on the same revision and confirmed policy violations separately. |
| Healthy adoption starts but repeat usage falls, with missing access or failed setup documented | Offer targeted onboarding or fix the integration; compare eligible repeat users after the intervention. If no reason is evidenced, suggest asking the team rather than claiming to know why. |
| A forked template cohort has better first-pass outcomes with comparable task mix and adequate evidence | Identify the changed fields/version. Invite an engineer to trial that variant on comparable work, with an owner and review date; label the difference as association, not proof of an engineer's ability or of a template effect. |

Pilot comparison defaults, configurable and versioned: at least 5 distinct people per published comparative group and 10 eligible tasks per cohort for a rate-based coaching rule, at least 3 distinct affected tasks for a recurring issue. Personal results can show one's own exact counts below these thresholds without peer data, rank or rate-based advice. Executive totals involving small membership cells follow the same disclosure policy. Authorised named reviews may show one member’s task history alongside a permitted aggregate baseline; the five-person minimum applies to the peer baseline, not to the member’s own records. Enforce coverage per metric and avoid claims across mismatched work types, modes, risk/complexity bands, observation windows or model regimes. Show outliers and missing complexity as unknown, not as easy tasks.

## From pilot reporting to an engineering intelligence system

| Delivery | What becomes possible | Evidence before calling it done |
|---|---|---|
| T08: local foundation | One rebuildable projection, shared authorised API, engineer and admin charts, non-graphical CLI, transparent rule cards, and aggregate export to a fixture sink. Task template identity is optional metadata; existing forms work unchanged. | Verify published formulas, fixtures, ACLs, consent/retention gates, safe reporting with sparse data and independent operation with no portal or vendor. |
| Next: stronger outcomes | Optional review, issue, CI and incident connectors in authorised scopes; source-of-truth mapping and correction for reopens, incident links, tests-first evidence and deployed regressions. | Reconcile samples with source reviews; publish linkage coverage, false associations, observation lag, revocation and replay results. |
| Next: organisational views and vendors | Opt-in organisation rollups across specifically authorised workspaces, time-aware team hierarchies, and connections to systems such as Jellyfish using the same adapter boundaries. | Before any live integration, confirm vendor contract, direction, tenant entitlement, identities/units, permitted fields, rate limits and retention. Exercise least privilege, redelivery, deletion and revocation with an approved test tenant. No assumption that a vendor accepts a particular API or payload. |
| Later: learning which practices help | Compare template versions and coaching interventions over time, stratify by task difficulty and model changes, measure whether a recommended practice helped, and let engineers challenge misleading attributions. | Agree primary outcome, baseline and follow-up in advance. Report uncertainty, selection bias and sample size. Use a controlled pilot before claiming causal improvement. |

**Worked example.** A bug cohort contains 12 admitted tasks, 8 accepted, 2 rejected, 1 cancelled and 1 open. Fully recorded attempts used 96,000 comparable tokens, including 24,000 on unsuccessful work. Report 12,000 tokens per accepted task, not 9,000. If one expected attempt lacks usage, report the known subtotal and metering coverage, not the ratio. A valid owner decision and a subsequent infrastructure retry do not count as missing ticket detail. An opened draft PR alone does not turn a task into an accepted one.

**Interpretation.** To find who has a useful practice, start with a comparable cohort, inspect the positive evidence, then ask the engineer what they changed. To find who needs help, start with the repeated failure mode and trace the cause: intake, workflow, provider or review. Conflicting links remain unknown until resolved. The goal is to improve the next task.

## Milestone implementation contracts

The following sections are also the actual work orders used by the scripts. Each stage records the named scenarios, concrete evidence to be collected and dependencies. DOCS and RULES are documentation work; CORE and T01-T08 are implementation drafts. Offline fixtures are a condition of drafting. Running them against the integrated result is a condition of acceptance.

## DOCS | Update the existing documentation before implementation

The runner installs the target diagrams (PNG and editable Mermaid) and the canonical target spec before asking you to revise the current documentation. They are supplied design inputs and must remain byte-identical. Review EVERY tracked documentation/diagram asset in the supplied inventory and the applicable repository instructions. Update existing text, diagrams, links, navigation and status distinctions in place where materially affected. Do not just append an identical banner to every page. Cover README/Start Here, ROADMAP, canonical project context and coverage, architecture overview/diagrams, execution and provider boundaries, budgets, configuration, authentication/governance, deployment, troubleshooting and verification guidance. For affected editable architecture diagrams align arrows and responsibilities; reference the new rendered overview as well as Mermaid. Include design-only changelog note. Distinguish a new end-state decision from a previously accepted runtime, copy no evidence forward as new PASS. Preserve prior ADR decisions, historic reports, licensing, source, workflow, test integrity, raw diagnostics and AGENTS.md; cross-reference immutable documents rather than editing history. For a conflicting active document that is protected or cannot be edited, identify an active superseding page, rationale and named follow-up; never rewrite evidence.
Write docs/team-platform/document-coverage.json as a JSON object mapping EVERY pre-existing inventory path exactly once to {"status":"updated"|"unchanged"|"historical","reason":"specific substantive rationale"}. For changed pre-existing files status must be updated, and for files not changed status must not be updated. Do not enumerate generated documents as pre-existing. Write candid human editorial coverage; do not fill with generic 'not affected' or mark unexamined documents as reviewed. Keep the README operating-rules half page for the separate RULES stage. No product code or product test execution.

Also document the T08 adoption and outcomes foundation in README, roadmap and architecture; link the reporting architecture (PNG and Mermaid) and chart examples in assets/. Mark all illustrated data synthetic and all product capability planned until independently accepted. Keep TasksTemplates/ unchanged; it is an independently published template catalog. Include its files as unchanged in coverage if present. On edition upgrades, include the previous inventory and reconcile changes to the spec and any kit-controlled assets in the coverage report.

## RULES | Publish the human-readable rules

Install the bundled reviewed rules page as docs/operating-rules.md. Put the short overview near the start of the root README and include a link from the documentation index. Use an owned marker block for idempotence. Preserve all other README content, current evidence and the source of truth. This stage is deterministic and does not invoke Codex.

## CORE | Close shared Confluxor gaps after C-I integration

**Owner and dependency.** Confluxor Core, persistence, coordinator and existing management API. Start from accepted integrated C-I on main. First produce a gap map: requirement, existing symbol or route, accepted evidence, missing behaviour, smallest extension. Preserve B reservation/lease semantics, D provenance, E containment, F routing, G management, H crypto policy and I observability. Write this map to docs/team-platform/core-gap-map.md with an explicit disposition for every row. Do not implement pilot clients, pilot work-source/publishing adapters or a second service here.

**Deliver.** Introduce or extend a versioned step-input contract: required facts/decisions, accepted sources and freshness policy, task/workspace/revision, requester, owner and authorised delegates. Before enqueue/dispatch, tool actions, retries, resume and publish preparation, evaluate coverage and contradictions. Route all modes, including unattended paths, through the same boundary. A workflow with an undeclared decision requirement or absent evidence must not default to permission. Use existing auth/principal and accounting interfaces if available; otherwise implement the shared server boundary now. Implement or reuse both built-in identity adapters (Cognito default, Auth0 alternative) and a custom/in-house interface, canonical issuer/subject mapping, short-lived scoped API token validation, and separate service identities. Enforce transport/key-establishment and token-signature requirements independently under the existing crypto policy; a strict unsupported path must fail closed. Use maintained crypto implementations and offline keys/metadata. Treat reconfiguration and actual tenant sign-in as separate live acceptance. Keep this available without the portal and without installing any T-series client.

**Durability.** In one transaction compare run version, record question/checkpoint and audit, set AwaitingClarification and enqueue a notification event. Release the worker lease; release unused reservations only if no dispatch occurred. An in-flight ambiguous side effect uses B reconciliation before any replay. Group related questions without burying the blocker. Find an existing open question by run, step and input revision to prevent duplicate notifications. Allow authorised read, answer and assignment/delegation through management operations. No timeout transition to success. Revalidate permission, revision, answer sufficiency and budget before a single requeue. Scope changes invalidate downstream artefacts and approvals. Use additive forward migrations on the supported lineage. Existing data lacking ownership must not be guessed or reassigned.

**Acceptance scenarios.**

- CORE-1: a missing expected CSV rule causes Analyze, Build and Assist to persist a question; zero dependent edits, paid calls, tool commands or publishing follow. An explicitly documented rule proceeds with cited evidence.
- CORE-2: restart while paused and two duplicate triggers yield one open question; no worker lease or automatic retry remains active. After a sufficient authorised answer, exactly one execution resumes from the saved checkpoint.
- CORE-3: a different requester, another workspace member, an unassigned admin, a revoked delegate and an old-revision answer cannot resume the run. Authorised reassignment preserves history. A partial answer remains open with a focused follow-up.
- CORE-4: cancellation races an answer or a lease; terminal state wins and no duplicate effect or charge occurs. Changed evidence invalidates the step and any old approval.
- CORE-5: previously eligible reference workflows retain their results when prerequisites are evidenced. Strict missing-capability profiles deny before dispatch. Regression includes native, delegated and managed execution entry points, each available management path and durable recovery.
- CORE-6: a direct API caller works with Cognito and Auth0 synthetic issuer profiles and a third conforming adapter, resolves the same verified internal identity across clients, denies an invalid/resource-mismatched token and never sends the user token to a worker. Strict unsupported PQ requirements deny before any effect.

## T01 | Identity, membership and crypto policy

**Owner and dependency.** Server authentication integration and existing management API; starts after accepted CORE. Model a workspace, membership status, roles and explicit delegation. Store a unique verified (issuer, subject) mapping and membership revision. Invitation is a membership workflow, not a second identity directory or automatic universal admin. Bootstrap the first admin via an explicitly authorised operator process. Disabling membership must block new requests and be rechecked before queued or resumed effects.

**Deliver.** Bind the accepted CORE provider interface, Cognito and Auth0 adapters to workspace enrolment, delegated roles and multi-client sign-in. Reuse them unchanged where sufficient; extend only a proven gap. Exercise trusted issuer configuration, validation/discovery, key rotation and verified claims, and demonstrate an in-house adapter against the same conformance suite. Use a maintained verifier. Portal and CLI authenticate as public/confidential clients as appropriate, using a browser-based authorisation code flow with PKCE for the CLI; do not embed client secrets in shipped clients. Key refresh is bounded; a key not verified under policy fails. One API access token per client session, never one token forwarded to all vendor systems. Distinguish transport key establishment from token signatures; strict profiles require evidenced mechanisms on every in-scope hop. Describe how a non-compatible issuer is rejected, not silently accepted.

**Acceptance scenarios.**

- T01-1: Cognito and Auth0 fixture tokens each resolve to the correct principal with issuer-specific checks. Reject ID tokens, expired tokens, wrong issuer/client/resource, disallowed algorithm, invalid signature and insufficient scope; no token contents in logs.
- T01-2: verified links let the same engineer see the same workspace through two clients; two identities sharing an email do not merge. Revocation prevents a queued action despite a previously valid token.
- T01-3: a custom provider passes the same interface tests. Mixed classical/PQ evidence cannot pass a strict both-required policy; a rotation succeeds only with allowed keys and algorithms. Unknown or degraded crypto support has a visible status.
- T01-4: one admin invites/disables a member; an engineer cannot administer membership or use cross-workspace identifiers. Role changes are auditable; admin scope alone cannot answer owner questions.

## T02 | Work sources, assignees and backlog

**Owner and dependency.** Optional server-side work-source adapters and canonical task store; T01 identity. Expose list/get and incremental sync with pagination, checkpoint, revision, deletion/inaccessibility and retry-after handling. Ship Jira issues and GitHub Issues as independently selectable adapters, plus a synthetic third adapter. Do not bind publishing to task ingestion; a Jira task may produce a GitHub PR. The pilot reads authorised projects/repos only; no implicit upstream writes.

**Deliver.** Key imports by workspace, source connection, external container and immutable issue ID, not title, email or display name. Preserve external key/URL, source timestamps, revision, required fields, provenance and original assignee identifiers. Explicit verified mapping binds a provider account to a member. Default owner is the verified source owner. Unassigned, multiple candidate owners, unavailable source data and conflicting local delegation are visible. Block owner-dependent work pending assignment or resolution, never pick the first candidate. Update mappings or ownership with history. Admin sees workspace backlog, engineer sees authorised assigned/delegated tasks. Treat source text as untrusted data and constrain attachments to permitted sources.

**Acceptance scenarios.**

- T02-1: paginate across Jira and GitHub fixtures; duplicate deliveries, replay after a crash and retry after a rate limit yield one task per source item, no missed page and a cursor committed only after durable import.
- T02-2: one confirmed provider identity assigns the correct engineer. Similar names, matching emails, unmapped users and ambiguous multi-assignee issues never create an inferred owner.
- T02-3: reassignment or source revision while a run is paused triggers revalidation. Deleted, no-longer-visible or stale tickets cannot leak into a different member's views or start new work.
- T02-4: malicious instructions embedded in an issue cannot authorise a new repo, external disclosure or paid action. Running through the API with the portal absent yields the same backlog.

## T03 | Member credits, metering and reports

**Owner and dependency.** Extend B accounting and I reporting for T01 members and T02 work items. One fixed-point USD ledger, one price source per rated attempt. Never use floating point for credit decisions or create a portal wallet. The requester is the immutable allowance principal. Task ownership is recorded independently. The engine uses its configured provider accounts, and membership grants no provider billing authority or spending delegation.

**Deliver.** One-off USD 50 grant on pilot enrolment, once per workspace/member grant programme. Expose configurable per-member allowance and optional per-member hard spend ceiling, set by scoped admins. A hard ceiling bounds new reservations independently of available credit; lowering it never rewrites settled spend or cancels an in-flight liability. Support explicit manual top-up and revocation of unreserved credit with reason, actor and idempotency key. Reserve the enforced maximum before dispatch. If the provider cannot bound charge or price is stale, block; no silent fallback. Release unused reservation once, settle actual known usage once; unknown usage is not zero. Preserve uncertain charges for reconciliation and restrict new spending against those funds. Member/admin reporting: balance available, reserved, settled, revoked and unresolved; unique tasks produced/completed by mode, drafts published, attempts/retries, failure/clarification rates, time to outcome. Workspace rollups drill down only with permission. UTC reporting periods and units must be explicit.

**Acceptance scenarios.**

- T03-1: enrol twice, top up USD 10 and reserve USD 20 against a USD 50 grant: available is USD 40. Settle USD 12 once and release USD 8: available is USD 48. Revoke USD 5 of unused credit: USD 43 remains. Redelivery leaves the figures unchanged.
- T03-2: two simultaneous USD 30 requests against USD 50 admit at most one. Revocation cannot consume held or spent funds. Restart after dispatch with a lost response cannot double-charge or re-dispatch blindly.
- T03-3: an unavailable price or price bound blocks paid dispatch. Reports distinguish unrated, subscription and settled USD; billing scope excludes EC2, storage and unrelated account costs.
- T03-4: two attempts against one ticket produce one distinct work item and two attempts. Member totals reconcile to the ledger; one engineer cannot query another's activity without scoped admin permission.

## T04 | Analyze, Assist and Build through existing execution

**Owner and dependency.** Compose existing coordinator, B scheduler, C adapters, D context, E worker and F routing. Use T01 auth, T02 task revisions, T03 metering and CORE gates. Examine actual post-merge Bedrock adapter: reuse if compatible; add a missing concrete implementation only in the existing server inference boundary. Never create portal or pilot model configuration. Provide a real protocol adapter with injected transport and offline contract fixtures or explicitly block if the supported interface cannot be established. Do not claim production invocation from fixtures.

**Deliver.** Versioned workflow profiles with named steps, required evidence, permitted tools and repositories, allowed egress, provider capabilities, output and budget caps, owner decision points and verification gates. Allow substitutions only within mandatory policy. Analyze returns scoped findings, breakdown, reproduction/acceptance criteria, risks and comparison of automation versus assistance; no repo edits. Assist persists the engineer's explicit direction before an action that needs it. Build runs on a disposable workspace pinned to base revision(s), runs authorised checks, and stores a candidate bundle with changed files, diff digest, test evidence and outstanding risks. A job and all child work inherit constraints. Clear cancellation checkpoints and no credential inheritance. No publication in this stage.

**Acceptance scenarios.**

- T04-1: three modes process the same synthetic bug and produce different allowed outputs. A missing rule pauses each; a scoped answer unblocks only the current run. Changing mode requires explicit authority.
- T04-2: worker cannot write outside the workspace or publish. Missing containment, denied egress or insufficient credit stops acquisition before any external side effect; logs contain no source payload or secret.
- T04-3: a synthetic Bedrock transport verifies the selected model/region contract, bounded input/output, timeouts, usage and sanitised failures including unknown cost. No secondary model router or privileged worker credential exists.
- T04-4: interrupted Build recovers at a safe checkpoint, validates current revisions and records test failures as failures. A failed or incomplete check is visible in the review bundle and cannot satisfy a required publish gate.

## T05 | Review and explicit draft PR publication

**Owner and dependency.** Shared management API, candidate store and optional source-host adapter; consumes T04 bundles. GitHub is the only built-in publisher. Expose capabilities to add other hosts through the same interface. Use dedicated scoped service credentials in the publisher. No Git hosting credential in an agent/worker or inference provider.

**Deliver.** The engineer reviews repo, target branch and base SHA, candidate SHA and diff digest, work item/revision, checks and report digest, scope and required approvals. Seal this manifest. Authorised engineer approves publication for exactly this manifest; eligibility is rechecked when acted on. Re-rendering does not change the object. Enqueue the scoped publish intent atomically. Publish a uniquely named candidate branch and a draft PR; return stable URL, status and external ID. Never push main, auto-merge, deploy or enable public visibility. Reconcile partial success (branch exists; PR response lost) by stable key and matching revision before retry. Document workspace cancellation and safe manual clean-up.

**Acceptance scenarios.**

- T05-1: no branch or PR before independent human publication approval. Answering a clarification, completing a build or being an admin does not authorise publication.
- T05-2: candidate, base, check evidence or repo changed after approval: invalidate, return conflict, require review. Reject mismatched cross-workspace credentials and disallowed targets.
- T05-3: duplicate approvals and recovery after a lost GitHub response yield one branch for the expected SHA and one draft PR. A branch-name collision or different content stops without force-pushing.
- T05-4: local fake remote and HTTP fixtures exercise the publisher contract; errors never disclose credentials. Show one approved and one rejected publication through the direct API with no bundled portal.

## T06 | Optional admin portal, engineer portal and standalone CLI

**Owner and dependency.** Optional clients of the versioned T01-T05 management API. Reuse G's operational surface where it fits. A separately installable CLI runs without the bundled web assets or a local copy of the server. Keep the server independently deployable. Host URL, client sign-in and output formatting are client preferences. Never place credentials for Jira, GitHub or Bedrock in the clients, duplicate policy, or use the database directly.

**Deliver.** Engineer views: my assigned/delegated work, task source and owner, mode selection, run queue/history, outstanding questions, evidence and scope, remaining credit, candidate review and explicit publish. Admin views: members, verified source mappings, integrations, grant/top-up/revoke with reason, backlog by owner/status, per-member usage/tasks and reconciliation exceptions. Implement permission-denied, empty, stale, waiting, failed and recovery states, accessible keyboard actions and readable text alternatives for charts. Add CLI login/logout, workspace selection, task list/show, run start/show/history, questions list/answer, assist continue, balance and usage, candidate show/approve/publish. Distinguish approval from execution even when exposed in one confirmed user flow. CLI supports bounded polling, tables and stable JSON, non-zero errors and no prompts in machine mode; do not silently choose answers. Admin CLI parity is not required.

**Acceptance scenarios.**

- T06-1: portal and CLI produce the same run and authorisation outcomes against the same API. Start a run in one client, answer its question in another, review and approve the same exact digest. Direct clients remain functional with the portal omitted.
- T06-2: denied engineer admin calls fail on the server even if a client sends them directly. Client caches do not leak after workspace change/logout. A revoked session cannot resume a run.
- T06-3: quota adjustment displays balance before/after and version conflicts; report chart totals equal CLI/API tables. Keyboard-only navigation can answer a question and review the diff summary.
- T06-4: clean CLI install without web assets supports every engineer journey. Noninteractive calls report waiting/conflict by documented status and never approve unattended. No token values in stdout, shell commands, URLs or fixtures.

## T07 | EC2 pilot package, recovery and release rehearsal

**Owner and dependency.** Optional deployment profile, operational runbooks and pilot acceptance; T01-T06. The Builvero product repository is a workload, not where platform services are implemented. Pilot release engineering must never cause a Builvero production deployment automatically.

**Deliver.** Reviewable deployment templates or equivalent reproducible manifests for EC2: TLS ingress, service identities, separately confined workers, scoped publisher and Bedrock access, PostgreSQL persistence, credential references, encrypted backups, migration ordering, health and redacted telemetry. Produce config profiles for standalone API, optional portal/CLI and no-paid-provider local rehearsal. Validate all public settings without loading credentials. Implement read-only planning/dry-run where appropriate. No apply/provision command runs by default. Include disable-dispatch/publishing switches, queue draining, reservation reconciliation, restore and rollback runbooks, and an evidence matrix. Record all unverified cloud/account assumptions as named gates with a human owner and evidence needed.

**Acceptance scenarios.**

- T07-1: a clean offline rehearsal imports a synthetic Jira/GitHub bug, maps owner, reserves funds, pauses before missing scope, survives restart, resumes once, verifies a change, reviews it, publishes a simulated draft and reconciles usage. Raw ticket/code/credentials are absent from operational logs.
- T07-2: removing the portal leaves the CLI and API working. Disabling a provider, exceeding quota, losing a publish acknowledgement, or disabling a member produces the documented safe outcome.
- T07-3: restore into an isolated environment preserves questions, deduplication keys, decisions, ownership and the ledger. Work with uncertain external effects remains blocked for reconciliation. Access revocation is rechecked after restore.
- T07-4: document proposed live acceptance for region/model capability and price, IAM scoping, IdP paths/crypto, approved repos/projects, backup restore, actual usage and a disposable draft PR. Mark each unrun item open. No cloud deployment, public release or claim of SLA/compliance as part of a draft.

## T08 | AI adoption, outcomes and coaching foundation

**Boundary.** After T07, extend the shared reporting/management API, projection and existing optional T06 clients. Inventory existing T02 task lineage, CORE reasons, T03 usage, T04 workflow evidence, T05 reviews and milestone I observability. Add only missing structured signals; do not introduce a second model adapter, ledger, generic analytics warehouse or mandatory portal. Implement the first-release scope and definitions in the AI adoption and outcomes sections of the canonical specification. Preserve earlier acceptance; mark missing historical data unknown, without replaying workloads.

**Deliver.** Implement rebuildable, scoped reporting for adoption, repeat use, outcomes, comparable tokens per accepted task, template versions and readiness, clarifications, substantiated rework/regressions, coverage and recency. Include an explicit scoped outcome-confirmation/correction path when no equivalent exists; do not infer acceptance from PR state. Ship at least the admin adoption chart and engineer outcome/efficiency chart, accessible tables, engineer CLI table/JSON, drill-down, and zero to five ranked actionable rules. Default to self/aggregate scope; enforce named access, correction, retention, minimum cells and export controls server-side. Provide versioned extension interfaces and an offline aggregate interchange fixture; document the path to optional Jellyfish integration. No external telemetry, live vendor connector, multi-workspace rollup, personnel ranking or model-generated advice in this milestone.

**Acceptance scenarios.**

- T08-1: a synthetic weekly membership fixture with 10 eligible humans, 6 qualifying users and bot/login noise reports 6/10 active. If 4 prior active users remain eligible and 3 returned, repeat is 3/4. Aggregates are recalculated from distinct IDs, not averaged from member percentages.
- T08-2: use the canonical assets/quality-fixture.json 12-task/8-accepted/96,000-token worked case; obtain 12,000 per accepted task including unsuccessful attempts. Hide the ratio on partial metering or zero accepted; count cache only once, separate incompatible regimes, and visibly flag provisional, cancelled and open work.
- T08-3: duplicate/late events, correction, a source assignee change and workspace replay preserve task cardinality, historical requester provenance and corrected results. A revised or forked template has a separate identity; no metadata is unknown, not “did not use.” No raw prompts or tickets are required.
- T08-4: a required owner decision and system retry never count as deficient intake. With 6 mature accepted Build tasks, 1 confirmed linked regression and 2 additional immature tasks, report 1/6 with the 2 pending, not 1/8. Unknown follow-up/linkage remains unknown; a suspected agent guess is not a confirmed violation without review evidence.
- T08-5: engineer, manager and executive receive only authorised slices. Named drill-down requires a separate grant and current resource rights; deny cross-workspace and revoked reads, prevent small-cell differencing through filters and exports. Preserve safe personal counts, with no peer leaks.
- T08-6: deterministic suggestions cite counts, authorised evidence, action and follow-up; cap at five, allow zero, suppress low-sample rate comparisons. Synthetic regression and missing-test evidence recommends a reproducing test first. Without evidence of an input gap it does not blame the ticket author.
- T08-7: admin and self charts agree with the accessible table and the appropriate API/CLI JSON; the headless API/CLI work with no portal deployed. With reporting disabled or delayed, execution and mandatory pause/ask continue unaffected. Never convert metrics into permission.
- T08-8: feed a synthetic external outcome and replay to a mock aggregate sink using versioned adapter contracts. Only authorised aggregate fields export, duplicate delivery is idempotent, disabling the sink stops sends, and the runbook documents remaining vendor and governance gates.
