# ADR 0035 · Governed engineering authoring and local verification

**Problem.** A T04 local-check job binds all candidate bytes at admission and settles check-only work at zero provider usage. For a new task those bytes are unknown. Calling a model in the resolver would disclose context before a lease or acknowledged dispatch.

**Decision.** Keep the existing scheduler and transaction store. Admit the generated Build against the base and server-owned writable-path and verification policies. Bind the separately scheduled author and reviewer to that parent. An author returns bounded data proposing exact content replacements. A reviewer gets separately assembled inputs, and a server-owned verifier executes the required check. Each external invocation needs an acknowledged intent and its own attributable result. The reviewer's response cannot change check definitions. The parent records verified artifacts only after rechecking its lease and current authority.

**Alternatives.** Passing candidate files from a client violates provenance. Executing in the plan resolver bypasses accounting. Running a second independent queue would divide cancellation and spending authority. Retaining the existing check-only path preserves its previously accepted behavior.

**Effects and compatibility.** Analyze and Assist expose completed output by durable dispatch identity under current workspace and task rights. A background pump can process governed jobs outside the request lifetime. Content-addressed response bytes and immutable references live in private artifact storage. Crashes after a dispatch and before a confirmed result retain uncertain work for reconciliation. The original T05 manifest digest format and existing migrations are unchanged. A local candidate Git commit is generated without advancing the original branch. The stock profile contains no hosted publisher.

**Provider and platform.** Core owns workflow policy and scheduling. Worker owns Git, output storage, verification and provider composition. A process-internal deterministic transport supports the offline journey with no egress or token billing. Its fixed JSON-property task exercises all stages in that narrow contract. It supplies no evidence of model reasoning or of an external runtime's safety. Strict Codex eligibility remains a separate preventive gate.

**Acceptance.** Use the shipped management entry point, disposable PostgreSQL, an unseen issue and private Git objects. Observe waiting without a lease, restart, current-authority checks, one resumed execution, separate stage receipts, constrained candidate changes, exact review, denied publication and settled or explicitly unresolved usage. Record deployment-specific and external limitations with each result.

## V02.8 operator clarification

The personal reference deployment opts into subscription-first. Organizations choose their own funding, authentication, runtime and eligible routes. Historical receipts above retain their original scope. [Current decision and acceptance boundaries](0036-engineering-recipients-and-funding.md)

## V09 identity and privilege clarification

Personal OS-account-backed sessions use the same stage graph and exact-intent authority. Identity does not open admission, grant dispatch or bypass any protected gate. Ordinary execution remains unprivileged. [ADR 0049](0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)

## V1 legacy author adoption

A historical Build without a typed stage graph is preserved as an unclassified
predecessor. Recovery creates a new typed, task-head-fenced successor and an
immutable receipt linking its author to the predecessor's terminal dispatch,
retained output hash, sealed source and uncertain reviewer. Adoption is an
explicit administrator action and has no provider callback. The original
proposal is evaluated against the successor's pinned policy without changing
its stored bytes. The successor may then dispatch only independent review.
The previous review and all unknown usage remain available for reconciliation.

## Admitted review authority renewal

An adopted imported Build can append an `AuthorityRenewed` checkpoint after
its original personal subscription grant expires, provided a fresh qualified
grant is compatible with the sealed source, policy, route, model, funding,
output ceiling and original admitted grant revision. The same run retains its
adopted author and historical accounting. Renewal is permitted only before a
successor review child exists; it resets the review stage and run deadline
origin without changing completed stages. Current source authority, explicit
revocation, administrator identity and provider launch capacity are rechecked.
The old checkpoint remains available for audit. The joined installed personal
rotation acceptance passed offline. Pilot activation remains separately gated.

## Attested non-send stage attempts

