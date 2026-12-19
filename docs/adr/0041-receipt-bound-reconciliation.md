# ADR 0041 · Recover uncertain effects from attributable evidence

## V1 Build capacity amendment

The owner authorizes separating occupancy from consumption in the V1 Build
ledger. Release occupancy when an attempt exits its live lease, including when
it enters reconciliation. A replacement attempt requires its own authorization,
capacity reservation and duplicate-execution fence.

An authorized closure of new uncertain subscription consumption may charge
the reserved ceiling to internal capacity with basis `assumed_ceiling`. Actual
provider usage remains unknown and `actual_amount` stays null. Report confirmed
consumption, assumed ceiling exposure, effective committed capacity and unknown
actual usage separately. Count active holds separately in available capacity.
Preserve historical unresolved holds until a separate authorized transition.
Migration, restart and credential rotation never release them automatically.

Uncertain metered exposure remains held pending attributable terminal evidence.
Settling a receipt records the actual once against the original reservation.
An internal assumed ceiling confers no authority to revise confirmed usage,
replay an operation or accept a later output.

A lost acknowledgement can follow a committed charge, branch or draft. The scheduler retains the original lease epoch, dispatch identity and reservation. A worker that presents a different fence cannot recover or learn another worker’s settlement result. A newly attempted dispatch checks the active funding period. Settlement of an acknowledged dispatch retains its original accounts across period changes.

Management recovery binds the workspace, job, dispatch UUID and expected version before consulting the coordinator’s durable completion. Domain reconciliation verifies current workspace authority again when committing. A repeated exact request can recover the result. Evidence of use without an attributable monetary amount leaves that amount reserved. The evidence issuer, operator identity and effect identity have distinct roles.

Publication recovery uses the approved manifest, repository and branch plus an existing create claim. The operator can look up the exact remote draft and persist its receipt. A missing result preserves uncertainty. A recovered receipt confers no authority to create another branch, PR, merge or deployment. Current issuer trust and tenant authority must still allow disclosure.

A second effect journal, user-entered zero consumption and blind retries would each divide responsibility for an already-attributable decision. Existing scheduler and coordinator records remain authoritative. The cost is that a genuinely unobservable external operation may need operator investigation. External billing statements, new production trust roots and target provider effects retain separate gates. [Effect inventory](../verification/v05-recovery.md) · [Exact publication](../verification/v05-candidate-publication.md)

## Confirmed observations after withdrawal

A confirmed exact draft receipt uses the original claim and a separate bounded recording token. The reconciliation transition commits the receipt and attributed decision together. Reply from the canonical stored receipt only after checking current identity and workspace authority. A failed response or a lost database acknowledgement leaves the original claim authoritative. A branch-only claim remains unresolved until a separately implemented transition can establish the exact remaining effect. [Focused recovery](../verification/v06-focused-recovery.md)

## V06 continuations and qualified late outcomes

A provider outcome authority authenticates observations outside Core.
A scheduler checkpoint binds the original qualification, dispatch, lease,
work, model and reservation set. A qualified observation settles from the
same ledger after cancellation or restart, with no caller admission or
output authority. Missing verifiable evidence keeps exposure unresolved.

The branch intent and draft-specific intent are distinct. An exact branch
may be independently confirmed under a publisher with an approved exclusive
namespace, provided its durable state establishes that this workflow has
never attempted the draft effect. Current authority and one acknowledged
draft intent precede the POST. A negative lookup on a legacy or uncertain
draft claim cannot authorise another attempt.
[Verification scope](../verification/v06-execution-recovery-completion.md)

## Stock publication checks

Stock publication can reuse immutable source bytes after Git object identity and content verification in the same request. Repository reads re-evaluate the current approved source and policy, verify Git configuration and mutable refs, and use the scheduler writer fence for exact publication evidence. Full proofs precede the durable branch claim, branch handoff, durable draft intent and draft POST. Reconciliation uses the existing claim and authorizes disclosure separately. [Publication evidence](../verification/v06-native-closure-progress.md#stock-publication-remediation)
