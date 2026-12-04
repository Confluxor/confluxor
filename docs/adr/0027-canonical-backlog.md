# ADR 0027 · Canonical backlog and source authority

Status · Draft. Integration review and acceptance evidence are pending.

Store imported task identities, provenance, source checkpoints and assignment
history through the atomic scheduling store used by CORE and T01. The initial
PostgreSQL implementation adds a per-container payload to both lineages.
Network reads occur outside the scheduler transaction. Apply a page against
the exact checkpoint version and current administrator membership, committing
its observations and next cursor together.

Separate full inventory evidence from an overlapping updated-time cursor. A
finished inventory establishes a bounded visibility window. Only that inventory
can mark unseen tasks unavailable and extend the window. A confirmed source
deletion also invalidates the task. Paused and scheduled work revalidate its
exact backlog revision, current source authority and T01 membership before
dependent effects.

Keep provider protocol handling and credentials in optional server adapters.
Explicit container reader grants and an attested account binding establish
ownership eligibility. Workspace administration grants access to backlog review
and assignment operations. The canonical run authority still requires the
verified task owner or delegate. The issue source contract has read operations
and no tool, publishing or financial authority.

There are no new provider or operating-system dependencies in Core. The
subscription-first native macOS reference workflow retains its defaults. The
optional management profile owns source configuration. Pilot-size payload growth,
tenant access and deployment portability remain acceptance gates.

[Platform independence](0016-opinionated-defaults-and-architectural-independence.md) ·
[Workspace membership authority](0026-workspace-membership-authority.md) ·
[T02 implementation](../implementation/milestone-t02.md)
