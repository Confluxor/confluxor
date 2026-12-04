# Milestone F · Evidence routing and synthetic engineering coordination

**Private, unverified candidate.** [Draft receipt](../verification/milestone-f.md)

## Advisory routing

Trusted application code calls `EvidenceRouter.Evaluate` with the existing
provider registry and a `RoutingRequest`. Supply exact provider, model and
reasoning-variant identities, with snapshots for the payload under
consideration. A snapshot version must resolve in the caller's records to
the authorised recipient, payload scope, availability, estimates and model
observations. Approvals and measurements come from trusted composition.
The router reads registration metadata without opening a provider.

1. Require registration and explicit enablement, operator and payload
   disclosure grants, fresh availability and the exact model variant.
2. Apply the existing execution policy and the policy-binding requirements
   for a scoped workspace, exact targets and structured output.
3. Apply the existing budget engine for one proposed attempt. Subscription
   routes require fresh quota evidence and confirmed prevention of additional
   usage credits. Local routes require available compute capacity. Monetary
   routes, premium tiers and credit redemption are outside this draft.
4. Compare the eligible routes using one versioned fixture set for the
   requested task class and execution mode. Require a fresh, independently
   reviewed observation for each fixture and a configurable minimum sample
   count. Duplicate observations for the same route and fixture are rejected.
5. Average configured weighted fixture scores. Quality is binary independent
   acceptance. Latency and token efficiency use target divided by observation,
   capped at one. Tokens are a resource proxy with no conversion to currency.
   Subscription-first is configurable and applies among comparable routes.
   Equal scores use ordinal provider, model and reasoning identity ordering.

The advisory result records algorithm, preferences, comparison, snapshot and
review versions, evaluation instant, eligibility reasons, coverage, scores
and the margin where a comparable runner-up exists in the selected funding
group. Sparse, partial, stale or missing evidence can leave the task without
a proposal. Coverage and margin are uncertainty indicators. The comparison
version should change with fixture content, verification rules or benchmark
conditions. Use equivalent synthetic workloads, settings and measurements
when assembling a comparison. The caller is responsible for authenticating
and retaining these evidence inputs. No provider credentials, payloads or
raw output are included in the routing result.

There is no host integration for converting the proposal to a dispatch.
Future composition must revalidate task and recipient authorisation,
capabilities, availability, quotas and budgets through existing scheduling
and execution interfaces at dispatch. Advisory evaluation does not reserve
capacity, execute a provider, retry, or select a fallback after failure.

## Synthetic coordination

`SyntheticEngineeringCoordinator` consumes an immutable, pre-staged author
submission followed by a distinct reviewer submission. The closed task enum
covers documentation edits, data transformations and arithmetic corrections.
The trusted host supplies synthetic fixtures, participant identities and an
independent verifier. The coordinator does not run models, commands, tools,
files or external operations. It enforces submission count, cumulative
artifact character and elapsed-time budgets for evaluation. Cancellation
and the deadline are passed into verification and checked at stage boundaries.
The synchronous verifier is trusted and must be bounded and cooperative.

The verification input includes the fixture identity and version, task type,
role and artifact. The reviewer check also gets the author artifact to bind
the review to the work examined. Agent claims are absent from verifier input
and output. Receipts contain typed check outcomes and verifier version.
A failed or unavailable check escalates. Passing both checks holds the task
for human review. No approval or external effect follows from a receipt.

The synthetic fixtures cover all three task types and include versioned
comparisons. Review timestamps and latency/token samples are synthetic. Durable
review records, authenticating participants and evidence, collecting real
benchmark observations and binding a later human decision to an invocation
are integration work. E's managed-tool candidate remains a separate interface.
