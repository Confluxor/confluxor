# Clarification and backlog response authority

The Worker sends the existing clarification, backlog page and item, source checkpoint and source history response shapes through the workspace delivery journal. The read still uses the scheduler’s existing owner, delegate, membership, source visibility and pagination rules. A standalone clarification can retain a declared non-UUID workspace scope when workspace membership is disabled; the scheduler still checks the full stored scope and the current question recipient.

PostgreSQL observes the projection, scheduler revision and database time in one read-only repeatable-read transaction. The delivery transaction uses the existing scheduler writer lock and verifies the revision and current membership before the exact serialized response is written. A concurrent revision change returns 409, and a withdrawn membership returns a hidden 404. If the page retains private source facts, the earliest source freshness deadline must remain current at each bounded response handoff. The Worker also checks the current identity, token scope and process credential epoch at each handoff. The existing delivery journal records the sealed response digest and server-side write. No new persistence schema is needed.

```mermaid
flowchart LR
  U[Verified requester] --> S[Read-only scheduler snapshot and database time]
  S --> P[Existing resource projection and source cutoff]
  P --> D[Workspace disclosure journal and scheduler writer lock]
  D --> A[Current revision, membership, identity and credential epoch]
  A --> H[Bounded Kestrel handoff of sealed bytes]
```

Source synchronization still uses the existing connector decision and import transaction. The connector admission records a durable decision, but the existing outbound adapter call starts after the scheduler lock is released. This leaves a separate effect-time source authority gap between intent and actual outbound invocation; tightening the response does not close it. Its success response reports the completed operation under fresh source-administrator disclosure authority. Source mappings and task assignments verify current bearer, linked target identities and the process epoch before committing. Clarification changes keep their existing effect transaction and now also recheck the process credential epoch. Hosted management requires the durable contract. Direct fixture/in-memory API use preserves its wire shape and checks the current projection twice without a PostgreSQL writer fence.

## Verification

The focused Kestrel fixture passed 18 checks using a versioned in-memory store. It verifies each exact response shape, task visibility, declared standalone scope, response digest, concurrent source and question changes, source freshness, membership and epoch withdrawal, and withholding of late response bytes. It also checks source-mapping rollback if the verified target is withdrawn before commit.

Run `dotnet run --project tests/independent/governance/clarification-backlog-delivery/WorkspaceReads.csproj` for the focused read and write checks. With disposable native PostgreSQL prerequisites available, `python3 -B tests/independent/governance/clarification-backlog-delivery/test_native.py` exercises the same Worker route code with real authority persistence on both existing database lineages. The native fixture independently checks durable intent and completed handoff against the exact delivered digest. Native cases were enumerated without starting their PostgreSQL fixtures.

If a read returns 409, the observed scheduler revision changed before handoff and its prior bytes were withheld. The current projection is obtained by a fresh read. No provider or platform dependency, credential setup, package, or deployment default changed.
