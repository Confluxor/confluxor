# ADR 0026 · Workspace membership authority

**Status** Draft. Offline and live acceptance pending.

Workspace authorisation has two inputs. The management identity boundary
authenticates an API bearer and resolves a canonical principal. Current
workspace membership grants workspace roles. CORE independently checks the
task owner or explicit delegate on each question operation.

Record membership as an append-only revision sequence in the existing
scheduler transaction. A workspace's first event is an explicitly configured
operator bootstrap. Admin actions and self-acceptance append attributable
events against an expected revision. Invitations grant the engineer role
after acceptance. Admin role changes require a distinct authorised action.

Bind team admission to the requesting membership revision. Revocation and
durable dispatch serialize through the scheduler state row. Recheck the
dispatched job and membership at coordinator effect boundaries. In-flight
calls are still governed by cancellation and settlement. Imported task
identities and a durable portal session are later concerns.

Issuer keys and client registration IDs are pinned per issuer. A controlled
configuration replacement supports key overlap and retirement. Strict crypto
policy treats key establishment and token signatures as independent
requirements. This decision uses the existing provider and storage
boundaries and preserves the opt-in deployment model.

[Milestone implementation and review gates](../implementation/milestone-t01.md)

## Recovered workspace authority

Recovery accepts a separately digest-pinned, complete authoritative membership event stream bound to the reviewed cutoff. Before opening the fenced listener the PostgreSQL scheduler compares all workspace/principal revisions against the restored history and replays every valid missing post-cutoff event under the existing lock and membership rules. It acknowledges the transition, typed decision and exact input digests together. The Worker also verifies the independent current identity withdrawal document and keeps its runtime floor. A contradictory history, older snapshot, scope mismatch or uncertain commit prevents startup. The supervisor supplies current evidence from outside the backup. [Isolated recovery](../deployment/recovery.md#reconcile-authority-before-restored-access)

The PostgreSQL scheduler rechecks mutable request identity, transport and invitation target verification immediately before committing membership and credit changes. If trust is withdrawn after staging, the scheduler rolls back the domain change and success attribution together. This also preserves administrator control to disable a target whose global identity link has been withdrawn. [Commit authority evidence](../verification/v06-workspace-mutation-commit.md)
