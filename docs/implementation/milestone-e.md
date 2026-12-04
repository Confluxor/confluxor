# Milestone E · Managed tools and delegated containment

**Private, unverified candidate.** See the [draft receipt](../verification/milestone-e.md).

## Managed library entry point

Trusted application code creates one `ManagedToolSession` per task and
repository revision. Supply a bounded projection of approved repository text
as relative path and text pairs, plus explicit `ManagedToolGrant` entries.
Keep this session with the trusted dispatcher. A proposed `ManagedToolRequest`
specifies an operation, its expected access and an exact target where needed.
Call `Invoke` and handle the typed status before using any returned reference text.

| Operation | Filesystem envelope | Process | Network | Disclosure | External effects |
| --- | --- | --- | --- | --- | --- |
| `ReadRepositoryText` | Read exact granted snapshot key. No host filesystem I/O. | Denied | Denied | Local return to trusted dispatcher only | Denied |
| `SyntheticRun` | None | Fixed in-process synthetic response. No subprocess. | Denied | Local return to trusted dispatcher only | Denied |

Operation grants are empty by default in the sense that the host must supply
each grant explicitly. Operation support is defined by the built-in adapter.
Unknown operation IDs and access combinations are unsupported even when a
known operation is granted. Target syntax and an exact ordinal grant are
checked before lookup. A granted key absent from the projection returns
`Unavailable`. The synthetic adapter accepts no target or executable input.
Inputs are copied into immutable collections and capped at 128 items per
collection. Each projected text value is at most 64 KiB in UTF-8. These are
per-session bounds. A future agent loop must separately enforce cumulative
invocation and output budgets.

Snapshot keys are logical identifiers and lack host filesystem semantics.
Selecting, materialising and authenticating the projection belongs to trusted
composition. It must establish repository and revision identity, exclude
credentials and sensitive material, and supply only content suitable for the
local task. This adapter has no importer or live checkout access. The D
retriever has separate controlled-filesystem prerequisites. E does not
inherit containment evidence from that candidate.

Treat reference text as untrusted data. The dispatcher owns its handling and
must exclude it from logs, default evidence and persistent records. Any
disclosure to a model, remote service or other recipient needs separate
authorisation for that payload and recipient. The managed session performs no
such transfer. No worker, CLI, provider, scheduler or automatic agent loop
composes these operations in E.

## Delegated runtime gate

The existing coordinator stops Codex before acquisition when required
preventive guarantees or policy binding are unavailable. Filesystem grants
require bound execution. An empty grant still requires preventive blocks.
E adds synthetic coverage against the real static descriptor using an inert
provider factory. Historical direct diagnostics are outside this gate and do
not supply containment evidence. See [ADR 0008](../adr/0008-explicit-tool-authorisation.md).

Before enabling another tool or strict delegated runtime, establish evidence
for the exact version, invocation mode, configuration and target environment.
Demonstrate preventive enforcement for filesystem resolution and race-safe
containment, descendants and inherited file handles, egress and IPC, payload
and recipient disclosure, and external effect prevention, including indirect
tools and inherited integrations. Demonstrate cancellation and fail-closed
behaviour when any required control is missing, weakened or unverified.
Telemetry can corroborate an outcome after dispatch. Approval of an external
effect remains separate from evidence that the adapter can enforce its scope.
A host filesystem adapter needs independent evidence for symlink, hard-link,
mount, alias, special-file and replacement handling. Review any live
acceptance and provider funding separately before execution.
