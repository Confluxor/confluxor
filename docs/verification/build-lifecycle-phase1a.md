# V1 Build lifecycle Phase 1A verification

Policy-bound Build intake records the exact policy and source position under
the scheduler-state lock. Generated inference jobs bind `(run, stage,
ordinal, attempt)` and the input digest to the existing queue. Output
acceptance is serialized under the scheduler-state lock and the run row.
It requires the exact settled dispatch and, for review, the recorded
independent disposition. Acceptance writes the output pointer and digest
with the next run position. Once accepted, identical output can be read back
and reused after reopening storage. A conflicting digest cannot replace it.

An uncertain policy-bound attempt releases only local occupancy. Unresolved
consumption keeps its reservation until exact usage can settle it. The
historical execution path continues to preserve all unresolved reservations.

Offline checks for this increment use a synthetic scheduler and disposable
loopback PostgreSQL 17 with restricted runtime roles on both lineages.
The fixture exercises admission, source sealing, refusal of a second author
job, occupancy release, preservation of unknown use, exact reconciliation,
withdrawn identity, and stage-output readback and replay. Fixture diagnostics
distinguished missing provider occupancy and an incorrect internal allowance
resource key from a product failure. Both fixtures were corrected using the
existing scheduler contract.

The policy-bound path is still opt-in through the internal Build policy
binding. Installed activation, explicit stage successors, conservative
non-monetary settlement, and complete restart acceptance remain open.
The AT-01 through AT-32 and A0 results are tracked for the integrated
candidate. No installed pilot or live requests were used for this increment.
