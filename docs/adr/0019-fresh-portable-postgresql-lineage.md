# ADR 0019 · Fresh portable PostgreSQL lineage

**Status** Implemented with scoped local PostgreSQL/container and six native
portable-target acceptance. [P closure](../verification/milestone-p-closure.md).
External deployment-specific acceptance and public image redistribution remain separate gates.

## Decision

Keep the legacy identity, resource catalogue and metadata markers for
existing installations. Select `portableV1` explicitly for a fresh
`orchestrix` or `custom` identity map. Reserve the legacy database names
and roles for the legacy lineage. Portable history uses its own two
metadata comments, pinned resource names and checksums, and IDs 1001 and
1002. Initialisation fails when the database contains unrecognised
application infrastructure. A partially applied portable installation is
resumable only when its history and corresponding bootstrap stage validate.

Use one relational contract. The baseline table, index, trigger and
persistence grants are the same in both catalogues. Portable migration SQL
receives the mapped role as a bound, transaction-local value. PostgreSQL
quotes that role as an identifier at the grant boundary. The adapter
verifies PostgreSQL 17, the actual database and login, the role membership
and capacity, ownership, effective isolation and ACLs. The migrator uses
an advisory lock, a repeatable read snapshot, and an explicit owner role.
Writes and history records share each migration transaction. An
unacknowledged commit requires validated status before a retry.

Provision database roles, passwords, transport and databases outside the
application with explicit operator authorisation. A test-only provision
may precede production. If both databases exist on the same cluster, the
other environment must deny access. The runtime login has no history
privileges. A portable runtime connection verifies the schema and effective
privilege boundary from the catalogues. The migrator validates the exact
history rows and hashes in its owner-scoped transaction.

Support mounted credentials through optional platform adapters in host
composition. Use descriptor-relative opens, trusted directory ownership,
a private single-link regular file and bounded UTF-8. macOS verifies APFS
ownership enforcement and the extended ACL. Linux requires the supported
local filesystem types and effective POSIX access modes. Unsupported
platforms or unverifiable permissions fail closed. Keep environment and
legacy Keychain as explicit alternatives. Core remains unchanged.

## Evolution

Apply future schema changes to both lineages using a shared reviewed SQL
resource when it has no identity-dependent commands. Keep lineage-specific
grants and bootstrap separate where needed. Pin each released resource in
its catalogue and verify baseline parity and both upgrade paths against
one persistence contract. Update the portable stage verifier alongside
intentional schema and grant changes. Old history remains immutable.
Migration IDs describe the SQL that ran in each lineage.

[Provisioning and live acceptance](../deployment/portable-postgresql.md) ·
[Original composition decision](0018-portable-composition-and-database-lineage.md)

## Milestone B acceptance update

[ADR 0021](0021-atomic-accounting-and-durable-scheduling.md) extends this decision
with atomic reservations, durable eligibility/leases and idempotent reconciliation.
New migrations 3/1003 preserve earlier immutable SQL. Implementation has local
database verification, full regression and six native hosted targets; exact
protected-test approval is applied and the private B branch is published. Monetary dispatch remains disabled. Earlier phase statements above retain
their historical scope. [B evidence](../verification/milestone-b.md)
