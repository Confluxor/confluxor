# ADR 0010 - Separate inference and agent execution

## Status

Accepted architectural direction.
Additional execution adapters remain planned.

## Context

Different engineering tasks require different execution
capabilities.

Autonomous coding agents may introduce significant prompt
overhead, tool access and configuration dependencies.

Simple classification, extraction and summarisation tasks
do not necessarily require autonomous agent execution.

## Decision

Distinguish between the following execution modes:

- Pure inference.
- Structured inference.
- Read-only agent execution.
- Workspace-write agent execution.
- Persistent agent sessions.
- Explicitly authorised tool-enabled execution.
- Supervised operational execution.

Providers must declare supported execution modes and
verified policy enforcement capabilities.

Do not treat a prompt requesting no tool use as an
enforced pure-inference boundary.

## Codex integration

Retain the existing CLI execution adapter.

Introduce app-server execution as a separate adapter
when its benefits and security properties are verified.

Potential benefits include:

- Persistent sessions.
- Thread and turn lifecycle management.
- Context injection.
- Structured output.
- Dynamic reasoning effort.
- Session branching.
- Execution cancellation.
- Workflow attribution.

Experimental protocol capabilities must not become
mandatory dependencies without compatibility and
runtime verification.

## Routing

Select eligible execution mechanisms before selecting
a model.

Security policy compatibility is a hard constraint.

Quality, latency, token consumption and monetary cost
are optimisation criteria.

Prefer lightweight inference mechanisms for tasks that
do not require autonomous agent capabilities.

Validate routing decisions through representative
benchmarks.

## Context management

Context retrieval remains independent of execution.

The orchestrator retrieves, validates, ranks and budgets
context before submitting it to an inference provider.

External tool access requires separate authorisation.

## Consequences

Multiple execution mechanisms may coexist for the same
intelligence provider.

The architecture gains flexibility at the cost of
additional adapter and capability-management complexity.
