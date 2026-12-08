# ADR 0033 · Pilot operational stops and rehearsal boundaries

Status: accepted; scoped offline T07 verification passed. Live deployment remains gated.

Keep deployment planning separate from execution authority. The pilot planner reads
only bounded public configuration, rejects unknown or unsafe settings, identifies
artifact/configuration versions and emits a deterministic review plan. It never
resolves credentials, provisions infrastructure, contacts an issuer/provider or
activates a deployment. Missing catalog, artifact and target evidence cannot be
self-attested away by configuration.

Runtime operational controls are server-owned and monotonic within a process:
stop new admission to drain, stop dispatch to freeze, stop publication, or deny a
provider. Re-enabling requires trusted recomposition/restart. An optional shared
control instance augments existing Core authorization; it cannot grant permission.
Recheck it at the existing final inference dispatch callback, Build checkpoints and
publication still-approved checks. Preserve settlement, durable claims and uncertain
reservations. A stop does not prove that an already-started external effect never
occurred and cannot safely create refund/retry authority.

Existing defaults remain unchanged for compatibility. Pilot profiles explicitly
select disabled effects until their gates are accepted. Host environment settings
are startup inputs, not silently reloadable user policy. No endpoint accepts a
client-provided operational-control snapshot.

Use real disposable PostgreSQL and a separate restore cluster for the offline
rehearsal, with synthetic providers, work sources and publication. Preserve the
same immutable SQL and candidate formats. A process restart, server restart and
restoration from backup are different evidence layers and must be reported
separately. Local synthetic backups do not establish production encryption, recovery
objectives, physical-failure durability, IAM or remote platform containment.

## Residual V06 drain

The installed Worker closes the engineering admission, dispatch and publication fences together when stopping. It stops polling and provides eight seconds for in-progress iterations to finish before cancelling under its 15-second host budget. Settlement and durable effect accounting can still finish during drain. An uncertain publication acknowledgement is returned as a retryable response for exact reconciliation. The API rechecks current authority before any new lookup or effect. Host supervisor force, native guest ownership and startup orphan reconciliation remain distinct. [Lifecycle evidence](../verification/v06-residual-closure.md#publication-acknowledgement-and-drain)

## Polling faults and active requests

An unexpected engineering polling failure uses the supervisor stop sequence. Close the shared effect fences, stop polling, and give sibling iterations and applicable requests the same eight-second drain before cancellation. Return failure after drain so supervisors configured to restart on failure can distinguish the fault from an operator stop. Explicit identity, membership and provider revocation still apply to running work. Limit provider disposal to the remaining host shutdown window. Reconcile the configured executor and recover scheduler state before serving new work after restart. [Focused evidence](../verification/v06-focused-recovery.md)
