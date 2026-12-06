# V04.1 native fixture corrections

## Original native regression

Implementation candidate:
`6982cc04a475a051337c78f168159849a182248a`

Registered receipt:
`diagnostics/v02/verification-b1kgdojg/summary.json`

Native gate:
`diagnostics/native-candidates/gate-7u2lbtf4/summary.json`

The original native regression passed 59 of 61 mandatory
suites. Two suites failed, zero were unavailable and six
separately gated categories were excluded.

Both original V04 ordered performance benchmarks passed
all eight criteria independently. IPC allocation remained
unchanged at two identifiers.

Failed native scheduling fixture:
`diagnostics/v02/b-postgresql/fixture-n8gcthwr`

Failed growth receipt:
`diagnostics/v041/growth-3pzt5t2x/summary.json`

## Root cause investigation

An isolated diagnostic checkout at
`/private/tmp/orchestrix-v041-diagnose.VnkzxZ`
retains the original assertion locations and detailed
investigation evidence.

The rollback assertion compared the ordering of account
records returned by PostgreSQL without an ordering contract.

Account sequence equality failed, but complete account set
equality passed. Reservation equality, settlement identity
equality and absence of an unintended dispatch all passed.

The subsequent coordinator operation was deferred with
CapacityExhausted and zero provider calls because the failed
test had not reached reservation cleanup.

The growth benchmark failed while seeding the unchanged
V04 reference persistence implementation. Its governed
fixture jobs lacked prerequisite registered task records.
The expected single-row scheduling insert affected no rows.

The production persistence contract rejected that state.

## Corrective changes

The rollback test now compares complete account records in
canonical account-ID order, preserving cardinality and value
equality.

The growth fixture establishes all prerequisite task records
through RegisterTaskAsync before measured operations.

This applies to seeded history, the two active control jobs
and the six mutation-cycle jobs.

The measured workload, history sizes, iteration counts,
concurrency, financial invariants and numerical acceptance
criteria are unchanged.

No production source code, database permissions, governance
controls or immutable migrations were modified.

## Focused native verification

The corrected B database suite passed all 23 groups:
20 isolated database groups and three shared offline groups.

Receipt:
`diagnostics/v02/b-postgresql/fixture-qxdqlqcb`

A separate zero-history native fixture passed:

- Reference migration and seed.
- Candidate schema upgrade.
- Empty, authority and checkpoint operations.
- Read-only scheduler version preservation.
- Initial accounting and event projection.
- Both tenant mutation cycles.
- Final accounting and tenant event projection.

Receipt:
`diagnostics/v041/seed-correction/fixture-yblsyy2a`

Both focused commands exited zero. IPC allocation remained
unchanged.

These focused results were obtained on the corrected working
tree. They are not a substitute for complete committed
candidate acceptance.

The four-size native growth gate and full registered
regression remain mandatory.
