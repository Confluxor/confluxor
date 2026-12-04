# Milestone H · Draft receipt

**Status** Private candidate. Static inspection and editing only. Builds,
restore/install, test execution, linting, verification suites, benchmarking,
simulation and live probes were deferred by the operator. Zero projects
built. Build and verification exits, warning and error counts and test
counts are unavailable. Git worktree status was read for scope. Protected
integrity verification and exact review remain pending. No live inference,
external spending, credential access, Git mutation, cloud or GitHub operation,
publication or deployment occurred. Merge approval remains pending.

| Deliverable | Draft evidence | Work held |
| --- | --- | --- |
| Defensive hardening | Offline guard checks exact candidate tuple, distinct publisher IDs, check names, success and approval scope. Additive synthetic tests cover valid, stale, duplicate, wrong-publisher and oversized inputs. | Execute guard tests. Authenticity and freshness require operator collection and current trusted reviews. |
| Benchmarks and reliability | Repeated synthetic local queue writes and reopen timings with functional invariants. | Run fixture on macOS and Linux targets. Collect baselines and extend beyond clean restarts with separately authorised supervisor/database recovery acceptance. Windows management lacks a confirmed state adapter. |
| Recovery and crypto | Queue, database and release runbooks. CBOM draft with classical dependencies, confidentiality exposure and migration/rotation steps. | Rehearse on disposable targets. Establish deployed backend, protocol, algorithm and downgrade evidence. |
| Licensing and private release | Source-level inventory delta and artifact-by-artifact release checklist. | Resolve actual runtime and transitive graphs, licence/notice obligations, SBOM, provenance, signing and security review. |
| Governance | Draft activation steps for exact checks, publisher separation, workflow provenance and stale review. | Separately approve bootstrap and activate/rehearse privately. Demonstrate independent check provenance and dismissal invalidation. Keep public release held pending explicit approval. |

## Changed files

- Source and fixtures are `scripts/check-release-evidence.py`,
  `tests/independent/release/test_release_evidence.py`, and
  `benchmarks/ManagementQueue.cs`.
- Project guidance is `README.md`, `ROADMAP.md`, `CHANGELOG.md`,
  `THIRD-PARTY-NOTICES.md`, `docs/README.md`, `docs/project-context.md`,
  `docs/troubleshooting.md`, and `docs/governance.md`.
- Technical records are `docs/architecture/overview.md`,
  `docs/architecture/diagrams.md`, `docs/architecture/cryptographic-inventory.md`,
  `docs/deployment/portable-hosting.md`, `docs/deployment/recovery.md`,
  `docs/adr/0017-protected-test-integrity.md`,
  `docs/adr/0020-cryptographic-agility-and-post-quantum-readiness.md`,
  `docs/implementation/milestone-h.md`, and this receipt.

H edits no existing protected input. The new
`tests/independent/release/test_release_evidence.py` uses the independent
additive test path. Review it at merge as the operator directed. Its
assertions cover the new offline release guard, with no changes to existing
fixtures or registration. Previous milestone protected additions retain
their own deferred reviews. No workflow, policy or migration SQL was edited.

## Deferred verification

After authorisation, run the isolated synthetic suite
`python3 -I -B tests/independent/release/test_release_evidence.py`, the
[queue fixture](../implementation/milestone-h.md#repeatable-synthetic-benchmarks-and-reliability-fixtures),
and the repository offline regression and architecture checks. Independently
compare exact protected inputs against trusted main and record exit codes,
build totals, compiler diagnostics and actual suite counts. Review prior
candidate gates in dependency order. Run separately authorised environment
and private release acceptance before marking H complete.

H uses the existing G interface rather than changing that candidate.
It introduces no provider, platform or Core runtime dependency. The fixture
inherits G's Unix state directory restriction and ASP.NET Core shared
framework. It uses fixed workload sizes and an explicit scratch directory
as a developer tool. No new product default was introduced. The existing
subscription-first and macOS reference workflow retains its behavior by
source scope. Provider and platform independence checks were deferred.
Reviewed architecture and trust boundaries are reflected in the diagram
catalogue, overview and inventory. ADR 0016 remains authoritative. ADRs
0017 and 0020 have draft evidence links. ADRs 0021 and 0023 retain their
scheduling and management boundaries.
