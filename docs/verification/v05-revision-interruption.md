# V05 revision interruption verification

The registered Workflows suite exercises six interruption points in the stock generated Build journey with a synthetic provider and private output files. The first author deliberately proposes a change that fails the source check. An independent reviewer requests one bounded revision. The test then interrupts either the revised author or the revised reviewer at the following boundaries.

| Interruption | Durable evidence | Result after rebuilding the workflow service |
|---|---|---|
| Immediately before writing the stage response | The dispatched job exists and retains its reservations. The exact response reference is absent. | Lease recovery enters reconciliation. Two further owner continuations produce zero new provider calls. The parent exposes no accepted review. |
| Immediately after writing the response, before acknowledging it | The private response reference exists for the dispatch. The scheduling ledger has no terminal settlement for the job. | The stage remains reconciliation-required. An existing response file cannot authorize the next review or candidate. |
| Immediately after persisting terminal scheduling settlement | One terminal settlement references the exact dispatch. The worker lost its acknowledgement. | Repeated continuation reconstructs the original role, stage UUID, claim epoch and dispatch. The parent accepts the candidate with its exact revised author and revised reviewer. The four stages generate four provider effects in total. |

All arms assert that a separate principal cannot resume the run or read its review, that each restored stage has one claim, and that draft event counts stay unchanged. Each case starts from an independent copy of the initial scheduling ledger. The restart uses its durable snapshot, existing execution receipts and private output files. Four ambiguity cases retain the uncertain hold. Two acknowledgement-loss cases finish with the exact revised candidate.

Run from the checkout with `python3 -I -B scripts/verify-v02.py --only sdk-Workflows`. The executable prints the six revision cases separately. This is deterministic service-level fault injection using synthetic effects. Native process termination, provider-specific acknowledgement behavior and hosted effects retain their separate qualification gates.
