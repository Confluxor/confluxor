# ADR 0030 · Temporary private V1 autonomous development

Status: accepted by standing repository-owner directive, 4 December 2026.

The owner authorizes autonomous routine engineering and verified private integration
through V1, superseding individual development approval requirements. Retain
meaningful test coverage, honest failure reporting, immutable migration history,
provider/platform independence and all product security controls. Safety boundaries
for host, credentials, spending, production, destructive history and public release
remain explicit approval gates.

A versioned repository-only profile selects `private-v1-autonomous`. A separate
local entry point inventories protected changes while allowing standing-authorized
edits and rejecting immutable-file violations. Original strict governance code and
remote workflow definitions remain unchanged and checksum-recorded. Remote CI
verification workflows stay disabled, with state verified before integration.
No profile setting is consumed by Confluxor runtime or product publication policy.

At V1 pre-release restore `strict`, independently verify protected-test review and
actual remote enforcement against the exact release candidate in the separately authorized V13 visibility window on GitHub Free, and obtain explicit public
release authorization. The local release gate rejects the private profile and stale
or incomplete restoration receipts; receipt provenance still requires independent
operator verification. No claim of independent verification follows from generating
a local receipt. [Procedure](../development/private-v1.md).

This temporarily supersedes the individual development approval portion of ADR 0017;
its strict implementation, behavioral integrity principles and historical evidence
are retained. It does not supersede product exact-approval or financial controls.
