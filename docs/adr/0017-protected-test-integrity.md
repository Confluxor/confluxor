# ADR 0017 · Protected test integrity

Status: Implemented with recorded offline evidence. GitHub activation and remote
merge enforcement are deferred to the mandatory Milestone H release gate.
Approved local P.2 protection and runner corrections are applied; their scoped
evidence and remaining final integrity acceptance are in the
[canonical context](../project-context.md#recovery-and-governance-evidence).

## Context

Existing tests define accepted behaviour. A green harness can still hide
a changed assertion, omitted project or replaced fixture. Build and test code
from a pull request must be treated as untrusted.

## Decision

Compare protected paths from the trusted base Git tree with the proposed
tree, including object IDs, modes and absence. Existing manual registration
and the milestone verifier stay intact. Independent test files have a
separate CI job.

Use a workflow from main to read candidate Git objects without checking out
candidate code. Use GitHub's authenticated review records and an operator
allowlist to authorise only the listed protected changes at a particular PR,
base and head. Publish the result from a dedicated Checks-only App. Run
candidate regression and architecture checks in unprivileged jobs.

## Consequences

The operator must install the App and enforce publisher-bound checks for
main. GitHub's private plan and environment policy determine availability.
GitHub checks are commit-scoped, so the operator verifies current PR scope
and reevaluates after review or base changes. Existing source-test contracts,
provider defaults and runtime dependencies remain intact.

[Trust model, approval and activation](../governance.md)

## H review note

The [activation proposal](../governance.md#h-activation-review-proposal)
adds explicit workflow provenance and stale-review acceptance criteria.
An offline receipt comparison may help with operator review. Authority
continues to reside with trusted GitHub checks and current exact approval.
