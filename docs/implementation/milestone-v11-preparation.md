# V11 independent readiness preparation

This is bounded preparation from the private V10 candidate, not V11 entry,
strict activation, an independent attestation, or an exact candidate freeze.
V09.1–V09.3 and V10 acceptance remain open. The private profile and disabled CI
posture remain in place. No repository settings, credentials or trust roots change.

Run the existing development tool in inventory mode:

```sh
python3 -I -B governance/development.py readiness
```

The command reads commit/tree, dirty state, profile and preserved strict baseline
hashes. It reuses `scripts/verify-v02.py --cumulative --list` for exact registration
membership and dispositions, preserving that output and its digest. It runs no
suites and performs no remote read or write. Exit 0 means inventory collection
succeeded; it does not mean the listed requirements passed. Missing, duplicate or
failed inventory collection and an invalid baseline path are errors. Baseline
drift is reported as a blocker with the actual and expected hashes.

Every report has `status: preparation-only`, `freezeEligible: false` and
`releaseAuthorized: false`, including under a strict profile. It explicitly lists
unverified predecessor acceptance, authenticated evidence provenance, actual
independent remote enforcement, exact-candidate verification, source/artifact
correspondence and independent freeze approval. Distinct reviewer strings or
self-authored receipt fields cannot clear these blockers. This report does not
consume acceptance receipts or replace the existing release operator controls.

The additive `v11-governance-readiness` registration executes five deterministic
cases: inventory-only behavior, drift/dirty source, strict mode with open independent
gates, absent/duplicate/failed inventory, and baseline path escape. The original
eight development-profile tests remain unchanged. Verification uses reproducible
synthetic repositories; these fixtures have no remote configured.

No product code, defaults, dependencies, provider or platform requirements change.
The original personal subscription-first behavior is preserved. ADR 0030 and the
repository-development section of the architecture overview were reviewed; the
existing governance boundary and diagrams remain applicable. The V10 inventory
continues to describe its tested revision; later V11 changes require renewed
inventory/public-surface reconciliation before freeze.

If inventory collection fails, preserve the exact command, exit and private receipt.
Repair the source or registration defect before retrying; do not reinterpret an
empty list as a complete mandatory inventory. Actual V11 cutover still follows the
[milestone specification](../../milestones/milestone-v11-execution.md).

## Local verification record

The initial gap run had 8 passing existing tests and 5 expected errors because the
readiness function did not exist. The first actual inventory command then failed
closed on an unexpected legacy `test_*.py` member. Moving the new cases to the
existing additive naming convention corrected registration without editing the
canonical runner or historical tests. The permanent fixtures cover empty,
duplicate and failed inventory collection. Private evidence retains both failures.

The focused additive registration and unchanged development-profile suite passed
5/5 and 8/8 respectively, with no failures or skips. The private-profile release
command still rejected release with exit 2. Development integrity and whitespace
checks exited 0. These are Python tooling checks: no .NET build, compiler result,
live provider, spending, target qualification or V11 acceptance is inferred.

A broader historical selector, `tests-independent-governance-test_regression_runner`,
failed with 18 error occurrences across 16 discovered tests. The same discovery
command reproduced exit 1 on the clean unchanged V10 baseline
`0fc48ca1af6e6414c107c3a53269177eceecd576` (tree
`d8f96eec9124d60b06c0a71adac29c82813bd68b`), both without and with the custody
environment set. The latter explicitly rejects retained fixture paths under
`TemporaryDirectory`. This is an existing fixture prerequisite incompatibility,
not a passing regression or an accepted exclusion. The first direct-file probe
ran no tests and contributes no verification evidence. A bounded future fixture
repair must establish owner-private persistent synthetic Git custody and preserve
all existing execution, exit, inventory and accounting assertions. No production
custody relaxation or historical assertion edits were made here.

The reproducer is:

```sh
python3 -I -B -m unittest discover -v -s tests/independent/governance -p test_regression_runner.py
```

Full cumulative acceptance is not claimed; this baseline defect and every actual
V11 predecessor/strict/independent prerequisite remain blocking.
