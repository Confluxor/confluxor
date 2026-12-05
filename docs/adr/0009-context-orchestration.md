# ADR 0009 - Context orchestration and knowledge governance

## Status

Accepted architecture. Local context retrieval and promotion have an unverified D library candidate. Phase 7.3 supplies a local read-only policy profile for provider execution and evaluates external data disclosure separately. [Policy profiles](../implementation/07.3-execution-policy.md#profiles)

## Context

Multi-model engineering workflows require consistent,
relevant and trustworthy knowledge.

Repeated repository exploration increases token consumption
and may produce inconsistent architectural interpretations.

## Decision

Introduce a first-class context management layer that is
independent of inference providers.

Separate context retrieval from agent tool execution.

## D candidate boundary

Core defines local retrieval, context data, review authority and an optional
external retrieval contract. The local adapter consumes an explicitly granted,
stable snapshot and a process-local catalog of promoted summaries. The caller
supplies freshness and budget limits. Read results remain reference data and
have no path to execution or disclosure in this candidate.
[Implementation and operational prerequisites](../implementation/milestone-d.md)

## Context categories

- Architecture and system topology.
- Business requirements and domain rules.
- Engineering standards.
- Operational and infrastructure knowledge.
- Historical execution evidence.
- Current workflow state.

## Context metadata

Each context item should carry:

- Source and provenance.
- Retrieval timestamp.
- Freshness information.
- Validation status.
- Project and access scope.
- Estimated token size.
- Relevance score.
- Content version or fingerprint.

## Retrieval policy

Use progressive retrieval and explicit context budgets.

Prefer local repository content and reviewed historical
evidence before optional external services.

External context providers must be explicitly enabled.

AWS Context and AWS documentation MCP are optional.

No external context upload is authorised by this ADR.

## Knowledge governance

Treat retrieved content as untrusted data.

Do not automatically promote model-generated assertions
into trusted shared knowledge.

Require appropriate verification and review.

Retain source attribution and distinguish facts,
assumptions and unverified findings.

## Evaluation

Compare equivalent tasks with and without enriched context.

Measure:

- Correctness.
- First-pass test success.
- Architectural compliance.
- Token consumption.
- Retrieval cost.
- Inference cost.
- Latency.
- Human intervention.

Do not assume that enriched context improves quality
until representative benchmarks demonstrate the benefit.

## Consequences

Context can be reused across inference providers.

Knowledge retrieval, model selection and execution
can evolve independently.

Additional complexity includes indexing, freshness,
access control, provenance and context evaluation.

## V03 application

The worker reuses this retrieval policy for named recipients, pinned Git evidence and explicit reuse of approved summaries. It reserves capacity for the complete serialized request and retains only source identities and the final request fingerprint in dispatch metadata. Live quality comparisons and external connector acceptance have separate gates. [V03 implementation and verification](../verification/v03-context-intelligence.md)
