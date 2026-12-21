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