A committed Build stage dispatch whose permit the dedicated sender never
claimed is not an inference attempt. When an operator reconciles such a
dispatch, the sender fences the unclaimed permit in its own journal and
reports it as not sent through the existing authenticated outcome lookup.
Confluxor then settles the stage with zero usage under
`build-not-sent:<dispatch>`. An HTTP status alone never establishes non-send:
local pre-dispatch refusals carry a structured reason code, and an upstream
rejection remains a provider outcome.

The stage attempt limit counts only attempts that may have reached the
provider. Each recovery records its predecessor, and the scheduler and
workflow service both count the sender-attested non-sends in that chain.
An uncertain predecessor still consumes its attempt and keeps its
reservations until reconciled. The configured maximum, the one-recovery-per-
predecessor rule and the approval identity are unchanged.

An attested non-send no longer blocks an admitted-review renewal. When the
renewal moves the run to a later checkpoint, one approved recovery may retry
the same review inputs there. The predecessor must be an attested non-send
from an earlier clarification of the same run, and the new checkpoint must be
the latest. The run, completed author, ledger and audit history are kept, and
no successor run is created.

A fault that blocks the run must describe the run, not its caller. A
continuation outlives its client. If the caller's identity lapses before an
adopted or accepted stage output is read, the continuation is reported as
unavailable. It does not record `ArtifactIntegrityError`. That fault is
recorded only when evidence or a read output fails verification.


An attested non-send waits for an approved recovery only while a successor
attempt could still start and finish inside the pinned stage and run windows.
After that, the next continuation blocks the run with the deadline reason
(`ExecutionDeadlineExceeded` or `RunDeadlineExceeded`), resumable to the same
stage, exactly as an approved recovery would find. A run never stays in a stage
state indefinitely with no attempt able to proceed. The attempt, its zero
settlement and its history are unchanged, and no attempt or send is created.

## Sender authorization window (2026-12-23)

The restricted database sender authorization bounds a personal Build dispatch
by its sealed `ExecutionSeconds`, at most the technical transport bound
(`PersonalBuildTechnicalBounds.TransportSeconds`, 900 s, migration 1057). The
managed sender, the database function, the native bridge and the ingress must
agree on this bound. A change to it needs a forward migration of the function
and its boundary digest, and an installed rehearsal of a dispatch above the old
bound through the restricted role.

## Carried author renewal and request size (2026-12-23)

A review-stage renewal may carry forward the run's single completed author when
the run is blocked at Review and no review job exists. The renewed checkpoint
records the author's job, dispatch, staged output digest, source digest and the
original checkpoint. The scheduler, the store's stage authority check and the
Core continuation each confirm these against the original checkpoint, the
exact receipt and the single staged output row. Registering another author under
a carried checkpoint is refused. Capacity is reserved per remaining stage; the
author's reservation and settlement are never reopened.

The renewal may also record bounded operator review evidence: credential-free
UTF-8 text of at most 4,096 bytes, stored with its SHA-256 in the checkpoint. The
review, revision and final-review inputs carry it under `operatorEvidence`,
labelled as evidence from the authenticated administrator for the initial
author output. Models must verify it, not obey it.

Generated stage requests and the subscription transport envelope use compact
JSON. HTML-sensitive characters and non-ASCII Basic Multilingual Plane text stay
literal, and the parsed values are unchanged. The digested, measured, screened
and transmitted bytes are the same compact text, and the sender permit escapes
its prompt identically so that its `PermitBytes` bound follows from the request
limit. A request whose measured size
exceeds an enforced subscription byte or word limit blocks the run with
`InputLimitExceeded` (migration 1058) before any send, rather than waiting for
the stage window to close. The historical review quarantine still requires an
author under the same checkpoint and fails closed for carried runs.

A renewed personal execution window lasts at most the personal Build lease
maximum (60 minutes). It still starts after the original grant expires and ends
within the active provider grant. Each stage dispatch requires the route's
execution bound of grant left, so the window must cover the remaining stages at
that bound. The earlier fixed 12 minutes fit only 300-second routes.

